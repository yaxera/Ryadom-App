using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Ryadom.Core;

namespace Ryadom.App;

internal static class WhatsNewContent
{
    public static string Load(string version, AppLanguage language)
    {
        var resourceName = language == AppLanguage.Russian
            ? "Ryadom.App.Changelog.md"
            : "Ryadom.App.ChangelogEnglish.md";
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
            if (stream is null)
            {
                return Fallback(version, language);
            }

            using var reader = new StreamReader(stream, Encoding.UTF8);
            var text = reader.ReadToEnd().Replace("\r\n", "\n").Replace('\r', '\n');
            var lines = text.Split('\n');
            var prefix = $"## [{version}]";
            var start = Array.FindIndex(lines, line => line.StartsWith(prefix, StringComparison.Ordinal));
            if (start < 0)
            {
                return Fallback(version, language);
            }

            start++;
            var end = start;
            while (end < lines.Length && !lines[end].StartsWith("## [", StringComparison.Ordinal))
            {
                end++;
            }

            var body = string.Join("\n", lines[start..end]).Trim();
            body = ToPlainText(body);
            return string.IsNullOrWhiteSpace(body) ? Fallback(version, language) : body;
        }
        catch
        {
            return Fallback(version, language);
        }
    }

    private static string ToPlainText(string markdown)
    {
        markdown = Regex.Replace(markdown, @"\[([^\]]+)\]\([^)]+\)", "$1");
        markdown = markdown.Replace("**", "").Replace("`", "");
        var result = new List<string>();
        foreach (var rawLine in markdown.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                if (result.Count > 0)
                {
                    result.Add("");
                }

                result.Add(line[4..]);
            }
            else if (line.StartsWith("- ", StringComparison.Ordinal))
            {
                result.Add("• " + line[2..]);
            }
            else
            {
                result.Add(line);
            }
        }

        var normalized = string.Join("\n", result);
        normalized = Regex.Replace(normalized, @"\n{3,}", "\n\n");
        return normalized.Trim();
    }

    private static string Fallback(string version, AppLanguage language) =>
        language == AppLanguage.Russian
            ? $"Установлена версия {version}."
            : $"Version {version} is installed.";
}
