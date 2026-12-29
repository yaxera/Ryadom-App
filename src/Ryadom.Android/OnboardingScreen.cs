using Android.App;
using Android.Views;
using Android.Widget;
using Ryadom.Core;

namespace Ryadom.Android;

internal sealed class OnboardingScreen
{
    private readonly Activity _activity;
    private readonly RyadomSession _session;
    private readonly Action _onDone;
    private readonly View[] _dots = new View[4];
    private readonly LinearLayout[] _panels = new LinearLayout[4];
    private readonly LinearLayout _contentHost;
    private readonly LinearLayout _footer;
    private readonly Button _back;
    private readonly Button _next;
    private readonly Button _skip;
    private EditText _nameEdit = null!;
    private Switch _discoverySwitch = null!;
    private Switch _clipboardSwitch = null!;
    private Switch _broadcastSwitch = null!;
    private Switch _smbSwitch = null!;
    private int _step;

    public View Root { get; }

    public OnboardingScreen(Activity activity, RyadomSession session, Action onDone)
    {
        _activity = activity;
        _session = session;
        _onDone = onDone;

        var root = Ui.Column(activity);
        root.SetBackgroundColor(Ui.Background);
        root.SetPadding(Ui.Dp(activity, 22), Ui.Dp(activity, 18), Ui.Dp(activity, 22), Ui.Dp(activity, 14));

        var top = Ui.Row(activity);
        top.SetGravity(GravityFlags.CenterVertical);
        var dots = Ui.Row(activity);
        dots.SetGravity(GravityFlags.CenterVertical);
        for (var i = 0; i < 4; i++)
        {
            var dot = new View(activity);
            dot.Background = Ui.Round(activity, Ui.Accent, 4);
            _dots[i] = dot;
            var lp = new LinearLayout.LayoutParams(Ui.Dp(activity, 7), Ui.Dp(activity, 7))
            {
                RightMargin = Ui.Dp(activity, 6)
            };
            dots.AddView(dot, lp);
        }

        top.AddView(dots, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        _skip = Ui.Button(activity, "Пропустить", global::Android.Graphics.Color.Transparent, Ui.Muted, 12.5f, 6, 4);
        _skip.Click += (_, _) => Skip();
        top.AddView(_skip);
        root.AddView(top, Ui.MatchWrap());

        _contentHost = new LinearLayout(activity) { Orientation = Orientation.Vertical };
        _contentHost.SetGravity(GravityFlags.CenterVertical);
        root.AddView(_contentHost, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, 0, 1f));

        var step1 = BuildStep1();
        var step2 = BuildStep2();
        var step3 = BuildStep3();
        var step4 = BuildStep4();
        _panels[0] = step1;
        _panels[1] = step2;
        _panels[2] = step3;
        _panels[3] = step4;
        foreach (var panel in _panels)
        {
            panel.Visibility = ViewStates.Gone;
            _contentHost.AddView(panel, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        }

        _footer = Ui.Row(activity);
        _back = Ui.Button(activity, "Назад", Ui.Surface, Ui.Ink, 14f, 14, 13);
        _back.Background = Ui.Round(activity, Ui.Surface, 14, Ui.Line, 1);
        _back.Click += (_, _) => GoBack();
        _footer.AddView(_back, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            RightMargin = Ui.Dp(activity, 9)
        });
        _next = Ui.PrimaryButton(activity, "Далее");
        _next.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 14f);
        _next.Click += (_, _) => GoNext();
        _footer.AddView(_next, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        root.AddView(_footer, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(activity, 10)
        });

