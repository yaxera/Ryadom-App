using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Ryadom.Core;

namespace Ryadom.Android;

[Service(
    Name = "org.yaxera.ryadom.RyadomService",
    Exported = false,
    ForegroundServiceType = ForegroundService.TypeDataSync)]
public sealed class RyadomService : Service
{
    public const string ActionStop = "org.yaxera.ryadom.action.STOP";
    public const int StatusNotificationId = 1001;
    public const int IncomingNotificationId = 1002;
    public const int CompletionNotificationId = 1003;

    private const string StatusChannelId = "ryadom_status";
    private const string AlertsChannelId = "ryadom_alerts";

    private readonly Handler _handler = new(Looper.MainLooper!);
    private NotificationManager? _notifications;
    private RyadomSession? _session;
    private DateTime _lastProgressUpdate = DateTime.MinValue;
    private bool _explicitStop;

    public override void OnCreate()
    {
        base.OnCreate();
        _notifications = (NotificationManager)GetSystemService(NotificationService)!;
        CreateChannels();

        var session = RyadomSession.Instance;
        _session = session;
        session.OfferArrived += OnOfferArrived;
        session.TransferChanged += OnTransferChanged;
        session.TransferCompleted += OnTransferCompleted;
        session.ExportFinished += OnExportFinished;
        session.Start();

        StartForeground(StatusNotificationId, BuildStatusNotification("Рядом работает", "Ожидание файлов"));
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent?.Action == ActionStop)
        {
            _explicitStop = true;
            StopForeground(StopForegroundFlags.Remove);
            StopSelf();
            return StartCommandResult.NotSticky;
        }

