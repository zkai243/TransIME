using TransIme.Core.Config;

namespace TransIme.Core.Translation;

/// <summary>
/// Dynamically routes translation requests to Local Offline NMT, Azure Translator v3,
/// OpenAI-Compatible API, or Phase 1 Mock based on live AppSettings.
/// </summary>
public sealed class SwitchableTranslationProvider : ITranslationProvider
{
    private readonly Func<AppSettings> _settingsAccessor;
    private readonly MockTranslationProvider _mockProvider;
    private readonly OpenAiCompatibleTranslationProvider _openAiProvider;
    private readonly AzureTranslatorProvider _azureProvider;
    private readonly LocalNmtTranslationProvider _localNmtProvider;

    public SwitchableTranslationProvider(
        Func<AppSettings> settingsAccessor,
        MockTranslationProvider mockProvider,
        OpenAiCompatibleTranslationProvider openAiProvider,
        AzureTranslatorProvider azureProvider,
        LocalNmtTranslationProvider localNmtProvider)
    {
        _settingsAccessor = settingsAccessor;
        _mockProvider = mockProvider;
        _openAiProvider = openAiProvider;
        _azureProvider = azureProvider;
        _localNmtProvider = localNmtProvider;
    }

    public string ProviderName => _settingsAccessor().Backend switch
    {
        TranslationBackendKind.LocalNmt => _localNmtProvider.ProviderName,
        TranslationBackendKind.AzureTranslator => _azureProvider.ProviderName,
        TranslationBackendKind.OpenAiCompatible => _openAiProvider.ProviderName,
        _ => _mockProvider.ProviderName
    };

    public async Task<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken)
    {
        var settings = _settingsAccessor();

        // For OpenAI-compatible LLMs, glossary is injected directly into the system prompt.
        // For NMT / Azure / Mock, protect glossary terms with safe placeholder tokens and restore after translation.
        var glossary = settings.Backend == TranslationBackendKind.OpenAiCompatible
            ? []
            : GlossaryHelper.Parse(settings.GlossaryText);

        var (protectedText, tokenMap) = GlossaryHelper.ProtectTerms(request.SourceText, glossary);
        var effectiveReq = tokenMap.Count > 0
            ? request with { SourceText = protectedText }
            : request;

        TranslationResult res = settings.Backend switch
        {
            TranslationBackendKind.LocalNmt => await _localNmtProvider.TranslateAsync(effectiveReq, cancellationToken),
            TranslationBackendKind.AzureTranslator => await _azureProvider.TranslateAsync(effectiveReq, cancellationToken),
            TranslationBackendKind.OpenAiCompatible => await _openAiProvider.TranslateAsync(effectiveReq, cancellationToken),
            _ => await _mockProvider.TranslateAsync(effectiveReq, cancellationToken)
        };

        if (res.Success && tokenMap.Count > 0)
        {
            res = res with { TranslatedText = GlossaryHelper.RestoreTerms(res.TranslatedText, tokenMap) };
        }

        return res;
    }
}
