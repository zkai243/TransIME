namespace TransIme.Core.Translation;

public enum MockTranslationMode
{
    Normal,
    Slow,
    Failure,
    OutOfOrder
}

/// <summary>
/// Phase 1 Mock translation provider (no API key required).
/// Simulates normal response, slow latency, failure/timeout, and out-of-order arrival
/// to verify input pipeline safety before connecting any cloud API.
/// </summary>
public sealed class MockTranslationProvider : ITranslationProvider
{
    private static readonly Dictionary<string, string> KnownSamples = new(StringComparer.Ordinal)
    {
        ["你好世界"] = "Hello, world.",
        ["今天天气很好"] = "The weather is great today.",
        ["我们现在开始测试"] = "Let's start testing now.",
        ["中文翻译输入法"] = "Chinese-to-English translation input method.",
        ["技术验证原型"] = "Technical verification prototype.",
        ["谢谢"] = "Thank you.",
        ["请问可以发送邮件吗"] = "Could you please send the email?",
    };

    private int _outOfOrderCounter;

    public MockTranslationMode Mode { get; set; } = MockTranslationMode.Normal;
    public int NormalDelayMs { get; set; } = 220;
    public int SlowDelayMs { get; set; } = 2500;

    public string ProviderName => $"MockTranslator ({Mode})";

    public async Task<TranslationResult> TranslateAsync(
        TranslationRequest request,
        CancellationToken cancellationToken)
    {
        var mode = Mode;
        int delayMs = mode switch
        {
            MockTranslationMode.Normal => NormalDelayMs,
            MockTranslationMode.Slow => SlowDelayMs,
            MockTranslationMode.Failure => 350,
            MockTranslationMode.OutOfOrder =>
                (Interlocked.Increment(ref _outOfOrderCounter) % 2 == 1) ? 1800 : 180,
            _ => NormalDelayMs
        };

        if (delayMs > 0)
        {
            await Task.Delay(delayMs, cancellationToken);
        }

        if (mode == MockTranslationMode.Failure)
        {
            return new TranslationResult(
                request.RequestId,
                Success: false,
                TranslatedText: string.Empty,
                ErrorMessage: "[Mock] Simulated network timeout / API error.");
        }

        if (request.Direction == TranslationDirection.EnToZh)
        {
            return new TranslationResult(
                request.RequestId,
                Success: true,
                TranslatedText: $"[模拟英译中] {request.SourceText}");
        }

        string english = KnownSamples.TryGetValue(request.SourceText, out var exact)
            ? exact
            : $"[Mock EN #{request.RequestId}] {request.SourceText}";

        return new TranslationResult(
            request.RequestId,
            Success: true,
            TranslatedText: english);
    }
}
