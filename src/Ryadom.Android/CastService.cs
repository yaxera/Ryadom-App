using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Hardware.Display;
using Android.Media.Projection;
using Android.OS;
using Android.Views;
using Android.Widget;
using Ryadom.Core;
using AUri = Android.Net.Uri;

namespace Ryadom.Android;

/// <summary>
/// Foreground service that sends the phone screen (MediaProjection + JPEG frames)
/// or serves a chosen video over LAN HTTP to the "Ryadom.Cast" receiver.
/// </summary>
[Service(
    Name = "org.yaxera.ryadom.CastService",
    Exported = false,
    ForegroundServiceType = ForegroundService.TypeDataSync | ForegroundService.TypeMediaProjection)]
public sealed class CastService : Service
{
    public const string ActionStartScreen = "org.yaxera.ryadom.action.CAST_SCREEN";
    public const string ActionStartVideo = "org.yaxera.ryadom.action.CAST_VIDEO";
    public const string ActionStop = "org.yaxera.ryadom.action.CAST_STOP";

    public const string ExtraResultCode = "resultCode";
    public const string ExtraData = "data";
    public const string ExtraHost = "cast_host";
    public const string ExtraPort = "cast_port";
    public const string ExtraTargetName = "cast_target_name";
    public const string ExtraSenderId = "cast_sender_id";
    public const string ExtraSenderName = "cast_sender_name";
    public const string ExtraUri = "cast_uri";
    public const string ExtraTitle = "cast_title";
    public const string ExtraAudio = "cast_audio";

    private const string ChannelId = "ryadom_cast";
    private const int NotificationId = 1004;
    private const int AudioSampleRate = 48000;
    private const int AudioChannels = 2;
    private const int AudioBits = 16;
    private const int AudioChunkBytes = 4096;

    private static int _running;
    public static bool IsRunning => Volatile.Read(ref _running) == 1;
    public static string? ActiveMode { get; private set; }
    public static string? ActiveTarget { get; private set; }
    public static event Action? StateChanged;

    private readonly object _gate = new();
    private NotificationManager? _notifications;
    private CancellationTokenSource? _cts;
    private CastSenderClient? _client;
    private LocalVideoServer? _videoServer;
    private MediaProjection? _projection;
    private VirtualDisplay? _virtualDisplay;
    private global::Android.Media.ImageReader? _imageReader;
    private ImageAvailableListener? _imageListener;
    private global::Android.Media.AudioRecord? _audioRecord;
    private HandlerThread? _imageThread;
    private Handler? _imageHandler;
    private MediaProjection.Callback? _projectionCallback;
    private int _sendingFrame;
    private long _lastFrameTicks;
    private string _mode = "";

    public override void OnCreate()
    {
        base.OnCreate();
        _notifications = (NotificationManager)GetSystemService(NotificationService)!;
        var channel = new NotificationChannel(ChannelId, "Трансляция на ТВ", NotificationImportance.Low)
        {
            Description = "Показ экрана или видео на телевизоре."
        };
        channel.SetShowBadge(false);
        _notifications.CreateNotificationChannel(channel);
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent?.Action == ActionStop)
        {
            Finish();
            return StartCommandResult.NotSticky;
        }

        if (intent?.Action is not (ActionStartScreen or ActionStartVideo))
        {
            StopSelf();
            return StartCommandResult.NotSticky;
        }

        StopCurrentInternal();

        var isScreen = intent.Action == ActionStartScreen;
        var token = StartSession(isScreen ? CastProtocol.ModeScreen : CastProtocol.ModeVideo,
            intent.GetStringExtra(ExtraTargetName) ?? "телевизор");
        var host = intent.GetStringExtra(ExtraHost) ?? "";
        var port = intent.GetIntExtra(ExtraPort, 0);
        var senderId = intent.GetStringExtra(ExtraSenderId) ?? "";
        var senderName = intent.GetStringExtra(ExtraSenderName) ?? "";
        var audioAllowed = intent.GetBooleanExtra(ExtraAudio, false);

