using TransIme.Core.Config;

namespace TransIme.Core.Translation;

/// <summary>
/// Dynamically routes translation requests to Local Offline NMT, Azure Translator v3,
/// OpenAI-Compatible API, or Phase 1 Mock based on live AppSettings, with a bounded
/// in-memory LRU cache (256 entries) for instant 0 ms repeated lookups.
/// </summary>
public sealed class SwitchableTranslationProvider : IStreamingTranslationProvider
{
    private const int MaxCacheEntries = 256;
    private readonly object _cacheLock = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, string Value)>> _cacheMap = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Key, string Value)> _cacheLru = new();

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
        return TranslateStreamingAsync(request, onPartialText: null, cancellationToken);
    }

    public async Task<TranslationResult> TranslateStreamingAsync(
        TranslationRequest request,
        Action<string>? onPartialText,
        CancellationToken cancellationToken)
    {
        var settings = _settingsAccessor();
        string endpointTag = settings.Backend switch
        {
            TranslationBackendKind.OpenAiCompatible => $"{settings.ApiBaseUrl.Trim()}|{settings.ModelName.Trim()}",
            TranslationBackendKind.AzureTranslator => $"{settings.AzureEndpoint.Trim()}|{settings.AzureRegion.Trim()}",
            _ => string.Empty
        };
        string targetLang = string.IsNullOrWhiteSpace(settings.TargetLanguage) ? "en" : settings.TargetLanguage.Trim().ToLowerInvariant();
        string cacheKey = $"{settings.Backend}|{request.Direction}|{targetLang}|{settings.Tone}|{endpointTag}|{settings.GlossaryText}|{request.SourceText}";

        if (!request.BypassCache && settings.Backend != TranslationBackendKind.Mock && TryGetCached(cacheKey, out string cachedText))
        {
            return new TranslationResult(request.RequestId, true, cachedText);
        }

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
            TranslationBackendKind.OpenAiCompatible => await _openAiProvider.TranslateStreamingAsync(effectiveReq, onPartialText, cancellationToken),
            _ => await _mockProvider.TranslateAsync(effectiveReq, cancellationToken)
        };

        bool usedOfflineFallback = false;
        if (!res.Success &&
            settings.FallbackToLocalNmtOnCloudError &&
            targetLang == "en" &&
            (settings.Backend == TranslationBackendKind.AzureTranslator || settings.Backend == TranslationBackendKind.OpenAiCompatible) &&
            _localNmtProvider.IsModelAvailable)
        {
            var fallbackGlossary = GlossaryHelper.Parse(settings.GlossaryText);
            var (fbText, fbMap) = GlossaryHelper.ProtectTerms(request.SourceText, fallbackGlossary);
            var fbReq = fbMap.Count > 0 ? request with { SourceText = fbText } : request;
            var fbRes = await _localNmtProvider.TranslateAsync(fbReq, cancellationToken);
            if (fbRes.Success && !string.IsNullOrWhiteSpace(fbRes.TranslatedText))
            {
                string restored = fbMap.Count > 0
                    ? GlossaryHelper.RestoreTerms(fbRes.TranslatedText, fbMap)
                    : fbRes.TranslatedText;
                res = fbRes with { TranslatedText = restored };
                usedOfflineFallback = true;
            }
        }

        if (!usedOfflineFallback && res.Success && tokenMap.Count > 0)
        {
            res = res with { TranslatedText = GlossaryHelper.RestoreTerms(res.TranslatedText, tokenMap) };
        }

        if (!usedOfflineFallback && res.Success && !string.IsNullOrWhiteSpace(res.TranslatedText) && settings.Backend != TranslationBackendKind.Mock)
        {
            PutCache(cacheKey, res.TranslatedText);
        }

        return res;
    }

    private bool TryGetCached(string key, out string value)
    {
        lock (_cacheLock)
        {
            if (_cacheMap.TryGetValue(key, out var node))
            {
                _cacheLru.Remove(node);
                _cacheLru.AddFirst(node);
                value = node.Value.Value;
                return true;
            }
        }
        value = string.Empty;
        return false;
    }

    private void PutCache(string key, string value)
    {
        lock (_cacheLock)
        {
            if (_cacheMap.TryGetValue(key, out var existing))
            {
                _cacheLru.Remove(existing);
                existing.Value = (key, value);
                _cacheLru.AddFirst(existing);
                return;
            }

            var node = new LinkedListNode<(string Key, string Value)>((key, value));
            _cacheLru.AddFirst(node);
            _cacheMap[key] = node;

            if (_cacheLru.Count > MaxCacheEntries && _cacheLru.Last != null)
            {
                var oldest = _cacheLru.Last;
                _cacheLru.RemoveLast();
                _cacheMap.Remove(oldest.Value.Key);
            }
        }
    }
}
