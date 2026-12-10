using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using TransIme.Core.Config;
using TransIme.Core.InputEngine;
using TransIme.Core.Security;
using TransIme.Core.Selection;
using TransIme.Core.Translation;
using TransIme.Host.Native;

namespace TransIme.Host.Views;

public partial class ControlPanelWindow : Window
{
    private readonly MockTranslationProvider _mockProvider;
    private readonly OpenAiCompatibleTranslationProvider _openAiProvider;
    private readonly AzureTranslatorProvider _azureProvider;
    private readonly SelectionTranslationService _selectionService;
    private readonly SelectionPopupWindow _selectionPopup;
    private readonly GlobalHotkeyManager _hotkeyManager;
    private readonly IChineseInputEngine _inputEngine;
    private readonly SettingsStore _settingsStore;
    private readonly DpapiSecretStore _secretStore;
    private readonly AppSettings _settings;
    private const int MaxUiLogLines = 500;
    private readonly Queue<string> _logLines = new(MaxUiLogLines + 1);
    private bool _initializing = true;

    public ControlPanelWindow(
        MockTranslationProvider mockProvider,
        OpenAiCompatibleTranslationProvider openAiProvider,
        AzureTranslatorProvider azureProvider,
        SelectionTranslationService selectionService,
        SelectionPopupWindow selectionPopup,
        GlobalHotkeyManager hotkeyManager,
        IChineseInputEngine inputEngine,
        SettingsStore settingsStore,
        DpapiSecretStore secretStore,
        AppSettings settings,
        string pipeName)
    {
        InitializeComponent();
        _mockProvider = mockProvider;
        _openAiProvider = openAiProvider;
        _azureProvider = azureProvider;
        _selectionService = selectionService;
        _selectionPopup = selectionPopup;
        _hotkeyManager = hotkeyManager;
        _inputEngine = inputEngine;
        _settingsStore = settingsStore;
        _secretStore = secretStore;
        _settings = settings;

        InitHotkeySelectors();

        string icoPath = Path.Combine(AppContext.BaseDirectory, "transime.ico");
        if (File.Exists(icoPath))
        {
            try
            {
                NavTabs.Tag = BitmapFrame.Create(new Uri(icoPath, UriKind.Absolute));
            }
            catch { }
        }

        string pipeFull = $"本地通信管道：\\\\.\\pipe\\{pipeName}（仅限当前用户 SID 访问）";
        PipeInfoText.Text = pipeFull;
        PipeInfoText.ToolTip = pipeFull;
        EngineBadgeText.Text = _inputEngine.EngineName;

        LoadSettingsToUi();
        _initializing = false;
    }

    private void LoadSettingsToUi()
    {
        BackendLocalNmtRadio.IsChecked = _settings.Backend == TranslationBackendKind.LocalNmt;
        BackendMockRadio.IsChecked = _settings.Backend == TranslationBackendKind.Mock;
        BackendAzureRadio.IsChecked = _settings.Backend == TranslationBackendKind.AzureTranslator;
        BackendCloudRadio.IsChecked = _settings.Backend == TranslationBackendKind.OpenAiCompatible;
        MockModesPanel.IsEnabled = _settings.Backend == TranslationBackendKind.Mock;
        UpdateBackendStatusText();

        AzureEndpointBox.Text = _settings.AzureEndpoint;
        AzureRegionBox.Text = _settings.AzureRegion;
        BaseUrlBox.Text = _settings.ApiBaseUrl;
        ModelNameBox.Text = _settings.ModelName;
        TimeoutBox.Text = _settings.TimeoutSeconds.ToString();
        RetriesBox.Text = _settings.MaxRetries.ToString();
        ClipboardFallbackCheckBox.IsChecked = _settings.EnableClipboardFallback;
        EnableEnToZhInputModeCheckBox.IsChecked = _settings.EnableEnToZhInputMode;
        EnableSelectionReplaceCheckBox.IsChecked = _settings.EnableSelectionReplace;
        SingleWordWithEcdictRadio.IsChecked = _settings.ShowEcdictInSingleWordTranslate;
        SingleWordDirectRadio.IsChecked = !_settings.ShowEcdictInSingleWordTranslate;
        ToneStandardRadio.IsChecked = _settings.Tone == TranslationTone.Standard;
        ToneFormalRadio.IsChecked = _settings.Tone == TranslationTone.FormalEmail;
        ToneCasualRadio.IsChecked = _settings.Tone == TranslationTone.CasualChat;
        ToneTechRadio.IsChecked = _settings.Tone == TranslationTone.TechnicalDocs;
        GlossaryTextBox.Text = _settings.GlossaryText;
        OfflineWarmupCheckBox.IsChecked = _settings.EnableOfflineWarmup;
        SchemaFlypyRadio.IsChecked = _settings.RimeSchemaId == "transime_flypy";
        SchemaPinyinRadio.IsChecked = _settings.RimeSchemaId != "transime_flypy";
        LaunchAtStartupCheckBox.IsChecked = StartupManager.IsEnabled();
        SelectCurrentHotkeyInCombos();
        UpdateKeyStatusText();
    }

