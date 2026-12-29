using System.Globalization;
using System.Windows.Media;

namespace Ryadom.App;

internal static class UiText
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public static string Plural(int count, string one, string few, string many)
    {
        var mod100 = Math.Abs(count) % 100;
        var mod10 = Math.Abs(count) % 10;
        if (mod100 is >= 11 and <= 14)
        {
            return many;
        }

        return mod10 switch
        {
            1 => one,
            2 or 3 or 4 => few,
            _ => many
        };
    }

    public static string Files(int count) =>
        Loc.IsEnglish
            ? Math.Abs(count) == 1 ? "file" : "files"
            : Plural(count, "файл", "файла", "файлов");

    public static string Devices(int count) =>
        Loc.IsEnglish
            ? Math.Abs(count) == 1 ? "device" : "devices"
            : Plural(count, "устройство", "устройства", "устройств");

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{Math.Max(0, bytes)} {(Loc.IsEnglish ? "B" : "Б")}";
        }

        var value = (double)bytes;
        var units = Loc.IsEnglish
            ? new[] { "KB", "MB", "GB", "TB" }
            : new[] { "КБ", "МБ", "ГБ", "ТБ" };
        var unitIndex = -1;
        do
        {
            value /= 1024;
            unitIndex++;
        }
        while (value >= 1024 && unitIndex < units.Length - 1);

        var format = value >= 100 ? "0" : "0.#";
        return $"{value.ToString(format, Loc.IsEnglish ? CultureInfo.GetCultureInfo("en-US") : Ru)} {units[unitIndex]}";
    }

    public static string FolderName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "";
        }

        try
        {
            var trimmed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var name = Path.GetFileName(trimmed);
            return string.IsNullOrWhiteSpace(name) ? trimmed : name;
        }
        catch
        {
            return path;
        }
    }

    public static string ShortTime(DateTimeOffset utc) =>
        utc.ToLocalTime().ToString("HH:mm", Ru);

    public static string LastContact(DateTimeOffset utc)
    {
        var local = utc.ToLocalTime();
        var today = DateTimeOffset.Now.Date;
        if (local.Date == today)
        {
            return Loc.IsEnglish ? $"today, {local:HH:mm}" : $"сегодня, {local:HH:mm}";
        }

        if (local.Date == today.AddDays(-1))
        {
            return Loc.IsEnglish ? $"yesterday, {local:HH:mm}" : $"вчера, {local:HH:mm}";
        }

        return local.ToString("dd.MM.yyyy, HH:mm", Ru);
    }
}

internal static class UiPalette
{
    public static readonly Brush Accent = Make("#17644C");
    public static readonly Brush AccentSoft = Make("#E3F1E9");
    public static readonly Brush Success = Make("#197A59");
    public static readonly Brush Warm = Make("#B87924");
    public static readonly Brush WarmSoft = Make("#FBF1DD");
    public static readonly Brush Danger = Make("#B54842");
    public static readonly Brush DangerSoft = Make("#FBE9E6");
    public static readonly Brush QuietSurface = Make("#F7F7F3");
    public static readonly Brush NeutralSoft = Make("#ECEFEA");
    public static readonly Brush Ink = Make("#19231D");
    public static readonly Brush Muted = Make("#68756D");
    public static readonly Brush Subtle = Make("#909B94");
    public static readonly Brush Surface = Make("#FFFFFF");
    public static readonly Brush Line = Make("#E5E3DB");
    public static readonly Brush AccentSoftStrong = Make("#CDE7DA");

    private static Brush Make(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}
