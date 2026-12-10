using TransIme.Core.InputEngine;
using TransIme.Core.Translation;

namespace TransIme.Core.StateMachine;

public enum SessionPhase
{
    Idle,
    Composing,
    Translating,
    PreviewReady,
    Error,
    ContextInvalidated
}

public sealed record TranslationSessionSnapshot(
    SessionPhase Phase,
    string PinyinBuffer,
    IReadOnlyList<CandidateItem> Candidates,
    string ChineseDraft,
    string EnglishPreview,
    string StatusMessage,
    long ActiveRequestId,
    long CurrentContextVersion,
    long BoundContextVersion,
    int CaretX,
    int CaretY,
    int CaretHeight,
    bool IsVisible,
    int SelectedCandidateIndex = 0,
    bool IsPersistentDraftMode = false,
    bool IsHalfWidthPunctuation = false,
    bool IsEnToZhInputMode = false,
    TranslationDirection ActiveDirection = TranslationDirection.ZhToEn,
    string DictionaryHint = "",
    bool IsTraditionalChinese = false);