    private void InitHotkeySelectors()
    {
        HotkeyKeyCombo.Items.Clear();
        for (char c = 'A'; c <= 'Z'; c++)
        {
            HotkeyKeyCombo.Items.Add(new ComboBoxItem { Content = c.ToString(), Tag = ((uint)c).ToString() });
        }
        for (int f = 1; f <= 12; f++)
        {
            HotkeyKeyCombo.Items.Add(new ComboBoxItem { Content = $"F{f}", Tag = ((uint)(0x6F + f)).ToString() });
        }

        TranslateKeyCombo.Items.Clear();
        TranslateKeyCombo.Items.Add(new ComboBoxItem { Content = "Tab", Tag = "9" });
        TranslateKeyCombo.Items.Add(new ComboBoxItem { Content = "Enter", Tag = "13" });
        TranslateKeyCombo.Items.Add(new ComboBoxItem { Content = "Space", Tag = "32" });
        for (char c = 'A'; c <= 'Z'; c++)
        {
            TranslateKeyCombo.Items.Add(new ComboBoxItem { Content = c.ToString(), Tag = ((uint)c).ToString() });
        }
        for (int f = 1; f <= 12; f++)
        {
            TranslateKeyCombo.Items.Add(new ComboBoxItem { Content = $"F{f}", Tag = ((uint)(0x6F + f)).ToString() });
        }
    }

    private void SelectCurrentHotkeyInCombos()
    {
        string modTag = _settings.SelectionHotkeyModifiers.ToString();
        HotkeyModCombo.SelectedIndex = 0;
        foreach (ComboBoxItem item in HotkeyModCombo.Items)
        {
            if (item.Tag?.ToString() == modTag) { HotkeyModCombo.SelectedItem = item; break; }
        }

        string vkTag = _settings.SelectionHotkeyVk.ToString();
        HotkeyKeyCombo.SelectedIndex = 3; // 'D'
        foreach (ComboBoxItem item in HotkeyKeyCombo.Items)
        {
            if (item.Tag?.ToString() == vkTag) { HotkeyKeyCombo.SelectedItem = item; break; }
        }

        string trModTag = _settings.TranslateModifiers.ToString();
        TranslateModCombo.SelectedIndex = 0; // None
        foreach (ComboBoxItem item in TranslateModCombo.Items)
        {
            if (item.Tag?.ToString() == trModTag) { TranslateModCombo.SelectedItem = item; break; }
        }

        string trVkTag = _settings.TranslateVk.ToString();
        TranslateKeyCombo.SelectedIndex = 0; // Tab
        foreach (ComboBoxItem item in TranslateKeyCombo.Items)
        {
            if (item.Tag?.ToString() == trVkTag) { TranslateKeyCombo.SelectedItem = item; break; }
        }

        string trLabel = GlobalHotkeyManager.FormatHotkey(_settings.TranslateModifiers, _settings.TranslateVk);
        TranslateKeyCapText.Text = trLabel;
        TranslateHotkeyMessageText.Text = $"当前已生效：{trLabel}（同时支持 Ctrl + Enter）";
    }

