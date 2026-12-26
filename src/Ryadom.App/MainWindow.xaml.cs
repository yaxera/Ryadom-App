using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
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
    private readonly ObservableCollection<PeerVm> _peers = new();
    private readonly ObservableCollection<TransferVm> _transfers = new();
    private readonly ObservableCollection<StagedItemVm> _staged = new();
    private readonly Dictionary<string, TransferVm> _transferIndex = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<StagedGroup> _stagedGroups = new();
    private readonly Queue<OfferRequest> _offerQueue = new();
    private readonly HashSet<string> _soundedTransfers = new(StringComparer.OrdinalIgnoreCase);
    private bool _suppressSelectionEvents;
    private bool _isAdding;
    private bool _isClosing;
    private bool _offerDialogOpen;
    private string? _selectedPeerId;
    private CancellationTokenSource? _noticeCts;
    private HwndSource? _windowSource;
    private bool _allowRealClose;
    private bool _closePromptOpen;
    private bool _trayBalloonShown;
    private bool _autoApplyPending;

    public MainWindow(TransferCoordinator coordinator, UpdateManager updateManager, PhoneUploadServer? phoneServer = null)
    {
        _coordinator = coordinator;
        _updateManager = updateManager;
        _phoneServer = phoneServer;
        InitializeComponent();
        IsVisibleChanged += MainWindow_IsVisibleChanged;
        _soundService = new SoundService();

        StagedList.ItemsSource = _staged;
        RecipientsList.ItemsSource = _peers;
        TransfersList.ItemsSource = _transfers;

        _coordinator.PeersChanged += Coordinator_PeersChanged;
        _coordinator.TransfersChanged += Coordinator_TransfersChanged;
        _coordinator.OfferReceived += Coordinator_OfferReceived;
        _coordinator.ConfigChanged += Coordinator_ConfigChanged;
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
        ApplyPeers(_coordinator.GetPeers());
        UpdateTransfersChrome();
        RefreshUpdateUi();
        RefreshPhoneServerHeader();
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        RefreshConfigUi();
        ApplyPeers(_coordinator.GetPeers());
        UpdateStagingUi();
        UpdateTransfersChrome();
        RefreshUpdateUi();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_allowRealClose)
        {
            base.OnClosing(e);
            return;
        }

        // The close button asks what to do (unless the user chose to always minimize).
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

        // WindowChrome's borderless maximize otherwise uses the full monitor rectangle
        // and pushes the bottom of the window under the taskbar. Constrain it to the
        // monitor's work area, just like a normal Windows application.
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

    // ----- Config and peers ----------------------------------------------

    private void RefreshConfigUi()
    {
        MyDeviceName.Text = _coordinator.DisplayName;
        var localIp = _coordinator.LocalIpAddress;
        MyDeviceIpButton.Content = string.IsNullOrWhiteSpace(localIp) ? "нет сети" : localIp;
        MyDeviceIpButton.Visibility = Visibility.Visible;

        var folder = _coordinator.ReceiveFolder;
        ReceiveFolderName.Text = UiText.FolderName(folder);
        ReceiveFolderPath.Text = folder;
        ReceiveFolderPath.ToolTip = folder;
        ReceiveFolderName.ToolTip = folder;

        var trusted = _coordinator.GetTrustedDevices();
        if (trusted.Count == 0)
        {
            TrustedSummary.Text = "Пока никого";
            TrustedSummary.Foreground = (Brush)FindResource("MutedBrush");
        }
        else
        {
            var names = trusted.Select(t => t.Name).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
            TrustedSummary.Text = trusted.Count == 1
                ? $"{names[0]} — доверенный"
                : $"{names[0]} и ещё {trusted.Count - 1} — доверенные";
            TrustedSummary.Foreground = (Brush)FindResource("AccentBrush");
        }
    }

    private void ApplyPeers(IReadOnlyList<PeerInfo> peers)
    {
        _suppressSelectionEvents = true;
        try
        {
            var incoming = peers
                .Where(p => !string.Equals(p.Id, _coordinator.DeviceId, StringComparison.OrdinalIgnoreCase))
                .GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            for (var i = _peers.Count - 1; i >= 0; i--)
            {
                if (!incoming.ContainsKey(_peers[i].Id))
                {
                    if (string.Equals(_selectedPeerId, _peers[i].Id, StringComparison.OrdinalIgnoreCase))
                    {
                        _selectedPeerId = null;
                    }

                    _peers.RemoveAt(i);
                }
            }

            foreach (var peer in incoming.Values)
            {
                var vm = _peers.FirstOrDefault(p => string.Equals(p.Id, peer.Id, StringComparison.OrdinalIgnoreCase));
                if (vm is null)
                {
                    vm = new PeerVm(peer.Id);
                    _peers.Add(vm);
                }

                vm.Update(peer);
            }

            var desired = _peers
                .OrderByDescending(p => p.IsOnline)
                .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenByDescending(p => p.LastSeenUtc)
                .ToList();
            for (var target = 0; target < desired.Count; target++)
            {
                var current = _peers.IndexOf(desired[target]);
                if (current != target && current >= 0)
                {
                    _peers.Move(current, target);
                }
            }

            if (_selectedPeerId is null || _peers.All(p => !string.Equals(p.Id, _selectedPeerId, StringComparison.OrdinalIgnoreCase)))
            {
                var online = _peers.Where(p => p.IsOnline).ToList();
                _selectedPeerId = online.Count == 1 ? online[0].Id : null;
            }

            RecipientsList.SelectedItem = _selectedPeerId is null
                ? null
                : _peers.FirstOrDefault(p => string.Equals(p.Id, _selectedPeerId, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            _suppressSelectionEvents = false;
        }

        UpdatePeerChrome();
        UpdateSendFooter();
    }

    private void UpdatePeerChrome()
    {
        var onlineCount = _peers.Count(p => p.IsOnline);
        OnlineCountText.Text = onlineCount == 0 ? "в сети никого" : $"в сети: {onlineCount}";
        NoPeersState.Visibility = _peers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RecipientsList.Visibility = _peers.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RecipientsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionEvents)
        {
            return;
        }

        _selectedPeerId = (RecipientsList.SelectedItem as PeerVm)?.Id;
        UpdateSendFooter();
    }

    private void UpdateSendFooter()
    {
        var selected = _selectedPeerId is null
            ? null
            : _peers.FirstOrDefault(p => string.Equals(p.Id, _selectedPeerId, StringComparison.OrdinalIgnoreCase));
        var online = selected?.IsOnline == true;

        if (selected is null)
        {
            SendTargetName.Text = _peers.Any(p => p.IsOnline) ? "Выберите компьютер" : "Нет компьютеров в сети";
            SendTargetName.Foreground = (Brush)FindResource("MutedBrush");
            SendTargetEyebrow.Text = "Получатель";
            SendTargetIconBack.Background = (Brush)FindResource("QuietSurfaceBrush");
            SendTargetIcon.Foreground = (Brush)FindResource("SubtleBrush");
            SendTargetIcon.Text = "\uE7F8";
        }
        else
        {
            SendTargetName.Text = selected.Name;
            SendTargetName.Foreground = online
                ? (Brush)FindResource("InkBrush")
                : (Brush)FindResource("SubtleBrush");
            SendTargetEyebrow.Text = online ? "Получатель · в сети" : "Получатель · не в сети";
            SendTargetIconBack.Background = online
                ? (Brush)FindResource("AccentSoftBrush")
                : (Brush)FindResource("QuietSurfaceBrush");
            SendTargetIcon.Foreground = online
                ? (Brush)FindResource("AccentBrush")
                : (Brush)FindResource("SubtleBrush");
            SendTargetIcon.Text = selected.IconGlyph;
        }

        var sourceCount = _stagedGroups.Sum(g => g.Files.Count);
        SendButton.IsEnabled = selected is not null && online && sourceCount > 0 && sourceCount <= MaxFilesPerTransfer && !_isAdding;
        SendButton.Content = _isAdding ? "Подготовка…" : "Отправить";
        ScheduleAutomaticUpdateIfPossible();
    }

    private void RefreshPeers_Click(object sender, RoutedEventArgs e)
    {
        _coordinator.AnnounceNow();
        ShowNotice("Ищем компьютеры в локальной сети…", NoticeKind.Info, 2.5);
    }

    // ----- Staging files --------------------------------------------------

    private async void PickFilesButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выберите файлы для отправки",
            Multiselect = true,
            CheckFileExists = true,
            Filter = "Все файлы|*.*"
        };

        if (dialog.ShowDialog(this) == true)
        {
            await AddPathsAsync(dialog.FileNames);
        }
    }

    private async void PickFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Выберите папку для отправки",
            Multiselect = false
        };

        if (dialog.ShowDialog(this) == true)
        {
            await AddPathsAsync(new[] { dialog.FolderName });
        }
    }

    private async Task AddPathsAsync(IEnumerable<string> paths)
    {
        if (_isAdding)
        {
            ShowNotice("Файлы ещё добавляются — подождите секунду.", NoticeKind.Info, 3);
            return;
        }

        var candidates = new List<string>();
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            string fullPath;
            try
            {
                fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
            }
            catch
            {
                continue;
            }

            if (_stagedGroups.Any(g => string.Equals(
                    Path.TrimEndingDirectorySeparator(g.RootPath),
                    fullPath,
                    StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (!candidates.Any(c => string.Equals(c, fullPath, StringComparison.OrdinalIgnoreCase)))
            {
                candidates.Add(fullPath);
            }
        }

        if (candidates.Count == 0)
        {
            return;
        }

        _isAdding = true;
        Mouse.OverrideCursor = Cursors.Wait;
        UpdateSendFooter();
        try
        {
            var result = await Task.Run(() => Stager.StagePaths(candidates));
            var added = 0;
            foreach (var group in result.Groups)
            {
                if (_stagedGroups.Any(g => string.Equals(
                        Path.TrimEndingDirectorySeparator(g.RootPath),
                        Path.TrimEndingDirectorySeparator(group.RootPath),
                        StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                _stagedGroups.Add(group);
                _staged.Add(new StagedItemVm(group));
                added++;
            }

            var totalFiles = _stagedGroups.Sum(g => g.Files.Count);
            if (totalFiles > MaxFilesPerTransfer)
            {
                ShowNotice("Выбрано больше 20 000 файлов. Для одной передачи это слишком много — уберите лишние папки.", NoticeKind.Warning, 9);
            }
            else if (result.Warnings.Count > 0)
            {
                ShowNotice(string.Join(" ", result.Warnings.Take(2)), NoticeKind.Warning, 8);
            }
            else if (added == 0)
            {
                ShowNotice("Эти файлы уже добавлены к отправке.", NoticeKind.Info, 4);
            }
        }
        catch (Exception ex)
        {
            ShowNotice("Не удалось подготовить файлы: " + ex.Message, NoticeKind.Error, 8);
        }
        finally
        {
            _isAdding = false;
            Mouse.OverrideCursor = null;
            UpdateStagingUi();
        }
    }

    private void UpdateStagingUi()
    {
        var totalFiles = _stagedGroups.Sum(g => g.Files.Count);
        var totalBytes = _stagedGroups.Sum(g => g.TotalSize);
        var hasFiles = _staged.Count > 0;
        EmptyState.Visibility = hasFiles ? Visibility.Collapsed : Visibility.Visible;
        StagedState.Visibility = hasFiles ? Visibility.Visible : Visibility.Collapsed;
        StagedCountBadge.Text = totalFiles.ToString();
        StagedTotalText.Text = hasFiles
            ? $"{totalFiles} {UiText.Files(totalFiles)} · {UiText.FormatSize(totalBytes)}"
            : "";
        UpdateSendFooter();
    }

    private void RemoveStaged_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: StagedItemVm item })
        {
            _stagedGroups.Remove(item.Group);
            _staged.Remove(item);
            UpdateStagingUi();
        }
    }

    private void ClearStaged_Click(object sender, RoutedEventArgs e)
    {
        _stagedGroups.Clear();
        _staged.Clear();
        UpdateStagingUi();
    }

    private void DropZone_PreviewDragEnter(object sender, DragEventArgs e)
    {
        var hasFiles = e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = hasFiles ? DragDropEffects.Copy : DragDropEffects.None;
        SetDropHighlight(hasFiles);
        e.Handled = true;
    }

    private void DropZone_PreviewDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void DropZone_PreviewDragLeave(object sender, DragEventArgs e)
    {
        SetDropHighlight(false);
    }

    private async void DropZone_PreviewDrop(object sender, DragEventArgs e)
    {
        SetDropHighlight(false);
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
        {
            e.Handled = true;
            await AddPathsAsync(paths);
        }
    }

    private void SetDropHighlight(bool active)
    {
        DropDash.Stroke = active
            ? (Brush)FindResource("AccentBrush")
            : (Brush)FindResource("LineStrongBrush");
        DropDash.StrokeThickness = active ? 2 : 1.5;
        DropBackdrop.Background = active
            ? (Brush)FindResource("AccentSoftBrush")
            : (Brush)FindResource("SurfaceBrush");
    }

    private void SendButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isAdding || _stagedGroups.Count == 0)
        {
            return;
        }

        var selected = _selectedPeerId is null
            ? null
            : _peers.FirstOrDefault(p => string.Equals(p.Id, _selectedPeerId, StringComparison.OrdinalIgnoreCase));
        if (selected is null || !selected.IsOnline)
        {
            ShowNotice("Этот компьютер сейчас не в сети. Дождитесь его появления или выберите другой.", NoticeKind.Warning, 6);
            UpdateSendFooter();
            return;
        }

        var sources = _stagedGroups.SelectMany(g => g.Files).ToList();
        if (sources.Count > MaxFilesPerTransfer)
        {
            ShowNotice("Для одной передачи выбрано больше 20 000 файлов. Уберите лишние папки.", NoticeKind.Warning, 7);
            return;
        }

        try
        {
            _coordinator.BeginSend(selected.Id, sources);
            _stagedGroups.Clear();
            _staged.Clear();
            UpdateStagingUi();
        }
        catch (Exception ex)
        {
            ShowNotice(ex.Message, NoticeKind.Error, 8);
        }
    }

    // ----- Transfers ------------------------------------------------------

    private void ApplyTransfer(TransferSnapshot snapshot)
    {
        if (_transferIndex.TryGetValue(snapshot.Id, out var vm))
        {
            if (snapshot.UpdatedAtUtc < vm.UpdatedAtUtc)
            {
                return;
            }

            vm.Update(snapshot);
        }
        else
        {
            vm = new TransferVm(snapshot);
            _transferIndex[snapshot.Id] = vm;
            var index = 0;
            while (index < _transfers.Count && _transfers[index].StartedAtUtc >= snapshot.StartedAtUtc)
            {
                index++;
            }

            _transfers.Insert(index, vm);
            while (_transfers.Count > 60)
            {
                var last = _transfers[^1];
                _transfers.RemoveAt(_transfers.Count - 1);
                _transferIndex.Remove(last.Id);
            }

            if (index == 0)
            {
                TransfersScroll.ScrollToTop();
            }
        }

        if (snapshot.Status == TransferStatus.Completed &&
            _soundedTransfers.Add(snapshot.Id) &&
            _coordinator.PlayNotificationSounds)
        {
            _soundService.Play(snapshot.Direction == TransferDirection.Outgoing
                ? SoundCue.Sent
                : SoundCue.Received);
        }

        UpdateTransfersChrome();
    }

    private void UpdateTransfersChrome()
    {
        var activeCount = _transfers.Count(t => t.IsActive);
        ActiveTransferCount.Text = activeCount.ToString();
        ActiveTransferBadge.Visibility = activeCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        NoTransfersState.Visibility = _transfers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TransfersScroll.Visibility = _transfers.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ScheduleAutomaticUpdateIfPossible();
    }

    private void CancelTransfer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TransferVm vm })
        {
            _coordinator.CancelTransfer(vm.Id);
        }
    }

    private void OpenTransferFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TransferFileLinkVm link })
        {
            OpenLocalFile(link.FullPath);
        }
    }

    private void OpenTransferFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: TransferVm vm } || string.IsNullOrWhiteSpace(vm.OpenFolderPath))
        {
            return;
        }

        var folder = vm.OpenFolderPath;
        try
        {
            if (!Directory.Exists(folder))
            {
                ShowNotice("Папка с файлами не найдена — возможно, её переместили или удалили.", NoticeKind.Warning, 6);
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{folder}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ShowNotice("Не удалось открыть папку: " + ex.Message, NoticeKind.Error, 7);
        }
    }

    private void OpenLocalFile(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                ShowNotice("Файл не найден — возможно, его переместили или удалили.", NoticeKind.Warning, 6);
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ShowNotice("Не удалось открыть файл: " + ex.Message, NoticeKind.Error, 7);
        }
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
        UpdateBarTitle.Text = $"Доступно обновление {release!.DisplayVersion}";
        UpdateBarProgress.Visibility = state == UpdateState.Downloading ? Visibility.Visible : Visibility.Collapsed;
        UpdateBarProgress.Value = _updateManager.ProgressPercent;
        UpdateGithubButton.Visibility = manual || automatic || state is UpdateState.Ready or UpdateState.Applying or UpdateState.DownloadFailed
            ? Visibility.Visible
            : Visibility.Collapsed;

        switch (state)
        {
            case UpdateState.Available:
                UpdateBarSubtitle.Text = manual
                    ? "Нажмите «Обновить», чтобы открыть релиз на GitHub."
                    : "Начинаем загрузку обновления…";
                UpdateActionButton.Content = "Обновить";
                UpdateActionButton.IsEnabled = manual;
                break;
            case UpdateState.Downloading:
                var total = _updateManager.BytesTotal ?? 0;
                var progress = _updateManager.ProgressPercent;
                UpdateBarSubtitle.Text = total > 0
                    ? $"Загружаем обновление… {progress:0}%"
                    : $"Загружаем обновление… {UiText.FormatSize(_updateManager.BytesReceived)}";
                UpdateActionButton.Content = total > 0 ? $"Загрузка… {progress:0}%" : "Загрузка…";
                UpdateActionButton.IsEnabled = false;
                break;
            case UpdateState.Ready:
                UpdateBarSubtitle.Text = automatic
                    ? "Обновление загружено и проверено. Приложение перезапустится автоматически, когда не будет активных передач."
                    : prompt
                        ? "Обновление загружено и проверено. Нажмите «Обновиться», чтобы установить его."
                        : "Обновление загружено и проверено. Установите его вручную с GitHub.";
                UpdateActionButton.Content = prompt ? "Обновиться" : automatic ? "Перезапустить" : "Обновить";
                UpdateActionButton.IsEnabled = true;
                break;
            case UpdateState.DownloadFailed:
                UpdateBarSubtitle.Text = _updateManager.ErrorMessage ??
                                         "Не удалось загрузить обновление. Попробуйте ещё раз.";
                UpdateActionButton.Content = manual ? "Обновить" : "Повторить";
                UpdateActionButton.IsEnabled = true;
                break;
            case UpdateState.Applying:
                UpdateBarSubtitle.Text = "Перезапускаем приложение…";
                UpdateActionButton.Content = "Перезапуск…";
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

        if (_staged.Count > 0 || _isAdding || _transfers.Any(t => t.IsActive))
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
            // Give the user a moment to see that the update is being installed.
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

        if (_transfers.Any(t => t.IsActive))
        {
            ShowNotice("Дождитесь завершения активных передач или отмените их — затем обновление установится.",
                NoticeKind.Info, 6);
            return;
        }

        if (_staged.Count > 0 || _isAdding)
        {
            ShowNotice("Сначала отправьте или очистите выбранные файлы, чтобы не потерять их при обновлении.",
                NoticeKind.Warning, 7);
            return;
        }

        var downloaded = _updateManager.DownloadedExePath;
        if (string.IsNullOrWhiteSpace(downloaded) || !File.Exists(downloaded))
        {
            ShowNotice("Файл обновления не найден. Нажмите «Повторить» или скачайте релиз с GitHub.",
                NoticeKind.Error, 7);
            return;
        }

        var currentExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentExe) || !File.Exists(currentExe))
        {
            ShowNotice("Не удалось определить путь к запущенному приложению. Скачайте обновление вручную.",
                NoticeKind.Error, 7);
            return;
        }

        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "Ryadom.dll")))
        {
            ShowNotice("Автоматическая установка работает только в опубликованной сборке Ryadom.exe. Открываю релиз на GitHub.",
                NoticeKind.Info, 7);
            OpenLatestRelease();
            return;
        }

        var targetDirectory = Path.GetDirectoryName(currentExe)!;
        if (!UpdateInstaller.CanWriteToDirectory(targetDirectory))
        {
            ShowNotice("Нет прав на запись в папку с приложением. Скачайте обновление вручную по кнопке «На GitHub».",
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

    // ----- Settings and folders ------------------------------------------

    private void PhoneServer_StateChanged() => Dispatch(RefreshPhoneServerHeader);

    private void RefreshPhoneServerHeader()
    {
        if (PhoneServerButton is null)
        {
            return;
        }

        var running = _phoneServer?.IsRunning == true;
        PhoneServerButton.Content = Loc.T(running ? "Сервер вкл" : "Сервер выкл");
        PhoneServerButton.Foreground = (Brush)FindResource(running ? "SuccessBrush" : "MutedBrush");
        PhoneServerDot.Fill = (Brush)FindResource(running ? "SuccessBrush" : "SubtleBrush");
        PhoneServerButton.ToolTip = running
            ? BuildPhoneServerToolTip()
            : Loc.T("Локальный сервер остановлен. Нажмите, чтобы запустить.");
        ToolTipService.SetShowDuration(PhoneServerButton, running ? 600000 : 15000);
        MyDeviceIpButton.Foreground = (Brush)FindResource(running ? "AccentBrush" : "MutedBrush");
        MyDeviceIpButton.Cursor = running ? Cursors.Hand : Cursors.Arrow;
        MyDeviceIpButton.ToolTip = Loc.T(running
            ? "Открыть QR-код и ссылку для телефона."
            : "Запустите локальный сервер, чтобы открыть ссылку для телефона.");
    }

    private ToolTip BuildPhoneServerToolTip()
    {
        var panel = new StackPanel { Margin = new Thickness(10, 8, 10, 10), MaxWidth = 360 };
        panel.Children.Add(new TextBlock
        {
            Text = Loc.T("Локальный сервер запущен"),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold
        });
        panel.Children.Add(new TextBlock
        {
            Text = Loc.T("Нажмите кнопку, чтобы остановить сервер."),
            FontSize = 11.5,
            Foreground = (Brush)FindResource("MutedBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 3, 0, 0)
        });
        panel.Children.Add(new Border
        {
            Background = (Brush)FindResource("QuietSurfaceBrush"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 5, 8, 5),
            Margin = new Thickness(0, 7, 0, 0),
            Child = new TextBlock
            {
                Text = _phoneServer?.Url ?? "",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12
            }
        });
        var copyButton = new Button
        {
            Content = Loc.T("Копировать ссылку"),
            Style = (Style)FindResource("GhostButton"),
            Padding = new Thickness(10, 5, 10, 5),
            FontSize = 12,
            Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        copyButton.Click += (_, _) => CopyPhoneServerUrl();
        panel.Children.Add(copyButton);
        return new ToolTip
        {
            Content = panel,
            Placement = PlacementMode.Bottom,
            PlacementTarget = PhoneServerButton,
            StaysOpen = true
        };
    }

    private void CopyPhoneServerUrl()
    {
        var url = _phoneServer?.Url;
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        try
        {
            Clipboard.SetText(url);
            ShowNotice("Ссылка скопирована.", NoticeKind.Success, 3);
        }
        catch (Exception ex)
        {
            ShowNotice(Loc.T("Не удалось скопировать ссылку: ") + Loc.T(ex.Message), NoticeKind.Error, 6);
        }
    }

    private void MyDeviceIpButton_Click(object sender, RoutedEventArgs e)
    {
        if (_phoneServer?.IsRunning != true)
        {
            ShowNotice("Сначала запустите локальный сервер.", NoticeKind.Info, 3);
            return;
        }

        ShowPhoneQrWindow();
    }

    private void ShowPhoneQrWindow()
    {
        var url = _phoneServer?.Url;
        if (_phoneServer?.IsRunning != true || string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        var window = new PhoneQrWindow(url) { Owner = this };
        window.ShowDialog();
    }

    private void PhoneServerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_phoneServer is null)
        {
            return;
        }

        var wasRunning = _phoneServer.IsRunning;
        var started = false;
        try
        {
            if (wasRunning)
            {
                _phoneServer.Stop();
            }
            else
            {
                _phoneServer.Start();
                started = _phoneServer.IsRunning;
            }
        }
        catch (Exception ex)
        {
            var prefix = Loc.T(wasRunning ? "Не удалось остановить сервер: " : "Не удалось запустить сервер: ");
            ShowNotice(prefix + Loc.T(ex.Message), NoticeKind.Error, 7);
        }

        RefreshPhoneServerHeader();
        if (started)
        {
            ShowPhoneQrWindow();
        }
    }

    private void WhatsNewButton_Click(object sender, RoutedEventArgs e)
    {
        var window = new WhatsNewWindow(_updateManager.CurrentVersionText) { Owner = this };
        window.ShowDialog();
    }

    private void PhoneServer_UploadCompleted(string savedFileName)
    {
        Dispatcher.BeginInvoke(new Action(() =>
            ShowNotice($"Файл с телефона сохранён: {savedFileName}", NoticeKind.Success, 6)));
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var window = new SettingsWindow(_coordinator, _updateManager, _phoneServer) { Owner = this };
        window.ShowDialog();
        RefreshConfigUi();
        RefreshUpdateUi();
        ScheduleAutomaticUpdateIfPossible();
    }

    private void ChangeFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Куда сохранять входящие файлы",
            Multiselect = false,
            InitialDirectory = _coordinator.ReceiveFolder
        };

        if (dialog.ShowDialog(this) == true)
        {
            try
            {
                _coordinator.SetReceiveFolder(dialog.FolderName);
                ShowNotice("Папка приёма изменена.", NoticeKind.Success, 4);
            }
            catch (Exception ex)
            {
                ShowNotice(ex.Message, NoticeKind.Error, 7);
            }
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = _coordinator.ReceiveFolder;
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{folder}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ShowNotice("Не удалось открыть папку: " + ex.Message, NoticeKind.Error, 6);
        }
    }

    // ----- Notices --------------------------------------------------------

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
        NoticeBar.Visibility = Visibility.Visible;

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
                NoticeBar.Visibility = Visibility.Collapsed;
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void NoticeClose_Click(object sender, RoutedEventArgs e)
    {
        _noticeCts?.Cancel();
        NoticeBar.Visibility = Visibility.Collapsed;
    }
}
