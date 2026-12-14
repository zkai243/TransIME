using System.Text;
using System.Text.RegularExpressions;

namespace TransIme.Core.Selection;

/// <summary>
/// Geometry-annotated OCR line produced by a screen/document OCR engine.
/// Coordinates are in the image's pixel space.
/// </summary>
public sealed record OcrLineInfo(string Text, double Left, double Top, double Width, double Height);

/// <summary>
/// Pure, unit-testable post-processing and scoring helpers for screenshot OCR:
/// - Smart multi-line merging (rejoins visually wrapped phrases/sentences while keeping real paragraph/list breaks)
/// - Language- and dictionary-aware candidate scoring across OCR engines and preprocessed image variants
/// - Suspicious-output detection to trigger contrast-enhanced retry only when needed
/// - ALL-CAPS English normalization before machine translation (while preserving acronyms and codes)
/// </summary>
public static partial class OcrTextProcessor
{
    private static readonly HashSet<string> CommonShortEnglishWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "am", "an", "as", "at", "be", "by", "do", "go", "he", "if", "in", "is", "me", "my",
        "no", "of", "on", "or", "so", "to", "up", "us", "we",
        "act", "add", "age", "ago", "aid", "aim", "air", "all", "and", "any", "are", "arm", "art",
        "ask", "bad", "bag", "ban", "bar", "bed", "big", "bit", "box", "boy", "bus", "but", "buy",
        "can", "cap", "car", "cat", "cup", "cut", "day", "did", "die", "dig", "dog", "dot", "dry",
        "due", "ear", "eat", "egg", "end", "era", "eye", "fan", "far", "fat", "fee", "few", "fit",
        "fix", "fly", "for", "fun", "gap", "gas", "get", "god", "got", "gun", "guy", "had", "has",
        "hat", "her", "him", "his", "hit", "hot", "how", "ice", "ill", "its", "job", "joy", "key",
        "kid", "lab", "law", "lay", "led", "leg", "let", "lie", "lip", "log", "lot", "low", "mad",
        "man", "map", "may", "men", "met", "mix", "mom", "mud", "net", "new", "nod", "nor", "not",
        "now", "nut", "odd", "off", "oil", "old", "one", "opt", "our", "out", "owe", "own", "pad",
        "pan", "pay", "pen", "per", "pet", "pie", "pin", "pit", "pop", "pot", "pro", "pub", "put",
        "ran", "raw", "red", "rid", "row", "rub", "run", "sad", "sat", "saw", "say", "sea", "see",
        "set", "she", "shy", "sin", "sir", "sit", "six", "ski", "sky", "son", "sum", "sun", "tab",
        "tag", "tap", "tax", "tea", "ten", "the", "tie", "tin", "tip", "toe", "ton", "too", "top",
        "toy", "try", "two", "use", "van", "via", "war", "was", "way", "web", "wet", "who", "why",
        "win", "won", "yes", "yet", "you", "zip"
    };

    private static readonly HashSet<string> PreservedAcronyms = new(StringComparer.OrdinalIgnoreCase)
    {
        "AI", "API", "ASCII", "AWS", "BIOS", "CEO", "CFO", "CLI", "CPU", "CRM", "CSS", "CSV",
        "CTO", "CUDA", "DHCP", "DLL", "DNS", "DPI", "ERP", "EU", "FAQ", "FCC", "FDA", "FTP",
        "GB", "GDPR", "GIF", "GMP", "GPU", "GRPC", "GUI", "HDMI", "HIPAA", "HR", "HTML", "HTTP",
        "HTTPS", "ID", "IDE", "IME", "IO", "IP", "ISO", "IT", "JDBC", "JPEG", "JPG", "JSON",
        "JWT", "KB", "LAN", "LDAP", "LED", "LLM", "LLVM", "LTE", "MAC", "MB", "MIME", "MQTT",
        "NAS", "NAT", "NFC", "NLP", "NMT", "NVME", "OCR", "ODBC", "OEM", "OLED", "OS", "OSHA",
        "PB", "PDF", "PHP", "PID", "PNG", "PR", "QA", "RAM", "REST", "RGB", "ROM", "RPC", "RSS",
        "SAAS", "SDK", "SEO", "SFTP", "SHA", "SIMD", "SIP", "SMTP", "SQL", "SSD", "SSH", "SSL",
        "SSO", "SVG", "TB", "TCP", "TLS", "TTS", "UDP", "UI", "UK", "UML", "UN", "URI", "URL",
        "US", "USA", "USB", "UTF", "UUID", "UX", "VLAN", "VPN", "WAN", "WASM", "WEBP", "WIFI",
        "WLAN", "WPF", "XML", "YAML", "YML"
    };

    private static readonly char[] OuterTokenTrimChars =
        ['.', ',', ';', ':', '!', '?', '"', '\'', '(', ')', '[', ']', '{', '}', '<', '>', '/', '\\', '-', '—', '–', '“', '”', '‘', '’'];

    private static readonly HashSet<char> OcrNoiseChars =
        ['|', '~', '^', '`', '¡', '¢', '£', '¤', '¦', '§', '¨', '¬', '¿', '\uFFFD'];

    public static string CleanLineText(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string trimmed = raw.Trim();
        // Windows Chinese OCR inserts spaces between every CJK character; remove CJK-adjacent spaces while keeping English spaces
        string noCjkSpaces = CjkSpaceRegex().Replace(trimmed, string.Empty);
        return MultiSpaceRegex().Replace(noCjkSpaces, " ").Trim();
    }

    /// <summary>
    /// Merges visually wrapped OCR lines into coherent sentences/phrases while preserving real
    /// paragraph gaps, font-size changes (headings vs. captions), key-value lines, and bullet lists.
    /// </summary>
    public static string MergeOcrLines(IReadOnlyList<OcrLineInfo> rawLines)
    {
        if (rawLines == null || rawLines.Count == 0) return string.Empty;

        var cleaned = new List<OcrLineInfo>(rawLines.Count);
        foreach (var line in rawLines)
        {
            string text = CleanLineText(line.Text);
            if (!string.IsNullOrEmpty(text))
            {
                cleaned.Add(line with { Text = text });
            }
        }

        if (cleaned.Count == 0) return string.Empty;
        if (cleaned.Count == 1) return cleaned[0].Text;

        var sb = new StringBuilder(cleaned.Sum(l => l.Text.Length + 2));
        sb.Append(cleaned[0].Text);

        for (int i = 1; i < cleaned.Count; i++)
        {
            var prev = cleaned[i - 1];
            var curr = cleaned[i];

            if (ShouldKeepLineBreak(prev, curr))
            {
                sb.Append(Environment.NewLine);
                sb.Append(curr.Text);
                continue;
            }

            // De-hyphenate wrapped lowercase English words (e.g. "manage-" + "ment" -> "management")
            if (prev.Text.Length >= 2 &&
                prev.Text[^1] == '-' &&
                char.IsAsciiLetterLower(prev.Text[^2]) &&
                char.IsAsciiLetterLower(curr.Text[0]))
            {
                sb.Length--;
                sb.Append(curr.Text);
            }
            else if (IsCjkOrCjkPunct(prev.Text[^1]) && IsCjkOrCjkPunct(curr.Text[0]))
            {
                sb.Append(curr.Text);
            }
            else
            {
                sb.Append(' ');
                sb.Append(curr.Text);
            }
        }

        return sb.ToString();
    }

    private static bool ShouldKeepLineBreak(OcrLineInfo prev, OcrLineInfo curr)
    {
        if (EndsWithTerminalPunctuation(prev.Text)) return true;
        if (StartsWithListMarker(curr.Text)) return true;
        if (ContainsKeyValueColon(prev.Text) || ContainsKeyValueColon(curr.Text)) return true;

        if (prev.Height > 0 && curr.Height > 0)
        {
            double minH = Math.Min(prev.Height, curr.Height);
            double maxH = Math.Max(prev.Height, curr.Height);
            if (maxH / minH >= 1.45)
            {
                return true;
            }

            double avgH = (prev.Height + curr.Height) * 0.5;
            double verticalGap = curr.Top - (prev.Top + prev.Height);
            // Typical title/double line spacing can be 1.0x–1.4x cap height; gaps > 1.6x indicate paragraph break.
            // Negative gap < -0.5x indicates a separate side-by-side column.
            if (verticalGap > avgH * 1.6 || verticalGap < -avgH * 0.5)
            {
                return true;
            }
        }

        return false;
    }

    private static bool EndsWithTerminalPunctuation(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        char last = text[^1];
        return last is '.' or '!' or '?' or ':' or ';' or '。' or '！' or '？' or '：' or '；' or '…';
    }

    private static bool StartsWithListMarker(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        char first = text[0];
        if (first is '•' or '·' or '▪' or '●' or '○' or '■' or '□' or '▸' or '►') return true;
        if (text.Length >= 2 && first is '-' or '*' or '+' or '>' && text[1] == ' ') return true;
        return NumberedListRegex().IsMatch(text);
    }

    private static bool ContainsKeyValueColon(string text)
    {
        return text.Contains(':') || text.Contains('：');
    }

    /// <summary>
    /// Scores an OCR candidate across languages and image-preprocessing variants.
    /// Rewards verified English dictionary words (when lookup is available), CJK characters,
    /// and engine-to-script alignment, while penalizing unmatched delimiters and OCR garbage.
    /// </summary>
    public static double ScoreCandidate(
        string text,
        string languageTag,
        Func<string, bool>? isKnownEnglishWord = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return -1000.0;

        double score = 0.0;
        int cjkCount = 0;
        int latinCount = 0;
        int digitCount = 0;
        int unmatchedDelims = CountUnmatchedDelimiters(text);
        score -= unmatchedDelims * 10.0;

        foreach (char c in text)
        {
            if (IsCjkScript(c)) cjkCount++;
            else if (char.IsAsciiLetter(c)) latinCount++;
            else if (char.IsAsciiDigit(c)) digitCount++;
            else if (OcrNoiseChars.Contains(c)) score -= 6.0;
        }

        string[] tokens = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        foreach (string token in tokens)
        {
            // Extra penalty when an unbalanced bracket is glued directly to a word (e.g. "(XEIJPATIONAL")
            if (unmatchedDelims > 0 && HasUnmatchedAttachedBracket(token))
            {
                score -= 10.0;
            }

            string stripped = token.Trim(OuterTokenTrimChars);
            if (string.IsNullOrEmpty(stripped)) continue;

            int tokLetters = 0;
            int tokDigits = 0;
            int tokCjk = 0;
            int tokOther = 0;
            foreach (char c in stripped)
            {
                if (char.IsAsciiLetter(c)) tokLetters++;
                else if (char.IsAsciiDigit(c)) tokDigits++;
                else if (IsCjkScript(c)) tokCjk++;
                else if (c is not ('\'' or '-' or '_')) tokOther++;
            }

            if (tokLetters > 0 && tokDigits == 0 && tokCjk == 0 && tokOther == 0)
            {
                if (tokLetters == 1)
                {
                    score += (stripped is "a" or "A" or "I") ? 2.0 : 0.3;
                }
                else if (isKnownEnglishWord != null)
                {
                    if (isKnownEnglishWord(stripped))
                    {
                        score += 6.0 + 2.5 * tokLetters;
                    }
                    else
                    {
                        score += 0.8 * tokLetters;
                        if (HasUnlikelyEnglishCluster(stripped))
                        {
                            score -= 6.0;
                        }
                    }
                }
                else
                {
                    score += 2.0 * tokLetters;
                    if (HasUnlikelyEnglishCluster(stripped))
                    {
                        score -= 8.0;
                    }
                }
            }
            else if (tokLetters > 0 && tokDigits > 0 && tokCjk == 0)
            {
                score += tokLetters * 1.0 + tokDigits * 1.0;
                if (HasDigitGlitchInsideWord(stripped))
                {
                    score -= 8.0;
                }
            }
            else if (tokDigits > 0 && tokLetters == 0 && tokCjk == 0)
            {
                score += tokDigits * 1.2;
            }
            else if (tokOther > 0 && tokCjk == 0)
            {
                score -= tokOther * 2.0;
            }
        }

        // Reward CJK characters strongly when genuinely present; discount a single isolated CJK glyph
        // amidst heavy English text (a common Chinese-OCR hallucination such as "口" for "O").
        if (cjkCount >= 2)
        {
            score += cjkCount * 5.0;
        }
        else if (cjkCount == 1)
        {
            score += latinCount >= 8 ? 0.5 : 5.0;
        }

        // Engine-script alignment bonus
        bool isEnEngine = languageTag.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        bool isCjkEngine = languageTag.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ||
                           languageTag.StartsWith("ja", StringComparison.OrdinalIgnoreCase) ||
                           languageTag.StartsWith("ko", StringComparison.OrdinalIgnoreCase);

        if (isEnEngine && latinCount >= 3 && cjkCount == 0)
        {
            score += 12.0;
        }
        else if (isCjkEngine && cjkCount >= 2)
        {
            score += 12.0;
        }
        else if (isCjkEngine && cjkCount == 0 && latinCount >= 6)
        {
            score -= 4.0;
        }

        return score;
    }

    /// <summary>
    /// Returns true when the primary OCR output looks empty or contains suspicious OCR artifacts
    /// (unmatched brackets, noise characters, digit-in-word glitches, or unknown long English words),
    /// signaling that an enhanced contrast/grayscale pass should be attempted.
    /// </summary>
    public static bool NeedsEnhancedRetry(string text, Func<string, bool>? isKnownEnglishWord = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (CountUnmatchedDelimiters(text) > 0) return true;

        int cjkCount = 0;
        int latinCount = 0;
        foreach (char c in text)
        {
            if (OcrNoiseChars.Contains(c)) return true;
            if (IsCjkScript(c)) cjkCount++;
            else if (char.IsAsciiLetter(c)) latinCount++;
        }

        if (cjkCount == 1 && latinCount >= 8) return true;

        string[] tokens = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        foreach (string token in tokens)
        {
            string stripped = token.Trim(OuterTokenTrimChars);
            if (string.IsNullOrEmpty(stripped)) continue;

            if (HasDigitGlitchInsideWord(stripped)) return true;

            bool pureAsciiWord = stripped.Length >= 4 && stripped.All(char.IsAsciiLetter);
            if (pureAsciiWord)
            {
                if (HasUnlikelyEnglishCluster(stripped)) return true;
                if (isKnownEnglishWord != null && !isKnownEnglishWord(stripped)) return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Normalizes ALL-CAPS English headings/phrases to sentence case before sending to NMT/Azure
    /// translation, dramatically improving translation quality for scanned certificates, PDF titles,
    /// and uppercase UI banners while preserving acronyms, serial numbers, and mixed-case text.
    /// </summary>
    public static string NormalizeAllCapsForTranslation(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;

        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        bool anyChanged = false;

        for (int i = 0; i < lines.Length; i++)
        {
            string normalized = NormalizeAllCapsLine(lines[i]);
            if (!string.Equals(normalized, lines[i], StringComparison.Ordinal))
            {
                lines[i] = normalized;
                anyChanged = true;
            }
        }

        return anyChanged ? string.Join(Environment.NewLine, lines) : text;
    }

    private static string NormalizeAllCapsLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return line;

        int upperCount = 0;
        int lowerCount = 0;
        foreach (char c in line)
        {
            if (c is >= 'A' and <= 'Z') upperCount++;
            else if (c is >= 'a' and <= 'z') lowerCount++;
        }

        int totalLetters = upperCount + lowerCount;
        if (upperCount < 10 || totalLetters == 0 || (double)upperCount / totalLetters < 0.90)
        {
            return line;
        }

        string[] tokens = line.Split(' ');
        int pureUpperLongWords = 0;
        foreach (string rawTok in tokens)
        {
            string core = rawTok.Trim(OuterTokenTrimChars);
            if (core.Length >= 4 && core.All(c => c is >= 'A' and <= 'Z') && !PreservedAcronyms.Contains(core))
            {
                pureUpperLongWords++;
            }
        }

        if (pureUpperLongWords < 2)
        {
            return line;
        }

        bool capitalizeNextWord = true;
        var sb = new StringBuilder(line.Length);

        for (int i = 0; i < tokens.Length; i++)
        {
            if (i > 0) sb.Append(' ');
            string tok = tokens[i];
            if (string.IsNullOrEmpty(tok)) continue;

            string normalizedTok = NormalizeAllCapsToken(tok, capitalizeNextWord);
            sb.Append(normalizedTok);

            if (tok.Any(char.IsAsciiLetter))
            {
                char last = tok[^1];
                capitalizeNextWord = last is '.' or '!' or '?' or ':';
            }
        }

        return sb.ToString();
    }

    private static string NormalizeAllCapsToken(string token, bool capitalizeFirstLetter)
    {
        // Preserve tokens with digits or underscores (e.g. ISO9001, 103925S0003R0S, UTF_8)
        if (token.Any(c => char.IsAsciiDigit(c) || c == '_'))
        {
            return token;
        }

        int start = 0;
        while (start < token.Length && !char.IsAsciiLetter(token[start])) start++;
        int end = token.Length - 1;
        while (end >= start && !char.IsAsciiLetter(token[end])) end--;

        if (start > end) return token;

        string core = token.Substring(start, end - start + 1);
        if (!core.All(c => char.IsAsciiLetter(c) || c is '-' or '\''))
        {
            return token;
        }

        if (PreservedAcronyms.Contains(core))
        {
            return token;
        }

        if (core.Length == 1 && core == "I")
        {
            return token;
        }

        // Short 2-3 letter tokens are lowercased only when they are common English words;
        // otherwise keep uppercase so domain acronyms (GMP, FDA, CE, UL) stay intact.
        if (core.Length <= 3 && !CommonShortEnglishWords.Contains(core))
        {
            return token;
        }

        string lower = core.ToLowerInvariant();
        if (capitalizeFirstLetter && lower.Length > 0)
        {
            lower = char.ToUpperInvariant(lower[0]) + lower[1..];
        }

        return string.Concat(token.AsSpan(0, start), lower, token.AsSpan(end + 1));
    }

    private static int CountUnmatchedDelimiters(string text)
    {
        int round = 0, square = 0, curly = 0;
        int unmatched = 0;
        foreach (char c in text)
        {
            switch (c)
            {
                case '(': round++; break;
                case ')': if (round > 0) round--; else unmatched++; break;
                case '[': square++; break;
                case ']': if (square > 0) square--; else unmatched++; break;
                case '{': curly++; break;
                case '}': if (curly > 0) curly--; else unmatched++; break;
            }
        }
        return unmatched + round + square + curly;
    }

    private static bool HasUnmatchedAttachedBracket(string token)
    {
        if (token.Length < 2) return false;
        char first = token[0];
        char last = token[^1];
        bool hasLetter = token.Any(char.IsAsciiLetter);
        if (!hasLetter) return false;

        if (first == '(' && !token.Contains(')')) return true;
        if (first == '[' && !token.Contains(']')) return true;
        if (first == '{' && !token.Contains('}')) return true;
        if (last == ')' && !token.Contains('(')) return true;
        if (last == ']' && !token.Contains('[')) return true;
        if (last == '}' && !token.Contains('{')) return true;
        return false;
    }

    private static bool HasDigitGlitchInsideWord(string token)
    {
        int letters = 0;
        int digits = 0;
        bool sandwichedDigit = false;
        for (int i = 0; i < token.Length; i++)
        {
            if (char.IsAsciiLetter(token[i])) letters++;
            else if (char.IsAsciiDigit(token[i]))
            {
                digits++;
                if (i > 0 && i + 1 < token.Length &&
                    char.IsAsciiLetter(token[i - 1]) && char.IsAsciiLetter(token[i + 1]))
                {
                    sandwichedDigit = true;
                }
            }
        }
        return sandwichedDigit && letters >= 4 && digits <= 2;
    }

    private static bool HasUnlikelyEnglishCluster(string word)
    {
        if (word.Length < 5) return false;
        string lower = word.ToLowerInvariant();

        // Extremely unlikely English bigrams/trigrams frequently produced by OCR glitches (e.g. "xeijpational")
        if (lower.Contains("ij", StringComparison.Ordinal) ||
            lower.Contains("jq", StringComparison.Ordinal) ||
            lower.Contains("qj", StringComparison.Ordinal) ||
            lower.Contains("qx", StringComparison.Ordinal) ||
            lower.Contains("vx", StringComparison.Ordinal) ||
            lower.Contains("xj", StringComparison.Ordinal) ||
            lower.Contains("zx", StringComparison.Ordinal))
        {
            return true;
        }

        int consecutiveConsonants = 0;
        bool hasVowel = false;
        foreach (char c in lower)
        {
            if (c is 'a' or 'e' or 'i' or 'o' or 'u' or 'y')
            {
                hasVowel = true;
                consecutiveConsonants = 0;
            }
            else if (char.IsAsciiLetter(c))
            {
                consecutiveConsonants++;
                if (consecutiveConsonants >= 5) return true;
            }
        }

        return !hasVowel && word.Length >= 5;
    }

    private static bool IsCjkScript(char c)
    {
        return (c >= '\u4E00' && c <= '\u9FFF') ||
               (c >= '\u3400' && c <= '\u4DBF') ||
               (c >= '\u3040' && c <= '\u30FF') ||
               (c >= '\uAC00' && c <= '\uD7AF');
    }

    private static bool IsCjkOrCjkPunct(char c)
    {
        return IsCjkScript(c) ||
               (c >= '\u3000' && c <= '\u303F') ||
               (c >= '\uFF00' && c <= '\uFFEF');
    }

    [GeneratedRegex(@"(?<=[\u4e00-\u9fff\u3000-\u303f\uff00-\uffef])\s+|\s+(?=[\u4e00-\u9fff\u3000-\u303f\uff00-\uffef])")]
    private static partial Regex CjkSpaceRegex();

    [GeneratedRegex(@"[ \t]{2,}")]
    private static partial Regex MultiSpaceRegex();

    [GeneratedRegex(@"^(?:\(\d+\)|\d{1,3}[\.\)、\)])\s*\S")]
    private static partial Regex NumberedListRegex();
}
