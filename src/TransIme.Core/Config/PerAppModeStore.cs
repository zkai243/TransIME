using System.Text.Json;

namespace TransIme.Core.Config;

/// <summary>
/// Persists per-application Chinese/English mode preferences across restarts
/// in a dedicated JSON file (%LOCALAPPDATA%\TransIME\app-modes.json) to avoid
/// contention with user-edited settings.json.
/// </summary>
public sealed class PerAppModeStore
{
    private const int MaxEntries = 200;
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly object _sync = new();
    private readonly string _storePath;

    public PerAppModeStore(string? customDirectory = null)
    {
        string dir = customDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TransIME");
        Directory.CreateDirectory(dir);
        _storePath = Path.Combine(dir, "app-modes.json");
    }

    public Dictionary<string, bool> Load()
    {
        var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        lock (_sync)
        {
            if (!File.Exists(_storePath))
            {
                return result;
            }

            try
            {
                string json = File.ReadAllText(_storePath);
                var loaded = JsonSerializer.Deserialize<Dictionary<string, bool>>(json);
                if (loaded != null)
                {
                    foreach (var kv in loaded)
                    {
                        if (!string.IsNullOrWhiteSpace(kv.Key))
                        {
                            result[kv.Key.Trim()] = kv.Value;
                            if (result.Count >= MaxEntries) break;
                        }
                    }
                }
            }
            catch
            {
            }
        }

        return result;
    }

    public void Save(IReadOnlyDictionary<string, bool> modes)
    {
        lock (_sync)
        {
            try
            {
                var trimmed = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in modes)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key))
                    {
                        trimmed[kv.Key.Trim()] = kv.Value;
                        if (trimmed.Count >= MaxEntries) break;
                    }
                }

                string json = JsonSerializer.Serialize(trimmed, JsonOpts);
                string tempPath = _storePath + ".tmp";
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, _storePath, overwrite: true);
            }
            catch
            {
            }
        }
    }
}
