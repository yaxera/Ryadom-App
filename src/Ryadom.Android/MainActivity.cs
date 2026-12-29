using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Media.Projection;
using Android.OS;
using Android.Provider;
using Android.Views;
using Android.Widget;
using Ryadom.Core;
using AUri = Android.Net.Uri;
using Path = System.IO.Path;

namespace Ryadom.Android;

[Activity(
    Label = "Рядом",
    MainLauncher = true,
    Exported = true,
    Theme = "@style/AppTheme",
    LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation |
                           ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize |
                           ConfigChanges.UiMode | ConfigChanges.Density)]
public sealed class MainActivity : Activity
{
    private const int PickFilesRequest = 1001;
    private const int PickFolderRequest = 1002;
    private const int NotificationPermissionRequest = 1003;
    private const int PickReceiveFolderRequest = 1004;
    private const int CastScreenRequest = 1005;
    private const int CastVideoRequest = 1006;
    private const int CastAudioPermissionRequest = 1007;
    private const int MaxFilesPerTransfer = 20_000;
    private static bool _isVisible;
    public static bool IsVisible => _isVisible;

    private RyadomSession? _session;
    private FrameLayout _root = null!;
    private FrameLayout _host = null!;
    private AppOverlayHost? _overlayHost;
    private ScrollView? _scroll;
    private LinearLayout? _content;
    private LinearLayout? _deviceList;
    private LinearLayout? _emptyState;
    private TextView? _countBadge;
    private LinearLayout? _updateBanner;
    private TextView? _updateBannerTitle;
    private Button? _updateButton;
    private readonly List<StagedGroup> _groups = new();
    private readonly List<PeerInfo> _peers = new();
    private string? _pendingPeerId;
    private string? _pendingPeerName;
    private bool _pendingBroadcast;
    private bool _busyStaging;
    private bool _offerDialogOpen;
    private bool _destinationDialogOpen;
    private OfferRequest? _offerAwaitingDestination;
    private bool _offerRemember;
    private CastTargetInfo? _pendingCastTarget;
    private bool _pendingCastAudio;
    private TextView? _castStatusText;
    private Button? _castScreenButton;
    private Button? _castVideoButton;
    private Button? _castStopButton;
    private string? _startupError;
    private ScreenKind _currentScreen = ScreenKind.Main;
    private HistoryScreen? _historyScreen;
    private SettingsScreen? _settingsScreen;
    private OnboardingScreen? _onboardingScreen;
    private Handler? _clipboardHandler;
    private Java.Lang.IRunnable? _clipboardRunnable;

    private enum ScreenKind
    {
        Main,
        History,
        Settings,
        Onboarding
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Window?.SetDecorFitsSystemWindows(false);
        Window?.SetStatusBarColor(Color.Transparent);
        Window?.SetNavigationBarColor(Color.Transparent);

        SetContentView(BuildRoot());
        ApplyInsets();

        var extraPeer = Intent?.GetStringExtra("extra_peer");
        if (!string.IsNullOrWhiteSpace(extraPeer))
        {
            RyadomSession.ExtraPeer = extraPeer;
        }

        var extraTcpPort = Intent?.GetIntExtra("tcp_port", 0) ?? 0;
        if (extraTcpPort is > 0 and <= 65535)
        {
            RyadomSession.TestTcpPort = extraTcpPort;
        }

        _session = RyadomSession.Instance;
        _session.PeersChanged += OnPeersChanged;
        _session.TransferChanged += OnTransferChanged;
        _session.OfferArrived += OnOfferArrived;
        _session.UpdateStateChanged += OnUpdateStateChanged;
        _session.ConfigChanged += OnConfigChanged;
        CastService.StateChanged += OnCastStateChanged;

        try
        {
            _session.Start();
            StartForegroundService(new Intent(this, typeof(RyadomService)));
        }
        catch (Exception ex)
        {
            _startupError = ex.Message;
            ShowNotice("Не удалось запустить приём файлов: " + ex.Message, NoticeTone.Error, true);
        }

        if (Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu &&
            CheckSelfPermission(global::Android.Manifest.Permission.PostNotifications) != Permission.Granted)
        {
            RequestPermissions(
                new[] { global::Android.Manifest.Permission.PostNotifications },
                NotificationPermissionRequest);
        }

        LoadPeers(_session.Coordinator.GetPeers());
        _overlayHost?.UpdateTransfers(_session.Coordinator.GetTransferSnapshots());
        ShowMainScreen();
        if (!_session.Coordinator.OnboardingCompleted)
        {
            ShowOnboardingScreen();
        }
    }

    protected override void OnResume()
    {
        base.OnResume();
        _isVisible = true;
        try
        {
            var manager = (NotificationManager?)GetSystemService(NotificationService);
            manager?.Cancel(RyadomService.IncomingNotificationId);
        }
        catch
        {
        }

        if (_session is not null)
        {
            LoadPeers(_session.Coordinator.GetPeers());
            if (_currentScreen == ScreenKind.Main)
            {
                RefreshMainDevices();
            }
            else if (_currentScreen == ScreenKind.History)
            {
                _historyScreen?.Refresh();
            }

            StartClipboardPolling();
            _session.Coordinator.AnnounceNow();
            UpdateCastUi();
            UpdateTransferStatusBar();
        }

        // The file picker and a fresh launch may leave the list scrolled past the
        // recipients. Always bring the recipients and the empty-state hint back into view.
        _scroll?.Post(() => _scroll?.ScrollTo(0, 0));
        ShowNextPendingOffer();
    }

    protected override void OnPause()
    {
        _isVisible = false;
        StopClipboardPolling();
        if (_session?.Coordinator.ClipboardSyncEnabled == true)
        {
            _session.Coordinator.SetLocalClipboardText(null);
        }

        base.OnPause();
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        ShowNextPendingOffer();
    }

    protected override void OnDestroy()
    {
        StopClipboardPolling();
        if (_session is not null)
        {
            _session.PeersChanged -= OnPeersChanged;
            _session.TransferChanged -= OnTransferChanged;
            _session.OfferArrived -= OnOfferArrived;
            _session.UpdateStateChanged -= OnUpdateStateChanged;
            _session.ConfigChanged -= OnConfigChanged;
        }
        CastService.StateChanged -= OnCastStateChanged;
        _overlayHost?.Dispose();

        if (IsFinishing)
        {
            _isVisible = false;
        }

        base.OnDestroy();
    }

    // ----- Layout ----------------------------------------------------------

