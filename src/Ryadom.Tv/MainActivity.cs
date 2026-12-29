using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Widget;
using Ryadom.Core;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Path = System.IO.Path;

namespace Ryadom.Tv;

[Activity(
    Label = "Ryadom.Cast",
    MainLauncher = true,
    Exported = true,
    LaunchMode = LaunchMode.SingleTask,
    Theme = "@style/TvTheme",
    ScreenOrientation = ScreenOrientation.Landscape,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation |
                           ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize |
                           ConfigChanges.UiMode | ConfigChanges.Density)]
[IntentFilter(new[] { "android.intent.action.MAIN" },
    Categories = new[] { "android.intent.category.LEANBACK_LAUNCHER", "android.intent.category.LAUNCHER" })]
public sealed class MainActivity : Activity
{
    private static readonly Color BackgroundColor = Color.ParseColor("#0B1511");
    private static readonly Color PanelColor = Color.ParseColor("#12241D");
    private static readonly Color AccentColor = Color.ParseColor("#3ED39A");
    private static readonly Color TextColor = Color.ParseColor("#F2F6F3");
    private static readonly Color MutedColor = Color.ParseColor("#A4B5AD");
    private static readonly Color DangerColor = Color.ParseColor("#B54842");

    private TransferCoordinator? _coordinator;
    private TcpListener? _castListener;
    private CancellationTokenSource? _hostCts;
    private Android.Net.Wifi.WifiManager.MulticastLock? _multicastLock;
    private int _castPort;
    private int _busy;
    private bool _destroyed;

    private FrameLayout _root = null!;
    private LinearLayout _idlePanel = null!;
    private ImageView _screenView = null!;
    private VideoView _videoView = null!;
    private Bitmap? _displayedBitmap;
    private LinearLayout _overlay = null!;
    private TextView _overlayTitle = null!;
    private TextView _deviceNameText = null!;
    private TextView _statusText = null!;
    private Button _stopButton = null!;
    private MediaController? _mediaController;
    private AlertDialog? _permissionDialog;

    private readonly object _sessionGate = new();
    private CancellationTokenSource? _sessionCts;
    private Stream? _sessionStream;
    private string? _sessionMode;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Window?.AddFlags(WindowManagerFlags.Fullscreen | WindowManagerFlags.KeepScreenOn);
        SetContentView(BuildUi());
        AcquireMulticastLock();

