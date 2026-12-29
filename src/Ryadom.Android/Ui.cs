using System.Globalization;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Util;
using Android.Views;
using Android.Widget;
using Ryadom.Core;
using Path = System.IO.Path;

namespace Ryadom.Android;

internal static class Ui
{
    public static readonly Color Ink = Color.ParseColor("#1E2A24")!;
    public static readonly Color Muted = Color.ParseColor("#68736C")!;
    public static readonly Color Subtle = Color.ParseColor("#8E9992")!;
    public static readonly Color Accent = Color.ParseColor("#17644C")!;
    public static readonly Color AccentDark = Color.ParseColor("#0F4D3B")!;
    public static readonly Color AccentSoft = Color.ParseColor("#E3F1E9")!;
    public static readonly Color Background = Color.ParseColor("#F4F2EC")!;
    public static readonly Color Surface = Color.ParseColor("#FFFDF8")!;
    public static readonly Color Quiet = Color.ParseColor("#F7F4EE")!;
    public static readonly Color Line = Color.ParseColor("#E8E4DA")!;
    public static readonly Color White = Color.White;
    public static readonly Color Success = Color.ParseColor("#157A53")!;
    public static readonly Color Danger = Color.ParseColor("#B34A3C")!;
    public static readonly Color DangerSoft = Color.ParseColor("#F7E4DF")!;
    public static readonly Color Warm = Color.ParseColor("#A66E26")!;
    public static readonly Color WarmSoft = Color.ParseColor("#F5E9D8")!;

    public static int Dp(Context context, float value) =>
        (int)Math.Round(value * context.Resources!.DisplayMetrics!.Density);

    public static GradientDrawable Round(Context context, Color fill, float radiusDp,
        Color? stroke = null, float strokeDp = 1)
    {
        var drawable = new GradientDrawable();
        drawable.SetShape(ShapeType.Rectangle);
        drawable.SetColor(fill);
        drawable.SetCornerRadius(Dp(context, radiusDp));
        if (stroke is not null)
        {
            drawable.SetStroke(Math.Max(1, Dp(context, strokeDp)), stroke.Value);
        }

        return drawable;
    }

    public static GradientDrawable Sheet(Context context, Color fill, float radiusDp)
    {
        var drawable = new GradientDrawable();
        drawable.SetShape(ShapeType.Rectangle);
        drawable.SetColor(fill);
        var r = (float)Dp(context, radiusDp);
        drawable.SetCornerRadii(new[] { r, r, r, r, 0, 0, 0, 0 });
        return drawable;
    }

    public static TextView Text(Context context, string text, float sp, Color color,
        bool bold = false, bool medium = false)
    {
        var view = new TextView(context);
        view.Text = text;
        view.SetTextSize(ComplexUnitType.Sp, sp);
        view.SetTextColor(color);
        view.SetIncludeFontPadding(false);
        if (bold)
        {
            view.SetTypeface(Typeface.Create("sans-serif", TypefaceStyle.Bold), TypefaceStyle.Bold);
        }
        else if (medium)
        {
            view.SetTypeface(Typeface.Create("sans-serif-medium", TypefaceStyle.Normal), TypefaceStyle.Normal);
        }
        else
        {
            view.SetTypeface(Typeface.Create("sans-serif", TypefaceStyle.Normal), TypefaceStyle.Normal);
        }

        return view;
    }

    public static LinearLayout Column(Context context)
    {
        var layout = new LinearLayout(context) { Orientation = Orientation.Vertical };
        return layout;
    }

    public static LinearLayout Row(Context context)
    {
        var layout = new LinearLayout(context) { Orientation = Orientation.Horizontal };
        return layout;
    }

    public static LinearLayout Card(Context context, Color? fill = null, float radiusDp = 18,
        float paddingDp = 16, Color? stroke = null)
    {
        var card = Column(context);
        card.Background = Round(context, fill ?? Surface, radiusDp, stroke);
        var p = Dp(context, paddingDp);
        card.SetPadding(p, p, p, p);
        return card;
    }

    public static Button Button(Context context, string text, Color fill, Color foreground,
        float fontSize = 13.5f, float padH = 14, float padV = 9)
    {
        var button = new Button(context);
        button.Text = text;
        button.SetAllCaps(false);
        button.SetTextSize(ComplexUnitType.Sp, fontSize);
        button.SetTextColor(foreground);
        button.SetTypeface(Typeface.Create("sans-serif-medium", TypefaceStyle.Normal), TypefaceStyle.Normal);
        button.Background = Round(context, fill, 13);
        button.SetMinHeight(0);
        button.SetMinimumHeight(0);
        button.SetMinWidth(0);
        button.SetMinimumWidth(0);
        button.SetIncludeFontPadding(false);
        button.SetPadding(Dp(context, padH), Dp(context, padV), Dp(context, padH), Dp(context, padV));
        button.Gravity = GravityFlags.Center;
        button.Elevation = 0;
        return button;
    }

