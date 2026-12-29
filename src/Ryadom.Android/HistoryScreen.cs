using Android.App;
using Android.Content.Res;
using Android.Views;
using Android.Widget;
using Ryadom.Core;

namespace Ryadom.Android;

internal sealed class HistoryScreen
{
    private readonly Activity _activity;
    private readonly RyadomSession _session;
    private readonly Action<string> _openFile;
    private readonly LinearLayout _list;
    private readonly LinearLayout _empty;
    private readonly TextView _message;

    public View Root { get; }

    public HistoryScreen(Activity activity, RyadomSession session, Action onBack, Action<string> openFile)
    {
        _activity = activity;
        _session = session;
        _openFile = openFile;

        var root = Ui.Column(activity);
        root.SetBackgroundColor(Ui.Background);

        var topBar = Ui.Row(activity);
        topBar.SetGravity(GravityFlags.CenterVertical);
        topBar.SetPadding(Ui.Dp(activity, 8), Ui.Dp(activity, 10), Ui.Dp(activity, 16), Ui.Dp(activity, 10));
        var back = Ui.Button(activity, "‹", global::Android.Graphics.Color.Transparent, Ui.Ink, 24f, 10, 4);
        back.ContentDescription = "Назад";
        back.Click += (_, _) => onBack();
        topBar.AddView(back, new LinearLayout.LayoutParams(Ui.Dp(activity, 42), Ui.Dp(activity, 42)));
        var title = Ui.Text(activity, "История передач", 19f, Ui.Ink, bold: true);
        var titleParams = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            LeftMargin = Ui.Dp(activity, 6)
        };
        topBar.AddView(title, titleParams);
        root.AddView(topBar, Ui.MatchWrap());