    private void ApplyTranslateHotkey_Click(object sender, RoutedEventArgs e)
    {
        if (TranslateModCombo.SelectedItem is not ComboBoxItem modItem ||
            TranslateKeyCombo.SelectedItem is not ComboBoxItem keyItem)
        {
            return;
        }

        uint mods = uint.Parse(modItem.Tag!.ToString()!);
        uint vk = uint.Parse(keyItem.Tag!.ToString()!);

        // Prevent accidental conflicts with normal typing or EN/ZH toggle
        if (mods == 0 && (vk == 0x20 || vk == 0x0D || (vk >= 'A' && vk <= 'Z')))
        {
            TranslateHotkeyMessageText.Text = "空格、回车和字母键用于正常打字，单键请使用 Tab 或 F1–F12，或搭配 Ctrl / Shift 使用。";
            return;
        }
        if (mods == GlobalHotkeyManager.MOD_CONTROL && vk == 0x20)
        {
            TranslateHotkeyMessageText.Text = "Ctrl + Space 已用于切换中/英直出模式，请选择其他组合（如 Tab、Ctrl + Enter 或 Shift + Enter）。";
            return;
        }

        _settings.TranslateModifiers = mods;
        _settings.TranslateVk = vk;
        _settingsStore.Save(_settings);

        string label = GlobalHotkeyManager.FormatHotkey(mods, vk);
        TranslateKeyCapText.Text = label;
        TranslateHotkeyMessageText.Text = $"已保存并立即生效：{label}（同时支持 Ctrl + Enter）";
        AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Updated translate shortcut -> {label}");
    }

    private void ApplySelectionHotkey_Click(object sender, RoutedEventArgs e)
    {
        if (HotkeyModCombo.SelectedItem is not ComboBoxItem modItem ||
            HotkeyKeyCombo.SelectedItem is not ComboBoxItem keyItem)
        {
            return;
        }

        uint mods = uint.Parse(modItem.Tag!.ToString()!);
        uint vk = uint.Parse(keyItem.Tag!.ToString()!);

        bool ok = _hotkeyManager.Register(mods, vk);
        if (ok)
        {
            _settings.SelectionHotkeyModifiers = mods;
            _settings.SelectionHotkeyVk = vk;
            _settingsStore.Save(_settings);
            UpdateHotkeyStatus(true, _hotkeyManager.DisplayGesture);
            HotkeyApplyMessageText.Text = $"已生效：{GlobalHotkeyManager.FormatHotkey(mods, vk)}（全局已注册）";
            AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Updated selection hotkey -> {_hotkeyManager.DisplayGesture}");
        }
        else
        {
            UpdateHotkeyStatus(false, _hotkeyManager.DisplayGesture);
            HotkeyApplyMessageText.Text = $"注册失败（可能与其他软件冲突，Win32={_hotkeyManager.LastWin32Error}），请换一个按键组合。";
        }
    }

