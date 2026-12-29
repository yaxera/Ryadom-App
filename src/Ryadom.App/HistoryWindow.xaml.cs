using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Ryadom.Core;

namespace Ryadom.App;

public partial class HistoryWindow : Window
{
    private readonly TransferCoordinator _coordinator;
    private readonly Action? _openSettings;
    private bool _closed;

    public HistoryWindow(TransferCoordinator coordinator, Action? openSettings = null)
    {
        _coordinator = coordinator;
        _openSettings = openSettings;
        InitializeComponent();
        _coordinator.TransfersChanged += Coordinator_TransfersChanged;
        _coordinator.ConfigChanged += Coordinator_ConfigChanged;
        _coordinator.HistoryChanged += Coordinator_HistoryChanged;
        RefreshHistory();
    }

    public void RefreshHistory() => Dispatch(RefreshHistoryCore);

    private void Dispatch(Action action)
    {
        if (_closed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(action);
            return;
        }

        action();
    }

    private void Coordinator_TransfersChanged(TransferSnapshot snapshot) => RefreshHistory();

    private void Coordinator_ConfigChanged() => RefreshHistory();

    private void Coordinator_HistoryChanged() => RefreshHistory();

    private void RefreshHistoryCore()
    {
        if (_closed)
        {
            return;
        }

        var snapshots = _coordinator.GetTransferSnapshots()
            .Where(s => s.Status is TransferStatus.Waiting or TransferStatus.Active)
            .ToList();
        var activeIds = snapshots.Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rows = new List<HistoryRowVm>();
        rows.AddRange(snapshots.OrderByDescending(s => s.UpdatedAtUtc).Select(FromSnapshot));
        rows.AddRange(_coordinator.TransferHistory
            .Where(e => !activeIds.Contains(e.Id))
            .OrderByDescending(e => e.UpdatedAtUtc)
            .Select(FromEntry));
        rows = rows.OrderByDescending(r => r.SortUtc).ToList();

        HistoryList.ItemsSource = rows;
        HistoryScroll.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyHistory.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static HistoryRowVm FromSnapshot(TransferSnapshot snapshot)
    {
        var canCancel = snapshot.Status == TransferStatus.Active ||
                        (snapshot.Status == TransferStatus.Waiting && snapshot.Direction == TransferDirection.Outgoing);
        return BuildRow(
            snapshot.Id,
            snapshot.Direction,
            snapshot.PeerName,
            snapshot.Files,
            snapshot.TotalBytes,
            snapshot.BytesTransferred,
            snapshot.Status,
            snapshot.Message,
            snapshot.SavedFolder,
            snapshot.UpdatedAtUtc,
            isActive: true,
            canCancel ? "cancel" : "",
            canCancel ? Loc.T("Отменить") : "");
    }

    private static HistoryRowVm FromEntry(TransferHistoryEntry entry)
    {
        string actionKind = "";
        string actionText = "";
        if (entry.Direction == TransferDirection.Outgoing)
        {
            actionKind = "repeat";
            actionText = Loc.T("Повторить");
        }
        else if (entry.Status == TransferStatus.Completed && !string.IsNullOrWhiteSpace(entry.SavedFolder))
        {
            actionKind = "openfolder";
            actionText = Loc.T("Открыть папку");
        }

        return BuildRow(
            entry.Id,
            entry.Direction,
            entry.PeerName,
            entry.Files,
            entry.TotalBytes,
            entry.BytesTransferred,
            entry.Status,
            entry.Message,
            entry.SavedFolder,
            entry.UpdatedAtUtc,
            isActive: false,
            actionKind,
            actionText);
    }

    private static HistoryRowVm BuildRow(
        string id,
        TransferDirection direction,
        string peerName,
        IReadOnlyList<TransferFile> files,
        long totalBytes,
        long bytesTransferred,
        TransferStatus status,
        string? message,
        string? savedFolder,
        DateTimeOffset updatedAtUtc,
        bool isActive,
        string actionKind,
        string actionText)
    {
        var outgoing = direction == TransferDirection.Outgoing;
        var title = files.Count == 1
            ? FileName(files[0].RelativePath)
            : $"{files.Count} {UiText.Files(files.Count)}";
        var moreSuffix = files.Count > 2
            ? Loc.IsEnglish ? $" and {files.Count - 2} more" : $" и ещё {files.Count - 2}"
            : "";
        var filesSummary = files.Count <= 1
            ? (message ?? "")
            : string.Join(", ", files.Take(2).Select(f => FileName(f.RelativePath))) + moreSuffix;

        var statusText = status switch
        {
            TransferStatus.Completed => Loc.T(outgoing ? "Доставлено" : "Принято"),
            TransferStatus.Failed => Loc.T("Ошибка"),
            TransferStatus.Declined => Loc.T("Отклонено"),
            TransferStatus.Canceled => Loc.T("Отменено"),
            TransferStatus.Waiting => Loc.T("Ожидание"),
            TransferStatus.Active => Loc.T(outgoing ? "Отправка" : "Приём"),
            _ => ""
        };
        var (statusBg, statusFg) = status switch
        {
            TransferStatus.Completed => (UiPalette.AccentSoft, UiPalette.Accent),
            TransferStatus.Failed => (UiPalette.DangerSoft, UiPalette.Danger),
            TransferStatus.Waiting => (UiPalette.WarmSoft, UiPalette.Warm),
            TransferStatus.Active => (UiPalette.AccentSoft, UiPalette.Accent),
            _ => (UiPalette.NeutralSoft, UiPalette.Muted)
        };
        var (iconBg, iconFg) = status switch
        {
            TransferStatus.Failed => (UiPalette.DangerSoft, UiPalette.Danger),
            TransferStatus.Completed when outgoing => (UiPalette.AccentSoft, UiPalette.Accent),
            TransferStatus.Completed => (UiPalette.NeutralSoft, UiPalette.Muted),
            TransferStatus.Active or TransferStatus.Waiting => (UiPalette.AccentSoft, UiPalette.Accent),
            _ => (UiPalette.NeutralSoft, UiPalette.Muted)
        };
        var glyph = status == TransferStatus.Failed
            ? "\uE7BA"
            : outgoing ? "\uE898" : "\uE896";
        var progress = totalBytes > 0
            ? Math.Round(Math.Clamp((double)bytesTransferred / totalBytes * 100, 0, 100), 1)
            : 0;

        return new HistoryRowVm
        {
            Id = id,
            PeerId = "",
            PeerName = peerName,
            Direction = direction,
            IsActive = isActive,
            IsFailed = status == TransferStatus.Failed,
            Title = title,
            Subtitle = $"{peerName} · {UiText.LastContact(updatedAtUtc)}",
            FilesSummary = filesSummary,
            StatusText = statusText,
            StatusBackground = statusBg,
            StatusForeground = statusFg,
            IconBackground = iconBg,
            IconForeground = iconFg,
            IconGlyph = glyph,
            ActionKind = actionKind,
            ActionText = actionText,
            ActionGlyph = actionKind == "cancel" ? "\uE711" : actionKind == "repeat" ? "\uE72C" : "\uE8B7",
            OpenFolderPath = savedFolder,
            ProgressPercent = progress,
            SortUtc = updatedAtUtc
        };
    }

    private static string FileName(string relativePath) =>
        Path.GetFileName(relativePath.Replace('/', Path.DirectorySeparatorChar));

    private void HistoryAction_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not HistoryRowVm row)
        {
            return;
        }