        return StartCommandResult.Sticky;
    }

    public override void OnDestroy()
    {
        if (_session is not null)
        {
            _session.OfferArrived -= OnOfferArrived;
            _session.TransferChanged -= OnTransferChanged;
            _session.TransferCompleted -= OnTransferCompleted;
            _session.ExportFinished -= OnExportFinished;
        }

        if (_explicitStop)
        {
            RyadomSession.Existing?.Dispose();
        }

        base.OnDestroy();
    }

    public override IBinder? OnBind(Intent? intent) => null;

    private void CreateChannels()
    {
        if (_notifications is null)
        {
            return;
        }

        var status = new NotificationChannel(
            StatusChannelId,
            "Рядом — работа в фоне",
            NotificationImportance.Low)
        {
            Description = "Постоянное уведомление о том, что приложение готово принимать файлы."
        };
        status.SetShowBadge(false);
        _notifications.CreateNotificationChannel(status);

        var alerts = new NotificationChannel(
            AlertsChannelId,
            "Входящие передачи",
            NotificationImportance.High)
        {
            Description = "Запросы на передачу и сообщения о завершении."
        };
        alerts.SetSound(null, null);
        _notifications.CreateNotificationChannel(alerts);
    }

    private PendingIntent OpenAppIntent()
    {
        var intent = new Intent(this, typeof(MainActivity))
            .AddFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        return PendingIntent.GetActivity(
            this,
            0,
            intent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;
    }

    private Notification BuildStatusNotification(string title, string text)
    {
        var stopIntent = new Intent(this, typeof(RyadomService)).SetAction(ActionStop);
        var stopPending = PendingIntent.GetService(
            this,
            2,
            stopIntent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
        return new Notification.Builder(this, StatusChannelId)
            .SetContentTitle(title)
            .SetContentText(text)
            .SetSmallIcon(Resource.Drawable.ic_stat_ryadom)
            .SetContentIntent(OpenAppIntent())
            .SetOnlyAlertOnce(true)
            .SetOngoing(true)
            .SetCategory(Notification.CategoryService)
            .AddAction(Resource.Drawable.ic_stat_ryadom, "Остановить", stopPending)
            .Build();
    }

    private Notification BuildAlertNotification(string title, string text, int? number)
    {
        var builder = new Notification.Builder(this, AlertsChannelId)
            .SetContentTitle(title)
            .SetContentText(text)
            .SetStyle(new Notification.BigTextStyle().BigText(text))
            .SetSmallIcon(Resource.Drawable.ic_stat_ryadom)
            .SetContentIntent(OpenAppIntent())
            .SetAutoCancel(true)
            .SetCategory(Notification.CategoryStatus);
        if (number is not null)
        {
            builder.SetNumber(number.Value);
        }

        return builder.Build();
    }

    private void OnOfferArrived(OfferRequest offer)
    {
        _handler.Post(() =>
        {
            _notifications?.Notify(
                StatusNotificationId,
                BuildStatusNotification("Входящая передача", $"От {offer.SenderName} · {Ui.FormatSize(offer.TotalBytes)}"));

            if (MainActivity.IsVisible)
            {
                return;
            }

            var text = $"{offer.SenderName} хочет отправить файлы: {Ui.FormatSize(offer.TotalBytes)}. " +
                       "Нажмите, чтобы принять или отклонить.";
            _notifications?.Notify(
                IncomingNotificationId,
                BuildAlertNotification("Входящая передача", text, offer.Files.Count));
        });
    }

    private void OnTransferChanged(TransferSnapshot snapshot)
    {
        _handler.Post(() =>
        {
            var now = DateTime.UtcNow;
            if (snapshot.Status is TransferStatus.Active or TransferStatus.Waiting)
            {
                if (now - _lastProgressUpdate < TimeSpan.FromMilliseconds(700))
                {
                    return;
                }

                _lastProgressUpdate = now;
                var percent = snapshot.TotalBytes > 0
                    ? (int)Math.Clamp(snapshot.BytesTransferred * 100 / snapshot.TotalBytes, 0, 100)
                    : 0;
                var title = snapshot.Direction == TransferDirection.Outgoing ? "Отправляем файлы" : "Принимаем файлы";
                var text = snapshot.Status == TransferStatus.Waiting
                    ? $"Ожидает подтверждения · {snapshot.PeerName}"
                    : $"{snapshot.PeerName} · {percent}%";
                _notifications?.Notify(StatusNotificationId, BuildStatusNotification(title, text));
                return;
            }

            var hasActive = _session?.Coordinator.GetTransferSnapshots()
                .Any(t => t.Status is TransferStatus.Active or TransferStatus.Waiting) == true;
            if (!hasActive)
            {
                _notifications?.Notify(
                    StatusNotificationId,
                    BuildStatusNotification("Рядом работает", "Ожидание файлов"));
            }
        });
    }

    private void OnTransferCompleted(TransferSnapshot snapshot)
    {
        if (snapshot.Direction != TransferDirection.Outgoing)
        {
            return;
        }

        _handler.Post(() =>
        {
            var count = snapshot.Files.Count;
            var text = $"{snapshot.PeerName} получил {Ui.FormatFiles(count)} ({Ui.FormatSize(snapshot.TotalBytes)}).";
            _notifications?.Notify(
                CompletionNotificationId,
                BuildAlertNotification("Файлы доставлены", text, count));
        });
    }

    private void OnExportFinished(TransferSnapshot snapshot, string? error, string? destinationLabel)
    {
        _handler.Post(() =>
        {
            if (snapshot.Direction != TransferDirection.Incoming)
            {
                return;
            }

            var count = snapshot.Files.Count;
            var label = string.IsNullOrWhiteSpace(destinationLabel) ? "Загрузки / Рядом" : destinationLabel;
            var title = error is null ? "Файлы получены" : "Файлы получены, но не сохранены в выбранную папку";
            var text = error is null
                ? $"От {snapshot.PeerName}: {Ui.FormatFiles(count)}. Сохранено в «{label}»."
                : $"От {snapshot.PeerName}: {Ui.FormatFiles(count)}. {error} Внутренняя копия доступна из списка передач.";
            _notifications?.Notify(
                CompletionNotificationId,
                BuildAlertNotification(title, text, count));
        });
    }
}
