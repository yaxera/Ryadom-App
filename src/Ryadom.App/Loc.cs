using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ryadom.Core;

namespace Ryadom.App;

/// <summary>
/// Small dictionary-based localization layer for the Windows UI.
/// Russian strings remain the keys in the source; English is applied when
/// the selected interface language is English. Android keeps its own Russian UI.
/// </summary>
internal static class Loc
{
    public static AppLanguage Current { get; private set; } = AppLanguage.English;
    public static bool IsEnglish => Current == AppLanguage.English;

    private static readonly Dictionary<string, string> Exact = new(StringComparer.Ordinal);
    private static readonly List<(string Russian, string English, Regex Pattern)> Templates = new();
    private static readonly List<(string Russian, string English)> Prefixes = new();

    static Loc()
    {
        Load();
    }

    public static void Initialize(AppLanguage language)
    {
        Current = language;
    }

    private static void Load()
    {
        using var stream = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("Ryadom.App.LocalizationEnglish.json")
            ?? throw new InvalidOperationException("LocalizationEnglish.json resource not found.");
        using var document = JsonDocument.Parse(stream);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            var russian = property.Name;
            var english = property.Value.GetString() ?? russian;
            Add(russian, english);
        }

        Templates.Sort((a, b) => b.Russian.Length.CompareTo(a.Russian.Length));
        Prefixes.Sort((a, b) => b.Russian.Length.CompareTo(a.Russian.Length));
    }

    private static void Add(string russian, string english)
    {
        if (Regex.IsMatch(russian, @"\{\d+\}"))
        {
            var pattern = "^";
            foreach (var part in Regex.Split(russian, @"(\{\d+\})"))
            {
                if (Regex.IsMatch(part, @"^\{\d+\}$"))
                {
                    pattern += "(.+?)";
                }
                else
                {
                    pattern += Regex.Escape(part);
                }
            }

            pattern += "$";
            Templates.Add((russian, english,
                new Regex(pattern, RegexOptions.Singleline | RegexOptions.CultureInvariant | RegexOptions.Compiled)));
            return;
        }

        Exact[russian] = english;
        if (russian.Length > 0 && (char.IsWhiteSpace(russian[^1]) || russian.EndsWith(": ", StringComparison.Ordinal)))
        {
            Prefixes.Add((russian, english));
        }
    }

    public static string T(string? text) => Translate(text, 0);

    public static string Translate(string? input, int depth = 0)
    {
        if (string.IsNullOrEmpty(input) || Current != AppLanguage.English || depth > 8 || !HasCyrillic(input))
        {
            return input ?? "";
        }

        if (Exact.TryGetValue(input, out var exact))
        {
            return exact;
        }

        foreach (var template in Templates)
        {
            var match = template.Pattern.Match(input);
            if (!match.Success)
            {
                continue;
            }

            var arguments = new object[match.Groups.Count - 1];
            for (var i = 1; i < match.Groups.Count; i++)
            {
                arguments[i - 1] = match.Groups[i].Value;
            }

            try
            {
                return string.Format(CultureInfo.InvariantCulture, template.English, arguments);
            }
            catch (FormatException)
            {
                return input;
            }
        }

        foreach (var prefix in Prefixes)
        {
            if (input.StartsWith(prefix.Russian, StringComparison.Ordinal))
            {
                var rest = input[prefix.Russian.Length..];
                return prefix.English + Translate(rest, depth + 1);
            }
        }

        return input;
    }

    private static bool HasCyrillic(string input)
    {
        foreach (var ch in input)
        {
            if (ch is >= '\u0400' and <= '\u04FF' || ch == '\u0451' || ch == '\u0401')
            {
                return true;
            }
        }

        return false;
    }
}
