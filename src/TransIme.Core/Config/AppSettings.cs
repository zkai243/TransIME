using System.Text.Json;

namespace TransIme.Core.Config;

public enum TranslationBackendKind
{
    Mock,
    OpenAiCompatible,
    AzureTranslator,
    LocalNmt
}

public enum TranslationTone
{
    Standard,
    FormalEmail,
    CasualChat,
    TechnicalDocs
}

public sealed class AppSettings
{
    public TranslationBackendKind Backend { get; set; } = TranslationBackendKind.LocalNmt;
    public string ApiBaseUrl { get; set; } = "https://api.openai.com/v1";
    public string ModelName { get; set; } = "gpt-4o-mini";
    public string AzureEndpoint { get; set; } = "https://api.cognitive.microsofttranslator.com";
    public string AzureRegion { get; set; } = "eastasia";
    public int TimeoutSeconds { get; set; } = 12;
    public int MaxRetries { get; set; } = 1;
    public bool PreferLibrime { get; set; } = true;
    public string RimeSchemaId { get; set; } = "transime_pinyin";
    public bool EnableSelectionHotkey { get; set; } = true;
    public uint SelectionHotkeyModifiers { get; set; } = 0x0006; // MOD_CONTROL (2) | MOD_SHIFT (4)
    public uint SelectionHotkeyVk { get; set; } = 0x44;          // 'D'
    public bool EnableScreenshotHotkey { get; set; } = true;
    public uint ScreenshotHotkeyModifiers { get; set; } = 0x0003; // MOD_CONTROL (2) | MOD_ALT (1)
    public uint ScreenshotHotkeyVk { get; set; } = 0x53;          // 'S' (Ctrl + Alt + S)
    public uint TranslateModifiers { get; set; } = 0x0000;       // None (single key Tab)
    public uint TranslateVk { get; set; } = 0x09;                // VK_TAB
    public uint DirectChineseModifiers { get; set; } = 0x0004;   // MOD_SHIFT (4)
    public uint DirectChineseVk { get; set; } = 0x0D;            // VK_RETURN (Shift + Enter)
    public bool DirectChineseCommitByDefault { get; set; } = true; // true: Mainland China IME direct commit; false: original draft-first mode
    public bool EnableEnToZhInputMode { get; set; } = true;      // Scheme A: Ctrl+Shift+Q En->Zh input mode + auto-detect
    public bool EnableSelectionReplace { get; set; } = true;     // Scheme B: one-click replace in selection popup
    public bool ShowEcdictInSingleWordTranslate { get; set; } = true; // Single-word En->Zh: show ECDICT dictionary + concise commit
    public bool EnableFuzzyPinyin { get; set; } = false;         // Rime fuzzy pinyin (z/zh, c/ch, s/sh, l/n, in/ing, en/eng, an/ang)
    public bool EnableCommaPeriodPaging { get; set; } = false;   // Use ',' and '.' keys to flip candidate pages (like Sogou/WeChat optional mode)
    public bool VerticalCandidateLayout { get; set; } = false;   // Horizontal vs. Vertical candidate bar
    public int CandidateFontSize { get; set; } = 14;             // Candidate bar font size (12..20)
    public int CandidatePageSize { get; set; } = 5;              // Candidates per page (5..9)
    public string FloatingThemeMode { get; set; } = "Light";     // "Light" (default), "Dark", "Auto" (follow Windows theme)
    public string TargetLanguage { get; set; } = "en";           // Target language for Cloud LLM & Azure: en, ja, ko, fr, de, es, ru
    public bool HasCompletedOnboarding { get; set; } = false;    // Show 2-step welcome card in Overview until dismissed
    public TranslationTone Tone { get; set; } = TranslationTone.Standard;
    public string GlossaryText { get; set; } = string.Empty;
    public bool EnableOfflineWarmup { get; set; } = true;
    public bool FallbackToLocalNmtOnCloudError { get; set; } = true;
    public bool EnablePerAppModeMemory { get; set; } = true;
    public string DefaultEnglishApps { get; set; } = string.Empty; // Optional comma/newline-separated process names defaulting to English direct mode (e.g. "windowsterminal,powershell,cmd")
    public bool EnablePanguSpacing { get; set; } = false;
    public bool EnableHistoryRecording { get; set; } = true;
    public bool AutoSpeakSelectionWord { get; set; } = false;
    public bool EnableClipboardFallback { get; set; } = true;
    public bool EnableUpdateMirror { get; set; } = false;
    public string SkippedUpdateTag { get; set; } = string.Empty;
}

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly string _settingsPath;

    public SettingsStore(string? customDirectory = null)
    {
        string dir = customDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TransIME");
        Directory.CreateDirectory(dir);
        _settingsPath = Path.Combine(dir, "settings.json");
    }

    public AppSettings Load()
    {
        if (!File.Exists(_settingsPath))
        {
            return new AppSettings();
        }

        try
        {
            string json = File.ReadAllText(_settingsPath);
            return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        string json = JsonSerializer.Serialize(settings, JsonOpts);
        string tempPath = _settingsPath + ".tmp";
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _settingsPath, overwrite: true);
    }
}
