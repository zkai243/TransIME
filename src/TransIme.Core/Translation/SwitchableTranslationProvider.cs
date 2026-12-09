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

    public Task<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken)
    {
        return _settingsAccessor().Backend switch
        {
            TranslationBackendKind.LocalNmt => _localNmtProvider.TranslateAsync(request, cancellationToken),
            TranslationBackendKind.AzureTranslator => _azureProvider.TranslateAsync(request, cancellationToken),
            TranslationBackendKind.OpenAiCompatible => _openAiProvider.TranslateAsync(request, cancellationToken),
            _ => _mockProvider.TranslateAsync(request, cancellationToken)
        };
    }
}
