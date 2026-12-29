using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using Ryadom.Core;
using Ryadom.Tray;

namespace Ryadom.App;

public partial class MainWindow : Window
{
    private const int MaxFilesPerTransfer = 20_000;
    private const int WmGetMinMaxInfo = 0x0024;
    private const uint MonitorDefaultToNearest = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    private enum NoticeKind
    {
        Info,
        Success,
        Warning,
        Error
    }

    private readonly TransferCoordinator _coordinator;
    private readonly UpdateManager _updateManager;
    private readonly PhoneUploadServer? _phoneServer;
    private readonly TrayIconHost _tray;
    private readonly SoundService _soundService;
    private readonly ObservableCollection<DeviceRowVm> _devices = new();
    private readonly HashSet<string> _broadcastSelection = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TransferSnapshot> _activeTransfers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<OfferRequest> _offerQueue = new();
    private readonly HashSet<string> _soundedTransfers = new(StringComparer.OrdinalIgnoreCase);
    private bool _isAdding;
    private bool _isClosing;
    private bool _offerDialogOpen;
    private DispatcherTimer? _clipboardTimer;
    private Border? _dragHighlighted;
    private HistoryWindow? _historyWindow;
    private CancellationTokenSource? _noticeCts;
    private HwndSource? _windowSource;
    private bool _allowRealClose;
    private bool _closePromptOpen;
    private bool _trayBalloonShown;
    private bool _autoApplyPending;
    private bool _modulesPopupUpdating;
    private string? _installingModuleId;
    private string? _installingModuleTitle;
    private bool _noticeShown;
    private bool _transferBarShown;

    public MainWindow(TransferCoordinator coordinator, UpdateManager updateManager, PhoneUploadServer? phoneServer = null)
    {
        _coordinator = coordinator;
        _updateManager = updateManager;
        _phoneServer = phoneServer;
        InitializeComponent();
        ModulesButton.Content = Loc.T("Модули ▾");
        IsVisibleChanged += MainWindow_IsVisibleChanged;
        _soundService = new SoundService();

        DevicesList.ItemsSource = _devices;
        foreach (var snapshot in _coordinator.GetTransferSnapshots())
        {
            if (snapshot.Status is TransferStatus.Waiting or TransferStatus.Active)
            {
                _activeTransfers[snapshot.Id] = snapshot;
            }
        }

        _coordinator.PeersChanged += Coordinator_PeersChanged;
        _coordinator.TransfersChanged += Coordinator_TransfersChanged;
        _coordinator.OfferReceived += Coordinator_OfferReceived;
        _coordinator.ConfigChanged += Coordinator_ConfigChanged;
        _coordinator.HistoryChanged += Coordinator_HistoryChanged;
        _updateManager.StateChanged += UpdateManager_StateChanged;
        if (_phoneServer is not null)
        {
            _phoneServer.UploadCompleted += PhoneServer_UploadCompleted;
            _phoneServer.StateChanged += PhoneServer_StateChanged;
        }

        Application.Current.SessionEnding += App_SessionEnding;

        _tray = new TrayIconHost(
            Loc.T("Рядом — файлы по локальной сети"),
            Loc.T("Открыть Рядом"),
            Loc.T("Выход"));
        _tray.OpenRequested += Tray_OpenRequested;
        _tray.ExitRequested += Tray_ExitRequested;

        RefreshConfigUi();
        RefreshUpdateUi();
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        RefreshConfigUi();
        RefreshUpdateUi();
        UpdateTransferBar();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_allowRealClose)
        {
            base.OnClosing(e);
            return;
        }

        e.Cancel = true;
        if (_isClosing || _closePromptOpen)
        {
            return;
        }

        if (_coordinator.AlwaysMinimizeToTray)
        {
            HideToTray();
            return;
        }