    private async void DetectOllama_Click(object sender, RoutedEventArgs e)
    {
        CloudTestResultText.Text = "正在检测本机 Ollama 服务 (http://127.0.0.1:11434)…";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2.5) };
            string json = await http.GetStringAsync("http://127.0.0.1:11434/api/tags");
            using var doc = JsonDocument.Parse(json);

            var models = new List<string>();
            if (doc.RootElement.TryGetProperty("models", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in arr.EnumerateArray())
                {
                    if (item.TryGetProperty("name", out var nameProp))
                    {
                        string? name = nameProp.GetString();
                        if (!string.IsNullOrWhiteSpace(name)) models.Add(name);
                    }
                }
            }

            if (models.Count == 0)
            {
                CloudTestResultText.Text = "检测到本机 Ollama 正在运行，但尚未拉取任何模型（可运行 ollama pull qwen2.5:7b）。";
                return;
            }

            string picked = models.FirstOrDefault(m => m.Contains("qwen", StringComparison.OrdinalIgnoreCase)) ?? models[0];
            BaseUrlBox.Text = "http://127.0.0.1:11434/v1";
            ModelNameBox.Text = picked;
            _settings.ApiBaseUrl = BaseUrlBox.Text;
            _settings.ModelName = picked;
            _settings.Backend = TranslationBackendKind.OpenAiCompatible;
            _settingsStore.Save(_settings);

            _initializing = true;
            BackendCloudRadio.IsChecked = true;
            BackendLocalNmtRadio.IsChecked = false;
            BackendAzureRadio.IsChecked = false;
            BackendMockRadio.IsChecked = false;
            MockModesPanel.IsEnabled = false;
            _initializing = false;
            UpdateBackendStatusText();
            UpdateKeyStatusText();

            CloudTestResultText.Text = $"已检测到本机 Ollama（共 {models.Count} 个模型），已自动配置为 {picked} 并切换至该通道！";
            AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Auto-configured local Ollama model={picked}");
        }
        catch
        {
            CloudTestResultText.Text = "未检测到本机 Ollama（127.0.0.1:11434）。如需使用本机大模型可先安装 Ollama，或直接使用「本地离线翻译」。";
        }
    }

    private void UpdateBackendStatusText()
    {
        BackendStatusText.Text = _settings.Backend switch
        {
            TranslationBackendKind.LocalNmt => "本地离线翻译（CTranslate2）",
            TranslationBackendKind.AzureTranslator => "Azure 翻译 API (v3)",
            TranslationBackendKind.OpenAiCompatible => $"OpenAI 兼容（{_settings.ModelName}）",
            _ => "模拟服务 (Mock)"
        };
    }

    private void LaunchAtStartupChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        bool enable = LaunchAtStartupCheckBox.IsChecked == true;
        bool ok = StartupManager.SetEnabled(enable);
        AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Launch at Windows startup -> {enable} (ok={ok})");
    }

    private void SchemaChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        string schemaId = SchemaFlypyRadio.IsChecked == true ? "transime_flypy" : "transime_pinyin";
        _settings.RimeSchemaId = schemaId;
        _settingsStore.Save(_settings);

        if (_inputEngine is RimeNativeInputEngine rime)
        {
            bool ok = rime.SwitchSchema(schemaId);
            EngineBadgeText.Text = rime.EngineName;
            AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Switched Rime schema -> {schemaId} (ok={ok})");
        }
    }

    private async void ImportRimeDict_Click(object sender, RoutedEventArgs e)
    {
        if (_inputEngine is not RimeNativeInputEngine rime)
        {
            AppendLog("当前未使用 librime 引擎，无法导入 Rime 词库。");
            return;
        }

        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择要导入的 Rime 词库或文本词表",
            Filter = "Rime 词库 / 文本词表 (*.dict.yaml;*.yaml;*.txt)|*.dict.yaml;*.yaml;*.txt|所有文件 (*.*)|*.*"
        };

        if (dlg.ShowDialog() != true) return;

        AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] 正在导入并重新部署词库：{Path.GetFileName(dlg.FileName)}…");
        int count = await Task.Run(() => rime.ImportCustomDictionary(dlg.FileName));
        AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] 词库导入完成：新增 {count:N0} 条词条并已重新部署生效。");
    }

    private void OpenRimeDir_Click(object sender, RoutedEventArgs e)
    {
        string dir = _inputEngine is RimeNativeInputEngine rime
            ? rime.UserDataDir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TransIME", "rime-user");
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
    }

    public void UpdateHotkeyStatus(bool registered, string gesture)
    {
        HotkeyStatusText.Text = registered
            ? $"{gesture}（已生效）"
            : $"{gesture}（未注册）";
    }

    public void UpdateDictionaryStatus(int entryCount)
    {
        DictStatusText.Text = entryCount > 0
            ? $"ECDICT · {entryCount:N0} 词条"
            : "未找到 ecdict-core.csv";
    }

    private void ClipboardFallbackChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _settings.EnableClipboardFallback = ClipboardFallbackCheckBox.IsChecked == true;
        _settingsStore.Save(_settings);
        AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] EnableClipboardFallback -> {_settings.EnableClipboardFallback}");
    }

    private void TranslationBehaviorChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _settings.EnableEnToZhInputMode = EnableEnToZhInputModeCheckBox.IsChecked == true;
        _settings.EnableSelectionReplace = EnableSelectionReplaceCheckBox.IsChecked == true;
        _settings.ShowEcdictInSingleWordTranslate = SingleWordWithEcdictRadio.IsChecked == true;
        _settings.EnableOfflineWarmup = OfflineWarmupCheckBox.IsChecked == true;
        if (ToneFormalRadio.IsChecked == true) _settings.Tone = TranslationTone.FormalEmail;
        else if (ToneCasualRadio.IsChecked == true) _settings.Tone = TranslationTone.CasualChat;
        else if (ToneTechRadio.IsChecked == true) _settings.Tone = TranslationTone.TechnicalDocs;
        else _settings.Tone = TranslationTone.Standard;

        _settingsStore.Save(_settings);
        AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Updated translation behavior: EnToZhInput={_settings.EnableEnToZhInputMode}, SelectionReplace={_settings.EnableSelectionReplace}, SingleWordEcdict={_settings.ShowEcdictInSingleWordTranslate}, Tone={_settings.Tone}, Warmup={_settings.EnableOfflineWarmup}");
    }

    private void SaveGlossary_Click(object sender, RoutedEventArgs e)
    {
        _settings.GlossaryText = GlossaryTextBox.Text.Trim();
        _settingsStore.Save(_settings);
        int count = GlossaryHelper.Parse(_settings.GlossaryText).Count;
        GlossaryStatusText.Text = count > 0
            ? $"已保存并立即生效：共 {count} 条术语规则"
            : "已清空术语表";
        AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Saved glossary ({count} entries).");
    }

    private async void TestSelectionLookup_Click(object sender, RoutedEventArgs e)
    {
        string text = SelectionTestInput.Text.Trim();
        if (string.IsNullOrEmpty(text)) return;

        int anchorX = (int)(Left + 300);
        int anchorY = (int)(Top + 320);
        _selectionPopup.ShowLoading(text, CaptureMethod.None, anchorX, anchorY);
        var result = await _selectionService.TranslateSelectionAsync(text, CancellationToken.None);
        _selectionPopup.ShowResult(result, CaptureMethod.None, anchorX, anchorY);
    }

    private void UpdateKeyStatusText()
    {
        bool hasAzure = _secretStore.HasSecretFor(DpapiSecretStore.ChannelAzure);
        bool hasOpenAi = _secretStore.HasSecretFor(DpapiSecretStore.ChannelOpenAi);
        if (hasAzure || hasOpenAi)
        {
            string az = hasAzure ? "已加密保存" : "未设置";
            string oa = hasOpenAi ? "已加密保存" : "未设置（本机 Ollama 免密钥）";
            ApiKeyStatusText.Text = $"DPAPI 密钥状态：Azure [{az}] · OpenAI 兼容 [{oa}]（输入框留空保存将保留原密钥不变）";
        }
        else
        {
            ApiKeyStatusText.Text = "尚未保存云端 API Key（可直接使用「本地离线翻译」或本机 Ollama 通道）";
        }
    }

    public void AppendLog(string line)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => AppendLog(line));
            return;
        }

        if (_logLines.Count >= MaxUiLogLines)
        {
            _logLines.Dequeue();
            _logLines.Enqueue(line);
            LogTextBox.Text = string.Join(Environment.NewLine, _logLines) + Environment.NewLine;
        }
        else
        {
            _logLines.Enqueue(line);
            LogTextBox.AppendText(line + Environment.NewLine);
        }
        LogTextBox.ScrollToEnd();
    }

    private void BackendChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;

        if (BackendLocalNmtRadio.IsChecked == true) _settings.Backend = TranslationBackendKind.LocalNmt;
        else if (BackendAzureRadio.IsChecked == true) _settings.Backend = TranslationBackendKind.AzureTranslator;
        else if (BackendCloudRadio.IsChecked == true) _settings.Backend = TranslationBackendKind.OpenAiCompatible;
        else _settings.Backend = TranslationBackendKind.Mock;

        MockModesPanel.IsEnabled = _settings.Backend == TranslationBackendKind.Mock;
        UpdateBackendStatusText();
        _settingsStore.Save(_settings);

        AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Switched translation backend -> {_settings.Backend}");
    }

    private void ModeChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing || _mockProvider == null) return;

        if (ModeNormal.IsChecked == true) _mockProvider.Mode = MockTranslationMode.Normal;
        else if (ModeSlow.IsChecked == true) _mockProvider.Mode = MockTranslationMode.Slow;
        else if (ModeFailure.IsChecked == true) _mockProvider.Mode = MockTranslationMode.Failure;
        else if (ModeOutOfOrder.IsChecked == true) _mockProvider.Mode = MockTranslationMode.OutOfOrder;

        AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Switched MockTranslationMode -> {_mockProvider.Mode}");
    }

    private void SaveCloudSettings_Click(object sender, RoutedEventArgs e)
    {
        _settings.AzureEndpoint = AzureEndpointBox.Text.Trim();
        _settings.AzureRegion = AzureRegionBox.Text.Trim();
        _settings.ApiBaseUrl = BaseUrlBox.Text.Trim();
        _settings.ModelName = ModelNameBox.Text.Trim();
        if (int.TryParse(TimeoutBox.Text.Trim(), out int timeout))
        {
            _settings.TimeoutSeconds = Math.Clamp(timeout, 3, 60);
        }
        if (int.TryParse(RetriesBox.Text.Trim(), out int retries))
        {
            _settings.MaxRetries = Math.Clamp(retries, 0, 3);
        }

        if (!string.IsNullOrWhiteSpace(AzureApiKeyBox.Password))
        {
            _secretStore.SaveApiKey(AzureApiKeyBox.Password, DpapiSecretStore.ChannelAzure);
            AzureApiKeyBox.Clear();
        }
        if (!string.IsNullOrWhiteSpace(ApiKeyBox.Password))
        {
            _secretStore.SaveApiKey(ApiKeyBox.Password, DpapiSecretStore.ChannelOpenAi);
            ApiKeyBox.Clear();
        }

        _settingsStore.Save(_settings);
        UpdateKeyStatusText();
        UpdateBackendStatusText();
        CloudTestResultText.Text = "已安全保存本机配置与 DPAPI 加密密钥。";
        AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Saved cloud settings (backend={_settings.Backend}, timeout={_settings.TimeoutSeconds}s)");
    }

    private async void TestAzureConnection_Click(object sender, RoutedEventArgs e)
    {
        await RunProviderTestAsync(_azureProvider, "Azure 翻译 API");
    }

    private async void TestOpenAiConnection_Click(object sender, RoutedEventArgs e)
    {
        await RunProviderTestAsync(_openAiProvider, "OpenAI 兼容 API");
    }

    private async Task RunProviderTestAsync(ITranslationProvider provider, string label)
    {
        SaveCloudSettings_Click(this, new RoutedEventArgs());
        CloudTestResultText.Text = $"正在测试 {label} 连通性…";

        var sw = Stopwatch.StartNew();
        try
        {
            var result = await provider.TranslateAsync(
                new TranslationRequest(999999, "你好世界", 0, TranslationDirection.ZhToEn),
                CancellationToken.None);
            sw.Stop();

            CloudTestResultText.Text = result.Success
                ? $"{label} 连接成功 ({sw.ElapsedMilliseconds} ms) · 返回示例：{result.TranslatedText}"
                : $"{label} 连接失败 ({sw.ElapsedMilliseconds} ms) · {result.ErrorMessage}";

            if (result.Success && _settings.Backend == TranslationBackendKind.Mock)
            {
                _settings.Backend = provider is AzureTranslatorProvider
                    ? TranslationBackendKind.AzureTranslator
                    : TranslationBackendKind.OpenAiCompatible;
                _settingsStore.Save(_settings);
                _initializing = true;
                BackendAzureRadio.IsChecked = _settings.Backend == TranslationBackendKind.AzureTranslator;
                BackendCloudRadio.IsChecked = _settings.Backend == TranslationBackendKind.OpenAiCompatible;
                BackendLocalNmtRadio.IsChecked = false;
                BackendMockRadio.IsChecked = false;
                MockModesPanel.IsEnabled = false;
                _initializing = false;
                UpdateBackendStatusText();
                CloudTestResultText.Text += "（已自动切换为该云端通道）";
            }
        }
        catch (Exception ex)
        {
            sw.Stop();
            CloudTestResultText.Text = $"{label} 测试异常 ({sw.ElapsedMilliseconds} ms) · {ex.Message}";
        }
    }

    private void DeleteApiKey_Click(object sender, RoutedEventArgs e)
    {
        _secretStore.DeleteAllApiKeys();
        AzureApiKeyBox.Clear();
        ApiKeyBox.Clear();
        UpdateKeyStatusText();
        CloudTestResultText.Text = "已从本机安全存储中清除全部云端 API Key。";
        AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Deleted local DPAPI API keys.");
    }

    private void OpenNotepad_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("notepad.exe") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppendLog($"Failed to launch notepad.exe: {ex.Message}");
        }
    }

    private void ClearLogs_Click(object sender, RoutedEventArgs e)
    {
        _logLines.Clear();
        LogTextBox.Clear();
    }
}
