using Android.Animation;
using Android.App;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Views.Animations;
using Android.Widget;
using Ryadom.Core;

namespace Ryadom.Android;

internal enum NoticeTone
{
    Info,
    Success,
    Warning,
    Error
}

/// <summary>
/// Animated in-app notices and the bottom transfer status bar. The overlay lives on the
/// activity root, so notices stay consistent across the main, history, settings and onboarding screens.
/// </summary>
internal sealed class AppOverlayHost : IDisposable
{
    private readonly Activity _activity;
    private readonly FrameLayout _layer;
    private readonly Handler _handler;
    private readonly Java.Lang.Runnable _hideNoticeAction;
    private readonly LinearLayout _noticeCard;
    private TextView _noticeIcon = null!;
    private TextView _noticeText = null!;
    private readonly LinearLayout _transferCard;
    private TextView _transferIcon = null!;
    private TextView _transferTitle = null!;
    private TextView _transferSubtitle = null!;
    private TextView _transferPercent = null!;
    private ProgressBar _transferProgress = null!;
    private ObjectAnimator? _transferAnimator;
    private bool _noticeVisible;
    private bool _transferVisible;
    private bool _disposed;

    public AppOverlayHost(Activity activity, FrameLayout host)
    {
        _activity = activity;
        _handler = new Handler(Looper.MainLooper!);
        _layer = new FrameLayout(activity)
        {
            Clickable = false,
            Focusable = false
        };
        _layer.SetClipChildren(false);

        _transferCard = BuildTransferCard();
        var transferParams = new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            Gravity = GravityFlags.Bottom | GravityFlags.CenterHorizontal,
            LeftMargin = Dp(14),
            RightMargin = Dp(14),
            BottomMargin = Dp(18)
        };
        _layer.AddView(_transferCard, transferParams);

