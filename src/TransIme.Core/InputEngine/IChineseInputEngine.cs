namespace TransIme.Core.InputEngine;

public sealed record CandidateItem(string Text, int ConsumedPinyinLength);

public interface IChineseInputEngine : IDisposable
{
    string EngineName { get; }
    string PinyinBuffer { get; }
    IReadOnlyList<CandidateItem> Candidates { get; }

    bool FeedAsciiLetter(char c);
    bool Backspace();
    bool PageNext();
    bool PagePrev();
    string? SelectCandidate(int index);
    void Clear();
}
