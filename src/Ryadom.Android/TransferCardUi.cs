using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using Ryadom.Core;
using Path = System.IO.Path;

namespace Ryadom.Android;

internal sealed class TransferCardUi
{
    private const int MaxVisibleFileLinks = 6;
    private readonly Context _context;
    private readonly Action<string> _cancel;
    private readonly Action<string> _open;
    private readonly Action<TransferSnapshot> _openAll;
    private readonly TextView _icon;
    private readonly TextView _title;
    private readonly TextView _subtitle;
    private readonly TextView _status;
    private readonly Button _cancelButton;
    private readonly ProgressBar _progress;
    private readonly LinearLayout _files;
    private string _filesSignature = "";
    private string _lastTitle = "";

    public string Id { get; }
    public LinearLayout Root { get; }

    public TransferCardUi(Context context, string id, Action<string> cancel,
        Action<string> open, Action<TransferSnapshot> openAll)
    {
        _context = context;
        Id = id;
        _cancel = cancel;
        _open = open;
        _openAll = openAll;

        Root = Ui.Column(context);
        Root.Background = Ui.Round(context, Ui.Quiet, 18, Ui.Line, 1);
        var cardPadding = Ui.Dp(context, 13);
        Root.SetPadding(cardPadding, cardPadding, cardPadding, cardPadding);
        var rootParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = Ui.Dp(context, 10)
        };
        Root.LayoutParameters = rootParams;