        try
        {
            StartForeground(
                NotificationId,
                BuildNotification($"Подключаемся к «{ActiveTarget}»…"),
                isScreen ? ForegroundService.TypeMediaProjection : ForegroundService.TypeDataSync);
        }
        catch (Exception ex)
        {
            ShowToast("Не удалось запустить трансляцию: " + ex.Message);
            Finish();
            return StartCommandResult.NotSticky;
        }

        if (isScreen)
        {
            var resultCode = intent.GetIntExtra(ExtraResultCode, 0);
            var data = intent.GetParcelableExtra(ExtraData) as Intent;
            _ = Task.Run(() => RunScreenAsync(
                resultCode, data, host, port, senderId, senderName, audioAllowed, token));
        }
        else
        {
            var uriText = intent.GetStringExtra(ExtraUri);
            var title = intent.GetStringExtra(ExtraTitle) ?? "Видео";
            _ = Task.Run(() => RunVideoAsync(uriText, title, host, port, senderId, senderName, token));
        }

        return StartCommandResult.NotSticky;
    }

    public override void OnDestroy()
    {
        StopCurrentInternal();
        base.OnDestroy();
    }

    public override IBinder? OnBind(Intent? intent) => null;

    private CancellationToken StartSession(string mode, string targetName)
    {
        var cts = new CancellationTokenSource();
        lock (_gate)
        {
            _cts = cts;
            _mode = mode;
        }

        ActiveMode = mode;
        ActiveTarget = targetName;
        Interlocked.Exchange(ref _running, 1);
        NotifyStateChanged();
        return cts.Token;
    }

    private async Task RunScreenAsync(
        int resultCode,
        Intent? data,
        string host,
        int port,
        string senderId,
        string senderName,
        bool audioAllowed,
        CancellationToken token)
    {
        global::Android.Media.AudioRecord? audioRecord = null;
        try
        {
            var manager = (MediaProjectionManager?)GetSystemService(MediaProjectionService);
            if (manager is null || data is null)
            {
                throw new InvalidOperationException("Нет разрешения на демонстрацию экрана.");
            }

            var projection = manager.GetMediaProjection(resultCode, data)
                ?? throw new InvalidOperationException("Не удалось получить доступ к экрану.");
            _projection = projection;
            if (audioAllowed)
            {
                audioRecord = TryCreateAudioRecord(projection);
            }

            var audioFormat = audioRecord is null
                ? null
                : new CastAudioFormat(AudioSampleRate, AudioChannels, AudioBits, CastAudioFormat.Pcm16);
            UpdateNotification("Ожидаем подтверждение на телевизоре…");
            var client = await ConnectAsync(host, port, senderId, senderName,
                CastProtocol.ModeScreen, null, null, audioFormat, token).ConfigureAwait(false);
            _client = client;
            if (token.IsCancellationRequested)
            {
                return;
            }

            var audioEnabled = audioRecord is not null && client.SupportsScreenAudio;
            if (audioRecord is not null)
            {
                if (audioEnabled)
                {
                    _audioRecord = audioRecord;
                    audioRecord = null;
                }
                else
                {
                    try { audioRecord.Release(); } catch { }
                    audioRecord = null;
                }
            }

            StartScreenCapture(client, token);
            if (audioEnabled)
            {
                StartAudioCapture(client, token);
            }

            UpdateNotification(audioEnabled
                ? $"Экран и звук транслируются на «{ActiveTarget}»."
                : $"Экран транслируется на «{ActiveTarget}».");
            await WatchControlAsync(client, token).ConfigureAwait(false);
        }
        catch (System.OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                ShowToast("Не удалось начать трансляцию экрана: " + ex.Message);
            }
        }
        finally
        {
            if (audioRecord is not null)
            {
                try { audioRecord.Release(); } catch { }
            }

            Finish();
        }
    }

    private async Task RunVideoAsync(
        string? uriText,
        string title,
        string host,
        int port,
        string senderId,
        string senderName,
        CancellationToken token)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(uriText))
            {
                throw new InvalidOperationException("Видео не выбрано.");
            }

            var uri = AUri.Parse(uriText) ?? throw new InvalidOperationException("Некорректная ссылка на видео.");
            var resolver = ContentResolver!;
            var mime = resolver.GetType(uri) ?? "video/mp4";
            var length = GetVideoLength(resolver, uri);
            if (length <= 0)
            {
                throw new InvalidOperationException("Не удалось определить размер видео. Выберите другой файл.");
            }

            var source = new CastVideoSource(title, mime, length, offset => Task.Run(async () =>
            {
                var stream = resolver.OpenInputStream(uri)
                    ?? throw new IOException("Не удалось открыть видео.");
                if (offset > 0)
                {
                    if (stream.CanSeek)
                    {
                        stream.Seek(offset, SeekOrigin.Begin);
                    }
                    else
                    {
                        await SkipAsync(stream, offset).ConfigureAwait(false);
                    }
                }

                return stream;
            }));
            _videoServer = await LocalVideoServer.StartAsync(source, token).ConfigureAwait(false);
            UpdateNotification("Ожидаем подтверждение на телевизоре…");
            var client = await ConnectAsync(host, port, senderId, senderName,
                CastProtocol.ModeVideo, title, _videoServer.Url, null, token).ConfigureAwait(false);
            _client = client;
            if (token.IsCancellationRequested)
            {
                return;
            }

            UpdateNotification($"Видео «{title}» воспроизводится на «{ActiveTarget}».");
            await WatchControlAsync(client, token).ConfigureAwait(false);
        }
        catch (System.OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                ShowToast("Не удалось воспроизвести видео: " + ex.Message);
            }
        }
        finally
        {
            Finish();
        }
    }

    private async Task<CastSenderClient> ConnectAsync(
        string host,
        int port,
        string senderId,
        string senderName,
        string mode,
        string? title,
        string? videoUrl,
        CastAudioFormat? audioFormat,
        CancellationToken token)
    {
        using var handshake = CancellationTokenSource.CreateLinkedTokenSource(token);
        handshake.CancelAfter(TimeSpan.FromSeconds(45));
        return await CastSenderClient.ConnectAsync(
            host,
            port,
            new CastHelloFrame
            {
                SenderId = senderId,
                SenderName = string.IsNullOrWhiteSpace(senderName) ? Build.Model ?? "Android" : senderName,
                Mode = mode,
                Title = title,
                VideoUrl = videoUrl,
                FrameVersion = CastProtocol.FrameVersion,
                Features = audioFormat is null ? null : CastProtocol.FeatureScreenAudio,
                AudioSampleRate = audioFormat?.SampleRate ?? 0,
                AudioChannels = audioFormat?.Channels ?? 0,
                AudioBits = audioFormat?.Bits ?? 0,
                AudioEncoding = audioFormat?.Encoding
            },
            handshake.Token).ConfigureAwait(false);
    }

    private async Task WatchControlAsync(CastSenderClient client, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var control = await client.ReadControlAsync(token).ConfigureAwait(false);
                if (control is null || control.Type == CastProtocol.StopType)
                {
                    return;
                }
            }
        }
        catch (System.OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (IOException)
        {
        }
    }

    private void StartScreenCapture(CastSenderClient client, CancellationToken token)
    {
        var projection = _projection ?? throw new InvalidOperationException("Нет доступа к экрану.");
        var metrics = Resources?.DisplayMetrics;
        var width = metrics?.WidthPixels ?? 1280;
        var height = metrics?.HeightPixels ?? 720;
        if (width <= 0 || height <= 0)
        {
            width = 1280;
            height = 720;
        }

        var longest = Math.Max(width, height);
        var scale = Math.Min(1.0, 1280.0 / longest);
        var targetWidth = Math.Max(2, (int)Math.Round(width * scale));
        var targetHeight = Math.Max(2, (int)Math.Round(height * scale));

        _imageThread = new HandlerThread("ryadom-cast-capture");
        _imageThread.Start();
        _imageHandler = new Handler(_imageThread.Looper!);

        _imageReader = global::Android.Media.ImageReader.NewInstance(
            targetWidth,
            targetHeight,
            (global::Android.Graphics.ImageFormatType)1, // PixelFormat.RGBA_8888
            3);
        _imageListener = new ImageAvailableListener(this);
        _imageReader.SetOnImageAvailableListener(_imageListener, _imageHandler);

        _projectionCallback = new ProjectionCallback(this);
        projection.RegisterCallback(_projectionCallback, _imageHandler);

        _virtualDisplay = projection.CreateVirtualDisplay(
            "RyadomCast",
            targetWidth,
            targetHeight,
            (int)(metrics?.DensityDpi ?? global::Android.Util.DisplayMetricsDensity.Default),
            DisplayFlags.None,
            _imageReader.Surface,
            null,
            _imageHandler);
    }

    private global::Android.Media.AudioRecord? TryCreateAudioRecord(MediaProjection projection)
    {
        try
        {
            if (CheckSelfPermission(global::Android.Manifest.Permission.RecordAudio) != Permission.Granted)
            {
                return null;
            }

            var config = new global::Android.Media.AudioPlaybackCaptureConfiguration.Builder(projection)
                .AddMatchingUsage(global::Android.Media.AudioUsageKind.Media)!
                .AddMatchingUsage(global::Android.Media.AudioUsageKind.Game)!
                .AddMatchingUsage(global::Android.Media.AudioUsageKind.Unknown)!
                .Build();
            var format = new global::Android.Media.AudioFormat.Builder()
                .SetEncoding(global::Android.Media.Encoding.Pcm16bit)!
                .SetSampleRate(AudioSampleRate)!
                .SetChannelMask(global::Android.Media.ChannelOut.Stereo)!
                .Build();
            var minBuffer = global::Android.Media.AudioRecord.GetMinBufferSize(
                AudioSampleRate,
                global::Android.Media.ChannelIn.Stereo,
                global::Android.Media.Encoding.Pcm16bit);
            var bufferSize = Math.Max(minBuffer > 0 ? minBuffer * 2 : AudioSampleRate, AudioSampleRate);
            var record = new global::Android.Media.AudioRecord.Builder()
                .SetAudioFormat(format)!
                .SetAudioPlaybackCaptureConfig(config)!
                .SetBufferSizeInBytes(bufferSize)!
                .Build();
            if (record is null || record.State != global::Android.Media.State.Initialized)
            {
                try { record?.Release(); } catch { }
                return null;
            }

            return record;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void StartAudioCapture(CastSenderClient client, CancellationToken token)
    {
        var record = _audioRecord;
        if (record is null)
        {
            return;
        }

        try
        {
            record.StartRecording();
            if (record.RecordingState != global::Android.Media.RecordState.Recording)
            {
                throw new InvalidOperationException("Захват звука не запустился.");
            }

            _ = Task.Run(() => RunAudioLoopAsync(client, token));
        }
        catch (Exception)
        {
            lock (_gate)
            {
                if (ReferenceEquals(_audioRecord, record))
                {
                    _audioRecord = null;
                }
            }

            try { record.Stop(); } catch { }
            try { record.Release(); } catch { }
            ShowToast("Не удалось захватить звук. Экран будет показан без звука.");
        }
    }

    private async Task RunAudioLoopAsync(CastSenderClient client, CancellationToken token)
    {
        var buffer = new byte[AudioChunkBytes];
        try
        {
            while (!token.IsCancellationRequested)
            {
                var record = _audioRecord;
                if (record is null)
                {
                    break;
                }

                var read = record.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                {
                    if (token.IsCancellationRequested)
                    {
                        break;
                    }

                    await Task.Delay(10, token).ConfigureAwait(false);
                    continue;
                }

                read &= ~1;
                if (read <= 0)
                {
                    continue;
                }

                await client.SendAudioFrameAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            }
        }
        catch (System.OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Java.Lang.Exception)
        {
        }
        catch (Exception)
        {
            // Video keeps running even if the audio device disappears mid-session.
        }
    }

    private async void HandleImageAvailable(global::Android.Media.ImageReader? reader)
    {
        if (reader is null)
        {
            return;
        }

        var now = System.Environment.TickCount64;
        if (now - _lastFrameTicks < 55)
        {
            return;
        }

        if (Interlocked.Exchange(ref _sendingFrame, 1) == 1)
        {
            return;
        }

        global::Android.Media.Image? image = null;
        Bitmap? raw = null;
        Bitmap? frame = null;
        try
        {
            image = reader.AcquireLatestImage();
            if (image is null)
            {
                return;
            }

            var planes = image.GetPlanes();
            if (planes is null || planes.Length == 0)
            {
                return;
            }

            var plane = planes[0];
            var buffer = plane.Buffer;
            if (buffer is null || plane.PixelStride <= 0)
            {
                return;
            }

            var width = image.Width;
            var height = image.Height;
            var paddedWidth = plane.RowStride / plane.PixelStride;
            if (paddedWidth < width || width <= 0 || height <= 0)
            {
                return;
            }

            raw = Bitmap.CreateBitmap(paddedWidth, height, Bitmap.Config.Argb8888!);
            raw.CopyPixelsFromBuffer(buffer);
            frame = paddedWidth == width
                ? raw
                : Bitmap.CreateBitmap(raw, 0, 0, width, height);
            using var output = new MemoryStream();
            frame.Compress(Bitmap.CompressFormat.Jpeg!, 72, output);
            var jpeg = output.ToArray();
            _lastFrameTicks = System.Environment.TickCount64;

            var client = _client;
            var cts = _cts;
            if (client is not null && cts is not null && !cts.IsCancellationRequested)
            {
                await client.SendScreenFrameAsync(jpeg, cts.Token).ConfigureAwait(false);
            }
        }
        catch (System.OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception)
        {
        }
        finally
        {
            Interlocked.Exchange(ref _sendingFrame, 0);
            try
            {
                if (frame is not null && !ReferenceEquals(frame, raw))
                {
                    frame.Recycle();
                }
            }
            catch
            {
            }

            try { raw?.Recycle(); } catch { }
            try { image?.Close(); } catch { }
        }
    }

    private void NotifyStateChanged()
    {
        try
        {
            StateChanged?.Invoke();
        }
        catch
        {
        }
    }

    private void UpdateNotification(string text)
    {
        try
        {
            _notifications?.Notify(NotificationId, BuildNotification(text));
        }
        catch
        {
        }
    }

    private Notification BuildNotification(string text)
    {
        var stopIntent = new Intent(this, typeof(CastService)).SetAction(ActionStop);
        var stopPending = PendingIntent.GetService(
            this,
            3,
            stopIntent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
        var openIntent = new Intent(this, typeof(MainActivity))
            .AddFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        var openPending = PendingIntent.GetActivity(
            this,
            0,
            openIntent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;
        return new Notification.Builder(this, ChannelId)
            .SetContentTitle("Трансляция на ТВ")
            .SetContentText(text)
            .SetSmallIcon(Resource.Drawable.ic_stat_ryadom)
            .SetContentIntent(openPending)
            .SetOnlyAlertOnce(true)
            .SetOngoing(true)
            .SetCategory(Notification.CategoryService)
            .AddAction(Resource.Drawable.ic_stat_ryadom, "Остановить", stopPending)
            .Build();
    }

    private void Finish()
    {
        StopCurrentInternal();
        try
        {
            StopForeground(StopForegroundFlags.Remove);
        }
        catch
        {
        }

        try
        {
            StopSelf();
        }
        catch
        {
        }
    }

    private void StopCurrentInternal()
    {
        CancellationTokenSource? cts;
        CastSenderClient? client;
        LocalVideoServer? server;
        MediaProjection? projection;
        VirtualDisplay? display;
        global::Android.Media.ImageReader? reader;
        ImageAvailableListener? listener;
        global::Android.Media.AudioRecord? audioRecord;
        HandlerThread? thread;
        MediaProjection.Callback? callback;

        lock (_gate)
        {
            cts = _cts;
            client = _client;
            server = _videoServer;
            projection = _projection;
            display = _virtualDisplay;
            reader = _imageReader;
            listener = _imageListener;
            audioRecord = _audioRecord;
            thread = _imageThread;
            callback = _projectionCallback;
            _cts = null;
            _client = null;
            _videoServer = null;
            _projection = null;
            _virtualDisplay = null;
            _imageReader = null;
            _imageListener = null;
            _audioRecord = null;
            _imageThread = null;
            _imageHandler = null;
            _projectionCallback = null;
            _mode = "";
        }

        var wasRunning = Interlocked.Exchange(ref _running, 0) == 1;
        ActiveMode = null;
        ActiveTarget = null;

        try { cts?.Cancel(); } catch { }
        try { audioRecord?.Stop(); } catch { }
        try { audioRecord?.Release(); } catch { }
        try { display?.Release(); } catch { }
        try { reader?.SetOnImageAvailableListener(null, null); } catch { }
        try { listener?.Dispose(); } catch { }
        try { reader?.Close(); } catch { }
        try
        {
            if (projection is not null && callback is not null)
            {
                projection.UnregisterCallback(callback);
            }
        }
        catch
        {
        }

        try { projection?.Stop(); } catch { }
        try { thread?.QuitSafely(); } catch { }
        try { thread?.Dispose(); } catch { }
        client?.Dispose();
        if (server is not null)
        {
            _ = server.DisposeAsync();
        }

        cts?.Dispose();
        if (wasRunning)
        {
            NotifyStateChanged();
        }
    }

    private void ShowToast(string message)
    {
        try
        {
            new Handler(Looper.MainLooper!).Post(() =>
                Toast.MakeText(this, message, ToastLength.Long)?.Show());
        }
        catch
        {
        }
    }

    private static long GetVideoLength(ContentResolver resolver, AUri uri)
    {
        try
        {
            using var descriptor = resolver.OpenAssetFileDescriptor(uri, "r");
            if (descriptor is not null && descriptor.Length > 0)
            {
                return descriptor.Length;
            }
        }
        catch
        {
        }

        try
        {
            using var cursor = resolver.Query(uri,
                new[] { global::Android.Provider.OpenableColumns.Size! }, null, null, null);
            if (cursor is not null && cursor.MoveToFirst())
            {
                var index = cursor.GetColumnIndex(global::Android.Provider.OpenableColumns.Size);
                if (index >= 0 && !cursor.IsNull(index))
                {
                    var size = cursor.GetLong(index);
                    if (size > 0)
                    {
                        return size;
                    }
                }
            }
        }
        catch
        {
        }

        return -1;
    }

    private static async Task SkipAsync(Stream stream, long count)
    {
        var buffer = new byte[64 * 1024];
        var remaining = count;
        while (remaining > 0)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0,
                (int)Math.Min(buffer.Length, remaining))).ConfigureAwait(false);
            if (read <= 0)
            {
                throw new IOException("Не удалось перейти к нужному месту видео.");
            }

            remaining -= read;
        }
    }

    private sealed class ImageAvailableListener : Java.Lang.Object, global::Android.Media.ImageReader.IOnImageAvailableListener
    {
        private readonly CastService _owner;

        public ImageAvailableListener(CastService owner)
        {
            _owner = owner;
        }

        public void OnImageAvailable(global::Android.Media.ImageReader? reader) =>
            _owner.HandleImageAvailable(reader);
    }

    private sealed class ProjectionCallback : MediaProjection.Callback
    {
        private readonly CastService _owner;

        public ProjectionCallback(CastService owner)
        {
            _owner = owner;
        }

        public override void OnStop()
        {
            _owner.Finish();
        }
    }
}
