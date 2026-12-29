using Android.App;
using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using Ryadom.Core;

namespace Ryadom.Android;

internal static class AndroidSheets
{
    public static void ShowDeviceActions(
        Activity activity,
        RyadomSession session,
        PeerInfo peer,
        bool isTrusted,
        Action<string, string> onSendFiles,
        Action onBroadcast,
        Action onChanged,
        Action<PeerInfo>? onCastScreen = null,
        Action<PeerInfo>? onCastVideo = null)
    {
        var dialog = new Dialog(activity);
        dialog.RequestWindowFeature((int)WindowFeatures.NoTitle);
        var sheet = Ui.Column(activity);
        sheet.Background = Ui.Sheet(activity, Ui.Surface, 24);
        sheet.SetPadding(Ui.Dp(activity, 14), Ui.Dp(activity, 8), Ui.Dp(activity, 14), Ui.Dp(activity, 24));
        AddHandle(activity, sheet);

        var header = Ui.Row(activity);
        header.SetGravity(GravityFlags.CenterVertical);
        header.SetPadding(Ui.Dp(activity, 6), 0, Ui.Dp(activity, 6), Ui.Dp(activity, 10));
        var icon = Ui.Text(activity, Ui.DeviceEmoji(peer.DeviceType), 19f, Ui.Accent);
        icon.Gravity = GravityFlags.Center;
        icon.Background = Ui.Round(activity, Ui.AccentSoft, 12);
        header.AddView(icon, new LinearLayout.LayoutParams(Ui.Dp(activity, 40), Ui.Dp(activity, 40))
        {
            RightMargin = Ui.Dp(activity, 12)
        });
        var headerText = Ui.Column(activity);
        header.AddView(headerText, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        headerText.AddView(Ui.Text(activity, peer.Name, 16.5f, Ui.Ink, bold: true));
        var subtitle = $"{Ui.DeviceTypeLabel(peer.DeviceType)} · {(peer.IsOnline ? "в сети" : "не в сети")}" +
                       (isTrusted ? " · доверенное" : "");
        var sub = Ui.Text(activity, subtitle, 11.5f, Ui.Muted);
        var subParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(activity, 2)
        };
        headerText.AddView(sub, subParams);
        sheet.AddView(header);

        var isTv = DeviceKinds.Normalize(peer.DeviceType) == DeviceKinds.Tv;
        if (peer.IsOnline && !isTv)
        {
            AddItem(activity, sheet, dialog, "⬆", "Отправить файлы", Ui.Accent, true,
                () => onSendFiles(peer.Id, peer.Name));
        }

        if (isTv && peer.IsOnline && peer.CastPort is > 0 and <= 65535 &&
            session.Coordinator.TvCastEnabled)
        {
            AddItem(activity, sheet, dialog, "📺", "Показать экран на ТВ", Ui.Accent, true,
                () => onCastScreen?.Invoke(peer));
            AddItem(activity, sheet, dialog, "🎬", "Воспроизвести видео на ТВ", Ui.Ink, false,
                () => onCastVideo?.Invoke(peer));
        }

        if (peer.IsOnline && session.Coordinator.ClipboardSyncEnabled && peer.ClipboardAvailable)
        {
            AddItem(activity, sheet, dialog, "📋", "Получить буфер", Ui.Ink, false, () =>
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var text = await session.Coordinator.FetchClipboardAsync(peer.Id);
                        activity.RunOnUiThread(() =>
                        {
                            try
                            {
                                var clipboard = (ClipboardManager?)activity.GetSystemService(Context.ClipboardService);
                                if (clipboard is not null)
                                {
                                    clipboard.PrimaryClip = ClipData.NewPlainText("Рядом", text);
                                }

                                MainActivity.Notify(activity,
                                    $"Текст из буфера «{peer.Name}» скопирован.", NoticeTone.Success);
                            }
                            catch (Exception ex)
                            {
                                MainActivity.Notify(activity, "Не удалось записать буфер: " + ex.Message,
                                    NoticeTone.Error, true);
                            }
                        });
                    }
                    catch (Exception ex)
                    {
                        activity.RunOnUiThread(() =>
                            MainActivity.Notify(activity, "Не удалось получить буфер: " + ex.Message,
                                NoticeTone.Error, true));
                    }
                });
            });
        }

        AddDivider(activity, sheet);
        AddItem(activity, sheet, dialog, isTrusted ? "🔓" : "🔒",
            isTrusted ? "Убрать из доверенных" : "Добавить в доверенные",
            isTrusted ? Ui.Danger : Ui.Ink, false, () =>
            {
                try
                {
                    session.Coordinator.SetTrusted(peer.Id, peer.Name, !isTrusted);
                    MainActivity.Notify(activity,
                        isTrusted ? "Устройство убрано из доверенных." : "Устройство добавлено в доверенные.",
                        isTrusted ? NoticeTone.Info : NoticeTone.Success);
                    onChanged();
                }
                catch (Exception ex)
                {
                    MainActivity.Notify(activity, "Не удалось изменить доверие: " + ex.Message,
                        NoticeTone.Error, true);
                }
            });
        AddItem(activity, sheet, dialog, "ⓘ", "Подробнее", Ui.Ink, false,
            () => ShowDeviceDetails(activity, peer, isTrusted));

        if (session.Coordinator.BroadcastEnabled)
        {
            AddDivider(activity, sheet);
            AddItem(activity, sheet, dialog, "📡", "Отправить всем доверенным", Ui.Ink, false, onBroadcast);
        }

        dialog.SetContentView(sheet);
        ConfigureBottomSheet(dialog);
        dialog.Show();
        dialog.Window?.SetLayout(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
    }

    public static void ShowDeviceDetails(Activity activity, PeerInfo peer, bool isTrusted)
    {
        var dialog = new Dialog(activity);
        dialog.RequestWindowFeature((int)WindowFeatures.NoTitle);
        var sheet = Ui.Column(activity);
        sheet.Background = Ui.Sheet(activity, Ui.Surface, 24);
        sheet.SetPadding(Ui.Dp(activity, 18), Ui.Dp(activity, 8), Ui.Dp(activity, 18), Ui.Dp(activity, 26));
        AddHandle(activity, sheet);

        var header = Ui.Row(activity);
        header.SetGravity(GravityFlags.CenterVertical);
        var icon = Ui.Text(activity, Ui.DeviceEmoji(peer.DeviceType), 19f, Ui.Accent);
        icon.Gravity = GravityFlags.Center;
        icon.Background = Ui.Round(activity, Ui.AccentSoft, 12);
        header.AddView(icon, new LinearLayout.LayoutParams(Ui.Dp(activity, 42), Ui.Dp(activity, 42))
        {
            RightMargin = Ui.Dp(activity, 12)
        });
        var headerText = Ui.Column(activity);
        header.AddView(headerText, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        headerText.AddView(Ui.Text(activity, peer.Name, 17f, Ui.Ink, bold: true));
        var sub = Ui.Text(activity, "Подробнее об устройстве", 11.5f, Ui.Muted);
        var subParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(activity, 2)
        };
        headerText.AddView(sub, subParams);
        sheet.AddView(header, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = Ui.Dp(activity, 12)
        });

        var card = Ui.Card(activity, Ui.Quiet, 15, 14);
        sheet.AddView(card, Ui.MatchWrap());
        var kind = DeviceKinds.Normalize(peer.DeviceType);
        var platform = kind == DeviceKinds.Phone ? "Android" : kind == DeviceKinds.Tv ? "Android TV" : "Windows";
        AddDetailRow(activity, card, "Тип", $"{Ui.DeviceTypeLabel(peer.DeviceType)} · {platform}", false);
        AddDetailRow(activity, card, "IP-адрес", string.IsNullOrWhiteSpace(peer.IpAddress) ? "неизвестно" : peer.IpAddress, true);
        var version = string.IsNullOrWhiteSpace(peer.AppVersion)
            ? "не сообщается"
            : peer.AppVersion.StartsWith("Рядом", StringComparison.OrdinalIgnoreCase)
                ? peer.AppVersion
                : "Рядом " + peer.AppVersion;
        AddDetailRow(activity, card, "Версия", version, true);
        AddDetailRow(activity, card, "Последний контакт",
            peer.LastSeenUtc == default ? "неизвестно" : Ui.HistoryTime(peer.LastSeenUtc), true);
        var status = $"{peer.IsOnline switch { true => "В сети", false => "Не в сети"}} · " +
                     (isTrusted ? "доверенное" : "не доверенное");
        AddDetailRow(activity, card, "Статус", status, true);

        var close = Ui.SoftButton(activity, "Закрыть");
        close.Click += (_, _) => dialog.Dismiss();
        sheet.AddView(close, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(activity, 14)
        });

        dialog.SetContentView(sheet);
        ConfigureBottomSheet(dialog);
        dialog.Show();
        dialog.Window?.SetLayout(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
    }

    private static void ConfigureBottomSheet(Dialog dialog)
    {
        var window = dialog.Window;
        if (window is null)
        {
            return;
        }

        window.SetGravity(GravityFlags.Bottom);
        window.SetBackgroundDrawable(new ColorDrawable(global::Android.Graphics.Color.Transparent));
        window.SetLayout(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
    }

    private static void AddHandle(Activity activity, LinearLayout sheet)
    {
        var handle = new View(activity);
        handle.Background = Ui.Round(activity, global::Android.Graphics.Color.ParseColor("#C8D0CA"), 2);
        var lp = new LinearLayout.LayoutParams(Ui.Dp(activity, 38), Ui.Dp(activity, 4))
        {
            Gravity = GravityFlags.CenterHorizontal
        };
        lp.TopMargin = Ui.Dp(activity, 4);
        lp.BottomMargin = Ui.Dp(activity, 12);
        sheet.AddView(handle, lp);
    }

    private static void AddDivider(Activity activity, LinearLayout sheet)
    {
        var divider = new View(activity);
        divider.SetBackgroundColor(Ui.Line);
        var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Math.Max(1, Ui.Dp(activity, 0.7f)))
        {
            TopMargin = Ui.Dp(activity, 4),
            BottomMargin = Ui.Dp(activity, 4)
        };
        lp.LeftMargin = Ui.Dp(activity, 8);
        lp.RightMargin = Ui.Dp(activity, 8);
        sheet.AddView(divider, lp);
    }

    private static void AddItem(
        Activity activity,
        LinearLayout sheet,
        Dialog dialog,
        string glyph,
        string text,
        Color color,
        bool primary,
        Action action)
    {
        var row = Ui.Row(activity);
        row.SetGravity(GravityFlags.CenterVertical);
        row.Clickable = true;
        row.Focusable = true;
        row.SetPadding(Ui.Dp(activity, 8), Ui.Dp(activity, 8), Ui.Dp(activity, 8), Ui.Dp(activity, 8));
        var icon = Ui.Text(activity, glyph, 16f, primary ? Ui.Accent : color);
        icon.Gravity = GravityFlags.Center;
        icon.Background = Ui.Round(activity,
            primary ? Ui.AccentSoft : color == Ui.Danger ? Ui.DangerSoft : Ui.Quiet, 11);
        row.AddView(icon, new LinearLayout.LayoutParams(Ui.Dp(activity, 36), Ui.Dp(activity, 36))
        {
            RightMargin = Ui.Dp(activity, 13)
        });
        var label = Ui.Text(activity, text, 14f, color, medium: true, bold: primary || color == Ui.Danger);
        row.AddView(label, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        row.Click += (_, _) =>
        {
            dialog.Dismiss();
            action();
        };
        sheet.AddView(row, Ui.MatchWrap());
    }

    private static void AddDetailRow(Activity activity, LinearLayout card, string label, string value, bool topMargin)
    {
        var row = Ui.Row(activity);
        var rowParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        if (topMargin)
        {
            rowParams.TopMargin = Ui.Dp(activity, 10);
        }

        var labelView = Ui.Text(activity, label, 12.5f, Ui.Muted);
        row.AddView(labelView, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        var valueView = Ui.Text(activity, value, 12.5f, Ui.Ink, medium: true);
        valueView.Gravity = GravityFlags.End;
        row.AddView(valueView, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1.15f));
        card.AddView(row, rowParams);
    }
}
