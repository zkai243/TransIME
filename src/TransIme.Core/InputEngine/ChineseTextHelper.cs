using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace TransIme.Core.InputEngine;

/// <summary>
/// Native Windows Simplified -> Traditional Chinese converter (via kernel32 LCMapStringEx, zero external DLLs),
/// dynamic Mainland IME smart candidates (date/time/weekday/common emoji),
/// and 'v' mode inline calculator & Chinese number/RMB uppercase converter.
/// </summary>
public static class ChineseTextHelper
{
    private const uint LCMAP_TRADITIONAL_CHINESE = 0x04000000;

    private static readonly Dictionary<string, string[]> EmojiKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["kaixin"] = ["😄", "😊"],
        ["haha"] = ["😂", "🤣"],
        ["kuxiao"] = ["😂", "😅"],
        ["aixin"] = ["❤️"],
        ["zan"] = ["👍"],
        ["ok"] = ["👌"],
        ["huo"] = ["🔥"],
        ["xingxing"] = ["⭐", "✨"],
        ["heshi"] = ["🙏"],
        ["qingzhu"] = ["🎉"],
        ["huojian"] = ["🚀"],
        ["duigou"] = ["✅"],
        ["jinggao"] = ["⚠️"],
        ["tixing"] = ["💡"],
        ["jiayou"] = ["💪", "🔥"],
        ["xiexie"] = ["🙏", "🌹"],
        ["woshou"] = ["🤝"],
        ["guzhang"] = ["👏"],
        ["jiantou"] = ["→", "←", "↑", "↓", "↔"],
        ["fuhao"] = ["✓", "✗", "★", "☆", "•", "±", "×", "÷", "℃"],
        ["xuhao"] = ["①", "②", "③", "④", "⑤", "⑥", "⑦", "⑧", "⑨"]
    };

    public static string ToTraditionalChinese(string simplified)
    {
        if (string.IsNullOrEmpty(simplified)) return simplified;
        try
        {
            int len = LCMapStringEx(null, LCMAP_TRADITIONAL_CHINESE, simplified, simplified.Length, null, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (len <= 0) return simplified;

            char[] buffer = new char[len];
            int written = LCMapStringEx(null, LCMAP_TRADITIONAL_CHINESE, simplified, simplified.Length, buffer, len, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            return written > 0 ? new string(buffer, 0, written) : simplified;
        }
        catch
        {
            return simplified;
        }
    }

    public static IReadOnlyList<CandidateItem> GetDynamicCandidates(string pinyinBuffer, DateTime? nowOverride = null)
    {
        if (string.IsNullOrEmpty(pinyinBuffer)) return [];
        string key = pinyinBuffer.Trim().ToLowerInvariant();
        var now = nowOverride ?? DateTime.Now;

        if (key is "rq" or "riqi")
        {
            return
            [
                new CandidateItem(now.ToString("yyyy年M月d日"), pinyinBuffer.Length),
                new CandidateItem(now.ToString("yyyy-MM-dd"), pinyinBuffer.Length)
            ];
        }

        if (key is "sj" or "shijian")
        {
            return
            [
                new CandidateItem(now.ToString("HH:mm"), pinyinBuffer.Length),
                new CandidateItem(now.ToString("HH:mm:ss"), pinyinBuffer.Length)
            ];
        }

        if (key is "xq" or "xingqi")
        {
            string[] days = ["星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六"];
            return [new CandidateItem(days[(int)now.DayOfWeek], pinyinBuffer.Length)];
        }

        if (EmojiKeywords.TryGetValue(key, out var emojis))
        {
            return emojis.Select(e => new CandidateItem(e, pinyinBuffer.Length)).ToList();
        }

        return [];
    }

    /// <summary>
    /// Generates candidates for 'v' mode (e.g. "v1234", "v123.45", "v(15+25)*3", "v2^10").
    /// </summary>
    public static IReadOnlyList<CandidateItem> GetVModeCandidates(string vBuffer)
    {
        if (string.IsNullOrEmpty(vBuffer) || vBuffer.Length < 2 || (vBuffer[0] != 'v' && vBuffer[0] != 'V'))
        {
            return [];
        }

        string expr = vBuffer[1..].Trim();
        if (string.IsNullOrEmpty(expr)) return [];

        var results = new List<CandidateItem>();
        void AddUnique(string text)
        {
            if (!string.IsNullOrWhiteSpace(text) && !results.Any(r => r.Text == text))
            {
                results.Add(new CandidateItem(text, vBuffer.Length));
            }
        }

        // Case 1: Pure non-negative number -> Chinese lowercase, uppercase, RMB uppercase, formatted number
        if (IsPureNumberLiteral(expr) && decimal.TryParse(expr, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal numVal) && numVal >= 0 && numVal < 1_000_000_000_000m)
        {
            AddUnique(NumberToChinese(numVal, uppercase: false));
            AddUnique(NumberToChinese(numVal, uppercase: true));
            AddUnique(NumberToRmbUppercase(numVal));
            if (numVal >= 1000m)
            {
                string formatted = numVal == Math.Truncate(numVal)
                    ? numVal.ToString("N0", CultureInfo.InvariantCulture)
                    : numVal.ToString("#,##0.##########", CultureInfo.InvariantCulture);
                AddUnique(formatted);
            }
            AddUnique(expr);
            return results;
        }

        // Case 2: Arithmetic expression -> evaluate safely via recursive-descent parser
        if (TryEvaluateExpression(expr, out double evalResult) && !double.IsNaN(evalResult) && !double.IsInfinity(evalResult))
        {
            string formatted = FormatMathResult(evalResult);
            AddUnique(formatted);
            AddUnique($"{expr}={formatted}");
            if (Math.Abs(evalResult) < 1_000_000_000_000d && Math.Abs(evalResult - Math.Truncate(evalResult)) < 1e-9 && evalResult >= 0)
            {
                AddUnique(NumberToChinese((decimal)Math.Truncate(evalResult), uppercase: false));
            }
            return results;
        }

        // Partial/incomplete expression while typing: still offer raw expression
        AddUnique(expr);
        return results;
    }

    private static bool IsPureNumberLiteral(string s)
    {
        bool seenDot = false;
        bool seenDigit = false;
        foreach (char c in s)
        {
            if (c >= '0' && c <= '9') { seenDigit = true; continue; }
            if (c == '.' && !seenDot) { seenDot = true; continue; }
            return false;
        }
        return seenDigit;
    }

    private static string FormatMathResult(double value)
    {
        double rounded = Math.Round(value, 10);
        if (Math.Abs(rounded - Math.Truncate(rounded)) < 1e-9 && Math.Abs(rounded) < 1e15)
        {
            return ((long)Math.Truncate(rounded)).ToString(CultureInfo.InvariantCulture);
        }
        return rounded.ToString("0.##########", CultureInfo.InvariantCulture);
    }

    public static string NumberToChinese(decimal value, bool uppercase)
    {
        string[] digits = uppercase
            ? ["零", "壹", "贰", "叁", "肆", "伍", "陆", "柒", "捌", "玖"]
            : ["零", "一", "二", "三", "四", "五", "六", "七", "八", "九"];

        long intPart = (long)Math.Truncate(value);
        string intStr = IntegerToChinese(intPart, uppercase);

        decimal frac = value - intPart;
        if (frac == 0m) return intStr;

        string fracRaw = value.ToString(CultureInfo.InvariantCulture);
        int dot = fracRaw.IndexOf('.');
        if (dot < 0 || dot == fracRaw.Length - 1) return intStr;

        var sb = new StringBuilder(intStr);
        sb.Append('点');
        for (int i = dot + 1; i < fracRaw.Length; i++)
        {
            int d = fracRaw[i] - '0';
            if (d is >= 0 and <= 9) sb.Append(digits[d]);
        }
        return sb.ToString();
    }

    public static string NumberToRmbUppercase(decimal value)
    {
        string[] digits = ["零", "壹", "贰", "叁", "肆", "伍", "陆", "柒", "捌", "玖"];
        decimal rounded = Math.Round(value, 2, MidpointRounding.AwayFromZero);
        long intPart = (long)Math.Truncate(rounded);
        int cents = (int)Math.Round((rounded - intPart) * 100m);
        int jiao = cents / 10;
        int fen = cents % 10;

        var sb = new StringBuilder();
        sb.Append(IntegerToChinese(intPart, uppercase: true)).Append('元');
        if (jiao == 0 && fen == 0)
        {
            sb.Append('整');
        }
        else
        {
            if (jiao > 0) sb.Append(digits[jiao]).Append('角');
            else if (intPart > 0) sb.Append('零');
            if (fen > 0) sb.Append(digits[fen]).Append('分');
        }
        return sb.ToString();
    }

    private static string IntegerToChinese(long num, bool uppercase)
    {
        string[] digits = uppercase
            ? ["零", "壹", "贰", "叁", "肆", "伍", "陆", "柒", "捌", "玖"]
            : ["零", "一", "二", "三", "四", "五", "六", "七", "八", "九"];
        string[] smallUnits = uppercase ? ["", "拾", "佰", "仟"] : ["", "十", "百", "千"];
        string[] bigUnits = ["", "万", "亿"];

        if (num == 0) return digits[0];

        var parts = new List<string>();
        int sectionIdx = 0;
        bool needZero = false;

        while (num > 0 && sectionIdx < bigUnits.Length)
        {
            int section = (int)(num % 10000);
            if (section == 0)
            {
                if (parts.Count > 0) needZero = true;
            }
            else
            {
                string secStr = SectionToChinese(section, digits, smallUnits);
                if (needZero)
                {
                    parts.Add(digits[0]);
                    needZero = false;
                }
                parts.Add(secStr + bigUnits[sectionIdx]);
                if (section < 1000 && num >= 10000)
                {
                    needZero = true;
                }
            }
            num /= 10000;
            sectionIdx++;
        }

        parts.Reverse();
        string combined = string.Concat(parts);
        // Idiomatic Chinese: "一十" at start -> "十" (lowercase only)
        if (!uppercase && combined.StartsWith("一十", StringComparison.Ordinal))
        {
            combined = combined[1..];
        }
        return combined;
    }

    private static string SectionToChinese(int section, string[] digits, string[] smallUnits)
    {
        var sb = new StringBuilder();
        bool zeroPending = false;
        for (int i = 3; i >= 0; i--)
        {
            int divisor = i switch { 3 => 1000, 2 => 100, 1 => 10, _ => 1 };
            int d = (section / divisor) % 10;
            if (d == 0)
            {
                if (sb.Length > 0) zeroPending = true;
            }
            else
            {
                if (zeroPending)
                {
                    sb.Append(digits[0]);
                    zeroPending = false;
                }
                sb.Append(digits[d]).Append(smallUnits[i]);
            }
        }
        return sb.ToString();
    }

    public static bool TryEvaluateExpression(string expr, out double result)
    {
        result = 0;
        if (string.IsNullOrWhiteSpace(expr) || expr.Length > 80) return false;
        var parser = new MathExpressionParser(expr);
        return parser.TryParse(out result);
    }

    private ref struct MathExpressionParser
    {
        private readonly string _text;
        private int _pos;

        public MathExpressionParser(string text)
        {
            _text = text;
            _pos = 0;
        }

        public bool TryParse(out double result)
        {
            result = 0;
            if (!ParseAddSub(out double val)) return false;
            SkipSpaces();
            if (_pos != _text.Length) return false;
            result = val;
            return true;
        }

        private void SkipSpaces()
        {
            while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos])) _pos++;
        }

        private bool ParseAddSub(out double val)
        {
            if (!ParseMulDiv(out val)) return false;
            while (true)
            {
                SkipSpaces();
                if (_pos >= _text.Length) break;
                char op = _text[_pos];
                if (op != '+' && op != '-') break;
                _pos++;
                if (!ParseMulDiv(out double rhs)) return false;
                val = op == '+' ? val + rhs : val - rhs;
            }
            return true;
        }

        private bool ParseMulDiv(out double val)
        {
            if (!ParsePower(out val)) return false;
            while (true)
            {
                SkipSpaces();
                if (_pos >= _text.Length) break;
                char op = _text[_pos];
                if (op != '*' && op != '/' && op != '%') break;
                _pos++;
                if (!ParsePower(out double rhs)) return false;
                if (op == '*') val *= rhs;
                else if (op == '/')
                {
                    if (Math.Abs(rhs) < 1e-15) return false;
                    val /= rhs;
                }
                else
                {
                    if (Math.Abs(rhs) < 1e-15) return false;
                    val %= rhs;
                }
            }
            return true;
        }

        private bool ParsePower(out double val)
        {
            if (!ParseUnary(out val)) return false;
            SkipSpaces();
            if (_pos < _text.Length && _text[_pos] == '^')
            {
                _pos++;
                if (!ParsePower(out double exp)) return false;
                val = Math.Pow(val, exp);
            }
            return true;
        }

        private bool ParseUnary(out double val)
        {
            SkipSpaces();
            if (_pos < _text.Length && _text[_pos] == '+')
            {
                _pos++;
                return ParseUnary(out val);
            }
            if (_pos < _text.Length && _text[_pos] == '-')
            {
                _pos++;
                if (!ParseUnary(out double inner)) { val = 0; return false; }
                val = -inner;
                return true;
            }
            return ParsePrimary(out val);
        }

        private bool ParsePrimary(out double val)
        {
            val = 0;
            SkipSpaces();
            if (_pos >= _text.Length) return false;

            if (_text[_pos] == '(')
            {
                _pos++;
                if (!ParseAddSub(out val)) return false;
                SkipSpaces();
                if (_pos >= _text.Length || _text[_pos] != ')') return false;
                _pos++;
                return true;
            }

            int start = _pos;
            bool seenDot = false;
            while (_pos < _text.Length)
            {
                char c = _text[_pos];
                if (c >= '0' && c <= '9') { _pos++; continue; }
                if (c == '.' && !seenDot) { seenDot = true; _pos++; continue; }
                break;
            }
            if (_pos == start) return false;
            return double.TryParse(_text.AsSpan(start, _pos - start), NumberStyles.Float, CultureInfo.InvariantCulture, out val);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int LCMapStringEx(
        string? lpLocaleName,
        uint dwMapFlags,
        string lpSrcStr,
        int cchSrc,
        [Out] char[]? lpDestStr,
        int cchDest,
        IntPtr lpVersionInformation,
        IntPtr lpReserved,
        IntPtr sortHandle);
}
