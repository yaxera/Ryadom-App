using Android.App;
using Android.Content;
using Android.Views;
using Android.Widget;
using Ryadom.Core;

namespace Ryadom.Android;

internal sealed class SettingsScreen
{
    private readonly Activity _activity;
    private readonly RyadomSession _session;
    private readonly Action _openRelease;
    private readonly Action _onExit;
    private readonly LinearLayout _trustedContainer;
    private readonly TextView _versionText;
    private readonly TextView _updateStatus;
    private readonly Button _checkButton;
    private readonly Button _releaseButton;
    private bool _loading;

    public View Root { get; }

    public SettingsScreen(Activity activity, RyadomSession session, Action onBack, Action onExit, Action openRelease)
    {
        _activity = activity;
        _session = session;
        _onExit = onExit;
        _openRelease = openRelease;

        var root = Ui.Column(activity);
        root.SetBackgroundColor(Ui.Background);

        var topBar = Ui.Row(activity);
        topBar.SetGravity(GravityFlags.CenterVertical);
        topBar.SetPadding(Ui.Dp(activity, 8), Ui.Dp(activity, 10), Ui.Dp(activity, 16), Ui.Dp(activity, 10));
        var back = Ui.Button(activity, "‹", global::Android.Graphics.Color.Transparent, Ui.Ink, 24f, 10, 4);
        back.ContentDescription = "Назад";
        back.Click += (_, _) => onBack();
        topBar.AddView(back, new LinearLayout.LayoutParams(Ui.Dp(activity, 42), Ui.Dp(activity, 42)));
        topBar.AddView(Ui.Text(activity, "Настройки", 19f, Ui.Ink, bold: true),
            new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f) { LeftMargin = Ui.Dp(activity, 6) });
        root.AddView(topBar, Ui.MatchWrap());