    private FrameLayout BuildRoot()
    {
        _root = new FrameLayout(this);
        _root.SetBackgroundColor(Ui.Background);
        _host = new FrameLayout(this);
        _root.AddView(_host, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _overlayHost = new AppOverlayHost(this, _root);
        return _root;
    }

    internal static void Notify(
        Activity activity,
        string message,
        NoticeTone tone = NoticeTone.Info,
        bool longDuration = false)
    {
        if (activity is MainActivity main && main._overlayHost is not null)
        {
            main._overlayHost.ShowNotice(message, tone, longDuration);
            return;
        }

        Toast.MakeText(activity, message, longDuration ? ToastLength.Long : ToastLength.Short)?.Show();
    }

    private void ShowNotice(
        string message,
        NoticeTone tone = NoticeTone.Info,
        bool longDuration = false) =>
        Notify(this, message, tone, longDuration);

    private void UpdateTransferStatusBar() =>
        _overlayHost?.UpdateTransfers(_session?.Coordinator.GetTransferSnapshots());

    private void ShowScreen(View view, ScreenKind kind)
    {
        _currentScreen = kind;
        _host.RemoveAllViews();
        _host.AddView(view, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
    }

    private void ShowMainScreen()
    {
        _historyScreen = null;
        _settingsScreen = null;
        _onboardingScreen = null;
        var view = BuildMainScreen();
        ShowScreen(view, ScreenKind.Main);
        _session?.Coordinator.AnnounceNow();
        RefreshUpdateBanner();
        RefreshMainDevices();
        UpdateCastUi();
    }

    private void ShowHistoryScreen()
    {
        if (_session is null)
        {
            return;
        }

        _historyScreen = new HistoryScreen(this, _session, ShowMainScreen, OpenLocalFile);
        _settingsScreen = null;
        _onboardingScreen = null;
        ShowScreen(_historyScreen.Root, ScreenKind.History);
    }

    private void ShowSettingsScreen()
    {
        if (_session is null)
        {
            return;
        }

        _settingsScreen = new SettingsScreen(this, _session, ShowMainScreen, StopAndExit, OpenAvailableUpdate);
        _historyScreen = null;
        _onboardingScreen = null;
        ShowScreen(_settingsScreen.Root, ScreenKind.Settings);
    }

    private void ShowOnboardingScreen()
    {
        if (_session is null)
        {
            return;
        }

        _onboardingScreen = new OnboardingScreen(this, _session, ShowMainScreen);
        _historyScreen = null;
        _settingsScreen = null;
        ShowScreen(_onboardingScreen.Root, ScreenKind.Onboarding);
    }

    public override void OnBackPressed()
    {
        if (_currentScreen == ScreenKind.Main)
        {
            base.OnBackPressed();
            return;
        }

        if (_currentScreen == ScreenKind.Onboarding)
        {
            return;
        }

        ShowMainScreen();
    }

    private LinearLayout BuildMainHeader()
    {
        var header = Ui.Row(this);
        header.SetGravity(GravityFlags.CenterVertical);
        header.SetPadding(Ui.Dp(this, 16), Ui.Dp(this, 12), Ui.Dp(this, 10), Ui.Dp(this, 10));
        var logo = new ImageView(this);
        logo.SetImageResource(Resource.Mipmap.icon);
        logo.SetScaleType(ImageView.ScaleType.FitCenter);
        header.AddView(logo, new LinearLayout.LayoutParams(Ui.Dp(this, 36), Ui.Dp(this, 36))
        {
            RightMargin = Ui.Dp(this, 9)
        });
        header.AddView(Ui.Text(this, "Рядом", 23f, Ui.Ink, bold: true));
        header.AddView(new Space(this), new LinearLayout.LayoutParams(0, 1, 1f));

        var history = Ui.Button(this, "🕘", Color.Transparent, Ui.Ink, 18f, 9, 4);
        history.ContentDescription = "История передач";
        history.Click += (_, _) => ShowHistoryScreen();
        header.AddView(history, new LinearLayout.LayoutParams(
            Ui.Dp(this, 42), Ui.Dp(this, 42)));

        var settings = Ui.Button(this, "⚙", Color.Transparent, Ui.Ink, 20f, 9, 4);
        settings.ContentDescription = "Настройки";
        settings.Click += (_, _) => ShowSettingsScreen();
        header.AddView(settings, new LinearLayout.LayoutParams(
            Ui.Dp(this, 42), Ui.Dp(this, 42)));
        return header;
    }

    private LinearLayout BuildUpdateBanner()
    {
        _updateBanner = Ui.Row(this);
        _updateBanner.Background = Ui.Round(this, Ui.AccentSoft, 16);
        _updateBanner.SetPadding(Ui.Dp(this, 13), Ui.Dp(this, 10), Ui.Dp(this, 13), Ui.Dp(this, 10));
        _updateBanner.SetGravity(GravityFlags.CenterVertical);
        _updateBanner.Visibility = ViewStates.Gone;
        var bannerText = Ui.Column(this);
        _updateBanner.AddView(bannerText, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        _updateBannerTitle = Ui.Text(this, "Доступно обновление", 13.5f, Ui.Accent, bold: true);
        bannerText.AddView(_updateBannerTitle);
        var updateSub = Ui.Text(this, "Откройте GitHub и скачайте новый APK.", 11.5f, Ui.Accent);
        var subParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(this, 2)
        };
        bannerText.AddView(updateSub, subParams);
        _updateButton = Ui.Button(this, "Скачать", Ui.Accent, Ui.White, 12.5f, 13, 7);
        _updateButton.ContentDescription = "Открыть страницу обновления";
        _updateButton.Click += (_, _) => OpenAvailableUpdate();
        var buttonParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            LeftMargin = Ui.Dp(this, 8)
        };
        _updateBanner.AddView(_updateButton, buttonParams);
        return _updateBanner;
    }

    private LinearLayout BuildMainScreen()
    {
        var screen = Ui.Column(this);
        screen.SetBackgroundColor(Ui.Background);
        screen.AddView(BuildMainHeader(), new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));

        _scroll = new ScrollView(this)
        {
            VerticalScrollBarEnabled = false,
            FillViewport = false
        };
        screen.AddView(_scroll, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, 0, 1f));

