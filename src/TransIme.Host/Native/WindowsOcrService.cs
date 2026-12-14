using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using TransIme.Core.Selection;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace TransIme.Host.Native;

public sealed record OcrRecognitionResult(
    bool Success,
    string Text,
    string? ErrorMessage = null,
    string? Diagnostics = null);

/// <summary>
/// Zero-dependency offline OCR powered by Windows 10/11 built-in Windows.Media.Ocr.OcrEngine.
/// Applies small-crop upscaling, background-matched quiet-zone padding, multi-language candidate
/// evaluation (English + Chinese + user profile), and adaptive contrast-enhanced grayscale retry
/// for scanned, serif, low-contrast, or dark-mode screenshots.
/// </summary>
public static class WindowsOcrService
{
    private const int QuietZonePaddingPx = 32;
    private const int MaxWorkingDimension = 3600;

    public static Task<OcrRecognitionResult> RecognizeAsync(
        Bitmap bitmap,
        CancellationToken cancellationToken = default)
    {
        return RecognizeAsync(bitmap, isKnownEnglishWord: null, cancellationToken);
    }

    public static async Task<OcrRecognitionResult> RecognizeAsync(
        Bitmap bitmap,
        Func<string, bool>? isKnownEnglishWord,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var engines = BuildCandidateEngines();
            if (engines.Count == 0)
            {
                return new OcrRecognitionResult(
                    false,
                    string.Empty,
                    "当前 Windows 系统未安装任何 OCR 语言包（可在 Windows「设置 → 时间和语言 → 语言」中安装中文或英语语言包）。");
            }

            // Pass 1: Upscale small crops (14–20px UI/PDF text) to ~40px+ cap height and add a
            // background-matched quiet-zone margin so Windows.Media.Ocr never clips edge glyphs.
            using var preparedColor = PrepareUpscaledPaddedBitmap(bitmap, out Color borderBg);
            double borderLuminance = 0.299 * borderBg.R + 0.587 * borderBg.G + 0.114 * borderBg.B;
            bool isDarkBackground = borderLuminance < 110.0;

            var best = await EvaluateVariantAsync(
                preparedColor,
                "color-upscaled",
                engines,
                isKnownEnglishWord,
                cancellationToken);

            // Pass 2: Run contrast-stretched, mildly sharpened grayscale (and dark-mode inversion)
            // when Pass 1 is empty, has suspicious OCR artifacts / unknown English words, or dark mode.
            bool shouldRunEnhanced =
                OcrTextProcessor.NeedsEnhancedRetry(best.Text, isKnownEnglishWord) ||
                (isDarkBackground && best.Score < 60.0);

            Bitmap? enhancedGray = null;
            try
            {
                if (shouldRunEnhanced)
                {
                    enhancedGray = CreateContrastEnhancedGrayscaleBitmap(preparedColor, invertDarkMode: isDarkBackground);
                    var enhancedRes = await EvaluateVariantAsync(
                        enhancedGray,
                        isDarkBackground ? "gray-inverted" : "gray-enhanced",
                        engines,
                        isKnownEnglishWord,
                        cancellationToken);

                    if (enhancedRes.Score > best.Score)
                    {
                        best = enhancedRes;
                    }
                }

                // Pass 3: Emergency Otsu binarization fallback ONLY if both prior passes returned nothing
                if (string.IsNullOrWhiteSpace(best.Text))
                {
                    enhancedGray ??= CreateContrastEnhancedGrayscaleBitmap(preparedColor, invertDarkMode: isDarkBackground);
                    using var binarized = CreateOtsuBinarizedBitmap(enhancedGray);
                    var binRes = await EvaluateVariantAsync(
                        binarized,
                        "otsu-binary",
                        engines,
                        isKnownEnglishWord,
                        cancellationToken);

                    if (binRes.Score > best.Score)
                    {
                        best = binRes;
                    }
                }
            }
            finally
            {
                enhancedGray?.Dispose();
            }

            if (string.IsNullOrWhiteSpace(best.Text))
            {
                return new OcrRecognitionResult(
                    false,
                    string.Empty,
                    "未在选区中识别到文字，请尝试框选更清晰的区域。",
                    best.Diagnostics);
            }

            return new OcrRecognitionResult(true, best.Text, ErrorMessage: null, Diagnostics: best.Diagnostics);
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

    private readonly record struct VariantEvaluation(string Text, double Score, string Diagnostics);

    private static async Task<VariantEvaluation> EvaluateVariantAsync(
        Bitmap bitmap,
        string variantName,
        List<OcrEngine> engines,
        Func<string, bool>? isKnownEnglishWord,
        CancellationToken cancellationToken)
    {
        using var softwareBitmap = await ToSoftwareBitmapAsync(bitmap, cancellationToken);

        string bestText = string.Empty;
        double bestScore = double.NegativeInfinity;
        string bestLang = "none";

        // Evaluate ALL candidate engines (typically 2: en-US + zh-Hans) without premature early-exit,
        // so Chinese system OCR cannot shadow the dedicated English OCR engine on English screenshots.
        foreach (var engine in engines)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await engine.RecognizeAsync(softwareBitmap).AsTask(cancellationToken);
            string formatted = FormatOcrResult(result);
            string langTag = engine.RecognizerLanguage.LanguageTag;
            double score = OcrTextProcessor.ScoreCandidate(formatted, langTag, isKnownEnglishWord);
            if (score > bestScore)
            {
                bestScore = score;
                bestText = formatted;
                bestLang = langTag;
            }
        }

        return new VariantEvaluation(bestText, bestScore, $"{bestLang}/{variantName}(score={bestScore:F1})");
    }

