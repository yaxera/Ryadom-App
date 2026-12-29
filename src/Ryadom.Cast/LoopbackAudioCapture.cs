using System.Buffers.Binary;
using System.Threading.Channels;
using NAudio.Wave;
using Ryadom.Core;

namespace Ryadom.Cast;

/// <summary>
/// Captures what Windows is currently playing through WASAPI loopback and converts it to
/// interleaved 16-bit PCM. The receiver gets raw PCM; resampling is not needed because both
/// Windows and Android TV handle common 44.1/48 kHz stereo formats directly.
/// </summary>
internal sealed class LoopbackAudioCapture : IDisposable
{
    private static readonly Guid PcmSubFormat = new("00000001-0000-0010-8000-00aa00389b71");
    private static readonly Guid FloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");

    private readonly WasapiLoopbackCapture _capture;
    private readonly Channel<byte[]> _pcm = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(48)
    {
        SingleReader = true,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.DropOldest,
        AllowSynchronousContinuations = false
    });
    private readonly WaveFormatEncoding? _encoding;
    private readonly int _channels;
    private readonly int _bytesPerSample;
    private bool _started;
    private bool _disposed;

    public LoopbackAudioCapture()
    {
        _capture = new WasapiLoopbackCapture();
        var format = _capture.WaveFormat;
        _encoding = ResolveEncoding(format);
        _channels = format.Channels;
        SampleRate = format.SampleRate;
        _bytesPerSample = format.BitsPerSample / 8;
        OutputChannels = _channels <= 1 ? 1 : 2;
        IsSupported = _encoding is not null &&
                      _channels > 0 &&
                      SampleRate >= 8000 &&
                      SampleRate <= 192000 &&
                      (format.BitsPerSample is 8 or 16 or 24 or 32 or 64) &&
                      format.BlockAlign > 0;
        _capture.DataAvailable += OnDataAvailable;
        _capture.RecordingStopped += OnRecordingStopped;
    }

    public bool IsSupported { get; }
    public int SampleRate { get; }
    public int OutputChannels { get; }

    public CastAudioFormat AudioFormat =>
        new(SampleRate, OutputChannels, 16, CastAudioFormat.Pcm16);

    public ChannelReader<byte[]> PcmReader => _pcm.Reader;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsSupported)
        {
            throw new NotSupportedException("Формат системного звука не поддерживается.");
        }

        if (_started)
        {
            return;
        }

        _capture.StartRecording();
        _started = true;
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        _pcm.Writer.TryComplete(e.Exception);
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (!IsSupported || e.BytesRecorded <= 0)
        {
            return;
        }

        try
        {
            var frameSize = _channels * _bytesPerSample;
            var frames = e.BytesRecorded / frameSize;
            if (frames <= 0)
            {
                return;
            }

            var pcm = new byte[frames * OutputChannels * 2];
            var output = 0;
            for (var frame = 0; frame < frames; frame++)
            {
                var offset = frame * frameSize;
                if (OutputChannels == 1)
                {
                    WritePcm16(pcm.AsSpan(output, 2), ReadSample(e.Buffer, offset, 0));
                    output += 2;
                    continue;
                }

                var left = ReadSample(e.Buffer, offset, 0);
                var right = ReadSample(e.Buffer, offset, 1);
                if (_channels is 6 or 8)
                {
                    // Standard WAVE channel order: FL, FR, FC, LFE, BL, BR (and SL, SR for 7.1).
                    var center = ReadSample(e.Buffer, offset, 2);
                    left += center * 0.70710677f;
                    right += center * 0.70710677f;
                    left += ReadSample(e.Buffer, offset, 4) * 0.70710677f;
                    right += ReadSample(e.Buffer, offset, 5) * 0.70710677f;
                    if (_channels == 8)
                    {
                        left += ReadSample(e.Buffer, offset, 6) * 0.70710677f;
                        right += ReadSample(e.Buffer, offset, 7) * 0.70710677f;
                    }
                }

                WritePcm16(pcm.AsSpan(output, 2), left);
                WritePcm16(pcm.AsSpan(output + 2, 2), right);
                output += 4;
            }

            _pcm.Writer.TryWrite(pcm);
        }
        catch (Exception)
        {
            // A malformed WASAPI packet should not terminate the capture thread.
        }
    }

    private float ReadSample(byte[] buffer, int frameOffset, int channel)
    {
        var offset = frameOffset + channel * _bytesPerSample;
        switch (_encoding)
        {
            case WaveFormatEncoding.IeeeFloat when _bytesPerSample == 4:
                return BitConverter.Int32BitsToSingle(
                    BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(offset, 4)));
            case WaveFormatEncoding.IeeeFloat when _bytesPerSample == 8:
                return (float)BitConverter.Int64BitsToDouble(
                    BinaryPrimitives.ReadInt64LittleEndian(buffer.AsSpan(offset, 8)));
            case WaveFormatEncoding.Pcm:
                switch (_bytesPerSample)
                {
                    case 1:
                        return (buffer[offset] - 128) / 128f;
                    case 2:
                        return BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(offset, 2)) / 32768f;
                    case 3:
                        var value = buffer[offset] |
                                    (buffer[offset + 1] << 8) |
                                    (buffer[offset + 2] << 16);
                        if ((value & 0x800000) != 0)
                        {
                            value |= unchecked((int)0xFF000000);
                        }

                        return value / 8388608f;
                    case 4:
                        return BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(offset, 4)) / 2147483648f;
                }

                break;
        }

        return 0f;
    }

    private static void WritePcm16(Span<byte> destination, float sample)
    {
        var value = (int)MathF.Round(sample * 32767f);
        if (value > short.MaxValue)
        {
            value = short.MaxValue;
        }
        else if (value < short.MinValue)
        {
            value = short.MinValue;
        }

        BinaryPrimitives.WriteInt16LittleEndian(destination, (short)value);
    }

    private static WaveFormatEncoding? ResolveEncoding(WaveFormat format)
    {
        if (format.Encoding != WaveFormatEncoding.Extensible)
        {
            return format.Encoding;
        }

        if (format is WaveFormatExtensible extensible)
        {
            if (extensible.SubFormat == PcmSubFormat)
            {
                return WaveFormatEncoding.Pcm;
            }

            if (extensible.SubFormat == FloatSubFormat)
            {
                return WaveFormatEncoding.IeeeFloat;
            }
        }

        return null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _capture.DataAvailable -= OnDataAvailable;
        _capture.RecordingStopped -= OnRecordingStopped;
        try
        {
            if (_started)
            {
                _capture.StopRecording();
            }
        }
        catch
        {
        }

        try
        {
            _capture.Dispose();
        }
        catch
        {
        }

        _pcm.Writer.TryComplete();
    }
}
