using System.Text;

namespace TransIme.Core.Translation;

public enum CodeNamingStyle
{
    Original = 0,
    CamelCase = 1,
    PascalCase = 2,
    SnakeCase = 3,
    KebabCase = 4,
    ConstantCase = 5
}

/// <summary>
/// Converts translated English phrases (e.g. "User permission management") into clean developer
/// identifier formats: camelCase, PascalCase, snake_case, kebab-case, and CONSTANT_CASE.
/// </summary>
public static class CodeNamingFormatter
{
    private static readonly HashSet<string> StopArticles = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the"
    };

    public static string GetStyleDisplayName(CodeNamingStyle style) => style switch
    {
        CodeNamingStyle.CamelCase => "camelCase",
        CodeNamingStyle.PascalCase => "PascalCase",
        CodeNamingStyle.SnakeCase => "snake_case",
        CodeNamingStyle.KebabCase => "kebab-case",
        CodeNamingStyle.ConstantCase => "CONSTANT_CASE",
        _ => "标准句子"
    };

    public static string Format(string rawEnglish, CodeNamingStyle style)
    {
        if (style == CodeNamingStyle.Original || string.IsNullOrWhiteSpace(rawEnglish))
        {
            return rawEnglish;
        }

        var words = TokenizeWords(rawEnglish);
        if (words.Count == 0)
        {
            return rawEnglish;
        }

        // Strip leading/intermediate English articles ("a", "an", "the") when >1 words remain for cleaner variable names
        if (words.Count > 1)
        {
            var filtered = words.Where(w => !StopArticles.Contains(w)).ToList();
            if (filtered.Count > 0) words = filtered;
        }

        return style switch
        {
            CodeNamingStyle.CamelCase => BuildCamelOrPascal(words, pascal: false),
            CodeNamingStyle.PascalCase => BuildCamelOrPascal(words, pascal: true),
            CodeNamingStyle.SnakeCase => string.Join("_", words.Select(w => w.ToLowerInvariant())),
            CodeNamingStyle.KebabCase => string.Join("-", words.Select(w => w.ToLowerInvariant())),
            CodeNamingStyle.ConstantCase => string.Join("_", words.Select(w => w.ToUpperInvariant())),
            _ => rawEnglish
        };
    }

    private static string BuildCamelOrPascal(List<string> words, bool pascal)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < words.Count; i++)
        {
            string w = words[i];
            if (w.Length == 0) continue;
            if (i == 0 && !pascal)
            {
                sb.Append(w.ToLowerInvariant());
            }
            else
            {
                sb.Append(char.ToUpperInvariant(w[0]));
                if (w.Length > 1) sb.Append(w[1..].ToLowerInvariant());
            }
        }
        return sb.ToString();
    }

    private static List<string> TokenizeWords(string input)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();

        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (char.IsAsciiLetterOrDigit(c))
            {
                // Split camelCase ("userId" -> "user", "Id") and acronym boundaries ("HTTPRequest" -> "HTTP", "Request")
                bool lowerToUpper = current.Length > 0 && char.IsUpper(c) && char.IsLower(current[^1]);
                bool acronymToWord = current.Length > 0 &&
                    char.IsUpper(c) &&
                    char.IsUpper(current[^1]) &&
                    i + 1 < input.Length &&
                    char.IsLower(input[i + 1]);
                if (lowerToUpper || acronymToWord)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
                current.Append(c);
            }
            else if (current.Length > 0)
            {
                tokens.Add(current.ToString());
                current.Clear();
            }
        }

        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }
}