        var scroll = new ScrollView(activity) { VerticalScrollBarEnabled = false, FillViewport = false };
        root.AddView(scroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f));
        var content = Ui.Column(activity);
        content.SetPadding(Ui.Dp(activity, 16), 0, Ui.Dp(activity, 16), Ui.Dp(activity, 24));
        scroll.AddView(content, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));

        // Main settings
        content.AddView(SectionTitle("ОСНОВНЫЕ"));
        var basics = Ui.Card(activity, Ui.Surface, 16, 13, Ui.Line);
        content.AddView(basics, SectionParams());

        basics.AddView(Ui.Text(activity, "Имя устройства", 13f, Ui.Ink, bold: true));
        var nameEdit = new EditText(activity)
        {
            Text = session.Coordinator.DisplayName,
            Hint = "Имя устройства"
        };
        nameEdit.SetSingleLine(true);
        nameEdit.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 13f);
        nameEdit.SetTextColor(Ui.Ink);
        nameEdit.SetHintTextColor(Ui.Subtle);
        nameEdit.Background = Ui.Round(activity, Ui.Quiet, 12, Ui.Line, 1);
        nameEdit.SetPadding(Ui.Dp(activity, 12), Ui.Dp(activity, 9), Ui.Dp(activity, 12), Ui.Dp(activity, 9));
        basics.AddView(nameEdit, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Ui.Dp(activity, 7) });
        var saveName = Ui.SoftButton(activity, "Сохранить имя");
        saveName.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 12f);
        saveName.Click += (_, _) =>
        {
            try
            {
                session.Coordinator.UpdateDisplayName(nameEdit.Text ?? "");
                nameEdit.Text = session.Coordinator.DisplayName;
                MainActivity.Notify(activity, "Имя сохранено.", NoticeTone.Success);
            }
            catch (Exception ex)
            {
                MainActivity.Notify(activity, ex.Message, NoticeTone.Error, true);
            }
        };
        basics.AddView(saveName, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(activity, 8)
        });

        basics.AddView(Divider(14));
        AddTextRow(basics, "Папка приёма", "Каждый приём: выбранная вами папка",
            Ui.FolderName(session.Coordinator.ReceiveFolder));
        basics.AddView(Divider(12));
        AddSwitchRow(basics, "Разрешить находить меня",
            "Другие устройства в этой сети смогут увидеть вас в списке.",
            session.Coordinator.AllowDiscovery, true, value =>
            {
                try
                {
                    session.Coordinator.SetAllowDiscovery(value);
                    MainActivity.Notify(activity,
                        value ? "Видимость в сети включена." : "Видимость в сети выключена.",
                        value ? NoticeTone.Success : NoticeTone.Info);
                }
                catch (Exception ex)
                {
                    ShowToast("Не удалось сохранить видимость в сети: " + ex.Message);
                }
            });
        basics.AddView(Divider(12));
        AddSwitchRow(basics, "Звуки уведомлений", null,
            session.Coordinator.PlayNotificationSounds, false, value =>
            {
                try
                {
                    session.Coordinator.SetPlayNotificationSounds(value);
                    MainActivity.Notify(activity,
                        value ? "Звуки уведомлений включены." : "Звуки уведомлений выключены.",
                        value ? NoticeTone.Success : NoticeTone.Info);
                }
                catch (Exception ex)
                {
                    ShowToast("Не удалось сохранить звуки: " + ex.Message);
                }
            });

        // Security
        content.AddView(SectionTitle("БЕЗОПАСНОСТЬ"));
        var security = Ui.Card(activity, Ui.Surface, 16, 13, Ui.Line);
        content.AddView(security, SectionParams());
        var id = session.Coordinator.DeviceId;
        var fingerprint = id.Length >= 8
            ? $"Отпечаток {id[..4].ToUpperInvariant()} •••• {id[^4..].ToUpperInvariant()}"
            : "Отпечаток недоступен";
        AddTextRow(security, "Ключ устройства", "Хранится только на этом устройстве", fingerprint);
        security.AddView(Divider(12));
        security.AddView(Ui.Text(activity, "Доверенные устройства", 13f, Ui.Ink, bold: true));
        _trustedContainer = Ui.Column(activity);
        security.AddView(_trustedContainer, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Ui.Dp(activity, 7) });
        RebuildTrusted();

        // Advanced features
        content.AddView(SectionTitle("РАСШИРЕННЫЕ ФУНКЦИИ"));
        var advancedCard = Ui.Card(activity, Ui.Surface, 16, 13, Ui.Line);
        content.AddView(advancedCard, SectionParams());
        var advHeader = Ui.Row(activity);
        advHeader.SetGravity(GravityFlags.CenterVertical);
        advHeader.Clickable = true;
        var advTitle = Ui.Column(activity);
        advHeader.AddView(advTitle, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        advTitle.AddView(Ui.Text(activity, "Расширенные функции", 13.5f, Ui.Ink, bold: true));
        var advSub = Ui.Text(activity, "По умолчанию всё выключено", 11f, Ui.Muted);
        advSub.SetPadding(0, Ui.Dp(activity, 2), 0, 0);
        advTitle.AddView(advSub);
        var chevron = Ui.Text(activity, "▾", 16f, Ui.Muted);
        advHeader.AddView(chevron);
        advancedCard.AddView(advHeader, Ui.MatchWrap());

        var features = Ui.Column(activity);
        advancedCard.AddView(features, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Ui.Dp(activity, 4) });
        advHeader.Click += (_, _) =>
        {
            var show = features.Visibility != ViewStates.Visible;
            features.Visibility = show ? ViewStates.Visible : ViewStates.Gone;
            chevron.Text = show ? "▾" : "▸";
        };
        features.AddView(Divider(6));
        AddSwitchRow(features, "Синхронизация буфера обмена",
            "Текст из буфера рядом появится в списке устройств.",
            session.Coordinator.ClipboardSyncEnabled, false, value =>
            {
                try
                {
                    session.Coordinator.SetClipboardSyncEnabled(value);
                    MainActivity.Notify(activity,
                        value ? "Синхронизация буфера включена." : "Синхронизация буфера выключена.",
                        value ? NoticeTone.Success : NoticeTone.Info);
                }
                catch (Exception ex)
                {
                    ShowToast("Не удалось сохранить буфер: " + ex.Message);
                }
            });
        features.AddView(Divider(8));
        AddSwitchRow(features, "Широковещательная рассылка",
            "Отправка файлов сразу всем доверенным устройствам.",
            session.Coordinator.BroadcastEnabled, false, value =>
            {
                try
                {
                    session.Coordinator.SetBroadcastEnabled(value);
                    MainActivity.Notify(activity,
                        value ? "Широковещательная рассылка включена." : "Широковещательная рассылка выключена.",
                        value ? NoticeTone.Success : NoticeTone.Info);
                }
                catch (Exception ex)
                {
                    ShowToast("Не удалось сохранить рассылку: " + ex.Message);
                }
            });
        features.AddView(Divider(8));
        AddSwitchRow(features, "Трансляция на ТВ",
            "Показывать экран со звуком или видео на телевизоре с приложением «Ryadom.Cast». Альфа-функция.",
            session.Coordinator.TvCastEnabled, false, value =>
            {
                try
                {
                    session.Coordinator.SetTvCastEnabled(value);
                    MainActivity.Notify(activity,
                        value ? "Трансляция на ТВ включена." : "Трансляция на ТВ выключена.",
                        value ? NoticeTone.Success : NoticeTone.Info);
                }
                catch (Exception ex)
                {
                    ShowToast("Не удалось сохранить настройку трансляции: " + ex.Message);
                }
            });
        features.AddView(Divider(8));
        var smbSwitch = AddSwitchRow(features, "Сетевая папка (SMB)",
            "Доступно только на компьютере с Windows.",
            false, false, _ => { });
        smbSwitch.Enabled = false;
        smbSwitch.Alpha = 0.5f;

        // Updates
        content.AddView(SectionTitle("ОБНОВЛЕНИЯ"));
        var updates = Ui.Card(activity, Ui.Surface, 16, 13, Ui.Line);
        content.AddView(updates, SectionParams());
        _versionText = Ui.Text(activity, $"Установлена версия {RyadomSession.AppVersion}", 13f, Ui.Ink, bold: true);
        updates.AddView(_versionText);
        _updateStatus = Ui.Text(activity, StatusText(), 11.5f, Ui.Muted);
        _updateStatus.SetPadding(0, Ui.Dp(activity, 3), 0, 0);
        updates.AddView(_updateStatus);
        var updateButtons = Ui.Row(activity);
        updateButtons.SetGravity(GravityFlags.End);
        _checkButton = Ui.SoftButton(activity, "Проверить обновления");
        _checkButton.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 12f);
        _checkButton.Click += async (_, _) =>
        {
            _checkButton.Enabled = false;
            _updateStatus.Text = "Проверяем обновления…";
            try
            {
                await session.CheckForUpdatesAsync();
            }
            catch
            {
            }

            activity.RunOnUiThread(() =>
            {
                _checkButton.Enabled = true;
                _updateStatus.Text = StatusText();
                UpdateReleaseButton();
            });
        };
        updateButtons.AddView(_checkButton);
        _releaseButton = Ui.PrimaryButton(activity, "Открыть релиз");
        _releaseButton.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 12f);
        _releaseButton.Click += (_, _) => _openRelease();
        var releaseParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { LeftMargin = Ui.Dp(activity, 8) };
        updateButtons.AddView(_releaseButton, releaseParams);
        updates.AddView(updateButtons, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Ui.Dp(activity, 9) });
        UpdateReleaseButton();

        // Exit
        content.AddView(SectionTitle("ДОПОЛНИТЕЛЬНО"));
        var exitCard = Ui.Card(activity, Ui.Surface, 16, 13, Ui.Line);
        content.AddView(exitCard, SectionParams());
        exitCard.AddView(Ui.Text(activity, "Выход из приложения", 13f, Ui.Ink, bold: true));
        var exitHint = Ui.Text(activity, "Приём файлов и уведомления будут остановлены.", 11.5f, Ui.Muted);
        exitHint.SetPadding(0, Ui.Dp(activity, 2), 0, 0);
        exitCard.AddView(exitHint);
        var exitButton = Ui.Button(activity, "Выйти", Ui.DangerSoft, Ui.Danger, 12.5f, 13, 8);
        exitButton.Click += (_, _) => ConfirmExit();
        exitCard.AddView(exitButton, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Ui.Dp(activity, 9) });

        Root = root;
    }

    private string StatusText()
    {
        if (_session.IsCheckingUpdates)
        {
            return "Проверяем обновления…";
        }

        if (_session.AvailableUpdate is { } release)
        {
            return $"Доступна версия {release.DisplayVersion}";
        }

        return _session.UpdateStatus;
    }

    private void UpdateReleaseButton()
    {
        _releaseButton.Visibility = _session.AvailableUpdate is null ? ViewStates.Gone : ViewStates.Visible;
    }

    private void ConfirmExit()
    {
        new AlertDialog.Builder(_activity)
            .SetTitle("Выйти из «Рядом»?")
            .SetMessage("Приём файлов и уведомления будут остановлены.")
            .SetPositiveButton("Выйти", (_, _) => _onExit())
            .SetNegativeButton("Отмена", (_, _) => { })
            .Show();
    }

    private TextView SectionTitle(string text)
    {
        var view = Ui.Text(_activity, text, 10.5f, Ui.Muted, medium: true);
        view.SetPadding(Ui.Dp(_activity, 4), 0, 0, 0);
        return view;
    }

    private LinearLayout.LayoutParams SectionParams() =>
        new(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(_activity, 7),
            BottomMargin = Ui.Dp(_activity, 4)
        };

    private View Divider(int margin)
    {
        var view = new View(_activity);
        view.SetBackgroundColor(Ui.Line);
        var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Math.Max(1, Ui.Dp(_activity, 0.7f)))
        {
            TopMargin = Ui.Dp(_activity, margin),
            BottomMargin = Ui.Dp(_activity, margin)
        };
        view.LayoutParameters = lp;
        return view;
    }

    private void AddTextRow(LinearLayout parent, string title, string? subtitle, string? value)
    {
        var row = Ui.Row(_activity);
        row.SetGravity(GravityFlags.CenterVertical);
        var text = Ui.Column(_activity);
        row.AddView(text, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        text.AddView(Ui.Text(_activity, title, 13f, Ui.Ink, bold: true));
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            var sub = Ui.Text(_activity, subtitle, 11f, Ui.Muted);
            sub.SetPadding(0, Ui.Dp(_activity, 2), 0, 0);
            text.AddView(sub);
        }

        if (!string.IsNullOrWhiteSpace(value))
        {
            var valueView = Ui.Text(_activity, value, 11.5f, Ui.Muted);
            valueView.SetSingleLine(true);
            valueView.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
            valueView.Gravity = GravityFlags.End;
            row.AddView(valueView, new LinearLayout.LayoutParams(
                Ui.Dp(_activity, 120), ViewGroup.LayoutParams.WrapContent));
        }

        parent.AddView(row, Ui.MatchWrap());
    }

    private Switch AddSwitchRow(
        LinearLayout parent,
        string title,
        string? subtitle,
        bool initial,
        bool isTrustedToggle,
        Action<bool> onChanged)
    {
        var row = Ui.Row(_activity);
        row.SetGravity(GravityFlags.CenterVertical);
        var text = Ui.Column(_activity);
        row.AddView(text, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        text.AddView(Ui.Text(_activity, title, 13f, Ui.Ink, bold: true));
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            var sub = Ui.Text(_activity, subtitle, 11f, Ui.Muted);
            sub.SetLineSpacing(0, 1.05f);
            sub.SetPadding(0, Ui.Dp(_activity, 2), 0, 0);
            text.AddView(sub);
        }

        var toggle = new Switch(_activity)
        {
            Checked = initial,
            ContentDescription = title
        };
        toggle.CheckedChange += (_, e) =>
        {
            if (_loading)
            {
                return;
            }

            try
            {
                onChanged(e.IsChecked);
            }
            catch (Exception ex)
            {
                toggle.Checked = initial;
                ShowToast("Не удалось сохранить настройку: " + ex.Message);
            }
        };
        row.AddView(toggle);
        parent.AddView(row, Ui.MatchWrap());
        return toggle;
    }

    private void RebuildTrusted()
    {
        _trustedContainer.RemoveAllViews();
        var trusted = _session.Coordinator.GetTrustedDevices()
            .ToDictionary(t => t.DeviceId, StringComparer.OrdinalIgnoreCase);
        var rows = new Dictionary<string, (string Id, string Name, bool Online, bool Trusted)>(StringComparer.OrdinalIgnoreCase);
        foreach (var peer in _session.Coordinator.GetPeers())
        {
            if (string.Equals(peer.Id, _session.Coordinator.DeviceId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            rows[peer.Id] = (peer.Id, peer.Name, peer.IsOnline, trusted.ContainsKey(peer.Id));
        }

        foreach (var device in trusted.Values)
        {
            if (!rows.ContainsKey(device.DeviceId))
            {
                rows[device.DeviceId] = (device.DeviceId, device.Name, false, true);
            }
        }

        if (rows.Count == 0)
        {
            var empty = Ui.Text(_activity, "Компьютеры появятся здесь, когда будут найдены в сети.", 11f, Ui.Muted);
            _trustedContainer.AddView(empty);
            return;
        }

        foreach (var item in rows.Values.OrderByDescending(r => r.Online).ThenByDescending(r => r.Trusted).ThenBy(r => r.Name))
        {
            var row = Ui.Row(_activity);
            row.SetGravity(GravityFlags.CenterVertical);
            var rowParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Ui.Dp(_activity, 7)
            };
            var text = Ui.Column(_activity);
            row.AddView(text, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
            text.AddView(Ui.Text(_activity, item.Name, 12.5f, Ui.Ink, bold: true));
            var details = item.Online ? "в сети" : item.Trusted ? "не в сети · сохранён в доверенных" : "не в сети";
            var detailsView = Ui.Text(_activity, details, 10.5f, Ui.Muted);
            detailsView.SetPadding(0, Ui.Dp(_activity, 2), 0, 0);
            text.AddView(detailsView);
            var toggle = new Switch(_activity)
            {
                Checked = item.Trusted,
                ContentDescription = "Доверять устройству " + item.Name
            };
            var id = item.Id;
            var name = item.Name;
            var wasTrusted = item.Trusted;
            toggle.CheckedChange += (_, e) =>
            {
                try
                {
                    _session.Coordinator.SetTrusted(id, name, e.IsChecked);
                }
                catch (Exception ex)
                {
                    toggle.Checked = wasTrusted;
                    ShowToast("Не удалось изменить доверие: " + ex.Message);
                }
            };
            row.AddView(toggle);
            _trustedContainer.AddView(row, rowParams);
        }
    }

    private void ShowToast(string message) =>
        MainActivity.Notify(_activity, message, NoticeTone.Error, true);
}
