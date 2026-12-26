using Android.App;
using Android.Content;
using Android.Views;
using Android.Widget;
using Ryadom.Core;

namespace Ryadom.Android;

internal static class SettingsDialog
{
    public static void Show(MainActivity activity, RyadomSession session)
    {
        var ctx = (Context)activity;
        var content = Ui.Column(ctx);
        AlertDialog? dialogRef = null;
        var hPadding = Ui.Dp(ctx, 22);
        content.SetPadding(hPadding, Ui.Dp(ctx, 20), hPadding, Ui.Dp(ctx, 18));

        var eyebrow = Ui.Text(ctx, "НАСТРОЙКИ", 11f, Ui.Accent, bold: true);
        eyebrow.LetterSpacing = 0.06f;
        content.AddView(eyebrow);
        var title = Ui.Text(ctx, "Рядом на этом устройстве", 22f, Ui.Ink, bold: true);
        content.AddView(title, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(ctx, 5)
        });
        var subtitle = Ui.Text(ctx, "Имя, приём файлов, звуки, доверие и обновления.", 12.5f, Ui.Muted);
        content.AddView(subtitle, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(ctx, 4),
            BottomMargin = Ui.Dp(ctx, 6)
        });

        // Name
        AddSectionTitle(ctx, content, "Имя устройства");
        var nameCard = Ui.Card(ctx, Ui.Quiet, 15, 12);
        content.AddView(nameCard, SectionParams(ctx));
        nameCard.AddView(Ui.Text(ctx, "Так вас увидят другие устройства в локальной сети.", 11.5f, Ui.Muted));
        var nameRow = Ui.Row(ctx);
        nameRow.SetGravity(GravityFlags.CenterVertical);
        var nameEdit = new EditText(ctx)
        {
            Text = session.Coordinator.DisplayName,
            Hint = "Имя устройства"
        };
        nameEdit.SetSingleLine(true);
        nameEdit.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 14f);
        nameEdit.SetTextColor(Ui.Ink);
        nameEdit.SetHintTextColor(Ui.Subtle);
        nameEdit.Background = Ui.Round(ctx, Ui.Surface, 12, Ui.Line, 1);
        nameEdit.SetPadding(Ui.Dp(ctx, 12), Ui.Dp(ctx, 9), Ui.Dp(ctx, 12), Ui.Dp(ctx, 9));
        var editParams = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            RightMargin = Ui.Dp(ctx, 8)
        };
        nameRow.AddView(nameEdit, editParams);
        var saveName = Ui.PrimaryButton(ctx, "Сохранить");
        saveName.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 12.5f);
        saveName.Click += (_, _) =>
        {
            try
            {
                session.Coordinator.UpdateDisplayName(nameEdit.Text ?? "");
                nameEdit.Text = session.Coordinator.DisplayName;
                Toast.MakeText(ctx, "Имя сохранено.", ToastLength.Short)?.Show();
            }
            catch (Exception ex)
            {
                Toast.MakeText(ctx, ex.Message, ToastLength.Long)?.Show();
            }
        };
        nameRow.AddView(saveName);
        nameCard.AddView(nameRow, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(ctx, 9)
        });

        // Receiving folder
        AddSectionTitle(ctx, content, "Куда сохранять");
        var folderCard = Ui.Card(ctx, Ui.Quiet, 15, 12);
        content.AddView(folderCard, SectionParams(ctx));
        folderCard.AddView(Ui.Text(ctx, "Выбор папки при каждой передаче", 14f, Ui.Ink, bold: true));
        var folderHint = Ui.Text(ctx,
            "После нажатия «Принять» откроется системный выбор папки для сохранения. Android не разрешает выбрать корень «Загрузки» — выберите или создайте папку внутри него. Внутри приложения файл можно открыть сразу после получения.",
            11.5f, Ui.Muted);
        folderHint.SetLineSpacing(0, 1.12f);
        var folderHintParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(ctx, 4)
        };
        folderCard.AddView(folderHint, folderHintParams);

        // Sounds
        AddSectionTitle(ctx, content, "Звуки");
        var soundCard = Ui.Card(ctx, Ui.Quiet, 15, 12);
        soundCard.Orientation = Orientation.Horizontal;
        soundCard.SetGravity(GravityFlags.CenterVertical);
        content.AddView(soundCard, SectionParams(ctx));
        var soundText = Ui.Column(ctx);
        soundCard.AddView(soundText, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            RightMargin = Ui.Dp(ctx, 8)
        });
        soundText.AddView(Ui.Text(ctx, "Звуковые уведомления", 13.5f, Ui.Ink, bold: true));
        var soundHint = Ui.Text(ctx,
            "Короткие сигналы при входящем запросе, успешной отправке и сохранении файлов у получателя.",
            11.5f, Ui.Muted);
        soundHint.SetLineSpacing(0, 1.12f);
        soundText.AddView(soundHint, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(ctx, 3)
        });
        var soundSwitch = new Switch(ctx)
        {
            Checked = session.Coordinator.PlayNotificationSounds
        };
        soundSwitch.CheckedChange += (_, e) =>
        {
            if (e.IsChecked == session.Coordinator.PlayNotificationSounds)
            {
                return;
            }

            try
            {
                session.Coordinator.SetPlayNotificationSounds(e.IsChecked);
            }
            catch (Exception ex)
            {
                soundSwitch.Checked = session.Coordinator.PlayNotificationSounds;
                Toast.MakeText(ctx, ex.Message, ToastLength.Long)?.Show();
            }
        };
        soundCard.AddView(soundSwitch);

        // Trusted devices
        AddSectionTitle(ctx, content, "Доверенные устройства");
        var trustedContainer = Ui.Column(ctx);
        content.AddView(trustedContainer, SectionParams(ctx));
        void RebuildTrusted()
        {
            trustedContainer.RemoveAllViews();
            var peers = session.Coordinator.GetPeers();
            var trusted = session.Coordinator.GetTrustedDevices();
            var trustedIds = trusted.Select(t => t.DeviceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var peersById = peers.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
            var items = new List<(string Id, string Name, bool? Online, bool Trusted)>();
            foreach (var peer in peers)
            {
                if (!trustedIds.Contains(peer.Id))
                {
                    items.Add((peer.Id, peer.Name, peer.IsOnline, false));
                }
            }

            foreach (var device in trusted)
            {
                items.Add((device.DeviceId, device.Name, peersById.TryGetValue(device.DeviceId, out var p) ? p.IsOnline : null, true));
            }

            if (items.Count == 0)
            {
                var empty = Ui.Card(ctx, Ui.Quiet, 15, 12);
                var hint = Ui.Text(ctx,
                    "Пока нет устройств. Доверие можно включить в окне входящей передачи или здесь, когда устройства появятся в сети.",
                    11.5f, Ui.Muted);
                hint.SetLineSpacing(0, 1.12f);
                empty.AddView(hint);
                trustedContainer.AddView(empty, new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
                return;
            }

            foreach (var item in items)
            {
                var row = Ui.Card(ctx, Ui.Quiet, 15, 11);
                row.Orientation = Orientation.Horizontal;
                row.SetGravity(GravityFlags.CenterVertical);
                var info = Ui.Column(ctx);
                row.AddView(info, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
                {
                    RightMargin = Ui.Dp(ctx, 8)
                });
                info.AddView(Ui.Text(ctx, item.Name, 13.5f, Ui.Ink, bold: true));
                var statusText = item.Online switch
                {
                    true => "в сети",
                    false => "не в сети",
                    null => "доверенное устройство"
                };
                var status = Ui.Text(ctx, statusText, 11.5f, item.Online == true ? Ui.Success : Ui.Muted);
                info.AddView(status, new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
                {
                    TopMargin = Ui.Dp(ctx, 2)
                });
                var toggle = new Switch(ctx)
                {
                    Checked = item.Trusted,
                    ContentDescription = "Доверять устройству " + item.Name
                };
                var itemId = item.Id;
                var itemName = item.Name;
                toggle.CheckedChange += (_, e) =>
                {
                    try
                    {
                        session.Coordinator.SetTrusted(itemId, itemName, e.IsChecked);
                    }
                    catch (Exception ex)
                    {
                        Toast.MakeText(ctx, "Не удалось изменить доверие: " + ex.Message, ToastLength.Long)?.Show();
                    }
                };
                row.AddView(toggle);
                trustedContainer.AddView(row, new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
                {
                    BottomMargin = Ui.Dp(ctx, 6)
                });
            }
        }

        RebuildTrusted();

        // Updates
        AddSectionTitle(ctx, content, "Обновления");
        var updateCard = Ui.Card(ctx, Ui.Quiet, 15, 12);
        content.AddView(updateCard, SectionParams(ctx));
        updateCard.AddView(Ui.Text(ctx, "Установлена версия 1.5.3", 13.5f, Ui.Ink, bold: true));
        var updateHint = Ui.Text(ctx,
            "Android устанавливает новую версию только после вашего подтверждения. Приложение проверит GitHub и предложит открыть релиз с APK.",
            11.5f, Ui.Muted);
        updateHint.SetLineSpacing(0, 1.12f);
        updateCard.AddView(updateHint, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(ctx, 4)
        });
        var updateStatus = Ui.Text(ctx, session.UpdateStatus, 12f, Ui.Muted);
        updateStatus.SetLineSpacing(0, 1.1f);
        updateCard.AddView(updateStatus, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(ctx, 8)
        });
        var updateButtons = Ui.Row(ctx);
        updateCard.AddView(updateButtons, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(ctx, 9)
        });
        var checkButton = Ui.SoftButton(ctx, "Проверить обновления");
        checkButton.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 12.5f);
        updateButtons.AddView(checkButton, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            RightMargin = Ui.Dp(ctx, 8)
        });
        var releaseButton = Ui.PrimaryButton(ctx, "Открыть релиз");
        releaseButton.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 12.5f);
        releaseButton.Visibility = session.AvailableUpdate is null ? ViewStates.Gone : ViewStates.Visible;
        releaseButton.Click += (_, _) => activity.OpenAvailableUpdate();
        updateButtons.AddView(releaseButton);

        checkButton.Click += (_, _) =>
        {
            _ = session.CheckForUpdatesAsync();
        };

        // Exit
        var exit = Ui.Button(ctx, "Остановить приём и выйти", Ui.DangerSoft, Ui.Danger, 13f, 14, 10);
        exit.Click += (_, _) =>
        {
            new AlertDialog.Builder(ctx)
                .SetTitle("Остановить «Рядом»?")
                .SetMessage("Приложение перестанет принимать файлы, пока вы снова его не откроете.")
                .SetNegativeButton("Отмена", (_, _) => { })
                .SetPositiveButton("Остановить", (_, _) =>
                {
                    dialogRef?.Dismiss();
                    activity.StopAndExit();
                })
                .Show();
        };
        content.AddView(exit, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(ctx, 8),
            BottomMargin = Ui.Dp(ctx, 4)
        });
        var footer = Ui.Text(ctx,
            "Приложение работает в фоне, пока вы не остановите его здесь или кнопкой «Остановить» в уведомлении. Данные хранятся только на этом устройстве.",
            11f, Ui.Subtle);
        footer.SetLineSpacing(0, 1.1f);
        content.AddView(footer, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(ctx, 5)
        });

        var scroll = new ScrollView(ctx);
        scroll.AddView(content, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        void RefreshUpdateUi()
        {
            activity.RunOnUiThread(() =>
            {
                if (dialogRef is null || !dialogRef.IsShowing)
                {
                    return;
                }

                updateStatus.Text = session.UpdateStatus;
                updateStatus.SetTextColor(session.UpdateStatus.Contains("Не удалось", StringComparison.Ordinal)
                    ? Ui.Danger
                    : Ui.Muted);
                checkButton.Enabled = !session.IsCheckingUpdates;
                checkButton.Alpha = session.IsCheckingUpdates ? 0.45f : 1f;
                releaseButton.Visibility = session.AvailableUpdate is null ? ViewStates.Gone : ViewStates.Visible;
            });
        }

        dialogRef = new AlertDialog.Builder(ctx)
            .SetView(scroll)
            .SetPositiveButton("Готово", (_, _) => { })
            .Create();
        dialogRef.SetOnDismissListener(new DismissListener(() =>
        {
            session.UpdateStateChanged -= RefreshUpdateUi;
        }));
        session.UpdateStateChanged += RefreshUpdateUi;
        dialogRef.Show();
    }

    private static void AddSectionTitle(Context ctx, LinearLayout parent, string text)
    {
        var tv = Ui.Text(ctx, text, 14.5f, Ui.Ink, bold: true);
        parent.AddView(tv, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(ctx, 15)
        });
    }

    private static LinearLayout.LayoutParams SectionParams(Context ctx) =>
        new(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(ctx, 8)
        };

    private sealed class DismissListener : Java.Lang.Object, IDialogInterfaceOnDismissListener
    {
        private readonly Action _action;
        public DismissListener(Action action) => _action = action;
        public void OnDismiss(IDialogInterface? dialog) => _action();
    }
}
