using System.Text;
using System.Text.Json;

namespace TransIme.Core.History;

public sealed record HistoryEntry(
    DateTime TimestampUtc,
    string Source,
    string Translation,
    string Direction,
    string Engine,
    bool IsWord);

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
            // Deduplicate consecutive identical entries
            if (_entries.Count > 0 &&
                string.Equals(_entries[0].Source, s, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(_entries[0].Translation, t, StringComparison.Ordinal))
            {
                return;
            }

            _entries.Insert(0, new HistoryEntry(DateTime.UtcNow, s, t, direction, engine, isWord));
            if (_entries.Count > MaxEntries)
            {
                _entries.RemoveRange(MaxEntries, _entries.Count - MaxEntries);
            }
            SaveToDiskLocked();
        }

        HistoryChanged?.Invoke();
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

    public void ExportCsv(string filePath)
    {
        IReadOnlyList<HistoryEntry> snapshot = GetAll();
        var sb = new StringBuilder();
        sb.AppendLine("Timestamp,Direction,Type,Source,Translation,Engine");
        foreach (var e in snapshot)
        {
            string localTime = e.TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
            string kind = e.IsWord ? "Word" : "Sentence";
            sb.AppendLine($"{CsvEscape(localTime)},{CsvEscape(e.Direction)},{kind},{CsvEscape(e.Source)},{CsvEscape(e.Translation)},{CsvEscape(e.Engine)}");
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
            File.WriteAllText(_filePath, json, new UTF8Encoding(false));
        }
        catch { }
    }
}