    public static Button PrimaryButton(Context context, string text) =>
        Button(context, text, Accent, White);

    public static Button SoftButton(Context context, string text) =>
        Button(context, text, AccentSoft, Accent);

    public static Button QuietButton(Context context, string text) =>
        Button(context, text, Quiet, Ink, 12.5f, 10, 7);

    public static Button LinkButton(Context context, string text) =>
        Button(context, text, Color.Transparent, Accent, 13f, 4, 2);

    public static void SetEnabled(Button button, bool enabled)
    {
        button.Enabled = enabled;
        button.Alpha = enabled ? 1f : 0.42f;
    }

    public static LinearLayout.LayoutParams Lp(int width, int height, float weight = 0, int margin = 0)
    {
        var layoutParams = new LinearLayout.LayoutParams(width, height);
        if (weight > 0)
        {
            layoutParams.Weight = weight;
        }
        if (margin != 0)
        {
            layoutParams.SetMargins(margin, margin, margin, margin);
        }

        return layoutParams;
    }

    public static LinearLayout.LayoutParams MatchWrap(int margin = 0) =>
        Lp(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent, 0, margin);

    public static LinearLayout.LayoutParams WrapWrap(int margin = 0) =>
        Lp(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent, 0, margin);

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} Б";
        }

        string[] units = { "КБ", "МБ", "ГБ", "ТБ" };
        var value = bytes / 1024d;
        var index = 0;
        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }

        var format = value >= 100 ? "0" : value >= 10 ? "0.#" : "0.#";
        return value.ToString(format, CultureInfo.GetCultureInfo("ru-RU")) + " " + units[index];
    }

    public static string FilesWord(int count)
    {
        var mod10 = count % 10;
        var mod100 = count % 100;
        if (mod10 == 1 && mod100 != 11)
        {
            return "файл";
        }

        if (mod10 is >= 2 and <= 4 && mod100 is < 12 or > 14)
        {
            return "файла";
        }

        return "файлов";
    }

    public static string FormatFiles(int count) => $"{count} {FilesWord(count)}";

    public static string DevicesWord(int count)
    {
        var mod10 = count % 10;
        var mod100 = count % 100;
        if (mod10 == 1 && mod100 != 11)
        {
            return "устройство";
        }

        if (mod10 is >= 2 and <= 4 && mod100 is < 12 or > 14)
        {
            return "устройства";
        }

        return "устройств";
    }

    public static string FormatDevices(int count) => $"{count} {DevicesWord(count)}";

    public static string DeviceTypeLabel(string? deviceType)
    {
        var normalized = DeviceKinds.Normalize(deviceType);
        return normalized switch
        {
            DeviceKinds.Phone => "Телефон",
            DeviceKinds.Laptop => "Ноутбук",
            DeviceKinds.Tv => "Телевизор",
            _ => "Компьютер"
        };
    }

    public static string DeviceEmoji(string? deviceType)
    {
        var normalized = DeviceKinds.Normalize(deviceType);
        return normalized switch
        {
            DeviceKinds.Phone => "📱",
            DeviceKinds.Laptop => "💻",
            DeviceKinds.Tv => "📺",
            _ => "🖥"
        };
    }

    public static string HistoryTime(DateTimeOffset utc)
    {
        var local = utc.ToLocalTime();
        var today = DateTimeOffset.Now.Date;
        if (local.Date == today)
        {
            return "сегодня, " + local.ToString("HH:mm", CultureInfo.GetCultureInfo("ru-RU"));
        }

        if (local.Date == today.AddDays(-1))
        {
            return "вчера, " + local.ToString("HH:mm", CultureInfo.GetCultureInfo("ru-RU"));
        }

        return local.ToString("dd.MM.yyyy, HH:mm", CultureInfo.GetCultureInfo("ru-RU"));
    }

    public static string Time(DateTimeOffset utc) => utc.ToLocalTime().ToString("HH:mm", CultureInfo.GetCultureInfo("ru-RU"));

    public static string FolderName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "Рядом";
        }

        return Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
    }

    public static Color WithAlpha(Color color, byte alpha) => new Color(alpha, color.R, color.G, color.B);
}
