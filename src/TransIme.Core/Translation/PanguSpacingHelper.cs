using System.Text.RegularExpressions;

namespace TransIme.Core.Translation;

/// <summary>
/// Adds clean spacing between CJK characters and ASCII letters/digits ("Pangu spacing"),
/// e.g. "使用TransIME输入法" -> "使用 TransIME 输入法".
/// </summary>
public static partial class PanguSpacingHelper
{
    [GeneratedRegex(@"([\u4e00-\u9fff])([A-Za-z0-9])")]
    private static partial Regex CjkBeforeAscii();

    [GeneratedRegex(@"([A-Za-z0-9])([\u4e00-\u9fff])")]
    private static partial Regex AsciiBeforeCjk();

    public static string Apply(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        string s = CjkBeforeAscii().Replace(text, "$1 $2");
        s = AsciiBeforeCjk().Replace(s, "$1 $2");
        return s;
    }
}
