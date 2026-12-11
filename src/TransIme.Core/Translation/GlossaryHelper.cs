using System.Text.RegularExpressions;

namespace TransIme.Core.Translation;

public sealed record GlossaryEntry(string Source, string Target);

/// <summary>
/// Parses user-defined proper-noun / domain glossaries (e.g. "反重力 -> Antigravity" or "豆包 = Doubao")
/// and protects terms across offline NMT, Azure, and LLM translation providers.
/// Also strips LLM reasoning tags (&lt;think&gt;...&lt;/think&gt;) and stray outer quotes.
/// </summary>
public static partial class GlossaryHelper
{
    [GeneratedRegex(@"<think>[\s\S]*?</think>", RegexOptions.IgnoreCase)]
    private static partial Regex ThinkTagRegex();

    public static IReadOnlyList<GlossaryEntry> Parse(string? glossaryText)
    {
        if (string.IsNullOrWhiteSpace(glossaryText)) return [];

        var list = new List<GlossaryEntry>();
        foreach (string rawLine in glossaryText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#') || line.StartsWith("//")) continue;

            string[] parts;
            if (line.Contains("->")) parts = line.Split("->", 2);
            else if (line.Contains("=>")) parts = line.Split("=>", 2);
            else if (line.Contains('=')) parts = line.Split('=', 2);
            else if (line.Contains('\t')) parts = line.Split('\t', 2);
            else continue;

            string src = parts[0].Trim();
            string dst = parts[1].Trim();
            if (!string.IsNullOrEmpty(src) && !string.IsNullOrEmpty(dst))
            {
                list.Add(new GlossaryEntry(src, dst));
            }
        }

        // Longest source terms first so multi-word phrases match before substrings
        return list.OrderByDescending(e => e.Source.Length).ToList();
    }

    public static (string ProtectedText, List<(string Token, string Target)> Map) ProtectTerms(
        string sourceText,
        IReadOnlyList<GlossaryEntry> entries)
    {
        if (string.IsNullOrEmpty(sourceText) || entries.Count == 0)
        {
            return (sourceText, []);
        }

        string text = sourceText;
        var map = new List<(string Token, string Target)>();
        int idx = 0;

        foreach (var entry in entries)
        {
            if (text.Contains(entry.Source, StringComparison.OrdinalIgnoreCase))
            {
                string token = $"XTERM{idx++}X";
                text = Regex.Replace(text, Regex.Escape(entry.Source), token, RegexOptions.IgnoreCase);
                map.Add((token, entry.Target));
            }
        }

        return (text, map);
    }

    public static string RestoreTerms(string translatedText, List<(string Token, string Target)> map)
    {
        if (string.IsNullOrEmpty(translatedText) || map.Count == 0) return translatedText;

        string result = translatedText;
        foreach (var (token, target) in map)
        {
            string literalTarget = target;
            result = Regex.Replace(result, Regex.Escape(token), _ => literalTarget, RegexOptions.IgnoreCase);
        }
        return result;
    }

    public static string CleanLlmOutput(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;

        // Remove reasoning model <think>...</think> blocks (DeepSeek-R1, QwQ, Qwen3, etc.)
        string cleaned = ThinkTagRegex().Replace(raw, string.Empty).Trim();

        // Strip matching stray outer quotes if the model wrapped the entire translation
        if (cleaned.Length >= 2)
        {
            bool pairedDouble = cleaned[0] == '"' && cleaned[^1] == '"';
            bool pairedCjk = cleaned[0] == '“' && cleaned[^1] == '”';
            if (pairedDouble || pairedCjk)
            {
                cleaned = cleaned[1..^1].Trim();
            }
        }

        return cleaned;
    }
}
