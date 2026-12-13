using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace TransIme.Host.Native;

public sealed record OcrRecognitionResult(bool Success, string Text, string? ErrorMessage = null);

/// <summary>
/// Zero-dependency offline OCR powered by Windows 10/11 built-in Windows.Media.Ocr.OcrEngine.
/// </summary>
public static partial class WindowsOcrService
{
    public static async Task<OcrRecognitionResult> RecognizeAsync(Bitmap bitmap, CancellationToken cancellationToken = default)
    {
        try
        {
            using var ms = new MemoryStream();
            bitmap.Save(ms, ImageFormat.Png);
            byte[] pngBytes = ms.ToArray();

            using var ras = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(ras.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(pngBytes);
                await writer.StoreAsync().AsTask(cancellationToken);
                await writer.FlushAsync().AsTask(cancellationToken);
                writer.DetachStream();
            }

            ras.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(ras).AsTask(cancellationToken);
            using var softwareBitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied)
                .AsTask(cancellationToken);

            var engines = BuildCandidateEngines();
            if (engines.Count == 0)
            {
                return new OcrRecognitionResult(
                    false,
                    string.Empty,
                    "当前 Windows 系统未安装任何 OCR 语言包（可在 Windows「设置 → 时间和语言 → 语言」中安装中文或英语语言包）。");
            }

            string bestText = string.Empty;
            int bestScore = -1;

            foreach (var engine in engines)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var result = await engine.RecognizeAsync(softwareBitmap).AsTask(cancellationToken);
                string formatted = FormatOcrResult(result);
                int score = ScoreRecognizedText(formatted);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestText = formatted;
                }
                // Early exit when primary recognizer already got crisp readable text
                if (score >= 12) break;
            }

            if (string.IsNullOrWhiteSpace(bestText))
            {
                return new OcrRecognitionResult(false, string.Empty, "未在选区中识别到文字，请尝试框选更清晰的区域。");
            }

            return new OcrRecognitionResult(true, bestText);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new OcrRecognitionResult(false, string.Empty, $"OCR 识别失败：{ex.Message}");
        }
    }

    private static List<OcrEngine> BuildCandidateEngines()
    {
        var list = new List<OcrEngine>();
        var seenTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(OcrEngine? engine)
        {
            if (engine != null && seenTags.Add(engine.RecognizerLanguage.LanguageTag))
            {
                list.Add(engine);
            }
        }

        // Prefer English & Simplified Chinese recognizers when available, plus system profile default
        var available = OcrEngine.AvailableRecognizerLanguages;
        TryAdd(OcrEngine.TryCreateFromUserProfileLanguages());

        foreach (Language lang in available)
        {
            if (lang.LanguageTag.StartsWith("en", StringComparison.OrdinalIgnoreCase) ||
                lang.LanguageTag.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase) ||
                lang.LanguageTag.StartsWith("zh-CN", StringComparison.OrdinalIgnoreCase))
            {
                TryAdd(OcrEngine.TryCreateFromLanguage(lang));
            }
        }

        if (list.Count == 0 && available.Count > 0)
        {
            TryAdd(OcrEngine.TryCreateFromLanguage(available[0]));
        }

        return list;
    }

    private static string FormatOcrResult(OcrResult result)
    {
        if (result.Lines == null || result.Lines.Count == 0)
        {
            return string.Empty;
        }

        var lines = new List<string>(result.Lines.Count);
        foreach (var line in result.Lines)
        {
            string raw = line.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(raw)) continue;
            // Windows Chinese OCR inserts spaces between every CJK character; remove CJK-adjacent spaces while keeping English spaces
            string cleaned = CjkSpaceRegex().Replace(raw, string.Empty).Trim();
            if (!string.IsNullOrEmpty(cleaned))
            {
                lines.Add(cleaned);
            }
        }

        if (lines.Count == 0) return string.Empty;
        return string.Join(Environment.NewLine, lines);
    }

    private static int ScoreRecognizedText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        int score = 0;
        foreach (char c in text)
        {
            if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '\u4E00' && c <= '\u9FFF'))
            {
                score += 2;
            }
            else if (char.IsDigit(c))
            {
                score += 1;
            }
        }
        return score;
    }

    [GeneratedRegex(@"(?<=[\u4e00-\u9fff\u3000-\u303f\uff00-\uffef])\s+|\s+(?=[\u4e00-\u9fff\u3000-\u303f\uff00-\uffef])")]
    private static partial Regex CjkSpaceRegex();
}