        var top = Ui.Row(context);
        Root.AddView(top, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));

        _icon = Ui.Text(context, "↑", 15f, Ui.Accent, medium: true);
        _icon.Gravity = GravityFlags.Center;
        var iconParams = new LinearLayout.LayoutParams(Ui.Dp(context, 36), Ui.Dp(context, 36));
        iconParams.RightMargin = Ui.Dp(context, 10);
        iconParams.TopMargin = Ui.Dp(context, 1);
        top.AddView(_icon, iconParams);

        var textColumn = Ui.Column(context);
        var textParams = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);
        top.AddView(textColumn, textParams);

        _title = Ui.Text(context, "", 14.5f, Ui.Ink, bold: true);
        _title.SetSingleLine(true);
        _title.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
        textColumn.AddView(_title);

        _subtitle = Ui.Text(context, "", 11.5f, Ui.Muted);
        _subtitle.SetSingleLine(true);
        _subtitle.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
        var subtitleParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(context, 3)
        };
        textColumn.AddView(_subtitle, subtitleParams);

        _status = Ui.Text(context, "", 11.5f, Ui.Muted);
        _status.SetLineSpacing(0, 1.05f);
        var statusParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(context, 5)
        };
        textColumn.AddView(_status, statusParams);

        _cancelButton = Ui.Button(context, "✕", Ui.DangerSoft, Ui.Danger, 11f, 8, 4);
        _cancelButton.ContentDescription = "Отменить передачу";
        var cancelParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(context, 1),
            LeftMargin = Ui.Dp(context, 6)
        };
        top.AddView(_cancelButton, cancelParams);
        _cancelButton.Click += (_, _) => _cancel(Id);

        _progress = new ProgressBar(context, null, global::Android.Resource.Attribute.ProgressBarStyleHorizontal)
        {
            Max = 1000
        };
        _progress.ProgressTintList = ColorStateList.ValueOf(Ui.Accent);
        _progress.ProgressBackgroundTintList = ColorStateList.ValueOf(Ui.Line);
        var progressParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, Ui.Dp(context, 8))
        {
            TopMargin = Ui.Dp(context, 9)
        };
        Root.AddView(_progress, progressParams);

        _files = Ui.Column(context);
        var filesParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(context, 7)
        };
        Root.AddView(_files, filesParams);
    }

    public void Update(TransferSnapshot snapshot)
    {
        var completed = snapshot.Status == TransferStatus.Completed;
        string title;
        if (completed && snapshot.Files.Count == 1)
        {
            title = snapshot.Direction == TransferDirection.Outgoing ? "Файл отправлен" : "Файл получен";
        }
        else if (snapshot.Files.Count == 1)
        {
            title = Path.GetFileName(snapshot.Files[0].RelativePath);
        }
        else
        {
            title = Ui.FormatFiles(snapshot.Files.Count);
        }

        if (!string.Equals(_lastTitle, title, StringComparison.Ordinal))
        {
            _title.Text = title;
            _lastTitle = title;
        }

        _subtitle.Text = snapshot.Direction == TransferDirection.Outgoing
            ? $"Для {snapshot.PeerName} · {Ui.FormatSize(snapshot.TotalBytes)}"
            : $"От {snapshot.PeerName} · {Ui.FormatSize(snapshot.TotalBytes)}";

        var percent = snapshot.TotalBytes > 0
            ? Math.Clamp((double)snapshot.BytesTransferred / snapshot.TotalBytes * 100, 0, 100)
            : completed ? 100 : 0;
        var statusText = snapshot.Status switch
        {
            TransferStatus.Waiting => snapshot.Direction == TransferDirection.Outgoing
                ? "Ожидает подтверждения…"
                : "Ожидает вашего ответа",
            TransferStatus.Active => percent >= 99.9
                ? "Завершаем…"
                : $"{(snapshot.Direction == TransferDirection.Outgoing ? "Отправка" : "Приём")}… {Math.Floor(percent):0}%",
            TransferStatus.Completed => snapshot.Direction == TransferDirection.Outgoing
                ? $"Доставлено · {Ui.Time(snapshot.UpdatedAtUtc)}"
                : $"Сохранено в «Загрузки / Рядом» · {Ui.Time(snapshot.UpdatedAtUtc)}",
            TransferStatus.Declined => snapshot.Message ?? "Отклонено",
            TransferStatus.Canceled => snapshot.Message ?? "Отменено",
            TransferStatus.Failed => snapshot.Message ?? "Ошибка передачи",
            _ => ""
        };
        _status.Text = statusText;

        var statusColor = snapshot.Status switch
        {
            TransferStatus.Completed => Ui.Success,
            TransferStatus.Failed => Ui.Danger,
            TransferStatus.Waiting => Ui.Warm,
            TransferStatus.Active => Ui.Accent,
            _ => Ui.Muted
        };
        _status.SetTextColor(statusColor);

        var iconBackground = snapshot.Status switch
        {
            TransferStatus.Completed => Ui.AccentSoft,
            TransferStatus.Failed => Ui.DangerSoft,
            TransferStatus.Waiting => Ui.WarmSoft,
            TransferStatus.Active => Ui.AccentSoft,
            _ => Ui.Line
        };
        var iconColor = snapshot.Status switch
        {
            TransferStatus.Completed => Ui.Success,
            TransferStatus.Failed => Ui.Danger,
            TransferStatus.Waiting => Ui.Warm,
            TransferStatus.Active => Ui.Accent,
            _ => Ui.Muted
        };
        _icon.Text = snapshot.Status switch
        {
            TransferStatus.Completed => "✓",
            TransferStatus.Failed => "!",
            TransferStatus.Declined or TransferStatus.Canceled => "✕",
            _ => snapshot.Direction == TransferDirection.Outgoing ? "↑" : "↓"
        };
        _icon.SetTextColor(iconColor);
        _icon.Background = Ui.Round(_context, iconBackground, 18);

        var isActive = snapshot.Status is TransferStatus.Waiting or TransferStatus.Active;
        _progress.Visibility = isActive ? ViewStates.Visible : ViewStates.Gone;
        _progress.Progress = (int)Math.Round(percent * 10);
        _cancelButton.Visibility = isActive &&
            (snapshot.Direction == TransferDirection.Outgoing || snapshot.Status == TransferStatus.Active)
            ? ViewStates.Visible
            : ViewStates.Gone;

        UpdateFileLinks(snapshot);
    }

    private void UpdateFileLinks(TransferSnapshot snapshot)
    {
        var paths = snapshot.LocalFilePaths ?? Array.Empty<string>();
        if (snapshot.Status != TransferStatus.Completed || paths.Count == 0)
        {
            if (_filesSignature.Length == 0)
            {
                return;
            }

            _filesSignature = "";
            _files.RemoveAllViews();
            _files.Visibility = ViewStates.Gone;
            return;
        }

        var signature = snapshot.Status + "|" + string.Join("|", paths);
        if (string.Equals(signature, _filesSignature, StringComparison.Ordinal))
        {
            return;
        }

        _filesSignature = signature;
        _files.RemoveAllViews();
        _files.Visibility = ViewStates.Visible;
        var visibleCount = Math.Min(MaxVisibleFileLinks, Math.Min(snapshot.Files.Count, paths.Count));
        for (var i = 0; i < visibleCount; i++)
        {
            var filePath = paths[i];
            var display = snapshot.Files[i].RelativePath.Replace("/", " › ");
            var link = Ui.Button(_context, "▤  " + display, Ui.Surface, Ui.Accent, 12.5f, 10, 7);
            link.Gravity = GravityFlags.Left | GravityFlags.CenterVertical;
            link.SetSingleLine(true);
            link.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
            var linkParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = i == 0 ? 0 : Ui.Dp(_context, 4)
            };
            link.Click += (_, _) => _open(filePath);
            _files.AddView(link, linkParams);
        }

        if (Math.Min(snapshot.Files.Count, paths.Count) > visibleCount)
        {
            var all = Ui.Button(_context, $"Все файлы ({snapshot.Files.Count})", Ui.AccentSoft, Ui.Accent, 12f, 10, 6);
            all.Gravity = GravityFlags.Left | GravityFlags.CenterVertical;
            var allParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Ui.Dp(_context, 5)
            };
            all.Click += (_, _) => _openAll(snapshot);
            _files.AddView(all, allParams);
        }
    }
}
