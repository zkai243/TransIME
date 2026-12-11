using System.Text;
using System.Text.Json;

namespace TransIme.Core.History;

public sealed record HistoryEntry(
    DateTime TimestampUtc,
    string Source,
    string Translation,
    string Direction,
    string Engine,
    bool IsWord,
    bool IsStarred = false);

/// <summary>
/// Thread-safe local translation history & vocabulary book persisted as JSON in %LOCALAPPDATA%\TransIME\history.json.
/// </summary>
public sealed class TranslationHistoryStore
{
    private const int MaxEntries = 150;
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly object _sync = new();
    private readonly string _filePath;
    private readonly List<HistoryEntry> _entries = [];

    public event Action? HistoryChanged;

    public TranslationHistoryStore(string? customDirectory = null)
    {
        string dir = customDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TransIME");
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, "history.json");
        LoadFromDiskLocked();
    }

    public IReadOnlyList<HistoryEntry> GetAll()
    {
        lock (_sync)
        {
            return _entries.ToArray();
        }
    }

    public void Add(string source, string translation, string direction, string engine, bool isWord)
    {
        string s = source.Trim();
        string t = translation.Trim();
        if (string.IsNullOrEmpty(s) || string.IsNullOrEmpty(t)) return;

        lock (_sync)
        {
            // Deduplicate consecutive identical entries (preserve star state)
            if (_entries.Count > 0 &&
                string.Equals(_entries[0].Source, s, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(_entries[0].Translation, t, StringComparison.Ordinal))
            {
                return;
            }

            bool wasStarred = _entries.Any(e => e.IsStarred && string.Equals(e.Source, s, StringComparison.OrdinalIgnoreCase));
            _entries.Insert(0, new HistoryEntry(DateTime.UtcNow, s, t, direction, engine, isWord, wasStarred));
            if (_entries.Count > MaxEntries)
            {
                // Prefer evicting oldest non-starred entries first
                int evictIdx = _entries.FindLastIndex(e => !e.IsStarred);
                if (evictIdx < 0) evictIdx = _entries.Count - 1;
                _entries.RemoveAt(evictIdx);
            }
            SaveToDiskLocked();
        }

        HistoryChanged?.Invoke();
    }

    public bool IsStarred(string source)
    {
        string s = source.Trim();
        if (string.IsNullOrEmpty(s)) return false;
        lock (_sync)
        {
            return _entries.Any(e => e.IsStarred && string.Equals(e.Source, s, StringComparison.OrdinalIgnoreCase));
        }
    }

    public bool ToggleStar(string source, string translation, string direction, string engine, bool isWord)
    {
        string s = source.Trim();
        string t = translation.Trim();
        if (string.IsNullOrEmpty(s)) return false;

        bool nowStarred;
        lock (_sync)
        {
            bool anyMatching = false;
            bool wasStarred = false;
            for (int i = 0; i < _entries.Count; i++)
            {
                if (string.Equals(_entries[i].Source, s, StringComparison.OrdinalIgnoreCase))
                {
                    anyMatching = true;
                    if (_entries[i].IsStarred) wasStarred = true;
                }
            }

            if (anyMatching)
            {
                nowStarred = !wasStarred;
                for (int i = 0; i < _entries.Count; i++)
                {
                    if (string.Equals(_entries[i].Source, s, StringComparison.OrdinalIgnoreCase))
                    {
                        _entries[i] = _entries[i] with { IsStarred = nowStarred };
                    }
                }
            }
            else
            {
                nowStarred = true;
                _entries.Insert(0, new HistoryEntry(DateTime.UtcNow, s, t, direction, engine, isWord, true));
            }
            SaveToDiskLocked();
        }

        HistoryChanged?.Invoke();
        return nowStarred;
    }

    public void Clear()
    {
        lock (_sync)
        {
            _entries.Clear();
            SaveToDiskLocked();
        }
        HistoryChanged?.Invoke();
    }

    public int MergeEntries(IEnumerable<HistoryEntry> incoming)
    {
        int added = 0;
        lock (_sync)
        {
            foreach (var item in incoming)
            {
                if (string.IsNullOrWhiteSpace(item.Source) || string.IsNullOrWhiteSpace(item.Translation)) continue;
                int existingIdx = _entries.FindIndex(e =>
                    string.Equals(e.Source, item.Source, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(e.Translation, item.Translation, StringComparison.Ordinal));
                if (existingIdx >= 0)
                {
                    if (item.IsStarred && !_entries[existingIdx].IsStarred)
                    {
                        _entries[existingIdx] = _entries[existingIdx] with { IsStarred = true };
                        added++;
                    }
                    continue;
                }

                _entries.Add(item);
                added++;
            }

            if (added > 0)
            {
                _entries.Sort((a, b) => b.TimestampUtc.CompareTo(a.TimestampUtc));
                while (_entries.Count > MaxEntries)
                {
                    int evictIdx = _entries.FindLastIndex(e => !e.IsStarred);
                    if (evictIdx < 0) evictIdx = _entries.Count - 1;
                    _entries.RemoveAt(evictIdx);
                }
                SaveToDiskLocked();
            }
        }

        if (added > 0) HistoryChanged?.Invoke();
        return added;
    }

    public void ExportCsv(string filePath)
    {
        IReadOnlyList<HistoryEntry> snapshot = GetAll();
        var sb = new StringBuilder();
        sb.AppendLine("Timestamp,Direction,Type,Starred,Source,Translation,Engine");
        foreach (var e in snapshot)
        {
            string localTime = e.TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
            string kind = e.IsWord ? "Word" : "Sentence";
            string star = e.IsStarred ? "Yes" : "No";
            sb.AppendLine($"{CsvEscape(localTime)},{CsvEscape(e.Direction)},{kind},{star},{CsvEscape(e.Source)},{CsvEscape(e.Translation)},{CsvEscape(e.Engine)}");
        }
        File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    private static string CsvEscape(string value)
    {
        string clean = value.Replace("\r", " ").Replace("\n", " / ");
        return $"\"{clean.Replace("\"", "\"\"")}\"";
    }

    private void LoadFromDiskLocked()
    {
        if (!File.Exists(_filePath)) return;
        try
        {
            string json = File.ReadAllText(_filePath);
            var loaded = JsonSerializer.Deserialize<List<HistoryEntry>>(json);
            if (loaded != null)
            {
                _entries.Clear();
                _entries.AddRange(loaded.Take(MaxEntries));
            }
        }
        catch { }
    }

    private void SaveToDiskLocked()
    {
        try
        {
            string json = JsonSerializer.Serialize(_entries, JsonOpts);
            string tempPath = _filePath + ".tmp";
            File.WriteAllText(tempPath, json, new UTF8Encoding(false));
            File.Move(tempPath, _filePath, overwrite: true);
        }
        catch { }
    }
}