        switch (row.ActionKind)
        {
            case "cancel":
                _coordinator.CancelTransfer(row.Id);
                ShowMessage(Loc.T("Передача отменена."), false);
                break;
            case "repeat":
                try
                {
                    _coordinator.RepeatHistoryEntry(row.Id);
                    ShowMessage(Loc.T("Передача повторяется."), false);
                }
                catch (Exception ex)
                {
                    ShowMessage(ex.Message, true);
                }

                break;
            case "openfolder":
                OpenFolder(row.OpenFolderPath);
                break;
        }
    }

    private void OpenFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            ShowMessage(Loc.T("Папка с файлами не найдена — возможно, её переместили или удалили."), true);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{folder}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ShowMessage(Loc.T("Не удалось открыть папку: ") + ex.Message, true);
        }
    }

    private void ShowMessage(string message, bool error)
    {
        HistoryMessage.Text = message;
        HistoryMessage.Foreground = (Brush)FindResource(error ? "DangerBrush" : "MutedBrush");
        HistoryMessage.Visibility = Visibility.Visible;
    }

    private void OpenSettingsButton_Click(object sender, RoutedEventArgs e) => _openSettings?.Invoke();

    private void BackButton_Click(object sender, RoutedEventArgs e) => Close();

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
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

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closed(object? sender, EventArgs e)
    {
        _closed = true;
        _coordinator.TransfersChanged -= Coordinator_TransfersChanged;
        _coordinator.ConfigChanged -= Coordinator_ConfigChanged;
        _coordinator.HistoryChanged -= Coordinator_HistoryChanged;
    }
}