        Root = root;
        ShowStep(0);
    }

    private LinearLayout BuildStep1()
    {
        var panel = Ui.Column(_activity);
        panel.SetGravity(GravityFlags.CenterHorizontal);
        var logo = new ImageView(_activity);
        logo.SetImageResource(Resource.Mipmap.icon);
        panel.AddView(logo, new LinearLayout.LayoutParams(Ui.Dp(_activity, 72), Ui.Dp(_activity, 72)));
        var title = Ui.Text(_activity, "Добро пожаловать в Рядом", 25f, Ui.Ink, bold: true);
        title.Gravity = GravityFlags.CenterHorizontal;
        panel.AddView(title, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(_activity, 16)
        });
        var line = Ui.Text(_activity, "Файлы и папки — между вашими устройствами, без облака и аккаунтов.", 13.5f, Ui.Muted);
        line.Gravity = GravityFlags.CenterHorizontal;
        line.SetLineSpacing(0, 1.15f);
        panel.AddView(line, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(_activity, 8)
        });
        return panel;
    }

    private LinearLayout BuildStep2()
    {
        var panel = Ui.Column(_activity);
        panel.AddView(Ui.Text(_activity, "Основные настройки", 25f, Ui.Ink, bold: true));
        var line = Ui.Text(_activity, "Имя и видимость в сети.", 13.5f, Ui.Muted);
        line.SetPadding(0, Ui.Dp(_activity, 7), 0, Ui.Dp(_activity, 6));
        panel.AddView(line);

        panel.AddView(Ui.Text(_activity, "Имя устройства", 11.5f, Ui.Muted, medium: true));
        _nameEdit = new EditText(_activity)
        {
            Text = _session.Coordinator.DisplayName,
            Hint = "Имя устройства"
        };
        _nameEdit.SetSingleLine(true);
        _nameEdit.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 13f);
        _nameEdit.SetTextColor(Ui.Ink);
        _nameEdit.SetHintTextColor(Ui.Subtle);
        _nameEdit.Background = Ui.Round(_activity, Ui.Surface, 13, Ui.Line, 1);
        _nameEdit.SetPadding(Ui.Dp(_activity, 12), Ui.Dp(_activity, 11), Ui.Dp(_activity, 12), Ui.Dp(_activity, 11));
        panel.AddView(_nameEdit, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(_activity, 5)
        });

        panel.AddView(Ui.Text(_activity, "Папка приёма", 11.5f, Ui.Muted, medium: true),
            new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Ui.Dp(_activity, 13)
            });
        var folderCard = Ui.Card(_activity, Ui.Surface, 13, 12, Ui.Line);
        folderCard.AddView(Ui.Text(_activity, "Каждый приём: выбранная вами папка", 12.5f, Ui.Muted));
        panel.AddView(folderCard, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(_activity, 5)
        });

        var discovery = Ui.Card(_activity, Ui.Surface, 13, 12, Ui.Line);
        _discoverySwitch = AddSwitchRow(discovery, "Разрешить находить меня",
            "Другие устройства в этой сети смогут увидеть вас в списке.",
            _session.Coordinator.AllowDiscovery);
        panel.AddView(discovery, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(_activity, 13)
        });
        return panel;
    }

    private LinearLayout BuildStep3()
    {
        var panel = Ui.Column(_activity);
        panel.AddView(Ui.Text(_activity, "Дополнительные функции", 25f, Ui.Ink, bold: true));
        var line = Ui.Text(_activity, "Можно включить позже в настройках.", 13.5f, Ui.Muted);
        line.SetPadding(0, Ui.Dp(_activity, 7), 0, Ui.Dp(_activity, 12));
        panel.AddView(line);

        _clipboardSwitch = AddFeature(panel, "📋", "Буфер обмена",
            "Быстро отправлять текст между устройствами рядом.", _session.Coordinator.ClipboardSyncEnabled);
        _broadcastSwitch = AddFeature(panel, "📡", "Рассылка на все устройства",
            "Один файл сразу всем доверенным устройствам.", _session.Coordinator.BroadcastEnabled);
        _smbSwitch = AddFeature(panel, "🗂", "Сетевая папка (SMB)",
            "Доступно только на компьютере с Windows.", false);
        _smbSwitch.Enabled = false;
        _smbSwitch.Alpha = 0.5f;
        return panel;
    }

    private LinearLayout BuildStep4()
    {
        var panel = Ui.Column(_activity);
        panel.SetGravity(GravityFlags.CenterHorizontal);
        var check = Ui.Text(_activity, "✓", 27f, Ui.Accent);
        check.Gravity = GravityFlags.Center;
        check.Background = Ui.Round(_activity, Ui.AccentSoft, 19);
        panel.AddView(check, new LinearLayout.LayoutParams(Ui.Dp(_activity, 62), Ui.Dp(_activity, 62)));
        var title = Ui.Text(_activity, "Готово", 25f, Ui.Ink, bold: true);
        title.Gravity = GravityFlags.CenterHorizontal;
        panel.AddView(title, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(_activity, 15)
        });
        var line = Ui.Text(_activity, "Рядом готово к работе. Другие устройства появятся в списке автоматически.", 13.5f, Ui.Muted);
        line.Gravity = GravityFlags.CenterHorizontal;
        line.SetLineSpacing(0, 1.15f);
        panel.AddView(line, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Ui.Dp(_activity, 8)
        });
        return panel;
    }

    private Switch AddSwitchRow(LinearLayout parent, string title, string? subtitle, bool initial)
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

        var toggle = new Switch(_activity) { Checked = initial, ContentDescription = title };
        row.AddView(toggle);
        parent.AddView(row, Ui.MatchWrap());
        return toggle;
    }

    private Switch AddFeature(LinearLayout panel, string glyph, string title, string desc, bool initial)
    {
        var card = Ui.Card(_activity, Ui.Surface, 15, 12, Ui.Line);
        card.Orientation = Orientation.Horizontal;
        card.SetGravity(GravityFlags.CenterVertical);
        var icon = Ui.Text(_activity, glyph, 18f, Ui.Accent);
        icon.Gravity = GravityFlags.Center;
        icon.Background = Ui.Round(_activity, Ui.AccentSoft, 12);
        card.AddView(icon, new LinearLayout.LayoutParams(Ui.Dp(_activity, 38), Ui.Dp(_activity, 38))
        {
            RightMargin = Ui.Dp(_activity, 11)
        });
        var text = Ui.Column(_activity);
        card.AddView(text, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        text.AddView(Ui.Text(_activity, title, 13f, Ui.Ink, bold: true));
        var descView = Ui.Text(_activity, desc, 11f, Ui.Muted);
        descView.SetLineSpacing(0, 1.1f);
        descView.SetPadding(0, Ui.Dp(_activity, 2), 0, 0);
        text.AddView(descView);
        var toggle = new Switch(_activity) { Checked = initial, ContentDescription = title };
        card.AddView(toggle);
        panel.AddView(card, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = Ui.Dp(_activity, 9)
        });
        return toggle;
    }

    private void ShowStep(int step)
    {
        _step = Math.Clamp(step, 0, 3);
        for (var i = 0; i < _panels.Length; i++)
        {
            _panels[i].Visibility = i == _step ? ViewStates.Visible : ViewStates.Gone;
            _dots[i].Background = Ui.Round(_activity, i == _step ? Ui.Accent : Ui.Line, 4);
            var lp = (LinearLayout.LayoutParams)_dots[i].LayoutParameters;
            lp.Width = Ui.Dp(_activity, i == _step ? 23 : 7);
            _dots[i].LayoutParameters = lp;
        }

        _skip.Visibility = _step == 0 ? ViewStates.Visible : ViewStates.Gone;
        _back.Visibility = _step is 1 or 2 ? ViewStates.Visible : ViewStates.Gone;
        _next.Text = _step == 3 ? "Открыть Рядом" : "Далее";
    }

    private void GoNext()
    {
        try
        {
            if (_step == 1)
            {
                _session.Coordinator.UpdateDisplayName(_nameEdit.Text ?? "");
                _session.Coordinator.SetAllowDiscovery(_discoverySwitch.Checked);
            }
            else if (_step == 2)
            {
                _session.Coordinator.SetClipboardSyncEnabled(_clipboardSwitch.Checked);
                _session.Coordinator.SetBroadcastEnabled(_broadcastSwitch.Checked);
                // SMB hosting is a Windows-only option; the Android switch is disabled.
            }
            else if (_step == 3)
            {
                _session.Coordinator.SetOnboardingCompleted(true);
                _onDone();
                return;
            }
        }
        catch (Exception ex)
        {
                    MainActivity.Notify(_activity, ex.Message, NoticeTone.Error, true);
            return;
        }

        ShowStep(_step + 1);
    }

    private void GoBack()
    {
        if (_step > 0)
        {
            ShowStep(_step - 1);
        }
    }

    private void Skip()
    {
        try
        {
            _session.Coordinator.SetOnboardingCompleted(true);
            _onDone();
        }
        catch (Exception ex)
        {
            MainActivity.Notify(_activity, "Не удалось сохранить настройки мастера: " + ex.Message,
                NoticeTone.Error, true);
        }
    }
}
