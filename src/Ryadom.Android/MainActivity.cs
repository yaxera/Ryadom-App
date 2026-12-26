using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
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
    private const int MaxFilesPerTransfer = 20_000;
    private static bool _isVisible;
    public static bool IsVisible => _isVisible;

    private RyadomSession? _session;
    private LinearLayout _root = null!;
    private ScrollView _scroll = null!;
    private LinearLayout _content = null!;
    private LinearLayout _stageContainer = null!;
    private LinearLayout _peersContainer = null!;
    private LinearLayout _transfersContainer = null!;
    private LinearLayout _transfersEmpty = null!;
    private LinearLayout _updateBanner = null!;
    private TextView _updateBannerTitle = null!;
    private TextView _peersCountBadge = null!;
    private TextView _transfersCountBadge = null!;
    private TextView _bottomHeading = null!;
    private TextView _bottomName = null!;
    private Button _sendButton = null!;
    private Button _refreshButton = null!;
    private Button _updateButton = null!;
    private readonly List<StagedGroup> _groups = new();
    private readonly List<PeerInfo> _peers = new();
    private readonly Dictionary<string, TransferCardUi> _cards = new();
    private readonly List<string> _cardOrder = new();
    private string? _selectedPeerId;
    private bool _busyStaging;
    private bool _offerDialogOpen;
    private bool _destinationDialogOpen;
    private OfferRequest? _offerAwaitingDestination;
    private bool _offerRemember;
    private string? _startupError;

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

        try
        {
            _session.Start();
            StartForegroundService(new Intent(this, typeof(RyadomService)));
        }
        catch (Exception ex)
        {
            _startupError = ex.Message;
            Toast.MakeText(this, "Не удалось запустить приём файлов: " + ex.Message, ToastLength.Long)?.Show();
        }

        if (Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu &&
            CheckSelfPermission(global::Android.Manifest.Permission.PostNotifications) != Permission.Granted)
        {
            RequestPermissions(
                new[] { global::Android.Manifest.Permission.PostNotifications },
                NotificationPermissionRequest);
        }

        LoadPeers(_session.Coordinator.GetPeers());
        foreach (var snapshot in _session.Coordinator.GetTransferSnapshots().OrderBy(t => t.StartedAtUtc))
        {
            ApplyTransfer(snapshot);
        }

        RebuildStage();
        RebuildPeers();
        RefreshUpdateBanner();
        UpdateBottomBar();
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
            RebuildPeers();
            UpdateBottomBar();
        }

        ShowNextPendingOffer();
    }

    protected override void OnPause()
    {
        _isVisible = false;
        base.OnPause();
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        ShowNextPendingOffer();
    }

    protected override void OnDestroy()
    {
        if (_session is not null)
        {
            _session.PeersChanged -= OnPeersChanged;
            _session.TransferChanged -= OnTransferChanged;
            _session.OfferArrived -= OnOfferArrived;
            _session.UpdateStateChanged -= OnUpdateStateChanged;
            _session.ConfigChanged -= OnConfigChanged;
        }

        if (IsFinishing)
        {
            _isVisible = false;
        }

        base.OnDestroy();
    }

    // ----- Layout ----------------------------------------------------------

    private LinearLayout BuildRoot()
    {
        _root = Ui.Column(this);
        _root.SetBackgroundColor(Ui.Background);
        _root.AddView(BuildHeader(), new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));

        _scroll = new ScrollView(this)
        {
            VerticalScrollBarEnabled = false,
            FillViewport = false
        };
        _root.AddView(_scroll, new LinearLayout.LayoutParams(
            0, 0, 1f));

        _content = Ui.Column(this);
        var horizontal = Ui.Dp(this, 16);
        _content.SetPadding(horizontal, Ui.Dp(this, 2), horizontal, Ui.Dp(this, 24));
        _scroll.AddView(_content, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));

        _updateBanner = Ui.Row(this);
        _updateBanner.Background = Ui.Round(this, Ui.AccentSoft, 16);
        var bannerPaddingH = Ui.Dp(this, 13);
        var bannerPaddingV = Ui.Dp(this, 10);
        _updateBanner.SetPadding(bannerPaddingH, bannerPaddingV, bannerPaddingH, bannerPaddingV);
        _updateBanner.SetGravity(GravityFlags.CenterVertical);
        _updateBanner.Visibility = ViewStates.Gone;
        var bannerParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = Ui.Dp(this, 12)
        };
        _content.AddView(_updateBanner, bannerParams);

        var bannerText = Ui.Column(this);
        _updateBanner.AddView(bannerText, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        _updateBannerTitle = Ui.Text(this, "Доступно обновление", 13.5f, Ui.Accent, bold: true);
        bannerText.AddView(_updateBannerTitle);
        var updateSub = Ui.Text(this, "Откройте GitHub и скачайте новый APK.", 11.5f, Ui.Accent);
        var updateSubParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(this, 2)
        };
        bannerText.AddView(updateSub, updateSubParams);
        _updateButton = Ui.Button(this, "Скачать", Ui.Accent, Ui.White, 12.5f, 13, 7);
        _updateButton.ContentDescription = "Открыть страницу обновления";
        _updateButton.Click += (_, _) => OpenAvailableUpdate();
        var updateButtonParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            LeftMargin = Ui.Dp(this, 8)
        };
        _updateBanner.AddView(_updateButton, updateButtonParams);

        var heroTitle = Ui.Text(this, "Отправить файлы", 27f, Ui.Ink, bold: true);
        _content.AddView(heroTitle);
        var heroSub = Ui.Text(this, "Выберите файлы или папку и устройство рядом.", 13f, Ui.Muted);
        heroSub.SetLineSpacing(0, 1.1f);
        var heroSubParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(this, 4),
            BottomMargin = Ui.Dp(this, 14)
        };
        _content.AddView(heroSub, heroSubParams);

        _stageContainer = Ui.Card(this, Ui.Surface, 20, 16, Ui.Line);
        var stageParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = Ui.Dp(this, 18)
        };
        _content.AddView(_stageContainer, stageParams);

        var peersHeader = Ui.Row(this);
        peersHeader.SetGravity(GravityFlags.CenterVertical);
        _content.AddView(peersHeader, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        peersHeader.AddView(Ui.Text(this, "Кому отправить", 17f, Ui.Ink, bold: true));
        _peersCountBadge = Ui.Text(this, "в сети: 0", 11f, Ui.Accent, medium: true);
        _peersCountBadge.Background = Ui.Round(this, Ui.AccentSoft, 10);
        _peersCountBadge.SetPadding(Ui.Dp(this, 8), Ui.Dp(this, 3), Ui.Dp(this, 8), Ui.Dp(this, 3));
        var peersBadgeParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            LeftMargin = Ui.Dp(this, 8)
        };
        peersHeader.AddView(_peersCountBadge, peersBadgeParams);
        peersHeader.AddView(new Space(this), new LinearLayout.LayoutParams(0, 1, 1f));
        _refreshButton = Ui.LinkButton(this, "Обновить");
        _refreshButton.ContentDescription = "Найти устройства в локальной сети";
        _refreshButton.Click += (_, _) =>
        {
            _session?.Coordinator.AnnounceNow();
            Toast.MakeText(this, "Ищу устройства в локальной сети…", ToastLength.Short)?.Show();
        };
        peersHeader.AddView(_refreshButton);

        _peersContainer = Ui.Column(this);
        var peersContainerParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(this, 10)
        };
        _content.AddView(_peersContainer, peersContainerParams);

        var transfersHeader = Ui.Row(this);
        transfersHeader.SetGravity(GravityFlags.CenterVertical);
        var transfersHeaderParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(this, 6)
        };
        _content.AddView(transfersHeader, transfersHeaderParams);
        transfersHeader.AddView(Ui.Text(this, "Передачи", 17f, Ui.Ink, bold: true));
        _transfersCountBadge = Ui.Text(this, "0", 11f, Ui.Muted, medium: true);
        _transfersCountBadge.Background = Ui.Round(this, Ui.Line, 10);
        _transfersCountBadge.SetPadding(Ui.Dp(this, 8), Ui.Dp(this, 3), Ui.Dp(this, 8), Ui.Dp(this, 3));
        _transfersCountBadge.Visibility = ViewStates.Gone;
        var transferBadgeParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            LeftMargin = Ui.Dp(this, 8)
        };
        transfersHeader.AddView(_transfersCountBadge, transferBadgeParams);

        _transfersContainer = Ui.Column(this);
        var transfersParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(this, 10)
        };
        _content.AddView(_transfersContainer, transfersParams);

        _transfersEmpty = Ui.Card(this, Ui.Quiet, 18, 20);
        _transfersEmpty.SetGravity(GravityFlags.CenterHorizontal);
        var emptyIcon = Ui.Text(this, "↻", 21f, Ui.Subtle, medium: true);
        emptyIcon.Gravity = GravityFlags.Center;
        emptyIcon.Background = Ui.Round(this, Ui.Surface, 22);
        var emptyIconParams = new LinearLayout.LayoutParams(Ui.Dp(this, 44), Ui.Dp(this, 44))
        {
            Gravity = GravityFlags.CenterHorizontal
        };
        _transfersEmpty.AddView(emptyIcon, emptyIconParams);
        var emptyTitle = Ui.Text(this, "Здесь будет виден прогресс", 14.5f, Ui.Ink, bold: true);
        var emptyTitleParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(this, 10)
        };
        _transfersEmpty.AddView(emptyTitle, emptyTitleParams);
        var emptyText = Ui.Text(this, "Отправленные и принятые файлы появятся в этом списке.", 12f, Ui.Muted);
        emptyText.Gravity = GravityFlags.CenterHorizontal;
        emptyText.SetLineSpacing(0, 1.1f);
        var emptyTextParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(this, 4)
        };
        _transfersEmpty.AddView(emptyText, emptyTextParams);
        var emptyWrapperParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(this, 10)
        };
        _content.AddView(_transfersEmpty, emptyWrapperParams);

        var footer = Ui.Text(this, "Только ваша локальная сеть · без облака и аккаунтов", 11f, Ui.Subtle);
        footer.Gravity = GravityFlags.CenterHorizontal;
        var footerParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(this, 16)
        };
        _content.AddView(footer, footerParams);

        _root.AddView(BuildBottomBar(), new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        return _root;
    }

    private LinearLayout BuildHeader()
    {
        var header = Ui.Row(this);
        header.SetGravity(GravityFlags.CenterVertical);
        var h = Ui.Dp(this, 16);
        header.SetPadding(h, Ui.Dp(this, 12), h, Ui.Dp(this, 10));

        var logo = new ImageView(this);
        logo.SetImageResource(Resource.Mipmap.icon);
        logo.SetScaleType(ImageView.ScaleType.FitCenter);
        var logoParams = new LinearLayout.LayoutParams(Ui.Dp(this, 38), Ui.Dp(this, 38))
        {
            RightMargin = Ui.Dp(this, 8)
        };
        header.AddView(logo, logoParams);

        header.AddView(Ui.Text(this, "рядом", 23f, Ui.Ink, bold: true));
        var badge = Ui.Text(this, "локальная сеть", 10.5f, Ui.Accent, medium: true);
        badge.Background = Ui.Round(this, Ui.AccentSoft, 10);
        badge.SetPadding(Ui.Dp(this, 8), Ui.Dp(this, 3), Ui.Dp(this, 8), Ui.Dp(this, 3));
        var badgeParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            LeftMargin = Ui.Dp(this, 8)
        };
        header.AddView(badge, badgeParams);
        header.AddView(new Space(this), new LinearLayout.LayoutParams(0, 1, 1f));

        var settings = Ui.Button(this, "⚙", Ui.AccentSoft, Ui.Accent, 19f, 9, 4);
        settings.ContentDescription = "Настройки";
        settings.Click += (_, _) =>
        {
            if (_session is not null)
            {
                SettingsDialog.Show(this, _session);
            }
        };
        header.AddView(settings);
        return header;
    }

    private LinearLayout BuildBottomBar()
    {
        var bar = Ui.Row(this);
        bar.Background = Ui.Round(this, Ui.Surface, 22, Ui.Line, 1);
        bar.SetGravity(GravityFlags.CenterVertical);
        var h = Ui.Dp(this, 16);
        bar.SetPadding(h, Ui.Dp(this, 10), h, Ui.Dp(this, 10));

        var column = Ui.Column(this);
        bar.AddView(column, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        _bottomHeading = Ui.Text(this, "Получатель", 11f, Ui.Muted);
        column.AddView(_bottomHeading);
        _bottomName = Ui.Text(this, "Нет устройств в сети", 15f, Ui.Ink, bold: true);
        _bottomName.SetSingleLine(true);
        _bottomName.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
        var nameParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(this, 2)
        };
        column.AddView(_bottomName, nameParams);

        _sendButton = Ui.PrimaryButton(this, "Отправить");
        _sendButton.SetPadding(Ui.Dp(this, 22), Ui.Dp(this, 11), Ui.Dp(this, 22), Ui.Dp(this, 11));
        _sendButton.Click += (_, _) => SendSelected();
        Ui.SetEnabled(_sendButton, false);
        var sendParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            LeftMargin = Ui.Dp(this, 10)
        };
        bar.AddView(_sendButton, sendParams);
        bar.Elevation = Ui.Dp(this, 8);
        return bar;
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
            RebuildPeers();
            UpdateBottomBar();
        });
    }

    private void LoadPeers(IReadOnlyList<PeerInfo> peers)
    {
        _peers.Clear();
        _peers.AddRange(peers.OrderByDescending(p => p.IsOnline)
            .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase));
        if (_selectedPeerId is not null && !_peers.Any(p => p.Id == _selectedPeerId && p.IsOnline))
        {
            _selectedPeerId = null;
        }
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
                RebuildPeers();
                UpdateBottomBar();
            }
        });
    }

    private void OnOfferArrived(OfferRequest offer)
    {
        RunOnUiThread(ShowNextPendingOffer);
    }

    // ----- Peers / bottom bar ---------------------------------------------

    private void RebuildPeers()
    {
        _peersContainer.RemoveAllViews();
        var onlineCount = _peers.Count(p => p.IsOnline);
        _peersCountBadge.Text = $"в сети: {onlineCount}";
        _peersCountBadge.SetTextColor(onlineCount > 0 ? Ui.Accent : Ui.Muted);
        _peersCountBadge.Background = Ui.Round(this, onlineCount > 0 ? Ui.AccentSoft : Ui.Line, 10);

        if (_peers.Count == 0)
        {
            var empty = Ui.Card(this, Ui.Quiet, 18, 14);
            empty.Orientation = Orientation.Horizontal;
            empty.SetGravity(GravityFlags.CenterVertical);

            var search = Ui.Text(this, "⌕", 22f, Ui.Subtle, medium: true);
            search.Gravity = GravityFlags.Center;
            search.Background = Ui.Round(this, Ui.Surface, 20);
            var searchParams = new LinearLayout.LayoutParams(Ui.Dp(this, 40), Ui.Dp(this, 40))
            {
                RightMargin = Ui.Dp(this, 11)
            };
            empty.AddView(search, searchParams);
            var text = Ui.Column(this);
            empty.AddView(text, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
            text.AddView(Ui.Text(this, "Пока никого нет рядом", 14f, Ui.Ink, bold: true));
            var hintText = string.IsNullOrWhiteSpace(_startupError)
                ? "Откройте «Рядом» на другом устройстве в этой же сети — оно появится здесь само. Если компьютер не появляется, разрешите Ryadom в брандмауэре Windows для частной сети."
                : "Не удалось запустить поиск в сети: " + _startupError + " Перезапустите приложение; если ошибка повторится, проверьте доступ к локальной сети.";
            var hint = Ui.Text(this, hintText, 11.5f, Ui.Muted);
            hint.SetLineSpacing(0, 1.1f);
            var hintParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Ui.Dp(this, 3)
            };
            text.AddView(hint, hintParams);
            _peersContainer.AddView(empty, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
            return;
        }

        var trusted = _session?.Coordinator.GetTrustedDevices()
            .Select(d => d.DeviceId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new HashSet<string>();
        foreach (var peer in _peers)
        {
            var selected = string.Equals(peer.Id, _selectedPeerId, StringComparison.OrdinalIgnoreCase);
            var card = Ui.Card(this, selected ? Ui.AccentSoft : Ui.Surface, 16, 12, selected ? Ui.Accent : Ui.Line);
            card.Orientation = Orientation.Horizontal;
            card.SetGravity(GravityFlags.CenterVertical);
            card.Clickable = true;
            card.Focusable = true;
            card.Enabled = peer.IsOnline;
            card.Alpha = peer.IsOnline ? 1f : 0.55f;
            var cardParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                BottomMargin = Ui.Dp(this, 8)
            };

            var initial = string.IsNullOrWhiteSpace(peer.Name) ? "?" : peer.Name.Trim()[..1].ToUpperInvariant();
            var avatar = Ui.Text(this, initial, 15f, selected ? Ui.White : Ui.Accent, bold: true);
            avatar.Gravity = GravityFlags.Center;
            avatar.Background = Ui.Round(this, selected ? Ui.Accent : Ui.AccentSoft, 20);
            var avatarParams = new LinearLayout.LayoutParams(Ui.Dp(this, 40), Ui.Dp(this, 40))
            {
                RightMargin = Ui.Dp(this, 11)
            };
            card.AddView(avatar, avatarParams);

            var column = Ui.Column(this);
            card.AddView(column, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
            var name = Ui.Text(this, peer.Name, 14.5f, Ui.Ink, bold: true);
            name.SetSingleLine(true);
            name.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
            column.AddView(name);
            var details = peer.IsOnline ? $"в сети · {peer.IpAddress}" : "не в сети";
            if (trusted.Contains(peer.Id))
            {
                details += " · доверенное";
            }

            var detailsView = Ui.Text(this, details, 11.5f, peer.IsOnline ? Ui.Muted : Ui.Subtle);
            var detailsParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Ui.Dp(this, 3)
            };
            column.AddView(detailsView, detailsParams);
            if (selected)
            {
                var check = Ui.Text(this, "✓", 17f, Ui.Accent, bold: true);
                var checkParams = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
                {
                    LeftMargin = Ui.Dp(this, 8)
                };
                card.AddView(check, checkParams);
            }

            if (peer.IsOnline)
            {
                card.Click += (_, _) =>
                {
                    _selectedPeerId = peer.Id;
                    RebuildPeers();
                    UpdateBottomBar();
                };
            }

            _peersContainer.AddView(card, cardParams);
        }
    }

    private void UpdateBottomBar()
    {
        var selected = _selectedPeerId is null
            ? null
            : _peers.FirstOrDefault(p => string.Equals(p.Id, _selectedPeerId, StringComparison.OrdinalIgnoreCase));
        if (selected is not null)
        {
            _bottomHeading.Text = "Получатель · в сети";
            _bottomName.Text = selected.Name;
        }
        else
        {
            _bottomHeading.Text = "Получатель";
            _bottomName.Text = _peers.Any(p => p.IsOnline) ? "Выберите устройство" : "Нет устройств в сети";
        }

        var canSend = selected is not null && _groups.Count > 0 && !_busyStaging;
        Ui.SetEnabled(_sendButton, canSend);
    }

    // ----- Staging ---------------------------------------------------------

    private void RebuildStage()
    {
        _stageContainer.RemoveAllViews();
        if (_busyStaging)
        {
            var busy = Ui.Column(this);
            busy.SetGravity(GravityFlags.CenterHorizontal);
            busy.AddView(Ui.Text(this, "Подготовка файлов…", 15f, Ui.Ink, bold: true));
            var hint = Ui.Text(this, "Копируем выбранное в защищённую папку приложения.", 12f, Ui.Muted);
            hint.Gravity = GravityFlags.CenterHorizontal;
            var p = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Ui.Dp(this, 4)
            };
            busy.AddView(hint, p);
            _stageContainer.AddView(busy);
            return;
        }

        if (_groups.Count == 0)
        {
            var body = Ui.Column(this);
            body.SetGravity(GravityFlags.CenterHorizontal);
            var icon = Ui.Text(this, "↑", 22f, Ui.Accent, medium: true);
            icon.Gravity = GravityFlags.Center;
            icon.Background = Ui.Round(this, Ui.AccentSoft, 24);
            var iconParams = new LinearLayout.LayoutParams(Ui.Dp(this, 48), Ui.Dp(this, 48))
            {
                Gravity = GravityFlags.CenterHorizontal
            };
            body.AddView(icon, iconParams);
            var title = Ui.Text(this, "Файлы ещё не выбраны", 16.5f, Ui.Ink, bold: true);
            title.Gravity = GravityFlags.CenterHorizontal;
            var titleParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Ui.Dp(this, 10)
            };
            body.AddView(title, titleParams);
            var desc = Ui.Text(this, "Можно отправить несколько файлов или папку целиком.", 12.5f, Ui.Muted);
            desc.Gravity = GravityFlags.CenterHorizontal;
            var descParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Ui.Dp(this, 4)
            };
            body.AddView(desc, descParams);

            var buttons = Ui.Row(this);
            buttons.SetGravity(GravityFlags.Center);
            var btnParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Ui.Dp(this, 12)
            };
            var pickFiles = Ui.PrimaryButton(this, "Выбрать файлы");
            pickFiles.Click += (_, _) => PickFiles();
            buttons.AddView(pickFiles, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
            {
                RightMargin = Ui.Dp(this, 8)
            });
            var pickFolder = Ui.SoftButton(this, "Выбрать папку");
            pickFolder.Click += (_, _) => PickFolder();
            buttons.AddView(pickFolder);
            body.AddView(buttons, btnParams);
            _stageContainer.AddView(body);
            return;
        }

        var header = Ui.Row(this);
        header.SetGravity(GravityFlags.CenterVertical);
        _stageContainer.AddView(header, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        header.AddView(Ui.Text(this, "Готово к отправке", 14.5f, Ui.Ink, bold: true));
        var badge = Ui.Text(this, _groups.Count.ToString(), 11f, Ui.Accent, medium: true);
        badge.Background = Ui.Round(this, Ui.AccentSoft, 10);
        badge.SetPadding(Ui.Dp(this, 8), Ui.Dp(this, 3), Ui.Dp(this, 8), Ui.Dp(this, 3));
        header.AddView(badge, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            LeftMargin = Ui.Dp(this, 8)
        });
        header.AddView(new Space(this), new LinearLayout.LayoutParams(0, 1, 1f));
        var clear = Ui.LinkButton(this, "Очистить");
        clear.Click += (_, _) => ClearGroups();
        header.AddView(clear);

        foreach (var group in _groups.ToList())
        {
            var row = Ui.Row(this);
            row.SetGravity(GravityFlags.CenterVertical);
            var rowParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Ui.Dp(this, 9)
            };
            var groupIcon = Ui.Text(this, "▤", 15f, Ui.Accent, medium: true);
            groupIcon.Gravity = GravityFlags.Center;
            groupIcon.Background = Ui.Round(this, Ui.AccentSoft, 17);
            row.AddView(groupIcon, new LinearLayout.LayoutParams(Ui.Dp(this, 34), Ui.Dp(this, 34))
            {
                RightMargin = Ui.Dp(this, 9)
            });
            var info = Ui.Column(this);
            row.AddView(info, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
            var groupName = Ui.Text(this, group.Name, 13.5f, Ui.Ink, bold: true);
            groupName.SetSingleLine(true);
            groupName.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
            info.AddView(groupName);
            var kind = group.IsFolder ? "Папка · " : "";
            var sub = Ui.Text(this, $"{kind}{Ui.FormatFiles(group.Files.Count)} · {Ui.FormatSize(group.TotalSize)}", 11.5f, Ui.Muted);
            var subParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Ui.Dp(this, 2)
            };
            info.AddView(sub, subParams);
            var remove = Ui.Button(this, "✕", Ui.Line, Ui.Muted, 11f, 8, 4);
            remove.ContentDescription = "Убрать из отправки";
            remove.Click += (_, _) => RemoveGroup(group);
            row.AddView(remove, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
            {
                LeftMargin = Ui.Dp(this, 6)
            });
            _stageContainer.AddView(row, rowParams);
        }

        var footer = Ui.Row(this);
        footer.SetGravity(GravityFlags.CenterVertical);
        var footerParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(this, 11)
        };
        var addFiles = Ui.LinkButton(this, "+ Файлы");
        addFiles.Click += (_, _) => PickFiles();
        footer.AddView(addFiles, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            RightMargin = Ui.Dp(this, 8)
        });
        var addFolder = Ui.LinkButton(this, "+ Папка");
        addFolder.Click += (_, _) => PickFolder();
        footer.AddView(addFolder);
        footer.AddView(new Space(this), new LinearLayout.LayoutParams(0, 1, 1f));
        var totalFiles = _groups.Sum(g => g.Files.Count);
        var totalSize = _groups.Sum(g => g.TotalSize);
        footer.AddView(Ui.Text(this, $"{Ui.FormatFiles(totalFiles)} · {Ui.FormatSize(totalSize)}", 11.5f, Ui.Muted));
        _stageContainer.AddView(footer, footerParams);
    }

    private void RemoveGroup(StagedGroup group)
    {
        _groups.Remove(group);
        DeleteGroupFiles(group);
        RebuildStage();
        UpdateBottomBar();
    }

    private void ClearGroups()
    {
        foreach (var group in _groups)
        {
            DeleteGroupFiles(group);
        }

        _groups.Clear();
        RebuildStage();
        UpdateBottomBar();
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
            Toast.MakeText(this, "Не удалось открыть выбор файлов: " + ex.Message, ToastLength.Long)?.Show();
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
            Toast.MakeText(this, "Не удалось открыть выбор папки: " + ex.Message, ToastLength.Long)?.Show();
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

        if (resultCode != Result.Ok || data is null)
        {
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
        }
        else if (requestCode == PickFolderRequest && data.Data is not null)
        {
            _ = HandlePickedFolderAsync(data.Data);
        }
    }

    private async Task HandlePickedFilesAsync(IReadOnlyList<AUri> uris)
    {
        _busyStaging = true;
        RebuildStage();
        UpdateBottomBar();
        try
        {
            var result = await Task.Run(() => CopyPickedFiles(uris));
            RunOnUiThread(() =>
            {
                _busyStaging = false;
                AddStagingResult(result);
                RebuildStage();
                UpdateBottomBar();
            });
        }
        catch (Exception ex)
        {
            RunOnUiThread(() =>
            {
                _busyStaging = false;
                RebuildStage();
                UpdateBottomBar();
                Toast.MakeText(this, "Не удалось подготовить файлы: " + ex.Message, ToastLength.Long)?.Show();
            });
        }
    }

    private async Task HandlePickedFolderAsync(AUri treeUri)
    {
        _busyStaging = true;
        RebuildStage();
        UpdateBottomBar();
        try
        {
            var result = await Task.Run(() => CopyPickedFolder(treeUri));
            RunOnUiThread(() =>
            {
                _busyStaging = false;
                AddStagingResult(result);
                RebuildStage();
                UpdateBottomBar();
            });
        }
        catch (Exception ex)
        {
            RunOnUiThread(() =>
            {
                _busyStaging = false;
                RebuildStage();
                UpdateBottomBar();
                Toast.MakeText(this, "Не удалось подготовить папку: " + ex.Message, ToastLength.Long)?.Show();
            });
        }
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
            Toast.MakeText(this, string.Join("\n", result.Warnings), ToastLength.Long)?.Show();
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
        if (!_cards.TryGetValue(snapshot.Id, out var card))
        {
            card = new TransferCardUi(
                this,
                snapshot.Id,
                id => _session?.Coordinator.CancelTransfer(id),
                OpenLocalFile,
                ShowAllFiles);
            _cards[snapshot.Id] = card;
            _cardOrder.Insert(0, snapshot.Id);
            _transfersContainer.AddView(card.Root, 0);
            while (_cardOrder.Count > 60)
            {
                var oldId = _cardOrder[^1];
                _cardOrder.RemoveAt(_cardOrder.Count - 1);
                if (_cards.Remove(oldId, out var old))
                {
                    _transfersContainer.RemoveView(old.Root);
                }
            }
        }

        card.Update(snapshot);
        _transfersEmpty.Visibility = _cards.Count == 0 ? ViewStates.Visible : ViewStates.Gone;
        _transfersCountBadge.Visibility = _cards.Count > 0 ? ViewStates.Visible : ViewStates.Gone;
        _transfersCountBadge.Text = _cards.Count.ToString();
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
                Toast.MakeText(this, "Файл не найден — возможно, его переместили или удалили.", ToastLength.Long)?.Show();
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
            Toast.MakeText(this, "Не удалось открыть файл: " + ex.Message, ToastLength.Long)?.Show();
        }
    }

    private void SendSelected()
    {
        if (_session is null || _selectedPeerId is null || _busyStaging || _groups.Count == 0)
        {
            return;
        }

        var sources = _groups.SelectMany(g => g.Files).ToList();
        if (sources.Count == 0)
        {
            return;
        }

        if (sources.Count > MaxFilesPerTransfer)
        {
            Toast.MakeText(this,
                $"Для одной передачи выбрано больше {MaxFilesPerTransfer} файлов. Уберите лишние папки.",
                ToastLength.Long)?.Show();
            return;
        }

        try
        {
            _session.Coordinator.BeginSend(_selectedPeerId, sources);
            _groups.Clear();
            RebuildStage();
            UpdateBottomBar();
            Toast.MakeText(this, "Передача начата", ToastLength.Short)?.Show();
            _scroll.Post(() =>
            {
                var target = Math.Max(0, _transfersContainer.Top - Ui.Dp(this, 52));
                _scroll.SmoothScrollTo(0, target);
            });
        }
        catch (Exception ex)
        {
            Toast.MakeText(this, "Не удалось отправить файлы: " + ex.Message, ToastLength.Long)?.Show();
        }
    }

    // ----- Updates ---------------------------------------------------------

    private void RefreshUpdateBanner()
    {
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
            Toast.MakeText(this, "Не удалось открыть браузер: " + ex.Message, ToastLength.Long)?.Show();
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
        hint.Text = "После нажатия «Принять» можно выбрать папку для сохранения. Пустые папки не передаются.";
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
                ShowSaveDestinationDialog(offer, rememberValue);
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

    private void ShowSaveDestinationDialog(OfferRequest offer, bool remember)
    {
        if (_session is null)
        {
            return;
        }

        var labels = new List<string> { "Загрузки / Ryadom" };
        var savedUri = _session.SavedReceiveTreeUri;
        var savedName = _session.SavedReceiveTreeName;
        var hasSaved = !string.IsNullOrWhiteSpace(savedUri);
        if (hasSaved)
        {
            labels.Add($"Сохранённая папка: {(string.IsNullOrWhiteSpace(savedName) ? "Выбранная папка" : savedName)}");
        }

        labels.Add("Выбрать другую папку…");
        var handled = false;
        _destinationDialogOpen = true;
        var builder = new AlertDialog.Builder(this)
            .SetTitle("Куда сохранить файлы?")
            .SetItems(labels.ToArray(), (_, e) =>
            {
                handled = true;
                var choice = e.Which;
                if (choice == 0)
                {
                    CompleteOfferAccept(offer, remember, null, null);
                    return;
                }

                if (hasSaved && choice == 1)
                {
                    CompleteOfferAccept(offer, remember, savedUri, savedName);
                    return;
                }

                _offerAwaitingDestination = offer;
                _offerRemember = remember;
                LaunchReceiveFolderPicker();
            });
        var dialog = builder.Create();
        dialog.SetOnDismissListener(new DismissListener(() =>
        {
            if (!handled && _offerAwaitingDestination is null)
            {
                _destinationDialogOpen = false;
                ShowNextPendingOffer();
            }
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
            Toast.MakeText(this, "Не удалось открыть выбор папки: " + ex.Message, ToastLength.Long)?.Show();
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
                Toast.MakeText(this, "Не удалось закрепить доступ к папке: " + ex.Message, ToastLength.Long)?.Show();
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

            _session.SaveReceiveTree(treeUri.ToString()!, folderName);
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
            Toast.MakeText(this, "Не удалось использовать выбранную папку: " + ex.Message, ToastLength.Long)?.Show();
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
            Toast.MakeText(this, "Запрос уже неактуален.", ToastLength.Short)?.Show();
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
