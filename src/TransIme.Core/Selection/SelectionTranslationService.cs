using TransIme.Core.Translation;

namespace TransIme.Core.Selection;

public enum SelectionSourceEngine
{
    LocalEcdict,
    CloudOrMockEnToZh,
    Error
}

public sealed record SelectionTranslationResult(
    bool Success,
    string SourceEnglish,
    string ChineseResult,
    string Phonetic,
    string Tag,
    SelectionSourceEngine Engine,
    string? ErrorMessage = null);

public sealed class SelectionTranslationService
{
    private readonly EcdictLocalDictionary _dictionary;
    private readonly ITranslationProvider _translator;
    private long _nextRequestId = 100_000;

    public SelectionTranslationService(
        EcdictLocalDictionary dictionary,
        ITranslationProvider translator)
    {
        _dictionary = dictionary;
        _translator = translator;
    }

    public async Task<SelectionTranslationResult> TranslateSelectionAsync(
        string selectedText,
        CancellationToken cancellationToken)
    {
        string trimmed = selectedText.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return new SelectionTranslationResult(
                false, "", "", "", "", SelectionSourceEngine.Error, "未检测到有效选中文本");
        }

        // 1. Single English word -> prefer local ECDICT dictionary (millisecond lookup, zero network)
        if (EcdictLocalDictionary.IsSingleEnglishWord(trimmed))
        {
            var entry = _dictionary.LookupWord(trimmed);
            if (entry != null)
            {
                return new SelectionTranslationResult(
                    Success: true,
                    SourceEnglish: entry.Word,
                    ChineseResult: entry.Translation,
                    Phonetic: entry.Phonetic,
                    Tag: entry.Tag,
                    Engine: SelectionSourceEngine.LocalEcdict);
            }
        }

        // 2. Phrases, sentences, or OOV words -> EN-to-ZH cloud/mock translation provider
        long reqId = Interlocked.Increment(ref _nextRequestId);
        var req = new TranslationRequest(reqId, trimmed, ContextVersion: 0, TranslationDirection.EnToZh);
        var res = await _translator.TranslateAsync(req, cancellationToken);

        if (!res.Success)
        {
            return new SelectionTranslationResult(
                Success: false,
                SourceEnglish: trimmed,
                ChineseResult: string.Empty,
                Phonetic: string.Empty,
                Tag: string.Empty,
                Engine: SelectionSourceEngine.Error,
                ErrorMessage: res.ErrorMessage ?? "英译中失败，请稍后重试");
        }

        return new SelectionTranslationResult(
            Success: true,
            SourceEnglish: trimmed,
            ChineseResult: res.TranslatedText,
            Phonetic: string.Empty,
            Tag: _translator.ProviderName,
            Engine: SelectionSourceEngine.CloudOrMockEnToZh);
    }

    /// <summary>
    /// Verifies that the clipboard was NOT modified externally since our simulated Ctrl+C,
    /// preventing us from overwriting new content copied by the user.
    /// </summary>
    public static bool ShouldRestoreClipboard(uint sequenceAfterSimulatedCopy, uint currentSequence)
    {
        return sequenceAfterSimulatedCopy != 0 && currentSequence == sequenceAfterSimulatedCopy;
    }
}