    private static async Task<SoftwareBitmap> ToSoftwareBitmapAsync(Bitmap bitmap, CancellationToken cancellationToken)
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
        return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied)
            .AsTask(cancellationToken);
    }

    private static List<OcrEngine> BuildCandidateEngines()
    {
        var list = new List<OcrEngine>(3);
        var seenTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(OcrEngine? engine)
        {
            if (engine != null && seenTags.Add(engine.RecognizerLanguage.LanguageTag))
            {
                list.Add(engine);
            }
        }

        var available = OcrEngine.AvailableRecognizerLanguages;

        // 1. Dedicated English recognizer (prefer en-US, else any en-*)
        Language? bestEn = available.FirstOrDefault(l =>
            l.LanguageTag.Equals("en-US", StringComparison.OrdinalIgnoreCase))
            ?? available.FirstOrDefault(l =>
                l.LanguageTag.StartsWith("en", StringComparison.OrdinalIgnoreCase));
        if (bestEn != null)
        {
            TryAdd(OcrEngine.TryCreateFromLanguage(bestEn));
        }

        // 2. Dedicated Simplified Chinese recognizer (prefer zh-Hans-CN / zh-CN / zh-Hans*)
        Language? bestZhHans = available.FirstOrDefault(l =>
            l.LanguageTag.Equals("zh-Hans-CN", StringComparison.OrdinalIgnoreCase) ||
            l.LanguageTag.Equals("zh-CN", StringComparison.OrdinalIgnoreCase))
            ?? available.FirstOrDefault(l =>
                l.LanguageTag.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase));
        if (bestZhHans != null)
        {
            TryAdd(OcrEngine.TryCreateFromLanguage(bestZhHans));
        }

        // 3. System user-profile default (adds zh-Hant, ja, ko, or European language if not already present)
        TryAdd(OcrEngine.TryCreateFromUserProfileLanguages());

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

        var lineInfos = new List<OcrLineInfo>(result.Lines.Count);
        foreach (var line in result.Lines)
        {
            string raw = line.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(raw)) continue;

            double left = double.MaxValue;
            double top = double.MaxValue;
            double right = double.MinValue;
            double bottom = double.MinValue;

            if (line.Words != null && line.Words.Count > 0)
            {
                foreach (var word in line.Words)
                {
                    var r = word.BoundingRect;
                    if (r.X < left) left = r.X;
                    if (r.Y < top) top = r.Y;
                    if (r.X + r.Width > right) right = r.X + r.Width;
                    if (r.Y + r.Height > bottom) bottom = r.Y + r.Height;
                }
            }

            if (left == double.MaxValue)
            {
                lineInfos.Add(new OcrLineInfo(raw, 0, 0, 0, 0));
            }
            else
            {
                lineInfos.Add(new OcrLineInfo(raw, left, top, Math.Max(0, right - left), Math.Max(0, bottom - top)));
            }
        }

        return OcrTextProcessor.MergeOcrLines(lineInfos);
    }

    private static Bitmap PrepareUpscaledPaddedBitmap(Bitmap source, out Color borderBgColor)
    {
        borderBgColor = EstimateMedianBorderColor(source);

        int maxDim = (int)Math.Min(OcrEngine.MaxImageDimension, (uint)MaxWorkingDimension);
        int minSide = Math.Min(source.Width, source.Height);
        int maxSide = Math.Max(source.Width, source.Height);

        double scale = 1.0;
        if (minSide < 120)
        {
            scale = 3.0;
        }
        else if (minSide < 280 || maxSide < 900)
        {
            scale = 2.0;
        }
        else if (minSide < 480 && maxSide < 1400)
        {
            scale = 1.5;
        }

        int pad = QuietZonePaddingPx;
        int maxContentDim = Math.Max(64, maxDim - 2 * pad);
        double maxAllowedScale = Math.Min((double)maxContentDim / Math.Max(1, source.Width),
                                          (double)maxContentDim / Math.Max(1, source.Height));
        scale = Math.Min(scale, maxAllowedScale);
        if (scale <= 0) scale = 1.0;

        int scaledW = Math.Max(1, (int)Math.Round(source.Width * scale));
        int scaledH = Math.Max(1, (int)Math.Round(source.Height * scale));

        var dest = new Bitmap(scaledW + 2 * pad, scaledH + 2 * pad, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(dest))
        {
            g.Clear(borderBgColor);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;

            // TileFlipXY prevents GDI+ bicubic sampling transparent black outside source bounds
            using var attrs = new ImageAttributes();
            attrs.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(
                source,
                new Rectangle(pad, pad, scaledW, scaledH),
                0,
                0,
                source.Width,
                source.Height,
                GraphicsUnit.Pixel,
                attrs);
        }

        return dest;
    }

    private static Color EstimateMedianBorderColor(Bitmap source)
    {
        int w = source.Width;
        int h = source.Height;
        if (w <= 0 || h <= 0) return Color.White;

        var rs = new List<byte>(128);
        var gs = new List<byte>(128);
        var bs = new List<byte>(128);

        int stepX = Math.Max(1, w / 48);
        int stepY = Math.Max(1, h / 48);

        void Sample(int x, int y)
        {
            Color c = source.GetPixel(x, y);
            rs.Add(c.R);
            gs.Add(c.G);
            bs.Add(c.B);
        }

        for (int x = 0; x < w; x += stepX)
        {
            Sample(x, 0);
            if (h > 1) Sample(x, h - 1);
        }
        for (int y = 0; y < h; y += stepY)
        {
            Sample(0, y);
            if (w > 1) Sample(w - 1, y);
        }

        if (rs.Count == 0) return Color.White;
        rs.Sort();
        gs.Sort();
        bs.Sort();
        int mid = rs.Count / 2;
        return Color.FromArgb(255, rs[mid], gs[mid], bs[mid]);
    }

    private static Bitmap CreateContrastEnhancedGrayscaleBitmap(Bitmap source32bpp, bool invertDarkMode)
    {
        int w = source32bpp.Width;
        int h = source32bpp.Height;
        var rect = new Rectangle(0, 0, w, h);

        byte[] srcBytes;
        int stride;
        var srcData = source32bpp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            stride = srcData.Stride;
            srcBytes = new byte[stride * h];
            Marshal.Copy(srcData.Scan0, srcBytes, 0, srcBytes.Length);
        }
        finally
        {
            source32bpp.UnlockBits(srcData);
        }

        int totalPixels = w * h;
        byte[] gray = new byte[totalPixels];
        int[] hist = new int[256];

        for (int y = 0; y < h; y++)
        {
            int rowOff = y * stride;
            int grayRow = y * w;
            for (int x = 0; x < w; x++)
            {
                int px = rowOff + x * 4;
                int lum = (srcBytes[px] * 29 + srcBytes[px + 1] * 150 + srcBytes[px + 2] * 77) >> 8;
                if (invertDarkMode) lum = 255 - lum;
                byte b = (byte)Math.Clamp(lum, 0, 255);
                gray[grayRow + x] = b;
                hist[b]++;
            }
        }

        // Percentile contrast stretch: push faint scanned paper/watermark gray to pure white (255)
        // while keeping dark ink crisp and preserving anti-aliased serif edges.
        int lowTarget = (int)(totalPixels * 0.015);
        int highTarget = (int)(totalPixels * 0.88);
        int pLow = 0;
        int pHigh = 255;
        int cum = 0;
        for (int i = 0; i < 256; i++)
        {
            cum += hist[i];
            if (cum >= lowTarget)
            {
                pLow = i;
                break;
            }
        }
        cum = 0;
        for (int i = 0; i < 256; i++)
        {
            cum += hist[i];
            if (cum >= highTarget)
            {
                pHigh = i;
                break;
            }
        }

        byte[] stretched = new byte[totalPixels];
        if (pHigh - pLow >= 20)
        {
            double invSpan = 255.0 / (pHigh - pLow);
            for (int i = 0; i < totalPixels; i++)
            {
                int v = (int)Math.Round((gray[i] - pLow) * invSpan);
                stretched[i] = (byte)Math.Clamp(v, 0, 255);
            }
        }
        else
        {
            System.Buffer.BlockCopy(gray, 0, stretched, 0, totalPixels);
        }

        // Mild 3x3 unsharp mask (amount = 0.35) to separate tight serif strokes cleanly
        byte[] outBytes = new byte[stride * h];
        for (int y = 0; y < h; y++)
        {
            int rowOff = y * stride;
            int ym = Math.Max(0, y - 1) * w;
            int y0 = y * w;
            int yp = Math.Min(h - 1, y + 1) * w;

            for (int x = 0; x < w; x++)
            {
                int xm = Math.Max(0, x - 1);
                int xp = Math.Min(w - 1, x + 1);
                int center = stretched[y0 + x];
                int sum =
                    stretched[ym + xm] + stretched[ym + x] + stretched[ym + xp] +
                    stretched[y0 + xm] + center + stretched[y0 + xp] +
                    stretched[yp + xm] + stretched[yp + x] + stretched[yp + xp];
                double avg = sum / 9.0;
                int sharp = (int)Math.Round(center + 0.35 * (center - avg));
                byte v = (byte)Math.Clamp(sharp, 0, 255);

                int px = rowOff + x * 4;
                outBytes[px] = v;
                outBytes[px + 1] = v;
                outBytes[px + 2] = v;
                outBytes[px + 3] = 255;
            }
        }

        var dest = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var dstData = dest.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            Marshal.Copy(outBytes, 0, dstData.Scan0, outBytes.Length);
        }
        finally
        {
            dest.UnlockBits(dstData);
        }

        return dest;
    }

    private static Bitmap CreateOtsuBinarizedBitmap(Bitmap grayscale32bpp)
    {
        int w = grayscale32bpp.Width;
        int h = grayscale32bpp.Height;
        var rect = new Rectangle(0, 0, w, h);

        byte[] bytes;
        int stride;
        var srcData = grayscale32bpp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            stride = srcData.Stride;
            bytes = new byte[stride * h];
            Marshal.Copy(srcData.Scan0, bytes, 0, bytes.Length);
        }
        finally
        {
            grayscale32bpp.UnlockBits(srcData);
        }

        int[] hist = new int[256];
        int total = w * h;
        for (int y = 0; y < h; y++)
        {
            int rowOff = y * stride;
            for (int x = 0; x < w; x++)
            {
                hist[bytes[rowOff + x * 4]]++;
            }
        }

        double sumAll = 0;
        for (int t = 0; t < 256; t++) sumAll += t * (double)hist[t];

        double sumB = 0;
        int wB = 0;
        double maxVar = -1;
        int threshold = 128;

        for (int t = 0; t < 256; t++)
        {
            wB += hist[t];
            if (wB == 0) continue;
            int wF = total - wB;
            if (wF == 0) break;

            sumB += t * (double)hist[t];
            double mB = sumB / wB;
            double mF = (sumAll - sumB) / wF;
            double diff = mB - mF;
            double betweenVar = (double)wB * wF * diff * diff;
            if (betweenVar > maxVar)
            {
                maxVar = betweenVar;
                threshold = t;
            }
        }

        for (int y = 0; y < h; y++)
        {
            int rowOff = y * stride;
            for (int x = 0; x < w; x++)
            {
                int px = rowOff + x * 4;
                byte v = bytes[px] <= threshold ? (byte)0 : (byte)255;
                bytes[px] = v;
                bytes[px + 1] = v;
                bytes[px + 2] = v;
                bytes[px + 3] = 255;
            }
        }

        var dest = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var dstData = dest.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            Marshal.Copy(bytes, 0, dstData.Scan0, bytes.Length);
        }
        finally
        {
            dest.UnlockBits(dstData);
        }

        return dest;
    }
}
