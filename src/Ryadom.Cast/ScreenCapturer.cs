using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Ryadom.Cast;

/// <summary>Captures the Windows desktop with GDI and encodes a JPEG frame with WPF.</summary>
internal sealed class ScreenCapturer : IDisposable
{
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;
    private const uint Srccopy = 0x00CC0020;
    private const uint CaptureBlt = 0x40000000;

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        public uint Colors;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(
        IntPtr hDC,
        ref BitmapInfo bitmapInfo,
        uint usage,
        out IntPtr bits,
        IntPtr section,
        uint offset);

    [DllImport("gdi32.dll")]
    private static extern bool StretchBlt(
        IntPtr hDest,
        int xDest,
        int yDest,
        int destWidth,
        int destHeight,
        IntPtr hSrc,
        int xSrc,
        int ySrc,
        int sourceWidth,
        int sourceHeight,
        uint rop);

    [DllImport("gdi32.dll")]
    private static extern int SetStretchBltMode(IntPtr hDC, int mode);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hDC);

    private IntPtr _screenDc;
    private IntPtr _memoryDc;
    private IntPtr _bitmap;
    private IntPtr _oldBitmap;
    private IntPtr _bits;
    private int _width;
    private int _height;
    private byte[] _pixels = Array.Empty<byte>();
    private bool _disposed;

    public ScreenCapturer()
    {
        _screenDc = GetDC(IntPtr.Zero);
        if (_screenDc == IntPtr.Zero)
        {
            throw new InvalidOperationException("Не удалось получить доступ к экрану.");
        }

        _memoryDc = CreateCompatibleDC(_screenDc);
        if (_memoryDc == IntPtr.Zero)
        {
            ReleaseDC(IntPtr.Zero, _screenDc);
            _screenDc = IntPtr.Zero;
            throw new InvalidOperationException("Не удалось подготовить захват экрана.");
        }
    }

    public byte[] CaptureJpeg(int maxWidth, int maxHeight, int quality = 72)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(ScreenCapturer));
        }

        if (maxWidth <= 0 || maxHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxWidth));
        }

        quality = Math.Clamp(quality, 1, 100);
        var left = GetSystemMetrics(SmXVirtualScreen);
        var top = GetSystemMetrics(SmYVirtualScreen);
        var width = GetSystemMetrics(SmCxVirtualScreen);
        var height = GetSystemMetrics(SmCyVirtualScreen);
        if (width <= 0 || height <= 0)
        {
            left = 0;
            top = 0;
            width = GetSystemMetrics(0);
            height = GetSystemMetrics(1);
        }

        if (width <= 0 || height <= 0)
        {
            throw new InvalidOperationException("Не удалось определить размер экрана.");
        }

        // Scale directly in GDI instead of copying and resizing a 4K framebuffer on every frame.
        // It keeps the encoder fast enough for smooth mirroring while preserving much of the detail.
        var scale = Math.Min(1.0, Math.Min((double)maxWidth / width, (double)maxHeight / height));
        var targetWidth = Math.Max(2, (int)Math.Round(width * scale));
        var targetHeight = Math.Max(2, (int)Math.Round(height * scale));
        EnsureSurface(targetWidth, targetHeight);
        SetStretchBltMode(_memoryDc, 4); // HALFTONE
        if (!StretchBlt(
                _memoryDc,
                0,
                0,
                targetWidth,
                targetHeight,
                _screenDc,
                left,
                top,
                width,
                height,
                Srccopy | CaptureBlt))
        {
            throw new InvalidOperationException("Не удалось захватить изображение экрана.");
        }

        var bytes = targetWidth * targetHeight * 4;
        if (_pixels.Length != bytes)
        {
            _pixels = new byte[bytes];
        }

        Marshal.Copy(_bits, _pixels, 0, bytes);
        var source = BitmapSource.Create(
            targetWidth, targetHeight, 96, 96, PixelFormats.Bgr32, null, _pixels, targetWidth * 4);

        var encoder = new JpegBitmapEncoder { QualityLevel = quality };
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    private void EnsureSurface(int width, int height)
    {
        if (_bitmap != IntPtr.Zero && width == _width && height == _height)
        {
            return;
        }

        ReleaseSurface();
        var info = new BitmapInfo();
        info.Header.Size = (uint)Marshal.SizeOf<BitmapInfoHeader>();
        info.Header.Width = width;
        info.Header.Height = -height;
        info.Header.Planes = 1;
        info.Header.BitCount = 32;
        info.Header.Compression = 0;
        var bitmap = CreateDIBSection(_memoryDc, ref info, 0, out var bits, IntPtr.Zero, 0);
        if (bitmap == IntPtr.Zero || bits == IntPtr.Zero)
        {
            if (bitmap != IntPtr.Zero)
            {
                DeleteObject(bitmap);
            }

            throw new InvalidOperationException("Не удалось выделить буфер для захвата экрана.");
        }

        _bitmap = bitmap;
        _bits = bits;
        _width = width;
        _height = height;
        _oldBitmap = SelectObject(_memoryDc, _bitmap);
    }

    private void ReleaseSurface()
    {
        if (_memoryDc != IntPtr.Zero && _oldBitmap != IntPtr.Zero)
        {
            SelectObject(_memoryDc, _oldBitmap);
            _oldBitmap = IntPtr.Zero;
        }

        if (_bitmap != IntPtr.Zero)
        {
            DeleteObject(_bitmap);
            _bitmap = IntPtr.Zero;
        }

        _bits = IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ReleaseSurface();
        if (_memoryDc != IntPtr.Zero)
        {
            DeleteDC(_memoryDc);
            _memoryDc = IntPtr.Zero;
        }

        if (_screenDc != IntPtr.Zero)
        {
            ReleaseDC(IntPtr.Zero, _screenDc);
            _screenDc = IntPtr.Zero;
        }
    }
}