        _noticeCard = BuildNoticeCard();
        var noticeParams = new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            Gravity = GravityFlags.Bottom | GravityFlags.CenterHorizontal,
            LeftMargin = Dp(14),
            RightMargin = Dp(14),
            BottomMargin = Dp(18)
        };
        _layer.AddView(_noticeCard, noticeParams);

        host.AddView(_layer, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _hideNoticeAction = new Java.Lang.Runnable(HideNoticeAnimated);
    }

    private LinearLayout BuildNoticeCard()
    {
        var card = new LinearLayout(_activity)
        {
            Orientation = Orientation.Horizontal,
            Visibility = ViewStates.Gone,
            Alpha = 0f,
            Clickable = true,
            Elevation = Dp(10)
        };
        card.SetGravity(GravityFlags.CenterVertical);
        card.Background = Ui.Round(_activity, Ui.Surface, 20, Ui.Line, 1);
        card.SetPadding(Dp(13), Dp(10), Dp(6), Dp(10));
        card.Click += (_, _) => HideNoticeAnimated();

        _noticeIcon = Ui.Text(_activity, "i", 14f, Ui.Accent, bold: true);
        _noticeIcon.Gravity = GravityFlags.Center;
        _noticeIcon.Background = Ui.Round(_activity, Ui.AccentSoft, 11);
        card.AddView(_noticeIcon, new LinearLayout.LayoutParams(Dp(32), Dp(32))
        {
            RightMargin = Dp(10)
        });

        _noticeText = Ui.Text(_activity, "", 13f, Ui.Ink);
        _noticeText.SetLineSpacing(0, 1.10f);
        _noticeText.SetMaxLines(7);
        _noticeText.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
        card.AddView(_noticeText, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            TopMargin = Dp(1)
        });

        var close = Ui.Button(_activity, "×", Color.Transparent, Ui.Muted, 15f, 8, 5);
        close.ContentDescription = "Скрыть уведомление";
        close.Click += (_, _) => HideNoticeAnimated();
        card.AddView(close, new LinearLayout.LayoutParams(Dp(38), Dp(38))
        {
            LeftMargin = Dp(4)
        });
        return card;
    }

    private LinearLayout BuildTransferCard()
    {
        var card = new LinearLayout(_activity)
        {
            Orientation = Orientation.Vertical,
            Visibility = ViewStates.Gone,
            Alpha = 0f,
            Elevation = Dp(12),
            Clickable = true
        };
        card.Background = Ui.Round(_activity, Color.ParseColor("#123D30"), 22,
            Color.ParseColor("#2E6A55"), 1);
        card.SetPadding(Dp(16), Dp(12), Dp(16), Dp(13));

        var row = Ui.Row(_activity);
        row.SetGravity(GravityFlags.CenterVertical);
        _transferIcon = Ui.Text(_activity, "⇅", 18f, Color.ParseColor("#BDF5D9"), bold: true);
        _transferIcon.Gravity = GravityFlags.Center;
        _transferIcon.Background = Ui.Round(_activity, Color.ParseColor("#1F5543"), 13);
        row.AddView(_transferIcon, new LinearLayout.LayoutParams(Dp(40), Dp(40))
        {
            RightMargin = Dp(11)
        });

        var text = Ui.Column(_activity);
        row.AddView(text, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        _transferTitle = Ui.Text(_activity, "Передача файлов", 13.5f, Color.ParseColor("#F4FBF7"), bold: true);
        _transferTitle.SetSingleLine(true);
        _transferTitle.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
        text.AddView(_transferTitle);
        _transferSubtitle = Ui.Text(_activity, "", 11.5f, Color.ParseColor("#B6D6C7"));
        _transferSubtitle.SetSingleLine(true);
        _transferSubtitle.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
        _transferSubtitle.SetPadding(0, Dp(2), 0, 0);
        text.AddView(_transferSubtitle);

        _transferPercent = Ui.Text(_activity, "", 13f, Color.ParseColor("#BDF5D9"), bold: true);
        row.AddView(_transferPercent, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            LeftMargin = Dp(8)
        });
        card.AddView(row, Ui.MatchWrap());

        _transferProgress = new ProgressBar(_activity, null,
            global::Android.Resource.Attribute.ProgressBarStyleHorizontal)
        {
            Max = 1000,
            Progress = 0
        };
        _transferProgress.ProgressTintList =
            global::Android.Content.Res.ColorStateList.ValueOf(Color.ParseColor("#A7F3D4"));
        _transferProgress.ProgressBackgroundTintList =
            global::Android.Content.Res.ColorStateList.ValueOf(Color.ParseColor("#275D4B"));
        card.AddView(_transferProgress, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, Dp(6))
        {
            TopMargin = Dp(11)
        });
        return card;
    }

    public void ShowNotice(string message, NoticeTone tone = NoticeTone.Info, bool longDuration = false)
    {
        if (_disposed || string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        if (Looper.MyLooper() != Looper.MainLooper)
        {
            _activity.RunOnUiThread(() => ShowNotice(message, tone, longDuration));
            return;
        }

        var (background, foreground, glyph) = tone switch
        {
            NoticeTone.Success => (Ui.AccentSoft, Ui.Success, "✓"),
            NoticeTone.Warning => (Ui.WarmSoft, Ui.Warm, "!"),
            NoticeTone.Error => (Ui.DangerSoft, Ui.Danger, "×"),
            _ => (Ui.AccentSoft, Ui.Accent, "i")
        };
        _noticeIcon.Background = Ui.Round(_activity, background, 11);
        _noticeIcon.SetTextColor(foreground);
        _noticeIcon.Text = glyph;
        _noticeText.Text = message;
        _handler.RemoveCallbacks(_hideNoticeAction);

        if (!_noticeVisible)
        {
            _noticeVisible = true;
            _noticeCard.Animate().Cancel();
            _noticeCard.Visibility = ViewStates.Visible;
            _noticeCard.Alpha = 0f;
            _noticeCard.TranslationY = NoticeShiftPx() + Dp(72);
            _noticeCard.Animate()
                .Alpha(1f)
                .TranslationY(NoticeShiftPx())
                .SetDuration(280)
                .SetInterpolator(new DecelerateInterpolator(1.5f))
                .Start();
        }

        _handler.PostDelayed(_hideNoticeAction, longDuration ? 4800 : 3000);
    }

    private void HideNoticeAnimated()
    {
        _handler.RemoveCallbacks(_hideNoticeAction);
        if (!_noticeVisible)
        {
            return;
        }

        _noticeVisible = false;
        _noticeCard.Animate().Cancel();
        _noticeCard.Animate()
            .Alpha(0f)
            .TranslationY(NoticeShiftPx() + Dp(56))
            .SetDuration(220)
            .SetInterpolator(new AccelerateInterpolator(1.4f))
            .WithEndAction(new Java.Lang.Runnable(() =>
            {
                if (!_noticeVisible)
                {
                    _noticeCard.Visibility = ViewStates.Gone;
                }
            }))
            .Start();
    }

    public void UpdateTransfers(IReadOnlyList<TransferSnapshot>? snapshots)
    {
        if (_disposed)
        {
            return;
        }

        var active = snapshots?
            .Where(t => t.Status is TransferStatus.Waiting or TransferStatus.Active)
            .ToList() ?? new List<TransferSnapshot>();
        if (active.Count == 0)
        {
            HideTransferBar();
            return;
        }

        var waiting = active.All(t => t.Status == TransferStatus.Waiting);
        long total = 0;
        long done = 0;
        foreach (var transfer in active)
        {
            var size = Math.Max(0, transfer.TotalBytes);
            total += size;
            done += Math.Clamp(transfer.BytesTransferred, 0, size);
        }

        var percent = total > 0 ? Math.Clamp(done * 100.0 / total, 0, 100) : 0;
        if (active.Count == 1)
        {
            var transfer = active[0];
            _transferTitle.Text = transfer.Direction == TransferDirection.Outgoing
                ? "Отправка файлов"
                : "Получение файлов";
            _transferSubtitle.Text = waiting
                ? $"Ожидание подтверждения · {transfer.PeerName}"
                : $"{transfer.PeerName} · {Ui.FormatFiles(transfer.Files.Count)}";
        }
        else
        {
            _transferTitle.Text = "Передача файлов";
            _transferSubtitle.Text = waiting
                ? $"Ожидание подтверждения · {Ui.FormatDevices(active.Count)}"
                : $"Активные передачи: {active.Count}";
        }

        _transferPercent.Text = waiting ? "" : $"{Math.Floor(percent):0}%";
        var targetProgress = (int)Math.Round((waiting ? 0 : percent) * 10);
        if (!_transferVisible)
        {
            _transferProgress.Progress = targetProgress;
            ShowTransferBar();
        }
        else
        {
            _transferAnimator?.Cancel();
            _transferAnimator = ObjectAnimator.OfInt(_transferProgress, "progress",
                _transferProgress.Progress, targetProgress);
            _transferAnimator.SetDuration(180);
            _transferAnimator.SetInterpolator(new DecelerateInterpolator(1.4f));
            _transferAnimator.Start();
        }
    }

    private void ShowTransferBar()
    {
        if (_transferVisible)
        {
            return;
        }

        _transferVisible = true;
        _transferCard.Animate().Cancel();
        _transferCard.Visibility = ViewStates.Visible;
        _transferCard.Alpha = 0f;
        _transferCard.TranslationY = Dp(108);
        _transferCard.Animate()
            .Alpha(1f)
            .TranslationY(0f)
            .SetDuration(320)
            .SetInterpolator(new DecelerateInterpolator(1.5f))
            .Start();
        _transferCard.Post(() =>
        {
            if (_transferVisible)
            {
                AnimateNoticeOffset();
            }
        });
    }

    private void HideTransferBar()
    {
        if (!_transferVisible)
        {
            return;
        }

        _transferVisible = false;
        _transferAnimator?.Cancel();
        _transferCard.Animate().Cancel();
        _transferCard.Animate()
            .Alpha(0f)
            .TranslationY(Dp(96))
            .SetDuration(220)
            .SetInterpolator(new AccelerateInterpolator(1.4f))
            .WithEndAction(new Java.Lang.Runnable(() =>
            {
                if (!_transferVisible)
                {
                    _transferCard.Visibility = ViewStates.Gone;
                }
            }))
            .Start();
        AnimateNoticeOffset();
    }

    private void AnimateNoticeOffset()
    {
        if (!_noticeVisible)
        {
            return;
        }

        _noticeCard.Animate().Cancel();
        _noticeCard.Alpha = 1f;
        _noticeCard.Animate()
            .TranslationY(NoticeShiftPx())
            .SetDuration(240)
            .SetInterpolator(new DecelerateInterpolator(1.4f))
            .Start();
    }

    private float NoticeShiftPx()
    {
        if (!_transferVisible || _transferCard.Height <= 0)
        {
            return 0f;
        }

        return -(_transferCard.Height + Dp(10));
    }

    private int Dp(int value) => Ui.Dp(_activity, value);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _handler.RemoveCallbacks(_hideNoticeAction);
        _transferAnimator?.Cancel();
        _noticeCard.Animate().Cancel();
        _transferCard.Animate().Cancel();
    }
}