        var scroll = new ScrollView(activity)
        {
            VerticalScrollBarEnabled = false,
            FillViewport = true
        };
        root.AddView(scroll, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, 0, 1f));
        var content = Ui.Column(activity);
        content.SetPadding(Ui.Dp(activity, 16), 0, Ui.Dp(activity, 16), Ui.Dp(activity, 16));
        scroll.AddView(content, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));

        _list = Ui.Column(activity);
        content.AddView(_list, Ui.MatchWrap());

        _empty = Ui.Column(activity);
        _empty.SetGravity(GravityFlags.CenterHorizontal);
        var emptyIcon = Ui.Text(activity, "🕘", 24f, Ui.Accent);
        emptyIcon.Gravity = GravityFlags.Center;
        emptyIcon.Background = Ui.Round(activity, Ui.AccentSoft, 19);
        _empty.AddView(emptyIcon, new LinearLayout.LayoutParams(Ui.Dp(activity, 58), Ui.Dp(activity, 58))
        {
            Gravity = GravityFlags.CenterHorizontal
        });
        var emptyTitle = Ui.Text(activity, "История пока пуста", 18f, Ui.Ink, bold: true);
        emptyTitle.Gravity = GravityFlags.CenterHorizontal;
        var titleParams2 = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(activity, 12)
        };
        _empty.AddView(emptyTitle, titleParams2);
        var emptyHint = Ui.Text(activity, "Отправленные и принятые файлы появятся здесь.", 12.5f, Ui.Muted);
        emptyHint.Gravity = GravityFlags.CenterHorizontal;
        var hintParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(activity, 5)
        };
        _empty.AddView(emptyHint, hintParams);
        content.AddView(_empty, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(activity, 120)
        });

        _message = Ui.Text(activity, "", 12f, Ui.Muted);
        var messageParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(activity, 8)
        };
        content.AddView(_message, messageParams);

        Root = root;
        Refresh();
    }

    public void Refresh()
    {
        _list.RemoveAllViews();
        _message.Visibility = ViewStates.Gone;
        var active = _session.Coordinator.GetTransferSnapshots()
            .Where(t => t.Status is TransferStatus.Waiting or TransferStatus.Active)
            .ToList();
        var activeIds = active.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rows = new List<HistoryData>();
        rows.AddRange(active.Select(HistoryData.FromSnapshot));
        rows.AddRange(_session.Coordinator.TransferHistory
            .Where(h => !activeIds.Contains(h.Id))
            .Select(HistoryData.FromEntry));
        rows = rows.OrderByDescending(r => r.SortUtc).ToList();
        _empty.Visibility = rows.Count == 0 ? ViewStates.Visible : ViewStates.Gone;

        foreach (var row in rows)
        {
            _list.AddView(BuildRow(row));
        }
    }

    private View BuildRow(HistoryData data)
    {
        var card = Ui.Card(_activity, Ui.Surface, 16, 14, Ui.Line);
        var cardParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = Ui.Dp(_activity, 9)
        };
        card.LayoutParameters = cardParams;

        var top = Ui.Row(_activity);
        top.SetGravity(GravityFlags.CenterVertical);
        card.AddView(top);

        var icon = Ui.Text(_activity, data.Glyph, 17f, data.IconForeground);
        icon.Gravity = GravityFlags.Center;
        icon.Background = Ui.Round(_activity, data.IconBackground, 12);
        top.AddView(icon, new LinearLayout.LayoutParams(Ui.Dp(_activity, 40), Ui.Dp(_activity, 40))
        {
            RightMargin = Ui.Dp(_activity, 11)
        });

        var info = Ui.Column(_activity);
        top.AddView(info, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));

        var titleRow = Ui.Row(_activity);
        titleRow.SetGravity(GravityFlags.CenterVertical);
        var title = Ui.Text(_activity, data.Title, 14f, Ui.Ink, bold: true);
        title.SetSingleLine(true);
        title.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
        titleRow.AddView(title, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        var badge = Ui.Text(_activity, data.StatusText, 10.5f, data.StatusForeground, medium: true);
        badge.Background = Ui.Round(_activity, data.StatusBackground, 8);
        badge.SetPadding(Ui.Dp(_activity, 7), Ui.Dp(_activity, 2), Ui.Dp(_activity, 7), Ui.Dp(_activity, 2));
        var badgeParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            LeftMargin = Ui.Dp(_activity, 7)
        };
        titleRow.AddView(badge, badgeParams);
        info.AddView(titleRow, Ui.MatchWrap());

        var sub = Ui.Text(_activity, data.Subtitle, 11.5f, Ui.Muted);
        var subParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(_activity, 3)
        };
        info.AddView(sub, subParams);

        if (!string.IsNullOrWhiteSpace(data.FilesSummary))
        {
            var files = Ui.Text(_activity, data.FilesSummary, 11f, Ui.Subtle);
            files.SetSingleLine(true);
            files.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
            var filesParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Ui.Dp(_activity, 2)
            };
            info.AddView(files, filesParams);
        }

        if (data.IsActive)
        {
            var progress = new ProgressBar(_activity, null, global::Android.Resource.Attribute.ProgressBarStyleHorizontal)
            {
                Max = 1000,
                Progress = (int)Math.Round(data.Progress * 10)
            };
            progress.ProgressTintList = ColorStateList.ValueOf(Ui.Accent);
            progress.ProgressBackgroundTintList = ColorStateList.ValueOf(Ui.Line);
            var progressParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, Ui.Dp(_activity, 7))
            {
                TopMargin = Ui.Dp(_activity, 8)
            };
            info.AddView(progress, progressParams);
        }

        if (!string.IsNullOrWhiteSpace(data.ActionText))
        {
            var actions = Ui.Row(_activity);
            actions.SetGravity(GravityFlags.End);
            var action = Ui.SoftButton(_activity, data.ActionText);
            action.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 12f);
            var actionParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Ui.Dp(_activity, 10)
            };
            action.Click += (_, _) => HandleAction(data);
            actions.AddView(action);
            card.AddView(actions, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Ui.Dp(_activity, 2)
            });
        }

        return card;
    }

    private void HandleAction(HistoryData data)
    {
        switch (data.ActionKind)
        {
            case "cancel":
                _session.Coordinator.CancelTransfer(data.Id);
                MainActivity.Notify(_activity, "Передача отменена.");
                Refresh();
                break;
            case "repeat":
                try
                {
                    _session.Coordinator.RepeatHistoryEntry(data.Id);
                    MainActivity.Notify(_activity, "Передача повторяется.", NoticeTone.Info);
                    Refresh();
                }
                catch (Exception ex)
                {
                    MainActivity.Notify(_activity, ex.Message, NoticeTone.Error, true);
                }

                break;
            case "openfolder":
                ShowFiles(data);
                break;
        }
    }

    private void ShowFiles(HistoryData data)
    {
        var count = Math.Min(data.Files.Count, data.Paths.Count);
        if (count == 0)
        {
            MainActivity.Notify(_activity, "Файлы этой передачи больше недоступны.",
                NoticeTone.Warning, true);
            return;
        }

        var names = new string[count];
        for (var i = 0; i < count; i++)
        {
            names[i] = data.Files[i].RelativePath.Replace("/", " › ");
        }

        new AlertDialog.Builder(_activity)
            .SetTitle("Файлы передачи")
            .SetItems(names, (_, e) =>
            {
                if (e.Which >= 0 && e.Which < count)
                {
                    _openFile(data.Paths[e.Which]);
                }
            })
            .SetNegativeButton("Закрыть", (_, _) => { })
            .Show();
    }

    private sealed class HistoryData
    {
        public string Id { get; init; } = "";
        public TransferDirection Direction { get; init; }
        public string Title { get; init; } = "";
        public string Subtitle { get; init; } = "";
        public string FilesSummary { get; init; } = "";
        public string StatusText { get; init; } = "";
        public bool IsActive { get; init; }
        public double Progress { get; init; }
        public string ActionKind { get; init; } = "";
        public string ActionText { get; init; } = "";
        public string Glyph { get; init; } = "";
        public global::Android.Graphics.Color IconBackground { get; init; }
        public global::Android.Graphics.Color IconForeground { get; init; }
        public global::Android.Graphics.Color StatusBackground { get; init; }
        public global::Android.Graphics.Color StatusForeground { get; init; }
        public List<TransferFile> Files { get; init; } = new();
        public List<string> Paths { get; init; } = new();
        public DateTimeOffset SortUtc { get; init; }

        public static HistoryData FromSnapshot(TransferSnapshot snapshot)
        {
            var outgoing = snapshot.Direction == TransferDirection.Outgoing;
            var canCancel = snapshot.Status == TransferStatus.Active ||
                            (snapshot.Status == TransferStatus.Waiting && outgoing);
            return Build(
                snapshot.Id, snapshot.Direction, snapshot.PeerName, snapshot.Files,
                snapshot.LocalFilePaths?.ToList() ?? new List<string>(),
                snapshot.TotalBytes, snapshot.BytesTransferred, snapshot.Status, snapshot.Message,
                snapshot.UpdatedAtUtc, true, canCancel ? "cancel" : "", canCancel ? "Отменить" : "");
        }

        public static HistoryData FromEntry(TransferHistoryEntry entry)
        {
            var actionKind = "";
            var actionText = "";
            if (entry.Direction == TransferDirection.Outgoing)
            {
                actionKind = "repeat";
                actionText = "Повторить";
            }
            else if (entry.Status == TransferStatus.Completed &&
                     entry.LocalFilePaths.Count > 0)
            {
                actionKind = "openfolder";
                actionText = "Открыть папку";
            }

            return Build(
                entry.Id, entry.Direction, entry.PeerName, entry.Files, entry.LocalFilePaths,
                entry.TotalBytes, entry.BytesTransferred, entry.Status, entry.Message,
                entry.UpdatedAtUtc, false, actionKind, actionText);
        }

        private static HistoryData Build(
            string id,
            TransferDirection direction,
            string peerName,
            IReadOnlyList<TransferFile> files,
            List<string> paths,
            long totalBytes,
            long transferredBytes,
            TransferStatus status,
            string? message,
            DateTimeOffset updatedAtUtc,
            bool isActive,
            string actionKind,
            string actionText)
        {
            var outgoing = direction == TransferDirection.Outgoing;
            var title = files.Count == 1
                ? Path.GetFileName(files[0].RelativePath.Replace('/', Path.DirectorySeparatorChar))
                : $"{files.Count} {Ui.FilesWord(files.Count)}";
            var summary = files.Count <= 1
                ? (message ?? "")
                : string.Join(", ", files.Take(2).Select(f => Path.GetFileName(f.RelativePath.Replace('/', Path.DirectorySeparatorChar)))) +
                  (files.Count > 2 ? $" и ещё {files.Count - 2}" : "");
            var statusText = status switch
            {
                TransferStatus.Completed => outgoing ? "Доставлено" : "Принято",
                TransferStatus.Failed => "Ошибка",
                TransferStatus.Declined => "Отклонено",
                TransferStatus.Canceled => "Отменено",
                TransferStatus.Waiting => "Ожидание",
                TransferStatus.Active => outgoing ? "Отправка" : "Приём",
                _ => ""
            };
            var statusBg = status switch
            {
                TransferStatus.Completed or TransferStatus.Active => Ui.AccentSoft,
                TransferStatus.Failed => Ui.DangerSoft,
                TransferStatus.Waiting => Ui.WarmSoft,
                _ => Ui.Line
            };
            var statusFg = status switch
            {
                TransferStatus.Completed or TransferStatus.Active => Ui.Accent,
                TransferStatus.Failed => Ui.Danger,
                TransferStatus.Waiting => Ui.Warm,
                _ => Ui.Muted
            };
            var iconBg = status switch
            {
                TransferStatus.Failed => Ui.DangerSoft,
                TransferStatus.Completed when outgoing => Ui.AccentSoft,
                TransferStatus.Completed => Ui.Quiet,
                TransferStatus.Active or TransferStatus.Waiting => Ui.AccentSoft,
                _ => Ui.Quiet
            };
            var glyph = status == TransferStatus.Failed ? "⚠" : outgoing ? "↑" : "↓";
            var progress = totalBytes > 0
                ? Math.Round(Math.Clamp((double)transferredBytes / totalBytes * 100, 0, 100), 1)
                : 0;
            return new HistoryData
            {
                Id = id,
                Direction = direction,
                Title = title,
                Subtitle = $"{peerName} · {Ui.HistoryTime(updatedAtUtc)}",
                FilesSummary = summary,
                StatusText = statusText,
                IsActive = isActive,
                Progress = progress,
                ActionKind = actionKind,
                ActionText = actionText,
                Glyph = glyph,
                IconBackground = iconBg,
                IconForeground = statusFg,
                StatusBackground = statusBg,
                StatusForeground = statusFg,
                Files = files.ToList(),
                Paths = paths,
                SortUtc = updatedAtUtc
            };
        }
    }
}
