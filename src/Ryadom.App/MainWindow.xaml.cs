using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Ryadom.Core;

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
    private readonly ObservableCollection<PeerVm> _peers = new();
    private readonly ObservableCollection<TransferVm> _transfers = new();
    private readonly ObservableCollection<StagedItemVm> _staged = new();
    private readonly Dictionary<string, TransferVm> _transferIndex = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<StagedGroup> _stagedGroups = new();
    private readonly Queue<OfferRequest> _offerQueue = new();
    private bool _suppressSelectionEvents;
    private bool _isAdding;
    private bool _isClosing;
    private bool _offerDialogOpen;
    private string? _selectedPeerId;
    private CancellationTokenSource? _noticeCts;
    private HwndSource? _windowSource;

    public MainWindow(TransferCoordinator coordinator)
    {
        _coordinator = coordinator;
        InitializeComponent();

        StagedList.ItemsSource = _staged;
        RecipientsList.ItemsSource = _peers;
        TransfersList.ItemsSource = _transfers;

        _coordinator.PeersChanged += Coordinator_PeersChanged;
        _coordinator.TransfersChanged += Coordinator_TransfersChanged;
        _coordinator.OfferReceived += Coordinator_OfferReceived;
        _coordinator.ConfigChanged += Coordinator_ConfigChanged;

        RefreshConfigUi();
        ApplyPeers(_coordinator.GetPeers());
        UpdateTransfersChrome();
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        RefreshConfigUi();
        ApplyPeers(_coordinator.GetPeers());
        UpdateStagingUi();
        UpdateTransfersChrome();
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _isClosing = true;
        _noticeCts?.Cancel();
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
        MyDeviceIp.Text = string.IsNullOrWhiteSpace(localIp) ? "нет сети" : localIp;
        MyDeviceIp.Visibility = Visibility.Visible;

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
        }

        var sourceCount = _stagedGroups.Sum(g => g.Files.Count);
        SendButton.IsEnabled = selected is not null && online && sourceCount > 0 && sourceCount <= MaxFilesPerTransfer && !_isAdding;
        SendButton.Content = _isAdding ? "Подготовка…" : "Отправить";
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

        UpdateTransfersChrome();
    }

    private void UpdateTransfersChrome()
    {
        var activeCount = _transfers.Count(t => t.IsActive);
        ActiveTransferCount.Text = activeCount.ToString();
        ActiveTransferBadge.Visibility = activeCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        NoTransfersState.Visibility = _transfers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TransfersScroll.Visibility = _transfers.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void CancelTransfer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TransferVm vm })
        {
            _coordinator.CancelTransfer(vm.Id);
        }
    }

    // ----- Incoming offers ------------------------------------------------

    private void EnqueueOffer(OfferRequest request)
    {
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
        }
    }

    // ----- Settings and folders ------------------------------------------

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var window = new SettingsWindow(_coordinator) { Owner = this };
        window.ShowDialog();
        RefreshConfigUi();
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
