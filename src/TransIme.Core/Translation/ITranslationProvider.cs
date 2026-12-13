namespace TransIme.Core.Translation;

public enum TranslationDirection
{
    ZhToEn,
    EnToZh
}

public sealed record TranslationRequest(
    long RequestId,
    string SourceText,
    long ContextVersion,
    TranslationDirection Direction = TranslationDirection.ZhToEn,
    bool BypassCache = false)
{
    public string SourceChinese => SourceText;
}

public sealed record TranslationResult(
    long RequestId,
    bool Success,
    string TranslatedText,
    string? ErrorMessage = null)
{
    public string TranslatedEnglish => TranslatedText;
}

public interface ITranslationProvider
{
    string ProviderName { get; }
    Task<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken);
}

public interface IStreamingTranslationProvider : ITranslationProvider
{
    Task<TranslationResult> TranslateStreamingAsync(
        TranslationRequest request,
        Action<string>? onPartialText,
        CancellationToken cancellationToken);
}
