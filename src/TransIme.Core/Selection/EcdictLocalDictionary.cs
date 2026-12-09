using System.Text;

namespace TransIme.Core.Selection;

public sealed record DictionaryEntry(
    string Word,
    string Phonetic,
    string Translation,
    string Definition,
    string Tag);

/// <summary>
/// Fast, low-memory local English-to-Chinese dictionary powered by ECDICT (MIT License).
/// Zero NuGet dependencies; parses only active columns into a pre-sized O(1) dictionary with stem fallback.
/// </summary>
public sealed class EcdictLocalDictionary
{
    private readonly Dictionary<string, DictionaryEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public int EntryCount => _entries.Count;
    public bool IsLoaded => _entries.Count > 0;

    public int LoadFromCsv(string csvPath)
    {
        if (!File.Exists(csvPath))
        {
            return 0;
        }

        _entries.Clear();
        _entries.EnsureCapacity(60_000);

        using var reader = new StreamReader(csvPath, Encoding.UTF8);
        var scratch = new StringBuilder(128);
        bool isHeader = true;

        while (reader.ReadLine() is { } line)
        {
            if (isHeader)
            {
                isHeader = false;
                continue;
            }

            if (string.IsNullOrWhiteSpace(line)) continue;

            if (!TryExtractRowFields(line.AsSpan(), scratch, out string word, out string phonetic, out string translation, out string tag))
            {
                continue;
            }

            _entries[word] = new DictionaryEntry(word, phonetic, translation, string.Empty, tag);
        }

        return _entries.Count;
    }

    public DictionaryEntry? LookupWord(string rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText)) return null;

        string word = rawText.Trim().Trim('.', ',', ';', ':', '!', '?', '"', '\'', '(', ')', '[', ']');
        if (string.IsNullOrEmpty(word) || word.Any(char.IsWhiteSpace))
        {
            return null;
        }

        if (_entries.TryGetValue(word, out var exact)) return exact;

        // Simple English inflection fallbacks (plural / past / gerund)
        foreach (string stem in GenerateCandidateStems(word))
        {
            if (_entries.TryGetValue(stem, out var found))
            {
                return found;
            }
        }

        return null;
    }

    public static bool IsSingleEnglishWord(string text)
    {
        string trimmed = text.Trim().Trim('.', ',', ';', ':', '!', '?', '"', '\'', '(', ')', '[', ']');
        if (trimmed.Length == 0 || trimmed.Length > 45) return false;

        bool hasLetter = false;
        foreach (char c in trimmed)
        {
            if (char.IsAsciiLetter(c))
            {
                hasLetter = true;
            }
            else if (c is not ('-' or '\''))
            {
                return false;
            }
        }
        return hasLetter;
    }

    private static IEnumerable<string> GenerateCandidateStems(string word)
    {
        string lower = word.ToLowerInvariant();
        if (lower.EndsWith("ies") && lower.Length > 4) yield return lower[..^3] + "y";
        if (lower.EndsWith("es") && lower.Length > 3) yield return lower[..^2];
        if (lower.EndsWith("s") && lower.Length > 2) yield return lower[..^1];
        if (lower.EndsWith("ied") && lower.Length > 4) yield return lower[..^3] + "y";
        if (lower.EndsWith("ed") && lower.Length > 3)
        {
            yield return lower[..^2];
            yield return lower[..^1]; // e.g., "used" -> "use"
        }
        if (lower.EndsWith("ing") && lower.Length > 4)
        {
            string stem = lower[..^3];
            yield return stem;
            yield return stem + "e"; // e.g., "making" -> "make"
            if (stem.Length >= 2 && stem[^1] == stem[^2])
            {
                yield return stem[..^1]; // e.g., "running" -> "run"
            }
        }
    }

    /// <summary>
    /// Single-pass CSV column extractor that only materializes strings for columns 0 (word),
    /// 1 (phonetic), 3 (translation), and 7 (tag), skipping unused columns (such as verbose English definitions)
    /// to cut startup GC allocations and resident heap memory.
    /// </summary>
    private static bool TryExtractRowFields(
        ReadOnlySpan<char> line,
        StringBuilder scratch,
        out string word,
        out string phonetic,
        out string translation,
        out string tag)
    {
        word = string.Empty;
        phonetic = string.Empty;
        translation = string.Empty;
        tag = string.Empty;

        int colIndex = 0;
        int i = 0;

        while (i <= line.Length && colIndex <= 7)
        {
            bool capture = colIndex is 0 or 1 or 3 or 7;
            if (capture) scratch.Clear();

            bool inQuotes = false;
            while (i < line.Length)
            {
                char c = line[i];
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"')
                        {
                            if (capture) scratch.Append('"');
                            i += 2;
                            continue;
                        }
                        inQuotes = false;
                        i++;
                        continue;
                    }
                    if (capture) scratch.Append(c);
                    i++;
                }
                else
                {
                    if (c == '"')
                    {
                        inQuotes = true;
                        i++;
                    }
                    else if (c == ',')
                    {
                        i++;
                        break;
                    }
                    else
                    {
                        if (capture) scratch.Append(c);
                        i++;
                    }
                }
            }

            if (capture)
            {
                string val = scratch.Length > 0 ? scratch.ToString().Trim() : string.Empty;
                switch (colIndex)
                {
                    case 0:
                        if (string.IsNullOrEmpty(val)) return false;
                        word = val;
                        break;
                    case 1:
                        phonetic = val;
                        break;
                    case 3:
                        if (string.IsNullOrEmpty(val)) return false;
                        translation = val.Contains("\\n", StringComparison.Ordinal)
                            ? val.Replace("\\n", "\n")
                            : val;
                        break;
                    case 7:
                        tag = val;
                        break;
                }
            }

            colIndex++;
            if (i == line.Length && (line.Length == 0 || line[^1] != ','))
            {
                break;
            }
        }

        return !string.IsNullOrEmpty(word) && !string.IsNullOrEmpty(translation);
    }
}
