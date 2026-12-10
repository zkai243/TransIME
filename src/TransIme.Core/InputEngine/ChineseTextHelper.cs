using System.Runtime.InteropServices;

namespace TransIme.Core.InputEngine;

/// <summary>
/// Native Windows Simplified -> Traditional Chinese converter (via kernel32 LCMapStringEx, zero external DLLs)
/// plus dynamic Mainland IME smart candidates (date/time/weekday/common emoji).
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
        ["tixing"] = ["💡"]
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