        try
        {
            StartHosting();
        }
        catch (Exception ex)
        {
            _statusText.Text = "Не удалось запустить приём: " + ex.Message;
        }
    }

    protected override void OnResume()
    {
        base.OnResume();
        _coordinator?.AnnounceNow();
    }

    protected override void OnDestroy()
    {
        _destroyed = true;
        try { _permissionDialog?.Dismiss(); } catch { }
        try { _hostCts?.Cancel(); } catch { }
        try { _castListener?.Stop(); } catch { }
        _sessionCts?.Cancel();
        _coordinator?.Dispose();
        _coordinator = null;
        try { _multicastLock?.Release(); } catch { }
        base.OnDestroy();
    }

    public override void OnBackPressed()
    {
        if (Volatile.Read(ref _busy) != 0)
        {
            StopCurrentSession();
            return;
        }

        base.OnBackPressed();
    }

    private void StartHosting()
    {
        var store = new ConfigStore(Path.Combine(FilesDir!.AbsolutePath, "tv-profile"));
        var config = store.LoadOrCreate();
        var model = ConfigStore.SanitizeDisplayName(Build.Model, "ТВ");
        var preferredName = string.IsNullOrWhiteSpace(model) ? "Ryadom.Cast" : "Ryadom.Cast · " + model;
        if (string.IsNullOrWhiteSpace(config.DisplayName) ||
            !config.DisplayName.StartsWith("Ryadom.Cast", StringComparison.Ordinal))
        {
            config.DisplayName = preferredName;
        }

        config.AllowDiscovery = true;
        config.ReceiveFolder = Path.Combine(FilesDir.AbsolutePath, "inbox");
        Directory.CreateDirectory(config.ReceiveFolder);
        store.Save(config);
        _deviceNameText.Text = config.DisplayName;
        _statusText.Text = "Ожидание трансляции…";

        _castListener = new TcpListener(IPAddress.Any, 0);
        _castListener.Start(16);
        _castPort = ((IPEndPoint)_castListener.LocalEndpoint).Port;

        _coordinator = new TransferCoordinator(store, new CoordinatorOptions
        {
            AppVersion = "1.7.2",
            DeviceType = DeviceKinds.Tv,
            CastPort = _castPort,
            TcpPortOverride = 0
        });
        _coordinator.OfferReceived += request =>
        {
            try
            {
                _coordinator?.RespondToOffer(request.TransferId, false, false);
            }
            catch
            {
            }
        };
        _coordinator.Start();

        _hostCts = new CancellationTokenSource();
        _ = Task.Run(() => AcceptLoopAsync(_hostCts.Token));
        _statusText.Text = $"Ожидание трансляции…  Порт {_castPort}";
    }

    private async Task AcceptLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _castListener!.AcceptTcpClientAsync(token).ConfigureAwait(false);
            }
            catch (System.OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (token.IsCancellationRequested)
                {
                    break;
                }

                continue;
            }

            _ = Task.Run(() => HandleClientAsync(client, token));
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken hostToken)
    {
        using (client)
        {
            var accepted = false;
            try
            {
                client.NoDelay = true;
                using var stream = client.GetStream();
                var remoteIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "";

                string senderName;
                string mode;
                string title;
                string videoUrl;
                CastAudioFormat? audioFormat;
                using (var document = await CastProtocol.ReadJsonAsync(stream, hostToken).ConfigureAwait(false))
                {
                    var root = document.RootElement;
                    var isHello = CastProtocol.MessageType(root) == CastProtocol.HelloType;
                    var versionOk = root.TryGetProperty("version", out var versionElement) &&
                                    versionElement.TryGetInt32(out var version) &&
                                    version == CastProtocol.Version;
                    senderName = CastProtocol.GetString(root, "senderName") ?? "Устройство";
                    mode = CastProtocol.GetString(root, "mode") ?? "";
                    title = CastProtocol.GetString(root, "title") ?? "";
                    videoUrl = CastProtocol.GetString(root, "videoUrl") ?? "";
                    audioFormat = CastAudioFormat.FromHello(root);

                    if (!isHello || !versionOk ||
                        (mode != CastProtocol.ModeScreen && mode != CastProtocol.ModeVideo))
                    {
                        await DeclineAsync(stream, "Неподдерживаемый запрос трансляции.", hostToken).ConfigureAwait(false);
                        return;
                    }
                }

                senderName = senderName.Trim();
                if (senderName.Length > 80)
                {
                    senderName = senderName[..80];
                }

                if (senderName.Length == 0)
                {
                    senderName = "Устройство";
                }

                title = title.Trim();
                if (title.Length > 120)
                {
                    title = title[..120];
                }

                if (mode == CastProtocol.ModeVideo)
                {
                    if (!Uri.TryCreate(videoUrl, UriKind.Absolute, out var uri) ||
                        uri.Scheme != Uri.UriSchemeHttp ||
                        !string.Equals(uri.Host, remoteIp, StringComparison.OrdinalIgnoreCase) ||
                        uri.Port is <= 0 or > 65535)
                    {
                        await DeclineAsync(stream, "Некорректная ссылка на видео.", hostToken).ConfigureAwait(false);
                        return;
                    }

                    if (title.Length == 0)
                    {
                        title = "Видео";
                    }
                }

                if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
                {
                    await DeclineAsync(stream, "Телевизор уже показывает другую трансляцию.", hostToken).ConfigureAwait(false);
                    return;
                }

                try
                {
                    var allowed = await AskPermissionAsync(senderName, mode, title, hostToken).ConfigureAwait(false);
                    if (!allowed)
                    {
                        await DeclineAsync(stream, "Трансляция отклонена на телевизоре.", hostToken).ConfigureAwait(false);
                        return;
                    }

                    await CastProtocol.WriteJsonAsync(stream,
                        new CastControlFrame
                        {
                            Type = CastProtocol.AcceptType,
                            FrameVersion = CastProtocol.FrameVersion,
                            Features = CastProtocol.FeatureScreenAudio
                        },
                        hostToken).ConfigureAwait(false);
                    accepted = true;
                    await RunSessionAsync(
                        stream, mode, senderName, title, videoUrl, audioFormat, hostToken).ConfigureAwait(false);
                }
                finally
                {
                    Interlocked.Exchange(ref _busy, 0);
                    if (accepted)
                    {
                        RunOnUiThread(ExitSessionUi);
                    }
                    else
                    {
                        RunOnUiThread(ResetIdleUi);
                    }
                }
            }
            catch (System.OperationCanceledException)
            {
            }
            catch (IOException)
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
            }
        }
    }

    private static async Task DeclineAsync(Stream stream, string message, CancellationToken token)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(1500);
            await CastProtocol.WriteJsonAsync(stream,
                new CastControlFrame { Type = CastProtocol.DeclineType, Message = message },
                timeout.Token).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private Task<bool> AskPermissionAsync(string senderName, string mode, string title, CancellationToken token)
    {
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = token.Register(() =>
        {
            result.TrySetCanceled(token);
            RunOnUiThread(() =>
            {
                try { _permissionDialog?.Dismiss(); } catch { }
            });
        });

        RunOnUiThread(() =>
        {
            if (_destroyed)
            {
                result.TrySetResult(false);
                return;
            }

            var isVideo = mode == CastProtocol.ModeVideo;
            var dialog = new AlertDialog.Builder(this)
                .SetTitle(isVideo ? "Воспроизвести видео?" : "Показать экран?")
                .SetMessage(isVideo
                    ? $"{senderName} хочет включить видео «{title}» на этом телевизоре."
                    : $"{senderName} хочет показать свой экран на этом телевизоре.")
                .SetPositiveButton("Разрешить", (_, _) => result.TrySetResult(true))
                .SetNegativeButton("Отклонить", (_, _) => result.TrySetResult(false))
                .SetCancelable(false)
                .Show();
            _permissionDialog = dialog;
        });

        return result.Task;
    }

    private async Task RunSessionAsync(
        NetworkStream stream,
        string mode,
        string senderName,
        string title,
        string videoUrl,
        CastAudioFormat? audioFormat,
        CancellationToken hostToken)
    {
        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(hostToken);
        lock (_sessionGate)
        {
            _sessionCts = sessionCts;
            _sessionStream = stream;
            _sessionMode = mode;
        }

        RunOnUiThread(() => EnterSessionUi(mode, senderName, title, videoUrl));
        try
        {
            if (mode == CastProtocol.ModeScreen)
            {
                await ReceiveScreenAsync(stream, audioFormat, sessionCts.Token).ConfigureAwait(false);
            }
            else
            {
                await ReceiveVideoControlAsync(stream, sessionCts.Token).ConfigureAwait(false);
            }
        }
        finally
        {
            lock (_sessionGate)
            {
                if (ReferenceEquals(_sessionCts, sessionCts))
                {
                    _sessionCts = null;
                    _sessionStream = null;
                    _sessionMode = null;
                }
            }
        }
    }

    private async Task ReceiveScreenAsync(
        NetworkStream stream,
        CastAudioFormat? audioFormat,
        CancellationToken token)
    {
        TvAudioPlayer? audio = null;
        if (audioFormat is { IsPcm16: true })
        {
            try
            {
                audio = new TvAudioPlayer(this, audioFormat);
            }
            catch
            {
                audio = null;
            }
        }

        try
        {
            while (!token.IsCancellationRequested)
            {
                var payload = await CastProtocol.ReadFrameAsync(
                    stream, CastProtocol.MaxFrameBytes, token).ConfigureAwait(false);
                if (payload is null)
                {
                    break;
                }

                Bitmap? bitmap = null;
                if (payload.Length > 0 && payload[0] == CastProtocol.FrameKindAudioPcm16)
                {
                    if (payload.Length > 1)
                    {
                        audio?.Enqueue(payload.AsSpan(1));
                    }

                    continue;
                }

                if (payload.Length > 0 && payload[0] == CastProtocol.FrameKindJpeg)
                {
                    if (payload.Length > 1)
                    {
                        bitmap = BitmapFactory.DecodeByteArray(payload, 1, payload.Length - 1);
                    }
                }
                else
                {
                    bitmap = BitmapFactory.DecodeByteArray(payload, 0, payload.Length);
                }

                if (bitmap is null)
                {
                    continue;
                }

                var frame = bitmap;
                RunOnUiThread(() => ShowScreenFrame(frame));
            }
        }
        finally
        {
            audio?.Dispose();
        }
    }

    private void ShowScreenFrame(Bitmap bitmap)
    {
        if (_destroyed || Volatile.Read(ref _busy) == 0)
        {
            try { bitmap.Recycle(); } catch { }
            return;
        }

        var previous = _displayedBitmap;
        _displayedBitmap = bitmap;
        _screenView.SetImageBitmap(bitmap);
        if (previous is not null && !ReferenceEquals(previous, bitmap))
        {
            try { previous.Recycle(); } catch { }
        }
    }

    private void ClearScreenFrame()
    {
        _screenView.SetImageBitmap(null);
        var previous = _displayedBitmap;
        _displayedBitmap = null;
        if (previous is not null)
        {
            try { previous.Recycle(); } catch { }
        }
    }

    private async Task ReceiveVideoControlAsync(NetworkStream stream, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var payload = await CastProtocol.ReadFrameAsync(stream, CastProtocol.MaxJsonBytes, token).ConfigureAwait(false);
            if (payload is null)
            {
                break;
            }

            CastControlFrame? control = null;
            try
            {
                control = JsonSerializer.Deserialize<CastControlFrame>(payload, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                });
            }
            catch (JsonException)
            {
            }

            if (control?.Type == CastProtocol.StopType)
            {
                break;
            }
        }
    }

    private void StopCurrentSession()
    {
        CancellationTokenSource? cts;
        Stream? stream;
        lock (_sessionGate)
        {
            cts = _sessionCts;
            stream = _sessionStream;
        }

        if (stream is null)
        {
            try { cts?.Cancel(); } catch { }
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                using var timeout = new CancellationTokenSource(700);
                await CastProtocol.WriteJsonAsync(stream,
                    new CastControlFrame { Type = CastProtocol.StopType }, timeout.Token).ConfigureAwait(false);
            }
            catch
            {
            }

            try { cts?.Cancel(); } catch { }
            try { stream.Dispose(); } catch { }
        });
    }

    private View BuildUi()
    {
        _root = new FrameLayout(this);
        _root.SetBackgroundColor(BackgroundColor);

        _screenView = new ImageView(this)
        {
            Visibility = ViewStates.Gone
        };
        _screenView.SetBackgroundColor(Color.Black);
        _screenView.SetScaleType(ImageView.ScaleType.FitCenter);
        _root.AddView(_screenView, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        _videoView = new VideoView(this)
        {
            Visibility = ViewStates.Gone,
            Focusable = true,
            FocusableInTouchMode = true
        };
        _videoView.SetBackgroundColor(Color.Black);
        _videoView.Completion += (_, _) => StopCurrentSession();
        _videoView.Error += (_, _) =>
        {
            RunOnUiThread(() => _statusText.Text = "Не удалось воспроизвести видео. Проверьте формат и сеть.");
            StopCurrentSession();
        };
        _mediaController = new MediaController(this);
        _mediaController.SetMediaPlayer(_videoView);
        _mediaController.SetAnchorView(_videoView);
        _videoView.SetMediaController(_mediaController);
        _root.AddView(_videoView, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        _idlePanel = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical
        };
        _idlePanel.SetGravity(GravityFlags.Center);
        _idlePanel.SetPadding(Dp(48), Dp(32), Dp(48), Dp(32));

        var title = new TextView(this) { Text = "Ryadom.Cast" };
        title.SetTextColor(TextColor);
        title.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 34f);
        title.SetTypeface(Typeface.Default, TypefaceStyle.Bold);
        title.Gravity = GravityFlags.CenterHorizontal;
        _idlePanel.AddView(title);

        var subtitle = new TextView(this) { Text = "Приём экрана и видео с компьютера и телефона" };
        subtitle.SetTextColor(MutedColor);
        subtitle.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 18f);
        subtitle.Gravity = GravityFlags.CenterHorizontal;
        subtitle.SetPadding(0, Dp(8), 0, 0);
        _idlePanel.AddView(subtitle);

        var card = new LinearLayout(this) { Orientation = Orientation.Vertical };
        var cardBackground = new Android.Graphics.Drawables.GradientDrawable();
        cardBackground.SetColor(PanelColor);
        cardBackground.SetCornerRadius(Dp(18));
        cardBackground.SetStroke(Dp(1), Color.ParseColor("#24483A"));
        card.Background = cardBackground;
        card.SetPadding(Dp(36), Dp(22), Dp(36), Dp(22));
        var cardParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            Gravity = GravityFlags.CenterHorizontal
        };
        cardParams.TopMargin = Dp(28);
        _idlePanel.AddView(card, cardParams);

        var deviceLabel = new TextView(this) { Text = "Этот телевизор" };
        deviceLabel.SetTextColor(MutedColor);
        deviceLabel.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 13f);
        deviceLabel.Gravity = GravityFlags.CenterHorizontal;
        card.AddView(deviceLabel);

        _deviceNameText = new TextView(this) { Text = "Ryadom.Cast" };
        _deviceNameText.SetTextColor(TextColor);
        _deviceNameText.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 21f);
        _deviceNameText.SetTypeface(Typeface.Default, TypefaceStyle.Bold);
        _deviceNameText.Gravity = GravityFlags.CenterHorizontal;
        _deviceNameText.SetPadding(0, Dp(4), 0, 0);
        card.AddView(_deviceNameText);

        _statusText = new TextView(this) { Text = "Ожидание трансляции…" };
        _statusText.SetTextColor(AccentColor);
        _statusText.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 16f);
        _statusText.Gravity = GravityFlags.CenterHorizontal;
        _statusText.SetPadding(0, Dp(12), 0, 0);
        card.AddView(_statusText);

        var hint = new TextView(this)
        {
            Text = "Запустите «Рядом» на компьютере или телефоне и выберите трансляцию на этот телевизор."
        };
        hint.SetTextColor(MutedColor);
        hint.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 15f);
        hint.Gravity = GravityFlags.CenterHorizontal;
        hint.SetPadding(0, Dp(18), 0, 0);
        _idlePanel.AddView(hint);

        _root.AddView(_idlePanel, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        _overlay = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            Visibility = ViewStates.Gone
        };
        _overlay.SetGravity(GravityFlags.CenterVertical);
        _overlay.SetBackgroundColor(Color.ParseColor("#99000000"));
        _overlay.SetPadding(Dp(22), Dp(12), Dp(22), Dp(12));

        _overlayTitle = new TextView(this);
        _overlayTitle.SetTextColor(TextColor);
        _overlayTitle.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 16f);
        _overlayTitle.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        _overlayTitle.SetSingleLine(true);
        _overlay.AddView(_overlayTitle, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));

        _stopButton = new Button(this) { Text = "Остановить", Focusable = true };
        _stopButton.SetAllCaps(false);
        _stopButton.SetTextColor(Color.White);
        _stopButton.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 15f);
        _stopButton.SetPadding(Dp(18), Dp(8), Dp(18), Dp(8));
        _stopButton.SetBackgroundColor(DangerColor);
        _stopButton.FocusChange += (_, e) =>
        {
            _stopButton.SetBackgroundColor(e.HasFocus ? Color.ParseColor("#E06A62") : DangerColor);
        };
        _stopButton.Click += (_, _) => StopCurrentSession();
        _overlay.AddView(_stopButton);

        var overlayParams = new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            Gravity = GravityFlags.Top
        };
        _root.AddView(_overlay, overlayParams);

        return _root;
    }

    private void EnterSessionUi(string mode, string senderName, string title, string videoUrl)
    {
        if (_destroyed)
        {
            return;
        }

        _idlePanel.Visibility = ViewStates.Gone;
        _overlay.Visibility = ViewStates.Visible;
        _overlayTitle.Text = string.IsNullOrWhiteSpace(title)
            ? senderName
            : $"{senderName} — {title}";

        if (mode == CastProtocol.ModeVideo)
        {
            _screenView.Visibility = ViewStates.Gone;
            _videoView.Visibility = ViewStates.Visible;
            try
            {
                _videoView.SetVideoURI(Android.Net.Uri.Parse(videoUrl));
                _videoView.RequestFocus();
                _videoView.Start();
                _mediaController?.Show(0);
            }
            catch
            {
                _overlayTitle.Text = "Не удалось запустить видео";
                StopCurrentSession();
            }
        }
        else
        {
            _videoView.Visibility = ViewStates.Gone;
            ClearScreenFrame();
            _screenView.Visibility = ViewStates.Visible;
            _stopButton.RequestFocus();
        }
    }

    private void ExitSessionUi()
    {
        try { _videoView.StopPlayback(); } catch { }
        _videoView.Visibility = ViewStates.Gone;
        _screenView.Visibility = ViewStates.Gone;
        ClearScreenFrame();
        ResetIdleUi();
    }

    private void ResetIdleUi()
    {
        if (_destroyed)
        {
            return;
        }

        _overlay.Visibility = ViewStates.Gone;
        if (Volatile.Read(ref _busy) == 0)
        {
            _videoView.Visibility = ViewStates.Gone;
            _screenView.Visibility = ViewStates.Gone;
            _idlePanel.Visibility = ViewStates.Visible;
            _statusText.Text = "Ожидание трансляции…";
        }
    }

    private void AcquireMulticastLock()
    {
        try
        {
            var wifi = (Android.Net.Wifi.WifiManager?)Application.Context.GetSystemService(Context.WifiService);
            _multicastLock = wifi?.CreateMulticastLock("ryadom-tv-discovery");
            if (_multicastLock is not null)
            {
                _multicastLock.SetReferenceCounted(false);
                _multicastLock.Acquire();
            }
        }
        catch
        {
        }
    }

    private int Dp(int value) => (int)(value * Resources?.DisplayMetrics?.Density ?? value);
}