        ShowCloseToTrayPrompt();
    }

    private void ShowCloseToTrayPrompt()
    {
        if (_closePromptOpen || _isClosing)
        {
            return;
        }

        _closePromptOpen = true;
        try
        {
            var dialog = new CloseToTrayWindow(_coordinator.AlwaysMinimizeToTray) { Owner = this };
            dialog.ShowDialog();
            if (dialog.Cancelled)
            {
                return;
            }

            try
            {
                _coordinator.SetAlwaysMinimizeToTray(dialog.AlwaysMinimizeToTray);
            }
            catch (Exception ex)
            {
                ShowNotice("Не удалось сохранить настройку трея: " + ex.Message, NoticeKind.Warning, 6);
            }

            if (dialog.KeepInTray)
            {
                HideToTray();
            }
            else if (dialog.ExitApplication)
            {
                _allowRealClose = true;
                Close();
            }
        }
        finally
        {
            _closePromptOpen = false;
        }
    }

    private void HideToTray()
    {
        if (!IsVisible)
        {
            return;
        }

        Hide();
        if (!_trayBalloonShown)
        {
            _trayBalloonShown = true;
            _tray.ShowBalloon(
                Loc.T("Рядом"),
                Loc.T("Приложение свёрнуто в трей и продолжает принимать файлы. Кликните по значку, чтобы открыть окно."));
        }
    }

    private void ShowFromTray()
    {
        if (_isClosing)
        {
            return;
        }

        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        ShowInTaskbar = true;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
        RefreshUpdateUi();
        ScheduleAutomaticUpdateIfPossible();
    }

    internal void RevealFromTray() => ShowFromTray();

    private void ExitFromTray()
    {
        _allowRealClose = true;
        Close();
    }

    private void Tray_OpenRequested()
    {
        try
        {
            Dispatcher.BeginInvoke(new Action(ShowFromTray));
        }
        catch (TaskCanceledException)
        {
        }
    }

    private void Tray_ExitRequested()
    {
        try
        {
            Dispatcher.BeginInvoke(new Action(ExitFromTray));
        }
        catch (TaskCanceledException)
        {
        }
    }

    private void App_SessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        _allowRealClose = true;
    }

    private void MainWindow_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible && !_isClosing)
        {
            try
            {
                Dispatcher.BeginInvoke(new Action(ScheduleAutomaticUpdateIfPossible));
            }
            catch (TaskCanceledException)
            {
            }
        }
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _isClosing = true;
        _clipboardTimer?.Stop();
        _noticeCts?.Cancel();
        _updateManager.StateChanged -= UpdateManager_StateChanged;
        if (_phoneServer is not null)
        {
            _phoneServer.UploadCompleted -= PhoneServer_UploadCompleted;
            _phoneServer.StateChanged -= PhoneServer_StateChanged;
            _phoneServer.Dispose();
        }

        Application.Current.SessionEnding -= App_SessionEnding;
        _soundService.Dispose();
        _tray.Dispose();
        _windowSource?.RemoveHook(WindowMessageHook);
        _windowSource = null;
        _coordinator.PeersChanged -= Coordinator_PeersChanged;
        _coordinator.TransfersChanged -= Coordinator_TransfersChanged;
        _coordinator.OfferReceived -= Coordinator_OfferReceived;
        _coordinator.ConfigChanged -= Coordinator_ConfigChanged;
        _coordinator.HistoryChanged -= Coordinator_HistoryChanged;
        _coordinator.Dispose();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        _windowSource = HwndSource.FromHwnd(handle);
        _windowSource?.AddHook(WindowMessageHook);
    }

    private IntPtr WindowMessageHook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != WmGetMinMaxInfo)
        {
            return IntPtr.Zero;
        }

        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info))
        {
            return IntPtr.Zero;
        }

        var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        mmi.MaxPosition.X = info.Work.Left - info.Monitor.Left;
        mmi.MaxPosition.Y = info.Work.Top - info.Monitor.Top;
        mmi.MaxSize.X = info.Work.Right - info.Work.Left;
        mmi.MaxSize.Y = info.Work.Bottom - info.Work.Top;
        Marshal.StructureToPtr(mmi, lParam, false);
        handled = true;
        return IntPtr.Zero;
    }

    private void Dispatch(Action action)
    {
        if (_isClosing || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        try
        {
            Dispatcher.BeginInvoke(action);
        }
        catch (TaskCanceledException)
        {
        }
    }

    private void Coordinator_PeersChanged(IReadOnlyList<PeerInfo> peers) =>
        Dispatch(() => ApplyPeers(peers));

    private void Coordinator_TransfersChanged(TransferSnapshot snapshot) =>
        Dispatch(() => ApplyTransfer(snapshot));

    private void Coordinator_OfferReceived(OfferRequest request) =>
        Dispatch(() => EnqueueOffer(request));

    private void Coordinator_ConfigChanged() =>
        Dispatch(RefreshConfigUi);

    private void Coordinator_HistoryChanged() => Dispatch(() =>
    {
        if (_historyWindow is not null)
        {
            _historyWindow.RefreshHistory();
        }
    });

    // ----- Window chrome -------------------------------------------------

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        if (MaximizeButton is null)
        {
            return;
        }

        var maximized = WindowState == WindowState.Maximized;
        MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
        MaximizeButton.ToolTip = maximized ? "Восстановить" : "Развернуть";
        AutomationProperties.SetName(MaximizeButton, maximized ? "Восстановить" : "Развернуть");
    }

    // ----- Config, peers and clipboard -----------------------------------

    private void RefreshConfigUi()
    {
        UpdateClipboardTimer();
        RefreshCastButton();
        ApplyPeers(_coordinator.GetPeers());
    }

    private void RefreshCastButton()
    {
        if (CastButton is not null)
        {
            CastButton.Visibility = CastModuleService.IsInstalled && _coordinator.CastModuleEnabled
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private void ModulesButton_Click(object sender, RoutedEventArgs e)
    {
        if (ModulesPopup.IsOpen)
        {
            ModulesPopup.IsOpen = false;
            return;
        }

        RefreshModulesPopup();
        ModulesPopup.PlacementTarget = ModulesButton;
        var width = ModulesButton.ActualWidth > 0 ? ModulesButton.ActualWidth : 96;
        ModulesPopup.HorizontalOffset = width - 440;
        ModulesPopup.VerticalOffset = 8;
        ModulesPopup.IsOpen = true;
    }

    private void PhoneServer_StateChanged()
    {
        Dispatch(() =>
        {
            if (ModulesPopup.IsOpen && !_modulesPopupUpdating)
            {
                RefreshModulesPopup();
            }
        });
    }

    private void RefreshModulesPopup()
    {
        if (ModulesPanel is null)
        {
            return;
        }

        _modulesPopupUpdating = true;
        try
        {
            ModulesPanel.Children.Clear();
            AddModulesSection("МОДУЛИ");

            var castInstalled = CastModuleService.IsInstalled;
            var castEnabled = castInstalled && _coordinator.CastModuleEnabled;
            AddModuleRow(
                "Трансляция на ТВ",
                !castInstalled
                    ? "Альфа-модуль · не установлен. Загрузите модуль, чтобы включить."
                    : castEnabled
                        ? "Альфа-модуль · установлен и включён · экран со звуком и видео на телевизоре."
                        : "Альфа-модуль · установлен, выключен.",
                "\uE7F4",
                castInstalled,
                castEnabled,
                "cast");

            var smbInstalled = SmbModuleService.IsInstalled;
            var smbEnabled = smbInstalled && _coordinator.SmbEnabled;
            AddModuleRow(
                "Сетевая папка SMB",
                !smbInstalled
                    ? "Не установлен · загрузите модуль, чтобы включить."
                    : smbEnabled
                        ? Loc.IsEnglish
                            ? $"Enabled · {SmbModuleHost.UncPath}"
                            : $"Включена · {SmbModuleHost.UncPath}"
                        : "Установлен, выключен.",
                "\uE8B7",
                smbInstalled,
                smbEnabled,
                "smb");

            AddModulesSection("ФУНКЦИИ");
            AddFeatureRow(
                "Синхронизация буфера обмена",
                "Текст из буфера рядом появится в списке устройств.",
                "\uE8C8",
                _coordinator.ClipboardSyncEnabled,
                value => _coordinator.SetClipboardSyncEnabled(value),
                "Не удалось сохранить настройку буфера обмена: ");
            AddFeatureRow(
                "Широковещательная рассылка",
                "Один файл сразу на выбранные или все доверенные устройства.",
                "\uE701",
                _coordinator.BroadcastEnabled,
                value => _coordinator.SetBroadcastEnabled(value),
                "Не удалось сохранить настройку рассылки: ");
            AddFeatureRow(
                "Приём с телефона",
                "Локальная веб-страница для отправки файлов с телефона.",
                "\uE8EA",
                _phoneServer?.IsRunning == true,
                TogglePhoneServer,
                "Не удалось изменить сервер приёма: ",
                _phoneServer is not null);
            AddFeatureRow(
                "Разрешить находить меня",
                "Другие устройства в сети смогут увидеть этот компьютер.",
                "\uE774",
                _coordinator.AllowDiscovery,
                value => _coordinator.SetAllowDiscovery(value),
                "Не удалось сохранить видимость в сети: ");
        }
        finally
        {
            _modulesPopupUpdating = false;
        }
    }

    private void AddModulesSection(string title)
    {
        ModulesPanel.Children.Add(new TextBlock
        {
            Text = Loc.T(title),
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("MutedBrush"),
            Margin = new Thickness(4, 10, 0, 6)
        });
    }

    private StackPanel CreateModulesRowText(string title, string subtitle)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = Loc.T(title),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("InkBrush")
        });
        text.Children.Add(new TextBlock
        {
            Text = Loc.T(subtitle),
            FontSize = 11,
            Foreground = (Brush)FindResource("MutedBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0)
        });
        return text;
    }

    private Grid CreateModulesRowGrid(string glyph, StackPanel text)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = (FontFamily)FindResource("IconFont"),
            FontSize = 16,
            Foreground = (Brush)FindResource("AccentBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        });
        text.Margin = new Thickness(0, 0, 12, 0);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        return grid;
    }

    private void AddModuleRow(
        string title,
        string subtitle,
        string glyph,
        bool installed,
        bool enabled,
        string moduleId)
    {
        var text = CreateModulesRowText(title, subtitle);
        var grid = CreateModulesRowGrid(glyph, text);
        if (installed)
        {
            var toggle = new CheckBox
            {
                Style = (Style)FindResource("SwitchCheckBox"),
                IsChecked = enabled,
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(toggle, Loc.T(title));
            toggle.Checked += (_, _) =>
            {
                if (!_modulesPopupUpdating)
                {
                    ToggleModuleAsync(moduleId, true, title);
                }
            };
            toggle.Unchecked += (_, _) =>
            {
                if (!_modulesPopupUpdating)
                {
                    ToggleModuleAsync(moduleId, false, title);
                }
            };
            Grid.SetColumn(toggle, 2);
            grid.Children.Add(toggle);
        }
        else
        {
            var installing = string.Equals(_installingModuleId, moduleId, StringComparison.Ordinal);
            var install = new Button
            {
                Content = Loc.T(installing ? "Установка…" : "Скачать"),
                Height = 32,
                MinHeight = 32,
                MinWidth = 88,
                Padding = new Thickness(10, 4, 10, 4),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = !installing && _installingModuleId is null
            };
            AutomationProperties.SetName(install,
                Loc.IsEnglish
                    ? $"Download module \"{Loc.T(title)}\""
                    : $"Скачать модуль «{Loc.T(title)}»");
            if (Application.Current?.TryFindResource("PrimaryButton") is Style style)
            {
                install.Style = style;
            }

            install.Click += (_, _) => _ = InstallModuleFromDropdownAsync(moduleId, title);
            Grid.SetColumn(install, 2);
            grid.Children.Add(install);
        }

        ModulesPanel.Children.Add(new Border
        {
            Background = (Brush)FindResource("QuietSurfaceBrush"),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(11, 9, 11, 9),
            Margin = new Thickness(0, 0, 0, 6),
            Child = grid
        });
    }

    private void AddFeatureRow(
        string title,
        string subtitle,
        string glyph,
        bool value,
        Action<bool> apply,
        string errorPrefix,
        bool enabled = true)
    {
        var text = CreateModulesRowText(title, subtitle);
        var grid = CreateModulesRowGrid(glyph, text);
        var toggle = new CheckBox
        {
            Style = (Style)FindResource("SwitchCheckBox"),
            IsChecked = value,
            IsEnabled = enabled,
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(toggle, Loc.T(title));
        void OnChanged(bool desired)
        {
            if (_modulesPopupUpdating)
            {
                return;
            }

            try
            {
                apply(desired);
            }
            catch (Exception ex)
            {
                _modulesPopupUpdating = true;
                try
                {
                    toggle.IsChecked = !desired;
                }
                finally
                {
                    _modulesPopupUpdating = false;
                }

                ShowNotice(errorPrefix + ex.Message, NoticeKind.Error, 8);
            }
        }

        toggle.Checked += (_, _) => OnChanged(true);
        toggle.Unchecked += (_, _) => OnChanged(false);
        Grid.SetColumn(toggle, 2);
        grid.Children.Add(toggle);
        ModulesPanel.Children.Add(new Border
        {
            Background = (Brush)FindResource("QuietSurfaceBrush"),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(11, 9, 11, 9),
            Margin = new Thickness(0, 0, 0, 6),
            Child = grid
        });
    }

    private void TogglePhoneServer(bool start)
    {
        if (_phoneServer is null)
        {
            throw new InvalidOperationException("Сервер приёма недоступен.");
        }

        if (start)
        {
            ModulesPopup.IsOpen = false;
            _phoneServer.Start();
            if (_phoneServer.IsRunning && _phoneServer.Url is { } url)
            {
                var window = new PhoneQrWindow(url) { Owner = this };
                window.Show();
            }
        }
        else
        {
            _phoneServer.Stop();
        }
    }

    private void ToggleModuleAsync(string moduleId, bool enabled, string title)
    {
        ModulesPopup.IsOpen = false;
        try
        {
            if (moduleId == "cast")
            {
                if (enabled && !CastModuleService.IsInstalled)
                {
                    ShowNotice("Модуль трансляции не установлен. Нажмите «Скачать».", NoticeKind.Warning, 7);
                    return;
                }

                _coordinator.SetCastModuleEnabled(enabled);
                RefreshCastButton();
                ShowNotice(
                    enabled ? "Трансляция на ТВ включена." : "Трансляция на ТВ выключена.",
                    enabled ? NoticeKind.Success : NoticeKind.Info,
                    4);
                return;
            }

            if (moduleId == "smb")
            {
                if (!enabled)
                {
                    if (SmbModuleService.IsInstalled)
                    {
                        SmbModuleHost.SetEnabled(false);
                    }

                    _coordinator.SetSmbEnabled(false);
                    ShowNotice("Сетевая папка SMB выключена.", NoticeKind.Info, 5);
                    return;
                }

                if (!SmbModuleService.IsInstalled)
                {
                    ShowNotice("Модуль сетевой папки SMB не установлен. Нажмите «Скачать».", NoticeKind.Warning, 7);
                    return;
                }

                if (!SmbModuleHost.TryChooseFolder(this, _coordinator.SmbFolder, out var folder))
                {
                    ShowNotice("Включение сетевой папки отменено.", NoticeKind.Info, 4);
                    return;
                }

                try
                {
                    _coordinator.SetSmbFolder(folder);
                    SmbModuleHost.SetEnabled(true, folder);
                    _coordinator.SetSmbEnabled(true);
                    ShowNotice(
                        $"Сетевая папка включена: {SmbModuleHost.UncPath} (локальная папка: {folder})",
                        NoticeKind.Success,
                        8);
                }
                catch
                {
                    try
                    {
                        SmbModuleHost.SetEnabled(false);
                    }
                    catch
                    {
                    }

                    try
                    {
                        _coordinator.SetSmbEnabled(false);
                    }
                    catch
                    {
                    }

                    throw;
                }
            }
        }
        catch (Exception ex)
        {
            ShowNotice("Не удалось изменить модуль «" + Loc.T(title) + "»: " + ex.Message, NoticeKind.Error, 9);
        }
    }

    private async Task InstallModuleFromDropdownAsync(string moduleId, string title)
    {
        if (_installingModuleId is not null)
        {
            return;
        }

        ModulesPopup.IsOpen = false;
        _installingModuleId = moduleId;
        _installingModuleTitle = title;
        ShowNotice($"Загрузка модуля «{title}»…", NoticeKind.Info, 90);
        try
        {
            var progress = new Progress<double>(value =>
            {
                if (!_isClosing && string.Equals(_installingModuleId, moduleId, StringComparison.Ordinal))
                {
                    ShowNotice($"Загрузка модуля «{title}»… {value * 100:0}%", NoticeKind.Info, 90);
                }
            });
            if (moduleId == "cast")
            {
                await CastModuleService.DownloadAndInstallAsync(progress);
            }
            else
            {
                await SmbModuleService.DownloadAndInstallAsync(progress);
            }

            _installingModuleId = null;
            _installingModuleTitle = null;
            if (moduleId == "cast")
            {
                _coordinator.SetCastModuleEnabled(true);
                RefreshCastButton();
                ShowNotice("Модуль «Трансляция на ТВ» установлен и включён.", NoticeKind.Success, 8);
            }
            else
            {
                ShowNotice(
                    "Модуль «Сетевая папка SMB» установлен. Включите его переключателем в меню «Модули».",
                    NoticeKind.Success,
                    9);
            }
        }
        catch (Exception ex)
        {
            _installingModuleId = null;
            _installingModuleTitle = null;
            ShowNotice($"Не удалось установить модуль «{title}»: {ex.Message}", NoticeKind.Error, 12);
        }
        finally
        {
            _installingModuleId = null;
            _installingModuleTitle = null;
        }
    }

    private void WriteCastTargets(IReadOnlyList<PeerInfo> peers)
    {
        try
        {
            var document = new CastTargetsDocument
            {
                SenderId = _coordinator.DeviceId,
                SenderName = _coordinator.DisplayName,
                UpdatedAtUtc = DateTimeOffset.UtcNow,
                Targets = peers
                    .Where(p => p.IsOnline && p.CastPort is > 0 and <= 65535)
                    .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(p => new CastTargetInfo(p.Id, p.Name, p.IpAddress, p.CastPort))
                    .ToList()
            };
            CastTargetsFile.Write(CastModuleService.TargetsFile, document);
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Не удалось записать список телевизоров: " + ex.Message);
        }
    }

    private void CastButton_Click(object sender, RoutedEventArgs e)
    {
        if (!CastModuleService.IsInstalled || !_coordinator.CastModuleEnabled)
        {
            OpenSettings();
            return;
        }

        LaunchCastModule(null);
    }

    private void LaunchCastModule(string? preferredTargetId)
    {
        try
        {
            WriteCastTargets(_coordinator.GetPeers());
            var assembly = CastModuleService.LoadInstalledAssembly();
            var type = assembly.GetType("Ryadom.Cast.CastModule", throwOnError: false);
            var method = type?.GetMethod("Show", BindingFlags.Public | BindingFlags.Static);
            if (method is null)
            {
                throw new InvalidOperationException("Модуль трансляции повреждён. Переустановите его в настройках.");
            }

            method.Invoke(null, new object?[] { this, CastModuleService.TargetsFile, preferredTargetId });
        }
        catch (TargetInvocationException ex)
        {
            ShowNotice(
                "Не удалось открыть модуль трансляции: " + (ex.InnerException?.Message ?? ex.Message),
                NoticeKind.Error,
                8);
        }
        catch (Exception ex)
        {
            ShowNotice("Не удалось открыть модуль трансляции: " + ex.Message, NoticeKind.Error, 8);
        }
    }

    private void UpdateClipboardTimer()
    {
        if (_clipboardTimer is null)
        {
            _clipboardTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
            _clipboardTimer.Tick += (_, _) => PollClipboard();
        }

        if (_coordinator.ClipboardSyncEnabled && !_isClosing)
        {
            PollClipboard();
            if (!_clipboardTimer.IsEnabled)
            {
                _clipboardTimer.Start();
            }
        }
        else
        {
            _clipboardTimer.Stop();
            _coordinator.SetLocalClipboardText(null);
        }
    }

    private void PollClipboard()
    {
        if (_isClosing || !_coordinator.ClipboardSyncEnabled)
        {
            return;
        }

        try
        {
            string? text = null;
            if (Clipboard.ContainsText(TextDataFormat.UnicodeText))
            {
                text = Clipboard.GetText(TextDataFormat.UnicodeText);
                if (text.Length > TransferCoordinator.MaxClipboardTextChars)
                {
                    text = null;
                }
            }

            _coordinator.SetLocalClipboardText(text);
        }
        catch (Exception ex)
        {
            // The clipboard is often briefly locked by another application.
            Debug.WriteLine($"Clipboard read failed: {ex.Message}");
        }
    }

    private void ApplyPeers(IReadOnlyList<PeerInfo> peers)
    {
        var trusted = _coordinator.GetTrustedDevices()
            .Select(d => d.DeviceId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var clipboardEnabled = _coordinator.ClipboardSyncEnabled;
        var broadcastEnabled = _coordinator.BroadcastEnabled;
        var sorted = peers
            .Where(p => !string.Equals(p.Id, _coordinator.DeviceId, StringComparison.OrdinalIgnoreCase))
            .Where(p => p.IsOnline)
            .GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenByDescending(p => p.LastSeenUtc)
            .ToList();

        if (!broadcastEnabled)
        {
            _broadcastSelection.Clear();
        }
        else
        {
            var onlineIds = sorted
                .Where(p => p.IsOnline)
                .Select(p => p.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            _broadcastSelection.RemoveWhere(id => !onlineIds.Contains(id));
        }

        ResetDragHighlight();
        SetBroadcastZoneHighlight(false);
        _devices.Clear();
        foreach (var peer in sorted)
        {
            var (active, progress) = GetPeerProgress(peer.Id);
            var vm = new DeviceRowVm(peer.Id);
            vm.Update(
                peer,
                trusted.Contains(peer.Id),
                clipboardEnabled,
                active,
                progress,
                broadcastEnabled,
                broadcastEnabled && _broadcastSelection.Contains(peer.Id));
            _devices.Add(vm);
        }

        DeviceCountText.Text = $"{_devices.Count} {UiText.Devices(_devices.Count)}";
        EmptyState.Visibility = _devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DevicesScroll.Visibility = _devices.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        UpdateDeviceProgress();
        UpdateBroadcastZone();
        WriteCastTargets(sorted);
    }

    private (bool Active, double Progress) GetPeerProgress(string peerId)
    {
        long total = 0;
        long done = 0;
        var active = false;
        foreach (var transfer in _activeTransfers.Values)
        {
            if (!string.Equals(transfer.PeerId, peerId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            active = true;
            total += Math.Max(0, transfer.TotalBytes);
            done += Math.Clamp(transfer.BytesTransferred, 0, Math.Max(0, transfer.TotalBytes));
        }

        return (active, total > 0 ? Math.Round(done * 100.0 / total, 1) : 0);
    }

    private void UpdateDeviceProgress()
    {
        foreach (var vm in _devices)
        {
            var (active, progress) = GetPeerProgress(vm.Id);
            vm.UpdateTransfer(active, progress);
        }
    }

    private void ApplyTransfer(TransferSnapshot snapshot)
    {
        if (snapshot.Status is TransferStatus.Waiting or TransferStatus.Active)
        {
            _activeTransfers[snapshot.Id] = snapshot;
        }
        else
        {
            _activeTransfers.Remove(snapshot.Id);
        }

        if (snapshot.Status == TransferStatus.Completed &&
            _soundedTransfers.Add(snapshot.Id) &&
            _coordinator.PlayNotificationSounds)
        {
            _soundService.Play(snapshot.Direction == TransferDirection.Outgoing
                ? SoundCue.Sent
                : SoundCue.Received);
        }

        UpdateDeviceProgress();
        if (_historyWindow is not null)
        {
            _historyWindow.RefreshHistory();
        }

        UpdateTransferBar();
        ScheduleAutomaticUpdateIfPossible();
    }

    // ----- Device actions ------------------------------------------------

    private void HistoryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_historyWindow is not null)
        {
            _historyWindow.Activate();
            return;
        }

        var window = new HistoryWindow(_coordinator, OpenSettings) { Owner = this };
        _historyWindow = window;
        window.Closed += (_, _) => _historyWindow = null;
        window.Show();
    }

    private void OpenSettings()
    {
        var window = new SettingsWindow(_coordinator, _updateManager, _phoneServer) { Owner = this };
        window.ShowDialog();
        RefreshConfigUi();
        RefreshUpdateUi();
        ScheduleAutomaticUpdateIfPossible();
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e) => OpenSettings();

    private void DeviceContextMenu_Opened(object? sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu ||
            menu.PlacementTarget is not FrameworkElement { DataContext: DeviceRowVm vm })
        {
            return;
        }

        menu.DataContext = vm;
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            switch (item.Tag as string)
            {
                case "clipboard":
                    item.Visibility = vm.HasClipboard ? Visibility.Visible : Visibility.Collapsed;
                    break;
                case "send":
                    item.IsEnabled = vm.IsOnline;
                    break;
                case "trust":
                    item.Header = vm.IsTrusted ? Loc.T("Убрать из доверенных") : Loc.T("Добавить в доверенные");
                    break;
                case "broadcast":
                    item.Visibility = _coordinator.BroadcastEnabled ? Visibility.Visible : Visibility.Collapsed;
                    break;
            }
        }

        foreach (var separator in menu.Items.OfType<Separator>())
        {
            if (string.Equals(separator.Tag as string, "broadcast-sep", StringComparison.Ordinal))
            {
                separator.Visibility = _coordinator.BroadcastEnabled ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }

    private static DeviceRowVm? GetMenuPeer(object sender) =>
        (sender as MenuItem)?.DataContext as DeviceRowVm;

    private async void SendFilesToPeer_Click(object sender, RoutedEventArgs e)
    {
        if (GetMenuPeer(sender) is not { } peer)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Выберите файлы для отправки",
            Multiselect = true,
            CheckFileExists = true,
            Filter = "Все файлы|*.*"
        };

        if (dialog.ShowDialog(this) == true)
        {
            await SendPathsToPeerAsync(peer.Id, peer.Name, dialog.FileNames);
        }
    }

    private async void BroadcastFiles_Click(object sender, RoutedEventArgs e)
    {
        if (!_coordinator.BroadcastEnabled)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Выберите файлы для отправки всем доверенным",
            Multiselect = true,
            CheckFileExists = true,
            Filter = "Все файлы|*.*"
        };

        if (dialog.ShowDialog(this) == true)
        {
            await SendPathsToBroadcastAsync(dialog.FileNames);
        }
    }

    private async Task SendPathsToPeerAsync(string peerId, string peerName, IEnumerable<string> paths)
    {
        var sources = await PrepareSourcesAsync(paths);
        if (sources is null)
        {
            return;
        }

        if (!_coordinator.TryGetPeer(peerId, out var peer) || peer is null || !peer.IsOnline)
        {
            ShowNotice("Этот компьютер сейчас не в сети. Дождитесь его появления или выберите другой.", NoticeKind.Warning, 6);
            return;
        }

        try
        {
            _coordinator.BeginSend(peerId, sources);
            ShowNotice($"Отправка: {sources.Count} {UiText.Files(sources.Count)} → {peerName}", NoticeKind.Success, 4);
        }
        catch (Exception ex)
        {
            ShowNotice("Не удалось отправить файлы: " + ex.Message, NoticeKind.Error, 8);
        }
    }

    private async Task SendPathsToBroadcastAsync(IEnumerable<string> paths)
    {
        var sources = await PrepareSourcesAsync(paths);
        if (sources is null)
        {
            return;
        }

        try
        {
            var result = _coordinator.BeginBroadcast(sources);
            ShowBroadcastStarted(result, sources.Count);
        }
        catch (Exception ex)
        {
            ShowNotice("Не удалось выполнить рассылку: " + ex.Message, NoticeKind.Error, 8);
        }
    }

    private void ShowBroadcastStarted(BroadcastResult result, int fileCount)
    {
        var skipped = result.SkippedNames.Count == 0
            ? ""
            : Loc.IsEnglish
                ? $" Not sent: {string.Join(", ", result.SkippedNames)}."
                : $" Не отправлено: {string.Join(", ", result.SkippedNames)}.";
        var message = Loc.IsEnglish
            ? $"Sending: {fileCount} {UiText.Files(fileCount)} to {result.TransferIds.Count} {UiText.Devices(result.TransferIds.Count)}.{skipped}"
            : $"Отправка: {fileCount} {UiText.Files(fileCount)} на {result.TransferIds.Count} {UiText.Devices(result.TransferIds.Count)}.{skipped}";
        ShowNotice(
            message,
            skipped.Length == 0 ? NoticeKind.Success : NoticeKind.Warning,
            6);
    }

    private void BroadcastCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: DeviceRowVm vm } box)
        {
            return;
        }

        if (box.IsChecked == true && vm.IsOnline)
        {
            _broadcastSelection.Add(vm.Id);
        }
        else
        {
            _broadcastSelection.Remove(vm.Id);
        }

        UpdateBroadcastZone();
    }

    private List<string> GetSelectedBroadcastPeerIds() =>
        _devices
            .Where(d => d.IsOnline && _broadcastSelection.Contains(d.Id))
            .Select(d => d.Id)
            .ToList();

    private void UpdateBroadcastZone()
    {
        if (BroadcastZone is null)
        {
            return;
        }

        var show = _coordinator.BroadcastEnabled;
        BroadcastZone.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show)
        {
            return;
        }

        var selected = GetSelectedBroadcastPeerIds();
        BroadcastZoneSubtitle.Text = selected.Count == 0
            ? Loc.T("Выберите устройства выше, затем перетащите файлы сюда или нажмите «Выбрать файлы».")
            : Loc.IsEnglish
                ? $"Selected: {selected.Count} {UiText.Devices(selected.Count)}. Drop files here or press \"Choose files\" — sending starts automatically."
                : $"Выбрано: {selected.Count} {UiText.Devices(selected.Count)}. Перетащите файлы сюда или нажмите «Выбрать файлы» — отправка начнётся автоматически.";
        BroadcastZoneButton.IsEnabled = selected.Count > 0;
    }

    private void SetBroadcastZoneHighlight(bool highlighted)
    {
        if (BroadcastZone is null)
        {
            return;
        }

        if (highlighted)
        {
            BroadcastZone.BorderBrush = (Brush)FindResource("AccentBrush");
            BroadcastZone.Background = new SolidColorBrush(Color.FromRgb(240, 248, 243));
        }
        else
        {
            BroadcastZone.BorderBrush = new SolidColorBrush(Color.FromRgb(207, 227, 215));
            BroadcastZone.Background = (Brush)FindResource("AccentSoftBrush");
        }
    }

    private async void BroadcastZoneChoose_Click(object sender, RoutedEventArgs e)
    {
        var selectedIds = GetSelectedBroadcastPeerIds();
        if (selectedIds.Count == 0)
        {
            ShowNotice("Выберите хотя бы одно устройство для рассылки.", NoticeKind.Warning, 5);
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = Loc.T("Выберите файлы для отправки выбранным устройствам"),
            Multiselect = true,
            CheckFileExists = true,
            Filter = "Все файлы|*.*"
        };

        if (dialog.ShowDialog(this) == true)
        {
            await SendPathsToSelectedBroadcastAsync(selectedIds, dialog.FileNames);
        }
    }

    private async Task SendPathsToSelectedBroadcastAsync(
        IReadOnlyList<string> peerIds,
        IEnumerable<string> paths)
    {
        if (peerIds.Count == 0)
        {
            ShowNotice("Выберите хотя бы одно устройство для рассылки.", NoticeKind.Warning, 5);
            return;
        }

        var sources = await PrepareSourcesAsync(paths);
        if (sources is null)
        {
            return;
        }

        try
        {
            var result = _coordinator.BeginSendToMany(peerIds, sources);
            ShowBroadcastStarted(result, sources.Count);
        }
        catch (Exception ex)
        {
            ShowNotice(
                Loc.IsEnglish
                    ? "Could not start sending: " + Loc.T(ex.Message)
                    : "Не удалось выполнить рассылку: " + ex.Message,
                NoticeKind.Error,
                8);
        }
    }

    private async Task<List<SendSource>?> PrepareSourcesAsync(IEnumerable<string> paths)
    {
        if (_isAdding)
        {
            ShowNotice("Файлы ещё подготавливаются — подождите секунду.", NoticeKind.Info, 3);
            return null;
        }

        var candidates = paths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (candidates.Count == 0)
        {
            return null;
        }

        _isAdding = true;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var result = await Task.Run(() => Stager.StagePaths(candidates));
            var sources = result.Groups.SelectMany(g => g.Files).ToList();
            if (sources.Count == 0)
            {
                ShowNotice(result.Warnings.FirstOrDefault() ?? "Нечего отправлять: выбранные файлы не найдены.", NoticeKind.Warning, 7);
                return null;
            }

            if (sources.Count > MaxFilesPerTransfer)
            {
                ShowNotice("Выбрано больше 20 000 файлов. Для одной передачи это слишком много.", NoticeKind.Warning, 8);
                return null;
            }

            if (result.Warnings.Count > 0)
            {
                ShowNotice(string.Join(" ", result.Warnings.Take(2)), NoticeKind.Warning, 8);
            }

            return sources;
        }
        catch (Exception ex)
        {
            ShowNotice("Не удалось подготовить файлы: " + ex.Message, NoticeKind.Error, 8);
            return null;
        }
        finally
        {
            _isAdding = false;
            Mouse.OverrideCursor = null;
            ScheduleAutomaticUpdateIfPossible();
        }
    }

    private void DeviceRow_PreviewDragEnter(object sender, DragEventArgs e) =>
        HandleRowDrag(sender, e);

    private void DeviceRow_PreviewDragOver(object sender, DragEventArgs e) =>
        HandleRowDrag(sender, e);

    private void HandleRowDrag(object sender, DragEventArgs e)
    {
        if (sender is not Border border || border.DataContext is not DeviceRowVm vm)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        if (!vm.IsOnline || !e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
        if (!ReferenceEquals(_dragHighlighted, border))
        {
            ResetDragHighlight();
            _dragHighlighted = border;
            border.BorderBrush = (Brush)FindResource("AccentBrush");
            border.Background = new SolidColorBrush(Color.FromRgb(247, 251, 248));
            border.BorderThickness = new Thickness(1.5);
        }
    }

    private void DeviceRow_PreviewDragLeave(object sender, DragEventArgs e)
    {
        if (sender is Border border && ReferenceEquals(_dragHighlighted, border))
        {
            ResetDragHighlight();
        }
    }

    private void ResetDragHighlight()
    {
        if (_dragHighlighted is not null)
        {
            _dragHighlighted.ClearValue(Border.BorderBrushProperty);
            _dragHighlighted.ClearValue(Border.BackgroundProperty);
            _dragHighlighted.ClearValue(Border.BorderThicknessProperty);
            _dragHighlighted = null;
        }
    }

    private async void DeviceRow_PreviewDrop(object sender, DragEventArgs e)
    {
        if (sender is not Border border || border.DataContext is not DeviceRowVm vm)
        {
            return;
        }

        ResetDragHighlight();
        e.Handled = true;
        if (!vm.IsOnline)
        {
            ShowNotice("Этот компьютер сейчас не в сети. Дождитесь его появления или выберите другой.", NoticeKind.Warning, 6);
            return;
        }

        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
        {
            await SendPathsToPeerAsync(vm.Id, vm.Name, paths);
        }
    }

    private void DropZone_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void DropZone_DragLeave(object sender, DragEventArgs e)
    {
        ResetDragHighlight();
    }

    private void DropZone_Drop(object sender, DragEventArgs e)
    {
        ResetDragHighlight();
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 })
        {
            e.Handled = true;
            ShowNotice("Перетащите файлы на строку нужного устройства.", NoticeKind.Info, 4);
        }
    }

    private void BroadcastZone_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
            SetBroadcastZoneHighlight(true);
        }
        else
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
        }
    }

    private void BroadcastZone_DragLeave(object sender, DragEventArgs e)
    {
        if (BroadcastZone is null || !BroadcastZone.IsMouseOver)
        {
            SetBroadcastZoneHighlight(false);
        }
    }

    private async void BroadcastZone_Drop(object sender, DragEventArgs e)
    {
        SetBroadcastZoneHighlight(false);
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths)
        {
            return;
        }

        e.Handled = true;
        var selectedIds = GetSelectedBroadcastPeerIds();
        if (selectedIds.Count == 0)
        {
            ShowNotice("Выберите хотя бы одно устройство для рассылки.", NoticeKind.Warning, 5);
            return;
        }

        await SendPathsToSelectedBroadcastAsync(selectedIds, paths);
    }

    private async void GetClipboardFromPeer_Click(object sender, RoutedEventArgs e)
    {
        if (GetMenuPeer(sender) is not { } peer)
        {
            return;
        }

        if (!peer.IsOnline || !peer.HasClipboard)
        {
            return;
        }

        try
        {
            var text = await _coordinator.FetchClipboardAsync(peer.Id);
            Clipboard.SetText(text);
            ShowNotice($"Текст из буфера «{peer.Name}» скопирован в ваш буфер обмена.", NoticeKind.Success, 5);
        }
        catch (Exception ex)
        {
            ShowNotice("Не удалось получить буфер обмена: " + ex.Message, NoticeKind.Error, 7);
        }
    }

    private void ToggleTrust_Click(object sender, RoutedEventArgs e)
    {
        if (GetMenuPeer(sender) is not { } peer)
        {
            return;
        }

        try
        {
            _coordinator.SetTrusted(peer.Id, peer.Name, !peer.IsTrusted);
            ShowNotice(
                peer.IsTrusted ? "Устройство убрано из доверенных." : "Устройство добавлено в доверенные.",
                NoticeKind.Success,
                4);
        }
        catch (Exception ex)
        {
            ShowNotice("Не удалось изменить доверие: " + ex.Message, NoticeKind.Error, 7);
        }
    }

    private void DeviceDetails_Click(object sender, RoutedEventArgs e)
    {
        if (GetMenuPeer(sender) is not { } peer)
        {
            return;
        }

        var window = new DeviceDetailsWindow(peer) { Owner = this };
        window.ShowDialog();
    }

    // ----- Incoming offers ------------------------------------------------

    private void EnqueueOffer(OfferRequest request)
    {
        if (_coordinator.PlayNotificationSounds)
        {
            _soundService.Play(SoundCue.IncomingRequest);
        }

        _offerQueue.Enqueue(request);
        PumpOffers();
    }

    private void PumpOffers()
    {
        if (_offerDialogOpen || _isClosing)
        {
            return;
        }

        _offerDialogOpen = true;
        try
        {
            while (_offerQueue.Count > 0 && !_isClosing)
            {
                var request = _offerQueue.Dequeue();
                if (!IsVisible)
                {
                    ShowFromTray();
                }

                var dialog = new OfferWindow(request, _coordinator.ReceiveFolder) { Owner = this };
                var accepted = false;
                var remember = false;
                try
                {
                    dialog.ShowDialog();
                    accepted = dialog.Accepted;
                    remember = dialog.Remember;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Offer dialog error: {ex}");
                }

                if (_isClosing)
                {
                    break;
                }

                _coordinator.RespondToOffer(request.TransferId, accepted, remember);
            }
        }
        finally
        {
            _offerDialogOpen = false;
            ScheduleAutomaticUpdateIfPossible();
        }
    }

    // ----- GitHub updates -------------------------------------------------

    private void UpdateManager_StateChanged() => Dispatch(RefreshUpdateUi);

    private void RefreshUpdateUi()
    {
        if (_isClosing)
        {
            return;
        }

        var state = _updateManager.State;
        var release = _updateManager.Release;
        var show = release is not null && state is
            UpdateState.Available or UpdateState.Downloading or UpdateState.Ready or
            UpdateState.DownloadFailed or UpdateState.Applying;
        UpdateBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show)
        {
            return;
        }

        var mode = _coordinator.UpdateMode;
        var manual = mode == UpdateInstallMode.Manual;
        var automatic = mode == UpdateInstallMode.Automatic;
        var prompt = mode == UpdateInstallMode.PromptToInstall;
        UpdateBarTitle.Text = Loc.T($"Доступно обновление {release!.DisplayVersion}");
        UpdateBarProgress.Visibility = state == UpdateState.Downloading ? Visibility.Visible : Visibility.Collapsed;
        UpdateBarProgress.Value = _updateManager.ProgressPercent;
        UpdateGithubButton.Visibility = manual || automatic || state is UpdateState.Ready or UpdateState.Applying or UpdateState.DownloadFailed
            ? Visibility.Visible
            : Visibility.Collapsed;

        switch (state)
        {
            case UpdateState.Available:
                UpdateBarSubtitle.Text = Loc.T(manual
                    ? "Нажмите «Обновить», чтобы открыть релиз на GitHub."
                    : "Начинаем загрузку обновления…");
                UpdateActionButton.Content = Loc.T("Обновить");
                UpdateActionButton.IsEnabled = manual;
                break;
            case UpdateState.Downloading:
                var total = _updateManager.BytesTotal ?? 0;
                var progress = _updateManager.ProgressPercent;
                UpdateBarSubtitle.Text = Loc.T(total > 0
                    ? $"Загружаем обновление… {progress:0}%"
                    : $"Загружаем обновление… {UiText.FormatSize(_updateManager.BytesReceived)}");
                UpdateActionButton.Content = Loc.T(total > 0 ? $"Загрузка… {progress:0}%" : "Загрузка…");
                UpdateActionButton.IsEnabled = false;
                break;
            case UpdateState.Ready:
                UpdateBarSubtitle.Text = Loc.T(automatic
                    ? "Обновление загружено и проверено. Приложение перезапустится автоматически, когда не будет активных передач."
                    : prompt
                        ? "Обновление загружено и проверено. Нажмите «Обновиться», чтобы установить его."
                        : "Обновление загружено и проверено. Установите его вручную с GitHub.");
                UpdateActionButton.Content = Loc.T(prompt ? "Обновиться" : automatic ? "Перезапустить" : "Обновить");
                UpdateActionButton.IsEnabled = true;
                break;
            case UpdateState.DownloadFailed:
                UpdateBarSubtitle.Text = Loc.T(_updateManager.ErrorMessage ??
                                               "Не удалось загрузить обновление. Попробуйте ещё раз.");
                UpdateActionButton.Content = Loc.T(manual ? "Обновить" : "Повторить");
                UpdateActionButton.IsEnabled = true;
                break;
            case UpdateState.Applying:
                UpdateBarSubtitle.Text = Loc.T("Перезапускаем приложение…");
                UpdateActionButton.Content = Loc.T("Перезапуск…");
                UpdateActionButton.IsEnabled = false;
                break;
        }

        ScheduleAutomaticUpdateIfPossible();
    }

    private void UpdateActionButton_Click(object sender, RoutedEventArgs e)
    {
        var mode = _coordinator.UpdateMode;
        switch (_updateManager.State)
        {
            case UpdateState.Available:
                if (mode == UpdateInstallMode.Manual)
                {
                    ShowUpdateChoice();
                }
                else
                {
                    _ = _updateManager.DownloadAsync();
                }

                break;
            case UpdateState.DownloadFailed:
                if (mode == UpdateInstallMode.Manual)
                {
                    ShowUpdateChoice();
                }
                else
                {
                    _ = _updateManager.DownloadAsync();
                }

                break;
            case UpdateState.Ready:
                if (mode == UpdateInstallMode.Manual)
                {
                    OpenLatestRelease();
                }
                else
                {
                    ApplyUpdateAndRestart();
                }

                break;
        }
    }

    private void ShowUpdateChoice()
    {
        var release = _updateManager.Release;
        if (release is null)
        {
            return;
        }

        var dialog = new UpdateChoiceWindow(_coordinator.UpdateMode, release) { Owner = this };
        dialog.ShowDialog();
        if (dialog.Cancelled || dialog.SelectedMode is null)
        {
            return;
        }

        var chosen = dialog.SelectedMode.Value;
        try
        {
            _coordinator.SetUpdateMode(chosen);
        }
        catch (Exception ex)
        {
            ShowNotice("Не удалось сохранить выбор режима обновления: " + ex.Message, NoticeKind.Error, 8);
            return;
        }

        if (chosen == UpdateInstallMode.Manual)
        {
            OpenLatestRelease();
        }
        else
        {
            _ = _updateManager.DownloadAsync();
        }
    }

    private void UpdateGithubButton_Click(object sender, RoutedEventArgs e) => OpenLatestRelease();

    private void OpenLatestRelease()
    {
        var url = _updateManager.Release?.HtmlUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            url = "https://github.com/yaxera/Ryadom-App/releases/latest";
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowNotice("Не удалось открыть страницу релиза: " + ex.Message, NoticeKind.Error, 7);
        }
    }

    private bool CanApplyUpdateNow()
    {
        if (_isClosing || _closePromptOpen || !IsVisible || WindowState == WindowState.Minimized)
        {
            return false;
        }

        if (_updateManager.State != UpdateState.Ready ||
            string.IsNullOrWhiteSpace(_updateManager.DownloadedExePath) ||
            !File.Exists(_updateManager.DownloadedExePath))
        {
            return false;
        }

        if (_isAdding || _activeTransfers.Count > 0)
        {
            return false;
        }

        return OwnedWindows.Cast<Window>().All(w => !w.IsVisible);
    }

    private void ScheduleAutomaticUpdateIfPossible()
    {
        if (_autoApplyPending || _isClosing || !_updateManager.IsAutomatic ||
            _updateManager.State != UpdateState.Ready || !CanApplyUpdateNow())
        {
            return;
        }

        _autoApplyPending = true;
        _ = AutoApplyAfterDelayAsync();
    }

    private async Task AutoApplyAfterDelayAsync()
    {
        try
        {
            await Task.Delay(1300);
            if (!_isClosing && _updateManager.IsAutomatic && _updateManager.State == UpdateState.Ready &&
                CanApplyUpdateNow())
            {
                ApplyUpdateAndRestart();
            }
        }
        finally
        {
            _autoApplyPending = false;
        }
    }

    private void ApplyUpdateAndRestart()
    {
        if (_updateManager.State != UpdateState.Ready)
        {
            return;
        }

        if (_activeTransfers.Count > 0)
        {
            ShowNotice(Loc.T("Дождитесь завершения активных передач или отмените их — затем обновление установится."),
                NoticeKind.Info, 6);
            return;
        }

        if (_isAdding)
        {
            ShowNotice(Loc.T("Дождитесь окончания подготовки файлов, чтобы не потерять их при обновлении."),
                NoticeKind.Warning, 7);
            return;
        }

        var downloaded = _updateManager.DownloadedExePath;
        if (string.IsNullOrWhiteSpace(downloaded) || !File.Exists(downloaded))
        {
            ShowNotice(Loc.T("Файл обновления не найден. Нажмите «Повторить» или скачайте релиз с GitHub."),
                NoticeKind.Error, 7);
            return;
        }

        var currentExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentExe) || !File.Exists(currentExe))
        {
            ShowNotice(Loc.T("Не удалось определить путь к запущенному приложению. Скачайте обновление вручную."),
                NoticeKind.Error, 7);
            return;
        }

        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "Ryadom.dll")))
        {
            ShowNotice(Loc.T("Автоматическая установка работает только в опубликованной сборке Ryadom.exe. Открываю релиз на GitHub."),
                NoticeKind.Info, 7);
            OpenLatestRelease();
            return;
        }

        var targetDirectory = Path.GetDirectoryName(currentExe)!;
        if (!UpdateInstaller.CanWriteToDirectory(targetDirectory))
        {
            ShowNotice(Loc.T("Нет прав на запись в папку с приложением. Скачайте обновление вручную по кнопке «На GitHub»."),
                NoticeKind.Warning, 9);
            return;
        }

        try
        {
            var updateDirectory = Path.GetDirectoryName(downloaded)!;
            var updaterExe = Path.Combine(updateDirectory, "Ryadom-updater.exe");
            File.Copy(currentExe, updaterExe, true);

            var startInfo = new ProcessStartInfo
            {
                FileName = updaterExe,
                WorkingDirectory = updateDirectory,
                UseShellExecute = false
            };
            startInfo.ArgumentList.Add(UpdateApplier.ArgumentName);
            startInfo.ArgumentList.Add(currentExe);
            startInfo.ArgumentList.Add(downloaded);
            startInfo.ArgumentList.Add(Environment.ProcessId.ToString());
            Process.Start(startInfo);

            _allowRealClose = true;
            _updateManager.MarkApplying();
            Close();
        }
        catch (Exception ex)
        {
            ShowNotice("Не удалось запустить установку обновления: " + ex.Message, NoticeKind.Error, 9);
        }
    }

    // ----- Notices --------------------------------------------------------

    private void PhoneServer_UploadCompleted(string savedFileName)
    {
        Dispatcher.BeginInvoke(new Action(() =>
            ShowNotice($"Файл с телефона сохранён: {savedFileName}", NoticeKind.Success, 6)));
    }

    private void ShowNotice(string message, NoticeKind kind, double seconds = 6)
    {
        message = Loc.T(message);
        var (backgroundKey, foregroundKey, glyph) = kind switch
        {
            NoticeKind.Success => ("AccentSoftBrush", "SuccessBrush", "\uE73E"),
            NoticeKind.Warning => ("WarmSoftBrush", "WarmBrush", "\uE7BA"),
            NoticeKind.Error => ("DangerSoftBrush", "DangerBrush", "\uE711"),
            _ => ("AccentSoftBrush", "AccentBrush", "\uE946")
        };

        NoticeBar.Background = (Brush)FindResource(backgroundKey);
        NoticeIcon.Foreground = (Brush)FindResource(foregroundKey);
        NoticeIcon.Text = glyph;
        NoticeText.Foreground = (Brush)FindResource("InkBrush");
        NoticeText.Text = message;
        NoticeText.ToolTip = message;
        var wasShown = _noticeShown && NoticeBar.Visibility == Visibility.Visible;
        if (!wasShown)
        {
            AnimateNoticeIn();
        }

        _noticeCts?.Cancel();
        _noticeCts?.Dispose();
        _noticeCts = new CancellationTokenSource();
        _ = HideNoticeAfterAsync(seconds, _noticeCts.Token);
    }

    private async Task HideNoticeAfterAsync(double seconds, CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds), token);
            if (!token.IsCancellationRequested && !_isClosing)
            {
                await HideNoticeAnimatedAsync(token);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void NoticeClose_Click(object sender, RoutedEventArgs e)
    {
        _noticeCts?.Cancel();
        _ = HideNoticeAnimatedAsync(CancellationToken.None);
    }

    private void AnimateNoticeIn()
    {
        _noticeShown = true;
        NoticeBar.BeginAnimation(OpacityProperty, null);
        NoticeTransform.BeginAnimation(TranslateTransform.YProperty, null);
        NoticeBar.Visibility = Visibility.Visible;
        NoticeBar.Opacity = 0;
        NoticeTransform.Y = -10;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        NoticeBar.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = ease
        });
        NoticeTransform.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(-10, 0, TimeSpan.FromMilliseconds(280)) { EasingFunction = ease });
    }

    private async Task HideNoticeAnimatedAsync(CancellationToken token)
    {
        if (!_noticeShown)
        {
            return;
        }

        _noticeShown = false;
        var opacity = NoticeBar.Opacity;
        var offset = NoticeTransform.Y;
        NoticeBar.BeginAnimation(OpacityProperty, null);
        NoticeTransform.BeginAnimation(TranslateTransform.YProperty, null);
        NoticeBar.Opacity = opacity;
        NoticeTransform.Y = offset;
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        NoticeBar.BeginAnimation(OpacityProperty, new DoubleAnimation(opacity, 0, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = ease
        });
        NoticeTransform.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(offset, -10, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        try
        {
            await Task.Delay(190, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!_noticeShown && !_isClosing)
        {
            NoticeBar.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateTransferBar()
    {
        var active = _activeTransfers.Values
            .Where(t => t.Status is TransferStatus.Waiting or TransferStatus.Active)
            .ToList();
        if (active.Count == 0)
        {
            HideTransferBar();
            return;
        }

        var waiting = active.All(t => t.Status == TransferStatus.Waiting);
        var total = active.Sum(t => Math.Max(0, t.TotalBytes));
        var done = active.Sum(t => Math.Clamp(t.BytesTransferred, 0, Math.Max(0, t.TotalBytes)));
        var percent = total > 0 ? Math.Clamp(done * 100.0 / total, 0, 100) : 0;

        if (active.Count == 1)
        {
            var transfer = active[0];
            TransferBarTitle.Text = Loc.T(transfer.Direction == TransferDirection.Outgoing
                ? "Отправка файлов"
                : "Получение файлов");
            TransferBarSubtitle.Text = waiting
                ? $"{Loc.T("Ожидание подтверждения")} · {transfer.PeerName}"
                : $"{transfer.PeerName} · {transfer.Files.Count} {UiText.Files(transfer.Files.Count)}";
        }
        else
        {
            TransferBarTitle.Text = Loc.T("Передача файлов");
            TransferBarSubtitle.Text = waiting
                ? $"{Loc.T("Ожидание подтверждения")} · {active.Count} {UiText.Devices(active.Count)}"
                : $"{Loc.T("Активные передачи")}: {active.Count}";
        }

        TransferBarPercent.Text = waiting ? "" : $"{Math.Floor(percent):0}%";
        var target = waiting ? 0 : percent;
        if (!_transferBarShown)
        {
            TransferBarProgress.BeginAnimation(RangeBase.ValueProperty, null);
            TransferBarProgress.Value = target;
            ShowTransferBar();
        }
        else
        {
            var current = TransferBarProgress.Value;
            TransferBarProgress.BeginAnimation(RangeBase.ValueProperty,
                new DoubleAnimation(current, target, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
        }
    }

    private void ShowTransferBar()
    {
        if (_transferBarShown)
        {
            return;
        }

        _transferBarShown = true;
        TransferBar.BeginAnimation(OpacityProperty, null);
        TransferBarTransform.BeginAnimation(TranslateTransform.YProperty, null);
        TransferBar.Visibility = Visibility.Visible;
        TransferBar.Opacity = 0;
        TransferBarTransform.Y = 34;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        TransferBar.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = ease
        });
        TransferBarTransform.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(34, 0, TimeSpan.FromMilliseconds(300)) { EasingFunction = ease });
    }

    private void HideTransferBar()
    {
        if (!_transferBarShown)
        {
            return;
        }

        _transferBarShown = false;
        var opacity = TransferBar.Opacity;
        var offset = TransferBarTransform.Y;
        TransferBar.BeginAnimation(OpacityProperty, null);
        TransferBarTransform.BeginAnimation(TranslateTransform.YProperty, null);
        TransferBar.Opacity = opacity;
        TransferBarTransform.Y = offset;
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var fade = new DoubleAnimation(opacity, 0, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = ease
        };
        fade.Completed += (_, _) =>
        {
            if (_transferBarShown)
            {
                return;
            }

            TransferBar.Visibility = Visibility.Collapsed;
            TransferBar.BeginAnimation(OpacityProperty, null);
            TransferBarTransform.BeginAnimation(TranslateTransform.YProperty, null);
            TransferBar.Opacity = 0;
            TransferBarTransform.Y = 36;
        };
        TransferBar.BeginAnimation(OpacityProperty, fade);
        TransferBarTransform.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(offset, 36, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
    }
}