        _content = Ui.Column(this);
        _content.SetPadding(Ui.Dp(this, 16), Ui.Dp(this, 2), Ui.Dp(this, 16), Ui.Dp(this, 16));
        _scroll.AddView(_content, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));

        var banner = BuildUpdateBanner();
        _content.AddView(banner, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = Ui.Dp(this, 10)
        });

        var heading = Ui.Row(this);
        heading.SetGravity(GravityFlags.CenterVertical);
        heading.AddView(Ui.Text(this, "Устройства рядом", 18f, Ui.Ink, bold: true));
        _countBadge = Ui.Text(this, "0", 11f, Ui.Accent, medium: true);
        _countBadge.Background = Ui.Round(this, Ui.AccentSoft, 10);
        _countBadge.SetPadding(Ui.Dp(this, 8), Ui.Dp(this, 3), Ui.Dp(this, 8), Ui.Dp(this, 3));
        heading.AddView(_countBadge, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            LeftMargin = Ui.Dp(this, 8)
        });
        heading.AddView(new Space(this), new LinearLayout.LayoutParams(0, 1, 1f));
        var refresh = Ui.SoftButton(this, "Обновить");
        refresh.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 12f);
        refresh.ContentDescription = "Обновить список устройств";
        refresh.Click += (_, _) => RefreshDevices();
        heading.AddView(refresh);
        _content.AddView(heading, Ui.MatchWrap());

        var hint = Ui.Row(this);
        hint.SetGravity(GravityFlags.CenterVertical);
        hint.SetPadding(0, Ui.Dp(this, 8), 0, Ui.Dp(this, 10));
        hint.AddView(Ui.Text(this, "ⓘ", 12f, Ui.Accent), new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            RightMargin = Ui.Dp(this, 6)
        });
        hint.AddView(Ui.Text(this, "Удерживайте устройство для действий", 11.5f, Ui.Muted));
        _content.AddView(hint, Ui.MatchWrap());

        if (_session?.Coordinator.TvCastEnabled == true)
        {
            _content.AddView(BuildCastCard(), new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                BottomMargin = Ui.Dp(this, 10)
            });
        }
        else
        {
            _castStatusText = null;
            _castScreenButton = null;
            _castVideoButton = null;
            _castStopButton = null;
        }

        _deviceList = Ui.Column(this);
        _content.AddView(_deviceList, Ui.MatchWrap());

        var footer = Ui.Text(this, "Только ваша локальная сеть · без интернета", 10.5f, Ui.Subtle);
        footer.Gravity = GravityFlags.CenterHorizontal;
        _content.AddView(footer, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(this, 10)
        });

        return screen;
    }

    private LinearLayout BuildEmptyState()
    {
        var empty = Ui.Card(this, Ui.Quiet, 20, 24);
        empty.SetGravity(GravityFlags.CenterHorizontal);
        var icon = Ui.Text(this, "🖥", 26f, Ui.Accent);
        icon.Gravity = GravityFlags.Center;
        icon.Background = Ui.Round(this, Ui.AccentSoft, 20);
        empty.AddView(icon, new LinearLayout.LayoutParams(Ui.Dp(this, 62), Ui.Dp(this, 62))
        {
            Gravity = GravityFlags.CenterHorizontal
        });
        var title = Ui.Text(this, "Устройства появятся здесь", 17f, Ui.Ink, bold: true);
        title.Gravity = GravityFlags.CenterHorizontal;
        empty.AddView(title, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(this, 12)
        });
        var hintText = string.IsNullOrWhiteSpace(_startupError)
            ? "Откройте «Рядом» на другом устройстве в этой же сети — оно появится в списке автоматически."
            : "Не удалось запустить поиск в сети: " + _startupError + " Перезапустите приложение; если ошибка повторится, проверьте доступ к локальной сети.";
        var hint = Ui.Text(this, hintText, 12f, Ui.Muted);
        hint.Gravity = GravityFlags.CenterHorizontal;
        hint.SetLineSpacing(0, 1.12f);
        empty.AddView(hint, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(this, 6)
        });
        var refresh = Ui.SoftButton(this, "Искать устройства");
        refresh.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 12f);
        refresh.Click += (_, _) => RefreshDevices();
        empty.AddView(refresh, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(this, 14)
        });
        return empty;
    }

    private View BuildCastCard()
    {
        var card = Ui.Card(this, Ui.Surface, 16, 13, Ui.Line);
        var titleRow = Ui.Row(this);
        titleRow.SetGravity(GravityFlags.CenterVertical);
        titleRow.AddView(Ui.Text(this, "📺", 18f, Ui.Accent), new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            RightMargin = Ui.Dp(this, 8)
        });
        titleRow.AddView(Ui.Text(this, "Трансляция на ТВ · альфа", 14.5f, Ui.Ink, bold: true));
        card.AddView(titleRow, Ui.MatchWrap());

        _castStatusText = Ui.Text(this, "", 11.5f, Ui.Muted);
        _castStatusText.SetLineSpacing(0, 1.08f);
        _castStatusText.SetPadding(0, Ui.Dp(this, 5), 0, 0);
        card.AddView(_castStatusText, Ui.MatchWrap());

        var buttons = Ui.Row(this);
        buttons.SetGravity(GravityFlags.CenterVertical);
        buttons.SetPadding(0, Ui.Dp(this, 10), 0, 0);
        _castScreenButton = Ui.PrimaryButton(this, "Показать экран");
        _castScreenButton.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 12f);
        _castScreenButton.Click += (_, _) => BeginCastSelection(false);
        buttons.AddView(_castScreenButton);

        _castVideoButton = Ui.SoftButton(this, "Видео");
        _castVideoButton.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 12f);
        _castVideoButton.Click += (_, _) => BeginCastSelection(true);
        buttons.AddView(_castVideoButton, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            LeftMargin = Ui.Dp(this, 7)
        });

        _castStopButton = Ui.Button(this, "Остановить", Ui.DangerSoft, Ui.Danger, 12f, 12, 7);
        _castStopButton.Click += (_, _) => StopCast();
        buttons.AddView(_castStopButton, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            LeftMargin = Ui.Dp(this, 7)
        });
        card.AddView(buttons, Ui.MatchWrap());
        return card;
    }

    private void UpdateCastUi()
    {
        if (_session is null || !_session.Coordinator.TvCastEnabled ||
            _castStatusText is null || _castScreenButton is null ||
            _castVideoButton is null || _castStopButton is null)
        {
            return;
        }

        var running = CastService.IsRunning;
        if (running)
        {
            var target = CastService.ActiveTarget ?? "телевизор";
            _castStatusText.Text = CastService.ActiveMode == CastProtocol.ModeScreen
                ? $"Показываем экран на «{target}»."
                : $"Видео воспроизводится на «{target}».";
        }
        else
        {
            var tvCount = _peers.Count(p => p.IsOnline && p.CastPort is > 0 and <= 65535);
            _castStatusText.Text = tvCount == 0
                ? "Телевизор не найден. Включите «Ryadom.Cast» на телевизоре в этой же сети."
                : $"Найдено телевизоров: {tvCount}. Выберите, что показать.";
        }

        _castScreenButton.Enabled = !running;
        _castVideoButton.Enabled = !running;
        _castStopButton.Enabled = running;
        _castStopButton.Alpha = running ? 1f : 0.45f;
    }

    private void OnCastStateChanged()
    {
        RunOnUiThread(() =>
        {
            if (!IsFinishing && !IsDestroyed)
            {
                UpdateCastUi();
            }
        });
    }

    private void BeginCastSelection(bool video)
    {
        if (_session is null)
        {
            return;
        }

        if (CastService.IsRunning)
        {
            ShowNotice("Трансляция уже идёт. Сначала остановите её.", NoticeTone.Warning);
            return;
        }

        var tvs = _session.Coordinator.GetPeers()
            .Where(p => p.IsOnline && p.CastPort is > 0 and <= 65535)
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        if (tvs.Count == 0)
        {
            ShowNotice("Телевизор не найден. Включите «Ryadom.Cast» на телевизоре в этой же сети.",
                NoticeTone.Warning, true);
            return;
        }

        if (tvs.Count == 1)
        {
            StartCast(tvs[0], video);
            return;
        }

        var labels = tvs.Select(p => p.Name).ToArray();
        new AlertDialog.Builder(this)
            .SetTitle("Выберите телевизор")
            .SetItems(labels, (_, args) =>
            {
                if (args.Which >= 0 && args.Which < tvs.Count)
                {
                    StartCast(tvs[args.Which], video);
                }
            })
            .SetNegativeButton("Отмена", (_, _) => { })
            .Show();
    }

    private void StartCast(PeerInfo target, bool video)
    {
        if (_session is null)
        {
            return;
        }

        _pendingCastTarget = new CastTargetInfo(target.Id, target.Name, target.IpAddress, target.CastPort);
        try
        {
            if (video)
            {
                _pendingCastAudio = false;
                var intent = new Intent(Intent.ActionOpenDocument);
                intent.AddCategory(Intent.CategoryOpenable);
                intent.SetType("video/*");
                StartActivityForResult(intent, CastVideoRequest);
            }
            else
            {
                if (CheckSelfPermission(global::Android.Manifest.Permission.RecordAudio) != Permission.Granted)
                {
                    ShowNotice(
                        "Для передачи звука нужно разрешение на запись аудио. Микрофон не используется.",
                        NoticeTone.Info, true);
                    RequestPermissions(
                        new[] { global::Android.Manifest.Permission.RecordAudio },
                        CastAudioPermissionRequest);
                    return;
                }

                _pendingCastAudio = true;
                RequestCastScreenCapture();
            }
        }
        catch (Exception ex)
        {
            _pendingCastTarget = null;
            ShowNotice("Не удалось запустить трансляцию: " + ex.Message, NoticeTone.Error, true);
        }
    }

    private void RequestCastScreenCapture()
    {
        var manager = (MediaProjectionManager?)GetSystemService(MediaProjectionService);
        if (manager is null)
        {
            _pendingCastTarget = null;
            _pendingCastAudio = false;
            ShowNotice("Здесь недоступна демонстрация экрана.", NoticeTone.Warning, true);
            return;
        }

        StartActivityForResult(manager.CreateScreenCaptureIntent(), CastScreenRequest);
    }

    public override void OnRequestPermissionsResult(
        int requestCode,
        string[] permissions,
        Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode != CastAudioPermissionRequest)
        {
            return;
        }

        if (_pendingCastTarget is null)
        {
            return;
        }

        var granted = grantResults.Length > 0 && grantResults[0] == Permission.Granted;
        _pendingCastAudio = granted;
        if (!granted)
        {
            ShowNotice(
                "Звук не передан: нет разрешения на запись аудио. Экран будет показан без звука.",
                NoticeTone.Warning, true);
        }

        try
        {
            RequestCastScreenCapture();
        }
        catch (Exception ex)
        {
            _pendingCastTarget = null;
            _pendingCastAudio = false;
            ShowNotice("Не удалось запустить трансляцию: " + ex.Message, NoticeTone.Error, true);
        }
    }

    private void StopCast()
    {
        try
        {
            var intent = new Intent(this, typeof(CastService)).SetAction(CastService.ActionStop);
            StartService(intent);
        }
        catch (Exception ex)
        {
            ShowNotice("Не удалось остановить трансляцию: " + ex.Message, NoticeTone.Error, true);
        }
    }

    private void RefreshDevices()
    {
        if (_session is null)
        {
            return;
        }

        _session.Coordinator.AnnounceNow();
        LoadPeers(_session.Coordinator.GetPeers());
        if (_currentScreen == ScreenKind.Main)
        {
            RefreshMainDevices();
        }

        ShowNotice("Ищу устройства в локальной сети…");
    }

    private void RefreshMainDevices()
    {
        if (_currentScreen != ScreenKind.Main || _deviceList is null || _session is null)
        {
            return;
        }

        _deviceList.RemoveAllViews();
        if (_countBadge is not null)
        {
            _countBadge.Text = _peers.Count.ToString();
        }

        if (_peers.Count == 0)
        {
            _deviceList.AddView(BuildEmptyState(), Ui.MatchWrap());
            return;
        }

        var trusted = _session.Coordinator.GetTrustedDevices()
            .Select(d => d.DeviceId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var clipboardEnabled = _session.Coordinator.ClipboardSyncEnabled;
        var activeTransfers = _session.Coordinator.GetTransferSnapshots()
            .Where(t => t.Status is TransferStatus.Waiting or TransferStatus.Active)
            .ToList();

        foreach (var peer in _peers)
        {
            var isTrusted = trusted.Contains(peer.Id);
            var card = Ui.Card(this, Ui.Surface, 16, 13, Ui.Line);
            card.Orientation = Orientation.Horizontal;
            card.SetGravity(GravityFlags.CenterVertical);
            card.LongClickable = true;
            card.Focusable = true;
            card.ContentDescription = "Действия с устройством " + peer.Name;

            var icon = Ui.Text(this, Ui.DeviceEmoji(peer.DeviceType), 20f,
                peer.IsOnline ? Ui.Accent : Ui.Muted);
            icon.Gravity = GravityFlags.Center;
            icon.Background = Ui.Round(this, peer.IsOnline ? Ui.AccentSoft : Ui.Line, 13);
            card.AddView(icon, new LinearLayout.LayoutParams(Ui.Dp(this, 44), Ui.Dp(this, 44))
            {
                RightMargin = Ui.Dp(this, 12)
            });

            var column = Ui.Column(this);
            card.AddView(column, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
            var name = Ui.Text(this, peer.Name, 15f, peer.IsOnline ? Ui.Ink : Ui.Muted, bold: true);
            name.SetSingleLine(true);
            name.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
            column.AddView(name);

            long total = 0;
            long done = 0;
            var hasActive = false;
            foreach (var transfer in activeTransfers)
            {
                if (!string.Equals(transfer.PeerId, peer.Id, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                hasActive = true;
                total += Math.Max(0, transfer.TotalBytes);
                done += Math.Clamp(transfer.BytesTransferred, 0, Math.Max(0, transfer.TotalBytes));
            }

            if (hasActive)
            {
                var percent = total > 0 ? Math.Round(done * 100.0 / total, 1) : 0;
                var progressRow = Ui.Row(this);
                progressRow.SetGravity(GravityFlags.CenterVertical);
                var progress = new ProgressBar(this, null,
                    global::Android.Resource.Attribute.ProgressBarStyleHorizontal)
                {
                    Max = 1000,
                    Progress = (int)Math.Round(percent * 10)
                };
                progress.ProgressTintList = global::Android.Content.Res.ColorStateList.ValueOf(Ui.Accent);
                progress.ProgressBackgroundTintList = global::Android.Content.Res.ColorStateList.ValueOf(Ui.Line);
                var progressParams = new LinearLayout.LayoutParams(0, Ui.Dp(this, 7), 1f)
                {
                    RightMargin = Ui.Dp(this, 8)
                };
                progressRow.AddView(progress, progressParams);
                progressRow.AddView(Ui.Text(this, $"{Math.Floor(percent):0}%", 11.5f, Ui.Accent, bold: true));
                column.AddView(progressRow, new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
                {
                    TopMargin = Ui.Dp(this, 7)
                });
            }

            var status = Ui.Row(this);
            status.SetGravity(GravityFlags.CenterVertical);
            var dot = Ui.Text(this, "●", 11f, peer.IsOnline ? Ui.Success : Ui.Subtle);
            status.AddView(dot, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
            {
                RightMargin = Ui.Dp(this, 9)
            });
            if (clipboardEnabled && peer.IsOnline && peer.ClipboardAvailable)
            {
                var clipboard = Ui.Text(this, "📋", 15f, Ui.Ink);
                clipboard.Gravity = GravityFlags.Center;
                clipboard.Background = Ui.Round(this, Ui.AccentSoft, 9);
                status.AddView(clipboard, new LinearLayout.LayoutParams(
                    Ui.Dp(this, 28), Ui.Dp(this, 28)) { RightMargin = Ui.Dp(this, 8) });
            }

            status.AddView(Ui.Text(this, isTrusted ? "🔒" : "🔓", 15f,
                isTrusted ? Ui.Accent : Ui.Subtle));
            card.AddView(status);

            var capturedPeer = peer;
            card.LongClick += (_, e) =>
            {
                ShowDeviceActions(capturedPeer);
                e.Handled = true;
            };
            _deviceList.AddView(card, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                BottomMargin = Ui.Dp(this, 10)
            });
        }
    }

    private void ShowDeviceActions(PeerInfo peer)
    {
        if (_session is null)
        {
            return;
        }

        var trusted = _session.Coordinator.GetTrustedDevices()
            .Any(d => string.Equals(d.DeviceId, peer.Id, StringComparison.OrdinalIgnoreCase));
        AndroidSheets.ShowDeviceActions(
            this,
            _session,
            peer,
            trusted,
            (id, name) =>
            {
                _pendingPeerId = id;
                _pendingPeerName = name;
                _pendingBroadcast = false;
                PickFiles();
            },
            () =>
            {
                _pendingPeerId = null;
                _pendingPeerName = null;
                _pendingBroadcast = true;
                PickFiles();
            },
            () =>
            {
                if (_currentScreen == ScreenKind.Main)
                {
                    RefreshMainDevices();
                }
            },
            castPeer => StartCast(castPeer, false),
            castPeer => StartCast(castPeer, true));
    }

    private void StartClipboardPolling()
    {
        StopClipboardPolling();
        if (_session is null || !_isVisible || !_session.Coordinator.ClipboardSyncEnabled)
        {
            return;
        }

        _clipboardHandler ??= new Handler(Looper.MainLooper!);
        _clipboardRunnable ??= new Java.Lang.Runnable(PollClipboard);
        PollClipboard();
    }

    private void PollClipboard()
    {
        if (_session is null || !_isVisible || !_session.Coordinator.ClipboardSyncEnabled)
        {
            return;
        }

        string? text = null;
        try
        {
            var clipboard = (ClipboardManager?)GetSystemService(Context.ClipboardService);
            var clip = clipboard?.PrimaryClip;
            if (clip is not null && clip.ItemCount > 0)
            {
                var item = clip.GetItemAt(0);
                if (item is not null)
                {
                    text = item.Text?.ToString();
                    if (text is not null && text.Length > TransferCoordinator.MaxClipboardTextChars)
                    {
                        text = null;
                    }
                }
            }
        }
        catch
        {
            // Android 10+ may reject clipboard reads while the app is not in the foreground.
        }

        _session.Coordinator.SetLocalClipboardText(text);
        if (_clipboardHandler is not null && _clipboardRunnable is not null)
        {
            _clipboardHandler.RemoveCallbacks(_clipboardRunnable);
            _clipboardHandler.PostDelayed(_clipboardRunnable, 1000);
        }
    }

    private void StopClipboardPolling()
    {
        if (_clipboardHandler is not null && _clipboardRunnable is not null)
        {
            _clipboardHandler.RemoveCallbacks(_clipboardRunnable);
        }
    }

    private void ApplyInsets()
    {
        _root.SetOnApplyWindowInsetsListener(new InsetsListener(insets =>
        {
            var bars = insets.GetInsets(WindowInsets.Type.SystemBars());
            _root.SetPadding(0, bars.Top, 0, bars.Bottom);
        }));
        _root.RequestApplyInsets();
    }

    private sealed class InsetsListener : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        private readonly Action<WindowInsets> _apply;
        public InsetsListener(Action<WindowInsets> apply) => _apply = apply;
        public WindowInsets OnApplyWindowInsets(View v, WindowInsets insets)
        {
            _apply(insets);
            return insets;
        }
    }

    // ----- Session events --------------------------------------------------

    private void OnPeersChanged(IReadOnlyList<PeerInfo> peers)
    {
        RunOnUiThread(() =>
        {
            if (IsFinishing || IsDestroyed || _session is null)
            {
                return;
            }

            LoadPeers(peers);
            if (_currentScreen == ScreenKind.Main)
            {
                RefreshMainDevices();
            }
            else if (_currentScreen == ScreenKind.History)
            {
                _historyScreen?.Refresh();
            }

            UpdateCastUi();
        });
    }

    private void LoadPeers(IReadOnlyList<PeerInfo> peers)
    {
        _peers.Clear();
        _peers.AddRange(peers.Where(p => p.IsOnline)
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase));
    }

    private void OnTransferChanged(TransferSnapshot snapshot)
    {
        RunOnUiThread(() =>
        {
            if (IsFinishing || IsDestroyed)
            {
                return;
            }

            ApplyTransfer(snapshot);
        });
    }

    private void OnUpdateStateChanged()
    {
        RunOnUiThread(() =>
        {
            if (!IsFinishing && !IsDestroyed)
            {
                RefreshUpdateBanner();
            }
        });
    }

    private void OnConfigChanged()
    {
        RunOnUiThread(() =>
        {
            if (!IsFinishing && !IsDestroyed)
            {
                LoadPeers(_session?.Coordinator.GetPeers() ?? Array.Empty<PeerInfo>());
                if (_currentScreen == ScreenKind.Main)
                {
                    RefreshMainDevices();
                }
                else if (_currentScreen == ScreenKind.History)
                {
                    _historyScreen?.Refresh();
                }

                StartClipboardPolling();
                UpdateCastUi();
            }
        });
    }

    private void OnOfferArrived(OfferRequest offer)
    {
        RunOnUiThread(ShowNextPendingOffer);
    }

    private void DeleteGroupFiles(StagedGroup group)
    {
        try
        {
            if (group.IsFolder)
            {
                if (Directory.Exists(group.RootPath))
                {
                    Directory.Delete(group.RootPath, recursive: true);
                }
            }
            else if (File.Exists(group.RootPath))
            {
                File.Delete(group.RootPath);
            }
        }
        catch
        {
        }
    }

    private void PickFiles()
    {
        if (_busyStaging)
        {
            return;
        }

        try
        {
            var intent = new Intent(Intent.ActionOpenDocument);
            intent.AddCategory(Intent.CategoryOpenable);
            intent.SetType("*/*");
            intent.PutExtra(Intent.ExtraAllowMultiple, true);
            StartActivityForResult(intent, PickFilesRequest);
        }
        catch (Exception ex)
        {
            ShowNotice("Не удалось открыть выбор файлов: " + ex.Message, NoticeTone.Error, true);
        }
    }

    private void PickFolder()
    {
        if (_busyStaging)
        {
            return;
        }

        try
        {
            var intent = new Intent(Intent.ActionOpenDocumentTree);
            intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantPersistableUriPermission);
            StartActivityForResult(intent, PickFolderRequest);
        }
        catch (Exception ex)
        {
            ShowNotice("Не удалось открыть выбор папки: " + ex.Message, NoticeTone.Error, true);
        }
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == PickReceiveFolderRequest)
        {
            if (resultCode != Result.Ok || data?.Data is null)
            {
                _offerAwaitingDestination = null;
                _destinationDialogOpen = false;
                ShowNextPendingOffer();
                return;
            }

            HandleReceiveFolderPicked(data);
            return;
        }

        if (requestCode == CastScreenRequest)
        {
            var target = _pendingCastTarget;
            var audio = _pendingCastAudio;
            _pendingCastTarget = null;
            _pendingCastAudio = false;
            if (resultCode != Result.Ok || data is null || target is null)
            {
                ShowNotice("Трансляция экрана отменена.");
                return;
            }

            var serviceIntent = new Intent(this, typeof(CastService))
                .SetAction(CastService.ActionStartScreen)
                .PutExtra(CastService.ExtraResultCode, (int)resultCode)
                .PutExtra(CastService.ExtraData, data)
                .PutExtra(CastService.ExtraHost, target.IpAddress)
                .PutExtra(CastService.ExtraPort, target.CastPort)
                .PutExtra(CastService.ExtraTargetName, target.Name)
                .PutExtra(CastService.ExtraAudio, audio)
                .PutExtra(CastService.ExtraSenderId, _session?.Coordinator.DeviceId ?? "")
                .PutExtra(CastService.ExtraSenderName, _session?.Coordinator.DisplayName ?? "");
            StartForegroundService(serviceIntent);
            return;
        }

        if (requestCode == CastVideoRequest)
        {
            var target = _pendingCastTarget;
            _pendingCastTarget = null;
            if (resultCode != Result.Ok || data?.Data is null || target is null)
            {
                ShowNotice("Выбор видео отменён.");
                return;
            }

            var uri = data.Data;
            var title = QueryDisplayName(uri);
            if (string.IsNullOrWhiteSpace(title))
            {
                title = System.IO.Path.GetFileName(uri.LastPathSegment ?? "") ?? "Видео";
                if (string.IsNullOrWhiteSpace(title))
                {
                    title = "Видео";
                }
            }

            var serviceIntent = new Intent(this, typeof(CastService))
                .SetAction(CastService.ActionStartVideo)
                .PutExtra(CastService.ExtraUri, uri.ToString() ?? "")
                .PutExtra(CastService.ExtraTitle, title)
                .PutExtra(CastService.ExtraHost, target.IpAddress)
                .PutExtra(CastService.ExtraPort, target.CastPort)
                .PutExtra(CastService.ExtraTargetName, target.Name)
                .PutExtra(CastService.ExtraSenderId, _session?.Coordinator.DeviceId ?? "")
                .PutExtra(CastService.ExtraSenderName, _session?.Coordinator.DisplayName ?? "");
            StartForegroundService(serviceIntent);
            return;
        }

        if (resultCode != Result.Ok || data is null)
        {
            if (requestCode is PickFilesRequest or PickFolderRequest)
            {
                ResetPendingSend();
            }

            return;
        }

        if (requestCode == PickFilesRequest)
        {
            var uris = new List<AUri>();
            if (data.ClipData is not null)
            {
                for (var i = 0; i < data.ClipData.ItemCount; i++)
                {
                    var uri = data.ClipData.GetItemAt(i)?.Uri;
                    if (uri is not null)
                    {
                        uris.Add(uri);
                    }
                }
            }
            else if (data.Data is not null)
            {
                uris.Add(data.Data);
            }

            if (uris.Count > 0)
            {
                _ = HandlePickedFilesAsync(uris);
            }
            else
            {
                ResetPendingSend();
            }
        }
        else if (requestCode == PickFolderRequest)
        {
            if (data.Data is not null)
            {
                _ = HandlePickedFolderAsync(data.Data);
            }
            else
            {
                ResetPendingSend();
            }
        }
    }

    private async Task HandlePickedFilesAsync(IReadOnlyList<AUri> uris)
    {
        _busyStaging = true;
        ShowNotice("Подготовка файлов…");
        try
        {
            var result = await Task.Run(() => CopyPickedFiles(uris));
            RunOnUiThread(() =>
            {
                AddStagingResult(result);
                FinishStaging();
            });
        }
        catch (Exception ex)
        {
            RunOnUiThread(() =>
            {
                _busyStaging = false;
                ResetPendingSend();
                _groups.Clear();
                ShowNotice("Не удалось подготовить файлы: " + ex.Message, NoticeTone.Error, true);
            });
        }
    }

    private async Task HandlePickedFolderAsync(AUri treeUri)
    {
        _busyStaging = true;
        ShowNotice("Подготовка папки…");
        try
        {
            var result = await Task.Run(() => CopyPickedFolder(treeUri));
            RunOnUiThread(() =>
            {
                AddStagingResult(result);
                FinishStaging();
            });
        }
        catch (Exception ex)
        {
            RunOnUiThread(() =>
            {
                _busyStaging = false;
                ResetPendingSend();
                _groups.Clear();
                ShowNotice("Не удалось подготовить папку: " + ex.Message, NoticeTone.Error, true);
            });
        }
    }

    private void FinishStaging()
    {
        _busyStaging = false;
        if (_session is null)
        {
            _groups.Clear();
            ResetPendingSend();
            return;
        }

        var sources = _groups.SelectMany(g => g.Files).ToList();
        var peerId = _pendingPeerId;
        var broadcast = _pendingBroadcast;
        ResetPendingSend();
        if (sources.Count == 0)
        {
            _groups.Clear();
            return;
        }

        if (sources.Count > MaxFilesPerTransfer)
        {
            ShowNotice(
                $"Для одной передачи выбрано больше {MaxFilesPerTransfer} файлов. Уберите лишние файлы.",
                NoticeTone.Warning, true);
            _groups.Clear();
            return;
        }

        try
        {
            if (broadcast)
            {
                var result = _session.Coordinator.BeginBroadcast(sources);
                var skipped = result.SkippedNames.Count == 0
                    ? ""
                    : " Не отправлено: " + string.Join(", ", result.SkippedNames) + ".";
                ShowNotice(
                    $"Отправка на {result.TransferIds.Count} {Ui.DevicesWord(result.TransferIds.Count)}.{skipped}",
                    result.SkippedNames.Count == 0 ? NoticeTone.Success : NoticeTone.Warning, true);
            }
            else if (peerId is not null)
            {
                _session.Coordinator.BeginSend(peerId, sources);
            }
        }
        catch (Exception ex)
        {
            ShowNotice("Не удалось отправить файлы: " + ex.Message, NoticeTone.Error, true);
        }

        _groups.Clear();
        if (_currentScreen == ScreenKind.Main)
        {
            RefreshMainDevices();
        }
    }

    private void ResetPendingSend()
    {
        _pendingPeerId = null;
        _pendingPeerName = null;
        _pendingBroadcast = false;
    }

    private void AddStagingResult(StagingResult result)
    {
        foreach (var group in result.Groups)
        {
            if (!_groups.Any(g => string.Equals(g.RootPath, group.RootPath, StringComparison.OrdinalIgnoreCase)))
            {
                _groups.Add(group);
            }
        }

        if (result.Warnings.Count > 0)
        {
            ShowNotice(string.Join("\n", result.Warnings), NoticeTone.Warning, true);
        }
    }

    private StagingResult CopyPickedFiles(IReadOnlyList<AUri> uris)
    {
        var stagingRoot = Path.Combine(CacheDir!.AbsolutePath, "ryadom-staging", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingRoot);
        var paths = new List<string>();
        var warnings = new List<string>();
        foreach (var uri in uris)
        {
            try
            {
                var name = SanitizeFileName(QueryDisplayName(uri) ?? "Файл");
                var destination = UniquePath(stagingRoot, name);
                using var input = ContentResolver?.OpenInputStream(uri)
                    ?? throw new IOException("Источник недоступен для чтения.");
                using var output = File.Create(destination);
                input.CopyTo(output);
                paths.Add(destination);
            }
            catch (Exception ex)
            {
                warnings.Add($"Не удалось прочитать файл: {ex.Message}");
            }
        }

        var result = paths.Count > 0 ? Stager.StagePaths(paths) : new StagingResult();
        result.Warnings.InsertRange(0, warnings);
        if (result.Groups.Count == 0)
        {
            TryDeleteDirectory(stagingRoot);
        }

        return result;
    }

    private StagingResult CopyPickedFolder(AUri treeUri)
    {
        var stagingRoot = Path.Combine(CacheDir!.AbsolutePath, "ryadom-staging", Guid.NewGuid().ToString("N"));
        var warnings = new List<string>();
        try
        {
            var rootDocId = DocumentsContract.GetTreeDocumentId(treeUri)
                ?? throw new IOException("Не удалось определить выбранную папку.");
            var rootDocUri = DocumentsContract.BuildDocumentUriUsingTree(treeUri, rootDocId);
            var folderName = SanitizeFileName(QueryDisplayName(rootDocUri) ?? "Папка");
            var destinationRoot = UniquePath(stagingRoot, folderName);
            Directory.CreateDirectory(destinationRoot);
            var fileCount = 0;
            CopyDocumentChildren(treeUri, rootDocId, destinationRoot, warnings, ref fileCount);
            var result = Stager.StagePaths(new[] { destinationRoot });
            result.Warnings.InsertRange(0, warnings);
            if (result.Groups.Count == 0)
            {
                TryDeleteDirectory(stagingRoot);
            }

            return result;
        }
        catch
        {
            TryDeleteDirectory(stagingRoot);
            throw;
        }
    }

    private void CopyDocumentChildren(AUri treeUri, string parentDocumentId, string destinationDir,
        List<string> warnings, ref int fileCount)
    {
        var childrenUri = DocumentsContract.BuildChildDocumentsUriUsingTree(treeUri, parentDocumentId);
        if (childrenUri is null)
        {
            return;
        }

        var projection = new[]
        {
            DocumentsContract.Document.ColumnDocumentId,
            DocumentsContract.Document.ColumnDisplayName,
            DocumentsContract.Document.ColumnMimeType
        };
        using var cursor = ContentResolver?.Query(childrenUri, projection, null, null, null);
        if (cursor is null)
        {
            return;
        }

        var idIndex = cursor.GetColumnIndex(DocumentsContract.Document.ColumnDocumentId);
        var nameIndex = cursor.GetColumnIndex(DocumentsContract.Document.ColumnDisplayName);
        var mimeIndex = cursor.GetColumnIndex(DocumentsContract.Document.ColumnMimeType);
        while (cursor.MoveToNext())
        {
            var documentId = idIndex >= 0 ? cursor.GetString(idIndex) : null;
            if (string.IsNullOrWhiteSpace(documentId))
            {
                continue;
            }

            var name = SanitizeFileName(nameIndex >= 0 ? cursor.GetString(nameIndex) : null);
            var mime = mimeIndex >= 0 ? cursor.GetString(mimeIndex) : null;
            try
            {
                if (string.Equals(mime, DocumentsContract.Document.MimeTypeDir, StringComparison.Ordinal))
                {
                    var childDir = UniquePath(destinationDir, name);
                    Directory.CreateDirectory(childDir);
                    CopyDocumentChildren(treeUri, documentId, childDir, warnings, ref fileCount);
                }
                else
                {
                    var documentUri = DocumentsContract.BuildDocumentUriUsingTree(treeUri, documentId)
                        ?? throw new IOException("Документ недоступен.");
                    var destination = UniquePath(destinationDir, name);
                    using var input = ContentResolver?.OpenInputStream(documentUri)
                        ?? throw new IOException("Документ недоступен для чтения.");
                    using var output = File.Create(destination);
                    input.CopyTo(output);
                    fileCount++;
                    if (fileCount > MaxFilesPerTransfer)
                    {
                        throw new InvalidOperationException($"В папке больше {MaxFilesPerTransfer} файлов.");
                    }
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"Пропущено «{name}»: {ex.Message}");
            }
        }
    }

    private string? QueryDisplayName(AUri uri)
    {
        try
        {
            using var cursor = ContentResolver?.Query(
                uri, new[] { OpenableColumns.DisplayName }, null, null, null);
            if (cursor is not null && cursor.MoveToFirst())
            {
                var index = cursor.GetColumnIndex(OpenableColumns.DisplayName);
                if (index >= 0)
                {
                    return cursor.GetString(index);
                }
            }
        }
        catch
        {
        }

        return null;
    }

    private static string SanitizeFileName(string? raw)
    {
        var name = Path.GetFileName((raw ?? "").Replace('\\', '/')).Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return "Файл";
        }

        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Select(ch => invalid.Contains(ch) || char.IsControl(ch) ? '_' : ch).ToArray();
        name = new string(chars).Trim().TrimEnd('.');
        if (name.Length == 0)
        {
            return "Файл";
        }

        if (name.Length > 120)
        {
            var extension = Path.GetExtension(name);
            if (extension.Length > 20)
            {
                extension = "";
            }

            name = name[..(120 - extension.Length)] + extension;
        }

        return name;
    }

    private static string UniquePath(string directory, string fileName)
    {
        var candidate = Path.Combine(directory, fileName);
        var isDirectoryTarget = string.IsNullOrEmpty(Path.GetExtension(fileName));
        var counter = 1;
        while (File.Exists(candidate) || Directory.Exists(candidate))
        {
            var baseName = Path.GetFileNameWithoutExtension(fileName);
            var extension = Path.GetExtension(fileName);
            candidate = Path.Combine(directory, $"{baseName} ({counter++}){extension}");
        }

        return candidate;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
        }
    }

    // ----- Transfers -------------------------------------------------------

    private void ApplyTransfer(TransferSnapshot snapshot)
    {
        UpdateTransferStatusBar();
        if (_currentScreen == ScreenKind.Main)
        {
            RefreshMainDevices();
        }
        else if (_currentScreen == ScreenKind.History)
        {
            _historyScreen?.Refresh();
        }
    }

    private void ShowAllFiles(TransferSnapshot snapshot)
    {
        var paths = snapshot.LocalFilePaths ?? Array.Empty<string>();
        var count = Math.Min(snapshot.Files.Count, paths.Count);
        if (count == 0)
        {
            return;
        }

        var names = new string[count];
        for (var i = 0; i < count; i++)
        {
            names[i] = snapshot.Files[i].RelativePath.Replace("/", " › ");
        }

        var builder = new AlertDialog.Builder(this)
            .SetTitle("Файлы передачи")
            .SetItems(names, (_, e) =>
            {
                if (e.Which >= 0 && e.Which < count)
                {
                    OpenLocalFile(paths[e.Which]);
                }
            })
            .SetNegativeButton("Закрыть", (_, _) => { });
        builder.Show();
    }

    private void OpenLocalFile(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                ShowNotice("Файл не найден — возможно, его переместили или удалили.",
                    NoticeTone.Warning, true);
                return;
            }

            var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(
                this,
                PackageName + ".fileprovider",
                new Java.IO.File(path));
            var intent = new Intent(Intent.ActionView);
            intent.SetDataAndType(uri, RyadomSession.GetMimeType(path));
            intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.NewTask);
            StartActivity(Intent.CreateChooser(intent, "Открыть файл"));
        }
        catch (Exception ex)
        {
                ShowNotice("Не удалось открыть файл: " + ex.Message, NoticeTone.Error, true);
        }
    }

    // ----- Updates ---------------------------------------------------------

    private void RefreshUpdateBanner()
    {
        if (_updateBanner is null || _updateBannerTitle is null)
        {
            return;
        }

        var release = _session?.AvailableUpdate;
        if (release is null)
        {
            _updateBanner.Visibility = ViewStates.Gone;
            return;
        }

        _updateBannerTitle.Text = $"Доступно обновление {release.DisplayVersion}";
        _updateBanner.Visibility = ViewStates.Visible;
    }

    public void OpenAvailableUpdate()
    {
        var url = _session?.AvailableUpdate?.HtmlUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        try
        {
            var intent = new Intent(Intent.ActionView, AUri.Parse(url));
            intent.AddFlags(ActivityFlags.NewTask);
            StartActivity(intent);
        }
        catch (Exception ex)
        {
                ShowNotice("Не удалось открыть браузер: " + ex.Message, NoticeTone.Error, true);
        }
    }

    // ----- Incoming offers -------------------------------------------------

    private void ShowNextPendingOffer()
    {
        if (!_isVisible || _offerDialogOpen || _destinationDialogOpen || _session is null || IsFinishing || IsDestroyed)
        {
            return;
        }

        foreach (var pending in _session.GetPendingOffers())
        {
            if ((DateTimeOffset.UtcNow - pending.ReceivedAtUtc).TotalSeconds > 110)
            {
                _session.RemovePendingOffer(pending.TransferId);
                try
                {
                    _session.Coordinator.RespondToOffer(pending.TransferId, false, false);
                }
                catch
                {
                }

                continue;
            }

            ShowOfferDialog(pending);
            return;
        }
    }

    private void ShowOfferDialog(OfferRequest offer)
    {
        if (_session is null)
        {
            return;
        }

        _offerDialogOpen = true;
        var view = Ui.Column(this);
        var res = Resources!;
        var padding = Ui.Dp(this, 22);
        view.SetPadding(padding, Ui.Dp(this, 20), padding, Ui.Dp(this, 6));

        var eyebrow = Ui.Text(this, "ВХОДЯЩАЯ ПЕРЕДАЧА", 11f, Ui.Accent, bold: true);
        eyebrow.LetterSpacing = 0.06f;
        view.AddView(eyebrow);
        var sender = Ui.Text(this, offer.SenderName, 23f, Ui.Ink, bold: true);
        sender.SetSingleLine(true);
        sender.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
        view.AddView(sender, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(this, 5)
        });
        var intentText = Ui.Text(this, $"хочет отправить вам файлы · {offer.SenderIpAddress}", 12.5f, Ui.Muted);
        view.AddView(intentText, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(this, 4),
            BottomMargin = Ui.Dp(this, 12)
        });

        var summary = Ui.Card(this, Ui.Quiet, 15, 12, Ui.Line);
        summary.AddView(Ui.Text(this, $"{Ui.FormatFiles(offer.Files.Count)} · {Ui.FormatSize(offer.TotalBytes)}", 13.5f, Ui.Ink, bold: true));
        var shown = Math.Min(offer.Files.Count, 5);
        for (var i = 0; i < shown; i++)
        {
            var line = Ui.Text(this, "▤  " + offer.Files[i].RelativePath.Replace("/", " › "), 12f, Ui.Muted);
            line.SetSingleLine(true);
            line.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
            var lineParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Ui.Dp(this, 6)
            };
            summary.AddView(line, lineParams);
        }

        if (offer.Files.Count > shown)
        {
            var more = Ui.Text(this, $"и ещё {Ui.FormatFiles(offer.Files.Count - shown)}", 12f, Ui.Subtle);
            var moreParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Ui.Dp(this, 5)
            };
            summary.AddView(more, moreParams);
        }

        view.AddView(summary, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = Ui.Dp(this, 12)
        });

        var remember = new CheckBox(this)
        {
            Text = "Принимать от этого устройства без подтверждения",
            Checked = false
        };
        remember.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 12.5f);
        remember.SetTextColor(Ui.Ink);
        view.AddView(remember, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        var hint = Ui.Text(this, "Доверие можно отозвать в настройках. Пустые папки не передаются.", 11.5f, Ui.Muted);
        hint.Text = "После нажатия «Принять» откроется системный выбор папки. Android не разрешает выбирать корень «Загрузки» — выберите или создайте папку внутри него. Пустые папки не передаются.";
        hint.SetLineSpacing(0, 1.1f);
        view.AddView(hint, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(this, 2),
            BottomMargin = Ui.Dp(this, 10)
        });

        var proceedToDestination = false;
        var rememberValue = false;
        var builder = new AlertDialog.Builder(this)
            .SetView(view)
            .SetNegativeButton("Отклонить", (_, _) =>
            {
                _session?.Coordinator.RespondToOffer(offer.TransferId, false, false);
            })
            .SetPositiveButton("Принять", (_, _) =>
            {
                proceedToDestination = true;
                rememberValue = remember.Checked;
            });
        var dialog = builder.Create();
        dialog.SetCanceledOnTouchOutside(false);
        dialog.SetOnDismissListener(new DismissListener(() =>
        {
            _offerDialogOpen = false;
            if (proceedToDestination)
            {
                _offerAwaitingDestination = offer;
                _offerRemember = rememberValue;
                _destinationDialogOpen = true;
                LaunchReceiveFolderPicker();
            }
            else
            {
                _session?.RemovePendingOffer(offer.TransferId);
                ShowNextPendingOffer();
            }
        }));
        dialog.SetOnCancelListener(new CancelListener(() =>
        {
            _session?.Coordinator.RespondToOffer(offer.TransferId, false, false);
        }));
        dialog.Show();
    }

    private void LaunchReceiveFolderPicker()
    {
        try
        {
            var intent = new Intent(Intent.ActionOpenDocumentTree);
            intent.AddFlags(
                ActivityFlags.GrantReadUriPermission |
                ActivityFlags.GrantWriteUriPermission |
                ActivityFlags.GrantPersistableUriPermission);
            StartActivityForResult(intent, PickReceiveFolderRequest);
        }
        catch (Exception ex)
        {
            _offerAwaitingDestination = null;
            _destinationDialogOpen = false;
            ShowNotice("Не удалось открыть выбор папки: " + ex.Message, NoticeTone.Error, true);
            ShowNextPendingOffer();
        }
    }

    private void HandleReceiveFolderPicked(Intent data)
    {
        var treeUri = data.Data;
        if (treeUri is null || _session is null)
        {
            _offerAwaitingDestination = null;
            _destinationDialogOpen = false;
            ShowNextPendingOffer();
            return;
        }

        try
        {
            var takeFlags = data.Flags & (ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission);
            try
            {
                ContentResolver?.TakePersistableUriPermission(treeUri, takeFlags);
            }
            catch (Exception ex)
            {
                ShowNotice("Не удалось закрепить доступ к папке: " + ex.Message,
                    NoticeTone.Error, true);
            }

            var rootDocumentId = DocumentsContract.GetTreeDocumentId(treeUri);
            var rootDocumentUri = rootDocumentId is null
                ? null
                : DocumentsContract.BuildDocumentUriUsingTree(treeUri, rootDocumentId);
            var folderName = rootDocumentUri is null ? null : QueryDisplayName(rootDocumentUri);
            if (string.IsNullOrWhiteSpace(folderName))
            {
                folderName = "Выбранная папка";
            }

            folderName = folderName.Trim();
            if (folderName.Length > 60)
            {
                folderName = folderName[..60];
            }

            var offer = _offerAwaitingDestination;
            var remember = _offerRemember;
            _offerAwaitingDestination = null;
            _offerRemember = false;
            if (offer is null)
            {
                _destinationDialogOpen = false;
                ShowNextPendingOffer();
                return;
            }

            CompleteOfferAccept(offer, remember, treeUri.ToString(), folderName);
        }
        catch (Exception ex)
        {
            _offerAwaitingDestination = null;
            _offerRemember = false;
            _destinationDialogOpen = false;
                ShowNotice("Не удалось использовать выбранную папку: " + ex.Message,
                    NoticeTone.Error, true);
            ShowNextPendingOffer();
        }
    }

    private void CompleteOfferAccept(OfferRequest offer, bool remember, string? destinationUri, string? destinationName)
    {
        if (_session is null)
        {
            _destinationDialogOpen = false;
            return;
        }

        _destinationDialogOpen = false;
        _offerAwaitingDestination = null;
        _offerRemember = false;
        var ok = destinationUri is null
            ? _session.AcceptOffer(offer.TransferId, remember)
            : _session.AcceptOffer(offer.TransferId, remember, destinationUri, destinationName);
        if (!ok)
        {
                ShowNotice("Запрос уже неактуален.");
        }

        _session.RemovePendingOffer(offer.TransferId);
        ShowNextPendingOffer();
    }

    private sealed class DismissListener : Java.Lang.Object, IDialogInterfaceOnDismissListener
    {
        private readonly Action _action;
        public DismissListener(Action action) => _action = action;
        public void OnDismiss(IDialogInterface? dialog) => _action();
    }

    private sealed class CancelListener : Java.Lang.Object, IDialogInterfaceOnCancelListener
    {
        private readonly Action _action;
        public CancelListener(Action action) => _action = action;
        public void OnCancel(IDialogInterface? dialog) => _action();
    }

    // ----- Exit ------------------------------------------------------------

    public void StopAndExit()
    {
        try
        {
            var intent = new Intent(this, typeof(RyadomService)).SetAction(RyadomService.ActionStop);
            StartService(intent);
        }
        catch
        {
            // If the service has already gone, finishing the activity is enough.
        }

        Finish();
    }
}
