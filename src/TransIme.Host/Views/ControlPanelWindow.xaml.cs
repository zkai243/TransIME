using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using TransIme.Core.Config;
using TransIme.Core.History;
using TransIme.Core.InputEngine;
using TransIme.Core.Security;
using TransIme.Core.Selection;
using TransIme.Core.StateMachine;
using TransIme.Core.Translation;
using TransIme.Host.Native;
using TransIme.Host.Themes;

namespace TransIme.Host.Views;

public partial class ControlPanelWindow : Window
{
    private readonly MockTranslationProvider _mockProvider;
    private readonly OpenAiCompatibleTranslationProvider _openAiProvider;
    private readonly AzureTranslatorProvider _azureProvider;
    private readonly LocalNmtTranslationProvider _localNmtProvider;
    private readonly SelectionTranslationService _selectionService;
    private readonly SelectionPopupWindow _selectionPopup;
    private readonly GlobalHotkeyManager _hotkeyManager;
    private readonly IChineseInputEngine _inputEngine;
    private readonly InputSessionStateMachine _stateMachine;
    private readonly SettingsStore _settingsStore;
    private readonly DpapiSecretStore _secretStore;
    private readonly TranslationHistoryStore _historyStore;
    private readonly AppSettings _settings;
    private readonly Action? _triggerScreenshotAction;
    private const int MaxUiLogLines = 500;
    private static readonly HttpClient SharedHttpClient = CreateSharedHttpClient();
    private readonly Queue<string> _logLines = new(MaxUiLogLines + 1);
    private static readonly string CurrentAppVersion = ResolveCurrentAppVersion();

    private static HttpClient CreateSharedHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("TransIME-Updater/1.0");
        return client;
    }
    private string _latestReleaseUrl = "https://github.com/zkai243/TransIME/releases";
    private string _latestTag = string.Empty;
    private string? _latestInstallerUrl;
    private string? _latestInstallerName;
    private long _latestInstallerSize;
    private bool _isDownloadingUpdate;
    private bool _isDownloadingModels;
    private CancellationTokenSource? _modelDownloadCts;
    private bool _initializing = true;

    private static string ResolveCurrentAppVersion()
    {
        var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        return ver is not null ? $"v{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}" : "v1.0.0";
    }

    public ControlPanelWindow(
        MockTranslationProvider mockProvider,
        OpenAiCompatibleTranslationProvider openAiProvider,
        AzureTranslatorProvider azureProvider,
        LocalNmtTranslationProvider localNmtProvider,
        SelectionTranslationService selectionService,
        SelectionPopupWindow selectionPopup,
        GlobalHotkeyManager hotkeyManager,
        IChineseInputEngine inputEngine,
        InputSessionStateMachine stateMachine,
        SettingsStore settingsStore,
        DpapiSecretStore secretStore,
        TranslationHistoryStore historyStore,
        AppSettings settings,
        string pipeName,
        Action? triggerScreenshotAction = null)
    {
        InitializeComponent();
        _mockProvider = mockProvider;
        _openAiProvider = openAiProvider;
        _azureProvider = azureProvider;
        _localNmtProvider = localNmtProvider;
        _selectionService = selectionService;
        _selectionPopup = selectionPopup;
        _hotkeyManager = hotkeyManager;
        _inputEngine = inputEngine;
        _stateMachine = stateMachine;
        _settingsStore = settingsStore;
        _secretStore = secretStore;
        _historyStore = historyStore;
        _settings = settings;
        _triggerScreenshotAction = triggerScreenshotAction;
        SourceInitialized += (_, _) => ThemeManager.ApplyTheme(_settings.FloatingThemeMode, this);
        SystemEvents.UserPreferenceChanged += OnSystemUserPreferenceChanged;
        Closed += (_, _) => SystemEvents.UserPreferenceChanged -= OnSystemUserPreferenceChanged;
        NavTabs.DataContext = $"{CurrentAppVersion} · 开源版";
        _historyStore.HistoryChanged += () => Dispatcher.BeginInvoke(RefreshHistoryList);

        string pngLogoPath = Path.Combine(AppContext.BaseDirectory, "transime-icon-512.png");
        string icoPath = Path.Combine(AppContext.BaseDirectory, "transime.ico");
        if (File.Exists(pngLogoPath))
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri(pngLogoPath, UriKind.Absolute);
                bmp.DecodePixelWidth = 128;
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                NavTabs.Tag = bmp;
            }
            catch { }
        }
        else if (File.Exists(icoPath))
        {
            try
            {
                var decoder = BitmapDecoder.Create(new Uri(icoPath, UriKind.Absolute), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                NavTabs.Tag = decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
            }
            catch { }
        }

        string pipeFull = $"本地通信管道：\\\\.\\pipe\\{pipeName}（仅限当前用户 SID 访问）";
        PipeInfoText.Text = pipeFull;
        PipeInfoText.ToolTip = pipeFull;
        EngineBadgeText.Text = _inputEngine.EngineName;

        LoadSettingsToUi();
        _initializing = false;
        _ = CheckForUpdatesAsync(silent: true);
    }

    private void LoadSettingsToUi()
    {
        BackendLocalNmtRadio.IsChecked = _settings.Backend is TranslationBackendKind.LocalNmt or TranslationBackendKind.Mock;
        BackendAzureRadio.IsChecked = _settings.Backend == TranslationBackendKind.AzureTranslator;
        BackendCloudRadio.IsChecked = _settings.Backend == TranslationBackendKind.OpenAiCompatible;
        UpdateBackendStatusText();

        AzureEndpointBox.Text = _settings.AzureEndpoint;
        AzureRegionBox.Text = _settings.AzureRegion;
        BaseUrlBox.Text = _settings.ApiBaseUrl;
        ModelNameBox.Text = _settings.ModelName;
        TimeoutBox.Text = _settings.TimeoutSeconds.ToString();
        RetriesBox.Text = _settings.MaxRetries.ToString();
        ClipboardFallbackCheckBox.IsChecked = _settings.EnableClipboardFallback;
        EnableScreenshotHotkeyCheckBox.IsChecked = _settings.EnableScreenshotHotkey;
        DirectChineseByDefaultCheckBox.IsChecked = _settings.DirectChineseCommitByDefault;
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
        CloudFallbackNmtCheckBox.IsChecked = _settings.FallbackToLocalNmtOnCloudError;
        PerAppModeMemoryCheckBox.IsChecked = _settings.EnablePerAppModeMemory;
        DefaultEnglishAppsBox.Text = _settings.DefaultEnglishApps;
        PanguSpacingCheckBox.IsChecked = _settings.EnablePanguSpacing;
        AutoSpeakWordCheckBox.IsChecked = _settings.AutoSpeakSelectionWord;
        EnableHistoryCheckBox.IsChecked = _settings.EnableHistoryRecording;
        FuzzyPinyinCheckBox.IsChecked = _settings.EnableFuzzyPinyin;
        CommaPeriodPagingCheckBox.IsChecked = _settings.EnableCommaPeriodPaging;
        LayoutVerticalRadio.IsChecked = _settings.VerticalCandidateLayout;
        LayoutHorizontalRadio.IsChecked = !_settings.VerticalCandidateLayout;
        PageSize7Radio.IsChecked = _settings.CandidatePageSize == 7;
        PageSize9Radio.IsChecked = _settings.CandidatePageSize >= 9;
        PageSize5Radio.IsChecked = _settings.CandidatePageSize <= 5 || (_settings.CandidatePageSize != 7 && _settings.CandidatePageSize < 9);
        FontSize13Radio.IsChecked = _settings.CandidateFontSize <= 13;
        FontSize16Radio.IsChecked = _settings.CandidateFontSize == 16;
        FontSize18Radio.IsChecked = _settings.CandidateFontSize >= 18;
        FontSize14Radio.IsChecked = _settings.CandidateFontSize == 14 || (_settings.CandidateFontSize != 13 && _settings.CandidateFontSize != 16 && _settings.CandidateFontSize < 18);
        ThemeDarkRadio.IsChecked = string.Equals(_settings.FloatingThemeMode, "Dark", StringComparison.OrdinalIgnoreCase);
        ThemeAutoRadio.IsChecked = string.Equals(_settings.FloatingThemeMode, "Auto", StringComparison.OrdinalIgnoreCase);
        ThemeLightRadio.IsChecked = !ThemeDarkRadio.IsChecked.GetValueOrDefault() && !ThemeAutoRadio.IsChecked.GetValueOrDefault();
        ThemeManager.ApplyTheme(_settings.FloatingThemeMode, this);
        UpdateLiveCandidatePreview();
        SchemaFlypyRadio.IsChecked = _settings.RimeSchemaId == "transime_flypy";
        SchemaPinyinRadio.IsChecked = _settings.RimeSchemaId != "transime_flypy";
        LaunchAtStartupCheckBox.IsChecked = StartupManager.IsEnabled();
        UpdateMirrorCheckBox.IsChecked = _settings.EnableUpdateMirror;
        OnboardingCard.Visibility = _settings.HasCompletedOnboarding ? Visibility.Collapsed : Visibility.Visible;
        SelectTargetLanguageInCombo();
        SelectCurrentHotkeyInCombos();
        UpdateKeyStatusText();
        UpdateOfflineModelStatusUi();
        RefreshHistoryList();
    }

    private void DismissOnboarding_Click(object sender, RoutedEventArgs e)
    {
        _settings.HasCompletedOnboarding = true;
        _settingsStore.Save(_settings);
        OnboardingCard.Visibility = Visibility.Collapsed;
    }

    private void SelectTargetLanguageInCombo()
    {
        string target = string.IsNullOrWhiteSpace(_settings.TargetLanguage) ? "en" : _settings.TargetLanguage.Trim().ToLowerInvariant();
        TargetLanguageCombo.SelectedIndex = 0;
        foreach (ComboBoxItem item in TargetLanguageCombo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), target, StringComparison.OrdinalIgnoreCase))
            {
                TargetLanguageCombo.SelectedItem = item;
                break;
            }
        }
        UpdateTargetLanguageHint();
    }

    private void TargetLanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || TargetLanguageCombo.SelectedItem is not ComboBoxItem item) return;
        _settings.TargetLanguage = item.Tag?.ToString() ?? "en";
        _settingsStore.Save(_settings);
        UpdateTargetLanguageHint();
        AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Updated target language -> {_settings.TargetLanguage}");
    }

    private void UpdateTargetLanguageHint()
    {
        if (TargetLanguageHintText == null) return;
        string target = (_settings.TargetLanguage ?? "en").Trim().ToLowerInvariant();
        if (target != "en" && _settings.Backend == TranslationBackendKind.LocalNmt)
        {
            TargetLanguageHintText.Text = "提示：本地离线 NMT 仅支持中↔英；使用非英语目标语种请切换上方「OpenAI 兼容大模型」或「Azure 翻译」。";
        }
        else
        {
            TargetLanguageHintText.Text = "默认译为英语（离线 NMT 与云端通用）；选择日/韩/法/德/西/俄语时使用 OpenAI 兼容大模型或 Azure 翻译生效。";
        }
    }

    private void UpdateOfflineModelStatusUi()
    {
        if (_localNmtProvider.IsModelAvailable)
        {
            OfflineModelStatusText.Text = _localNmtProvider.IsBundledModelAvailable
                ? "已就绪（完整版内置 · 双向 CTranslate2 离线模型，免联网约 60 ms / 句）"
                : $"已就绪（已按需下载至用户目录 · {LocalNmtTranslationProvider.UserModelsRootDir}）";
            DownloadOfflineModelButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            OfflineModelStatusText.Text = "当前为轻量版（未内置离线模型，约 115 MB）。可直接配置云端 API，或点击右侧按需一键下载离线模型。";
            DownloadOfflineModelButton.Content = "一键下载离线模型";
            DownloadOfflineModelButton.IsEnabled = !_isDownloadingModels;
            DownloadOfflineModelButton.Visibility = Visibility.Visible;
        }
    }

    private async void DownloadOfflineModel_Click(object sender, RoutedEventArgs e)
    {
        if (_isDownloadingModels) return;
        _isDownloadingModels = true;
        _modelDownloadCts?.Dispose();
        _modelDownloadCts = new CancellationTokenSource();
        DownloadOfflineModelButton.IsEnabled = false;
        DownloadOfflineModelButton.Content = "下载中…";
        CancelOfflineModelButton.Visibility = Visibility.Visible;
        CancelOfflineModelButton.IsEnabled = true;
        OfflineModelStatusText.Text = "正在准备下载双向离线翻译模型…";

        var progress = new Progress<string>(msg => OfflineModelStatusText.Text = msg);
        try
        {
            await _localNmtProvider.DownloadModelsAsync(progress, _modelDownloadCts.Token);
            _settings.Backend = TranslationBackendKind.LocalNmt;
            _settingsStore.Save(_settings);

            _initializing = true;
            BackendLocalNmtRadio.IsChecked = true;
            BackendAzureRadio.IsChecked = false;
            BackendCloudRadio.IsChecked = false;
            _initializing = false;

            UpdateBackendStatusText();
            UpdateOfflineModelStatusUi();
            AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Downloaded on-demand offline NMT models to {LocalNmtTranslationProvider.UserModelsRootDir}");

            _ = Task.Run(() => _localNmtProvider.WarmupAsync());
        }
        catch (OperationCanceledException)
        {
            OfflineModelStatusText.Text = "已取消离线模型下载，临时文件已清理。需要时可随时重新下载。";
            DownloadOfflineModelButton.Content = "一键下载离线模型";
            DownloadOfflineModelButton.IsEnabled = true;
            AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] User cancelled on-demand NMT model download.");
        }
        catch (Exception ex)
        {
            OfflineModelStatusText.Text = $"离线模型下载失败：{ex.Message}（可稍后重试或先使用云端 API）";
            DownloadOfflineModelButton.Content = "重试下载";
            DownloadOfflineModelButton.IsEnabled = true;
            AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] On-demand NMT model download failed: {ex.Message}");
        }
        finally
        {
            _isDownloadingModels = false;
            CancelOfflineModelButton.Visibility = Visibility.Collapsed;
            _modelDownloadCts?.Dispose();
            _modelDownloadCts = null;
        }
    }

    private void CancelOfflineModel_Click(object sender, RoutedEventArgs e)
    {
        CancelOfflineModelButton.IsEnabled = false;
        OfflineModelStatusText.Text = "正在取消下载并清理临时文件…";
        _modelDownloadCts?.Cancel();
    }

    private void RepairImeRegistration_Click(object sender, RoutedEventArgs e)
    {
        string baseDir = AppContext.BaseDirectory;
        string tsfDll = Path.Combine(baseDir, "TransImeTsf.dll");
        if (!File.Exists(tsfDll))
        {
            string devDll = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "bin", "TransImeTsf.dll"));
            if (File.Exists(devDll)) tsfDll = devDll;
        }

        if (!File.Exists(tsfDll))
        {
            ImeRepairStatusText.Text = "未在当前目录找到 TransImeTsf.dll，请确认安装包或便携版目录完整。";
            return;
        }

        try
        {
            using var proc = Process.Start(new ProcessStartInfo("regsvr32.exe", $"/s \"{tsfDll}\"")
            {
                UseShellExecute = true,
                Verb = "runas"
            });
            proc?.WaitForExit(10000);
            if (proc is { ExitCode: 0 })
            {
                ImeRepairStatusText.Text = "输入法组件已重新注册成功！按 Win + Space 即可切换到 TransIME。";
                AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Repaired TSF IME registration: {tsfDll}");
            }
            else
            {
                ImeRepairStatusText.Text = $"注册返回非零退出码（{proc?.ExitCode}），请以管理员身份运行安装程序重试。";
            }
        }
        catch (System.ComponentModel.Win32Exception)
        {
            ImeRepairStatusText.Text = "已取消管理员授权，未修改输入法注册状态。";
        }
        catch (Exception ex)
        {
            ImeRepairStatusText.Text = $"修复注册失败：{ex.Message}";
        }
    }

    private void SelectCurrentHotkeyInCombos()
    {
        string trLabel = GlobalHotkeyManager.FormatHotkey(_settings.TranslateModifiers, _settings.TranslateVk);
        string selLabel = GlobalHotkeyManager.FormatHotkey(_settings.SelectionHotkeyModifiers, _settings.SelectionHotkeyVk);
        string shotLabel = GlobalHotkeyManager.FormatHotkey(_settings.ScreenshotHotkeyModifiers, _settings.ScreenshotHotkeyVk);
        TranslateKeyCapText.Text = trLabel;
        TranslateHotkeyRecorderBox.Text = trLabel;
        SelectionHotkeyRecorderBox.Text = selLabel;
        ScreenshotHotkeyRecorderBox.Text = shotLabel;
        TranslateHotkeyMessageText.Text = $"当前已生效：{trLabel}（同时支持 Ctrl + Enter）";
        HotkeyApplyMessageText.Text = $"当前已生效：{selLabel}（备用：Ctrl + Alt + T）";
        ScreenshotHotkeyMessageText.Text = _settings.EnableScreenshotHotkey
            ? $"当前已生效：{shotLabel}（Windows 原生离线 OCR）"
            : $"已暂停（预设：{shotLabel}，可在「划词与截图」页重新开启）";
    }

    private void HotkeyRecorder_GotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is System.Windows.Controls.TextBox tb)
        {
            tb.Text = "请直接按下快捷键…";
        }
    }

    private void HotkeyRecorder_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        TranslateHotkeyRecorderBox.Text = GlobalHotkeyManager.FormatHotkey(_settings.TranslateModifiers, _settings.TranslateVk);
        SelectionHotkeyRecorderBox.Text = GlobalHotkeyManager.FormatHotkey(_settings.SelectionHotkeyModifiers, _settings.SelectionHotkeyVk);
        ScreenshotHotkeyRecorderBox.Text = GlobalHotkeyManager.FormatHotkey(_settings.ScreenshotHotkeyModifiers, _settings.ScreenshotHotkeyVk);
    }

    private static bool TryExtractRecordedHotkey(System.Windows.Input.KeyEventArgs e, out uint mods, out uint vk)
    {
        mods = 0;
        vk = 0;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.None)
        {
            return false;
        }

        ModifierKeys modKeys = Keyboard.Modifiers;
        if ((modKeys & ModifierKeys.Control) != 0) mods |= GlobalHotkeyManager.MOD_CONTROL;
        if ((modKeys & ModifierKeys.Shift) != 0) mods |= GlobalHotkeyManager.MOD_SHIFT;
        if ((modKeys & ModifierKeys.Alt) != 0) mods |= GlobalHotkeyManager.MOD_ALT;

        int virtualKey = KeyInterop.VirtualKeyFromKey(key);
        if (virtualKey <= 0) return false;
        vk = (uint)virtualKey;
        return true;
    }

    private void TranslateHotkeyRecorder_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        e.Handled = true;
        if (e.Key == Key.Escape)
        {
            Keyboard.ClearFocus();
            return;
        }
        if (!TryExtractRecordedHotkey(e, out uint mods, out uint vk)) return;

        if (mods == 0 && (vk == 0x20 || vk == 0x0D || (vk >= 'A' && vk <= 'Z')))
        {
            TranslateHotkeyMessageText.Text = "空格、回车和字母键用于正常打字，单键请用 Tab / F1–F12，或搭配 Ctrl / Shift 使用。";
            Keyboard.ClearFocus();
            return;
        }
        if (mods == GlobalHotkeyManager.MOD_CONTROL && vk == 0x20)
        {
            TranslateHotkeyMessageText.Text = "Ctrl + Space 已用于切换中/英直出模式，请按其他组合键。";
            Keyboard.ClearFocus();
            return;
        }

        _settings.TranslateModifiers = mods;
        _settings.TranslateVk = vk;
        _settingsStore.Save(_settings);

        string label = GlobalHotkeyManager.FormatHotkey(mods, vk);
        TranslateKeyCapText.Text = label;
        TranslateHotkeyRecorderBox.Text = label;
        TranslateHotkeyMessageText.Text = $"已录制并立即生效：{label}（同时支持 Ctrl + Enter）";
        AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Recorded translate shortcut -> {label}");
        Keyboard.ClearFocus();
    }

    private void SelectionHotkeyRecorder_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        e.Handled = true;
        if (e.Key == Key.Escape)
        {
            Keyboard.ClearFocus();
            return;
        }
        if (!TryExtractRecordedHotkey(e, out uint mods, out uint vk)) return;

        if (mods == 0)
        {
            HotkeyApplyMessageText.Text = "全局划词快捷键需要搭配 Ctrl、Alt 或 Shift 修饰键（例如 Ctrl + Shift + D）。";
            Keyboard.ClearFocus();
            return;
        }

        bool ok = _hotkeyManager.Register(mods, vk);
        if (ok)
        {
            _settings.SelectionHotkeyModifiers = mods;
            _settings.SelectionHotkeyVk = vk;
            _settingsStore.Save(_settings);
            string label = GlobalHotkeyManager.FormatHotkey(mods, vk);
            SelectionHotkeyRecorderBox.Text = label;
            UpdateHotkeyStatus(true, _hotkeyManager.DisplayGesture);
            HotkeyApplyMessageText.Text = $"已录制并生效：{label}（全局已注册）";
            AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Recorded selection hotkey -> {_hotkeyManager.DisplayGesture}");
        }
        else
        {
            UpdateHotkeyStatus(false, _hotkeyManager.DisplayGesture);
            HotkeyApplyMessageText.Text = $"注册失败（可能与其他软件冲突，Win32={_hotkeyManager.LastWin32Error}），请换一个组合键。";
        }
        Keyboard.ClearFocus();
    }

    private void ScreenshotHotkeyRecorder_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        e.Handled = true;
        if (e.Key == Key.Escape)
        {
            Keyboard.ClearFocus();
            return;
        }
        if (!TryExtractRecordedHotkey(e, out uint mods, out uint vk)) return;

        if (mods == 0)
        {
            ScreenshotHotkeyMessageText.Text = "截图翻译快捷键需要搭配 Ctrl、Alt 或 Shift 修饰键（例如 Ctrl + Alt + S）。";
            Keyboard.ClearFocus();
            return;
        }

        _settings.ScreenshotHotkeyModifiers = mods;
        _settings.ScreenshotHotkeyVk = vk;
        _settings.EnableScreenshotHotkey = true;
        _settingsStore.Save(_settings);

        _initializing = true;
        EnableScreenshotHotkeyCheckBox.IsChecked = true;
        _initializing = false;

        bool ok = _hotkeyManager.RegisterScreenshotHotkey(mods, vk);
        string label = GlobalHotkeyManager.FormatHotkey(mods, vk);
        ScreenshotHotkeyRecorderBox.Text = label;
        ScreenshotHotkeyMessageText.Text = ok
            ? $"已录制并生效：{label}（全局已注册）"
            : $"注册失败（可能与其他软件冲突，Win32={_hotkeyManager.LastWin32Error}），请换一个组合键。";
        AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Recorded screenshot hotkey -> {label} (ok={ok})");
        Keyboard.ClearFocus();
    }

    private void ResetScreenshotHotkey_Click(object sender, RoutedEventArgs e)
    {
        const uint defaultMods = GlobalHotkeyManager.MOD_CONTROL | GlobalHotkeyManager.MOD_ALT;
        const uint defaultVk = 0x53; // S
        _settings.ScreenshotHotkeyModifiers = defaultMods;
        _settings.ScreenshotHotkeyVk = defaultVk;
        _settings.EnableScreenshotHotkey = true;
        _settingsStore.Save(_settings);

        _initializing = true;
        EnableScreenshotHotkeyCheckBox.IsChecked = true;
        _initializing = false;

        bool ok = _hotkeyManager.RegisterScreenshotHotkey(defaultMods, defaultVk);
        SelectCurrentHotkeyInCombos();
        ScreenshotHotkeyMessageText.Text = ok
            ? "已恢复默认截图翻译快捷键：Ctrl + Alt + S（全局已注册）"
            : $"恢复默认失败（Win32={_hotkeyManager.LastWin32Error}），Ctrl + Alt + S 可能被其他软件占用。";
        AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Reset screenshot hotkey to default (Ctrl+Alt+S, ok={ok}).");
    }

    private void ScreenshotHotkeyEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        bool enabled = EnableScreenshotHotkeyCheckBox.IsChecked == true;
        _settings.EnableScreenshotHotkey = enabled;
        _settingsStore.Save(_settings);

        if (enabled)
        {
            bool ok = _hotkeyManager.RegisterScreenshotHotkey(_settings.ScreenshotHotkeyModifiers, _settings.ScreenshotHotkeyVk);
            string label = GlobalHotkeyManager.FormatHotkey(_settings.ScreenshotHotkeyModifiers, _settings.ScreenshotHotkeyVk);
            ScreenshotHotkeyMessageText.Text = ok
                ? $"已启用：{label}（Windows 原生离线 OCR）"
                : $"启用失败（Win32={_hotkeyManager.LastWin32Error}），请更换其他组合键。";
        }
        else
        {
            _hotkeyManager.UnregisterScreenshotHotkey();
            ScreenshotHotkeyMessageText.Text = "已暂停全局截图翻译快捷键（仍可从托盘菜单或控制台触发）。";
        }
        AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] EnableScreenshotHotkey -> {enabled}");
    }

    private void TriggerScreenshotFromUi_Click(object sender, RoutedEventArgs e)
    {
        _triggerScreenshotAction?.Invoke();
    }

    private void ResetTranslateHotkey_Click(object sender, RoutedEventArgs e)
    {
        _settings.TranslateModifiers = 0x0000;
        _settings.TranslateVk = 0x09; // Tab
        _settingsStore.Save(_settings);
        SelectCurrentHotkeyInCombos();
        TranslateHotkeyMessageText.Text = "已恢复默认翻译快捷键：Tab（同时支持 Ctrl + Enter）";
        AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Reset translate shortcut to default (Tab).");
    }

    private void ResetSelectionHotkey_Click(object sender, RoutedEventArgs e)
    {
        const uint defaultMods = 0x0006; // Ctrl + Shift
        const uint defaultVk = 0x44;     // D
        bool ok = _hotkeyManager.Register(defaultMods, defaultVk);
        if (ok)
        {
            _settings.SelectionHotkeyModifiers = defaultMods;
            _settings.SelectionHotkeyVk = defaultVk;
            _settingsStore.Save(_settings);
            SelectCurrentHotkeyInCombos();
            UpdateHotkeyStatus(true, _hotkeyManager.DisplayGesture);
            HotkeyApplyMessageText.Text = "已恢复默认划词快捷键：Ctrl + Shift + D（全局已注册）";
            AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Reset selection hotkey to default (Ctrl+Shift+D).");
        }
        else
        {
            HotkeyApplyMessageText.Text = $"恢复默认失败（Win32={_hotkeyManager.LastWin32Error}），Ctrl + Shift + D 可能被其他软件占用。";
        }
    }

    private void UpdateLiveCandidatePreview()
    {
        if (LivePreviewCandidatesPanel == null) return;
        LivePreviewCandidatesPanel.Orientation = _settings.VerticalCandidateLayout
            ? System.Windows.Controls.Orientation.Vertical
            : System.Windows.Controls.Orientation.Horizontal;

        int fs = Math.Clamp(_settings.CandidateFontSize, 12, 20);
        LivePreviewCand1.FontSize = fs;
        LivePreviewCand2.FontSize = fs;
        LivePreviewCand3.FontSize = fs;
        LivePreviewCand4.FontSize = fs;
    }

    private async void DetectOllama_Click(object sender, RoutedEventArgs e)
    {
        CloudTestResultText.Text = "正在检测本机 Ollama 服务 (http://127.0.0.1:11434)…";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2.5));
            string json = await SharedHttpClient.GetStringAsync("http://127.0.0.1:11434/api/tags", cts.Token);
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
        _settings.DirectChineseCommitByDefault = DirectChineseByDefaultCheckBox.IsChecked == true;
        _settings.EnableEnToZhInputMode = EnableEnToZhInputModeCheckBox.IsChecked == true;
        _settings.EnableSelectionReplace = EnableSelectionReplaceCheckBox.IsChecked == true;
        _settings.ShowEcdictInSingleWordTranslate = SingleWordWithEcdictRadio.IsChecked == true;
        _settings.EnableOfflineWarmup = OfflineWarmupCheckBox.IsChecked == true;
        _settings.FallbackToLocalNmtOnCloudError = CloudFallbackNmtCheckBox.IsChecked == true;
        _settings.EnablePerAppModeMemory = PerAppModeMemoryCheckBox.IsChecked == true;
        _settings.EnablePanguSpacing = PanguSpacingCheckBox.IsChecked == true;
        _settings.AutoSpeakSelectionWord = AutoSpeakWordCheckBox.IsChecked == true;
        _settings.EnableHistoryRecording = EnableHistoryCheckBox.IsChecked == true;
        _settings.EnableCommaPeriodPaging = CommaPeriodPagingCheckBox.IsChecked == true;
        _settings.VerticalCandidateLayout = LayoutVerticalRadio.IsChecked == true;

        if (FontSize13Radio.IsChecked == true) _settings.CandidateFontSize = 13;
        else if (FontSize16Radio.IsChecked == true) _settings.CandidateFontSize = 16;
        else if (FontSize18Radio.IsChecked == true) _settings.CandidateFontSize = 18;
        else _settings.CandidateFontSize = 14;

        if (ThemeDarkRadio.IsChecked == true) _settings.FloatingThemeMode = "Dark";
        else if (ThemeAutoRadio.IsChecked == true) _settings.FloatingThemeMode = "Auto";
        else _settings.FloatingThemeMode = "Light";
        ThemeManager.ApplyTheme(_settings.FloatingThemeMode, this);
        UpdateLiveCandidatePreview();

        if (ToneFormalRadio.IsChecked == true) _settings.Tone = TranslationTone.FormalEmail;
        else if (ToneCasualRadio.IsChecked == true) _settings.Tone = TranslationTone.CasualChat;
        else if (ToneTechRadio.IsChecked == true) _settings.Tone = TranslationTone.TechnicalDocs;
        else _settings.Tone = TranslationTone.Standard;

        _settingsStore.Save(_settings);
        AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Updated settings: DirectZh={_settings.DirectChineseCommitByDefault}, EnToZh={_settings.EnableEnToZhInputMode}, Layout={(_settings.VerticalCandidateLayout ? "Vertical" : "Horizontal")}, Font={_settings.CandidateFontSize}px");
    }

    private async void RimePreferencesChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _settings.EnableFuzzyPinyin = FuzzyPinyinCheckBox.IsChecked == true;
        if (PageSize7Radio.IsChecked == true) _settings.CandidatePageSize = 7;
        else if (PageSize9Radio.IsChecked == true) _settings.CandidatePageSize = 9;
        else _settings.CandidatePageSize = 5;
        _settingsStore.Save(_settings);

        if (_inputEngine is RimeNativeInputEngine rime)
        {
            bool fuzzy = _settings.EnableFuzzyPinyin;
            int pageSize = _settings.CandidatePageSize;
            AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Applying Rime preferences (Fuzzy={fuzzy}, PageSize={pageSize})…");
            try
            {
                await Task.Run(() => rime.ConfigurePreferences(fuzzy, pageSize));
                AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Rime preferences applied and redeployed.");
            }
            catch (Exception ex)
            {
                AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Failed to apply Rime preferences: {ex.Message}");
            }
        }
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        CheckUpdateButton.Content = "检查中…";
        try
        {
            await CheckForUpdatesAsync(silent: false);
        }
        finally
        {
            CheckUpdateButton.Content = "检查更新";
            CheckUpdateButton.IsEnabled = true;
        }
    }

    private void OnSystemUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General) return;
        if (!string.Equals(_settings.FloatingThemeMode, "Auto", StringComparison.OrdinalIgnoreCase)) return;

        Win32WindowHelper.InvalidateSystemThemeCache();
        _ = Dispatcher.BeginInvoke(() => ThemeManager.ApplyTheme(_settings.FloatingThemeMode, this));
    }

    private sealed record ReleaseLookupInfo(
        string Tag,
        string Name,
        string Body,
        string HtmlUrl,
        string? InstallerUrl,
        string? InstallerName,
        long InstallerSize);

    private async Task<ReleaseLookupInfo?> FetchLatestReleaseInfoAsync()
    {
        // 1. Primary: GitHub Releases API
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            string json = await SharedHttpClient.GetStringAsync("https://api.github.com/repos/zkai243/TransIME/releases/latest", cts.Token);
            using var doc = JsonDocument.Parse(json);
            string latestTag = doc.RootElement.TryGetProperty("tag_name", out var tagProp) ? (tagProp.GetString() ?? "") : "";
            if (!string.IsNullOrWhiteSpace(latestTag))
            {
                string releaseName = doc.RootElement.TryGetProperty("name", out var nameProp) ? (nameProp.GetString() ?? "") : "";
                string releaseBody = doc.RootElement.TryGetProperty("body", out var bodyProp) ? (bodyProp.GetString() ?? "") : "";
                string htmlUrl = doc.RootElement.TryGetProperty("html_url", out var urlProp) ? (urlProp.GetString() ?? _latestReleaseUrl) : _latestReleaseUrl;
                string? installerUrl = null;
                string? installerName = null;
                long installerSize = 0;

                bool preferLiteAsset = !_localNmtProvider.IsBundledModelAvailable;
                string? fallbackInstallerUrl = null;
                string? fallbackInstallerName = null;
                long fallbackInstallerSize = 0;

                if (doc.RootElement.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var asset in assetsProp.EnumerateArray())
                    {
                        string name = asset.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
                        if (name.StartsWith("TransIME-Setup-", StringComparison.OrdinalIgnoreCase) &&
                            name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                            asset.TryGetProperty("browser_download_url", out var dlUrlProp))
                        {
                            bool isLiteName = name.Contains("-Lite-", StringComparison.OrdinalIgnoreCase);
                            long szBytes = asset.TryGetProperty("size", out var sz) && sz.TryGetInt64(out long bytes) ? bytes : 0;
                            if (isLiteName == preferLiteAsset)
                            {
                                installerUrl = dlUrlProp.GetString();
                                installerName = name;
                                installerSize = szBytes;
                                break;
                            }
                            if (fallbackInstallerUrl == null)
                            {
                                fallbackInstallerUrl = dlUrlProp.GetString();
                                fallbackInstallerName = name;
                                fallbackInstallerSize = szBytes;
                            }
                        }
                    }
                }

                if (installerUrl == null && fallbackInstallerUrl != null)
                {
                    installerUrl = fallbackInstallerUrl;
                    installerName = fallbackInstallerName;
                    installerSize = fallbackInstallerSize;
                }

                return new ReleaseLookupInfo(latestTag, releaseName, releaseBody, htmlUrl, installerUrl, installerName, installerSize);
            }
        }
        catch { }

        // 2. Fallback (rate-limited or China network without proxy): fetch CHANGELOG.md via ghfast.top mirror
        string[] changelogUrls =
        [
            "https://ghfast.top/https://raw.githubusercontent.com/zkai243/TransIME/main/CHANGELOG.md",
            "https://raw.githubusercontent.com/zkai243/TransIME/main/CHANGELOG.md"
        ];
        foreach (string url in changelogUrls)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                string md = await SharedHttpClient.GetStringAsync(url, cts.Token);
                var match = System.Text.RegularExpressions.Regex.Match(
                    md,
                    @"(?ms)^## \[(v\d+\.\d+\.\d+[^\]]*)\][^\r\n]*\r?\n(.*?)(?=^## \[|\z)");
                if (match.Success)
                {
                    string tag = match.Groups[1].Value.Trim();
                    string body = match.Groups[2].Value.Trim();
                    string editionSuffix = _localNmtProvider.IsBundledModelAvailable ? "" : "-Lite";
                    string installerName = $"TransIME-Setup-{tag}{editionSuffix}-win-x64.exe";
                    string installerUrl = $"https://github.com/zkai243/TransIME/releases/download/{tag}/{installerName}";
                    string htmlUrl = $"https://github.com/zkai243/TransIME/releases/tag/{tag}";
                    return new ReleaseLookupInfo(tag, $"TransIME {tag}", body, htmlUrl, installerUrl, installerName, 0);
                }
            }
            catch { }
        }

        return null;
    }

    private async Task CheckForUpdatesAsync(bool silent)
    {
        try
        {
            var info = await FetchLatestReleaseInfoAsync();
            if (info == null)
            {
                throw new HttpRequestException("Unable to reach GitHub releases or mirror.");
            }

            string latestTag = info.Tag;
            string releaseName = info.Name;
            string releaseBody = info.Body;
            string htmlUrl = info.HtmlUrl;

            if (!string.IsNullOrWhiteSpace(latestTag) &&
                !string.Equals(latestTag, CurrentAppVersion, StringComparison.OrdinalIgnoreCase) &&
                IsNewerVersion(latestTag, CurrentAppVersion))
            {
                bool isCritical = IsCriticalUpdate(releaseName, releaseBody);

                // For non-critical updates, respect the user's "Skip this version" preference on silent checks
                if (silent && !isCritical &&
                    string.Equals(_settings.SkippedUpdateTag, latestTag, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                _latestReleaseUrl = htmlUrl;
                _latestTag = latestTag;
                _latestInstallerUrl = info.InstallerUrl;
                _latestInstallerName = info.InstallerName;
                _latestInstallerSize = info.InstallerSize;

                DownloadUpdateButton.Content = _latestInstallerUrl != null ? "立即更新" : "前往下载";
                DownloadUpdateButton.Visibility = Visibility.Visible;
                OpenReleasePageButton.Visibility = Visibility.Collapsed;
                CloseUpdateBannerButton.Visibility = Visibility.Collapsed;
                UpdateMirrorCheckBox.Visibility = _latestInstallerUrl != null ? Visibility.Visible : Visibility.Collapsed;

                UpdateReleaseTitleText.Text = string.IsNullOrWhiteSpace(releaseName) ||
                    string.Equals(releaseName.Trim(), latestTag.Trim(), StringComparison.OrdinalIgnoreCase)
                    ? latestTag
                    : $"{latestTag} · {releaseName.Trim()}";
                UpdateNotesText.Text = FormatReleaseNotes(releaseBody);
                UpdateNotesBorder.Visibility = Visibility.Visible;

                if (isCritical)
                {
                    UpdateCriticalBadge.Visibility = Visibility.Visible;
                    UpdateBannerBorder.SetResourceReference(Border.BackgroundProperty, "WarningSoftBgBrush");
                    UpdateBannerBorder.SetResourceReference(Border.BorderBrushProperty, "WarningBrush");
                    UpdateBannerText.Text = $"发现重大修复版本 {latestTag}（当前 {CurrentAppVersion}），包含严重问题修复，建议立即更新。";
                    // Critical bugfix updates cannot be skipped or dismissed silently
                    RemindLaterUpdateButton.Visibility = Visibility.Collapsed;
                    SkipVersionButton.Visibility = Visibility.Collapsed;
                }
                else
                {
                    UpdateCriticalBadge.Visibility = Visibility.Collapsed;
                    UpdateBannerBorder.SetResourceReference(Border.BackgroundProperty, "AccentSoftBgBrush");
                    UpdateBannerBorder.SetResourceReference(Border.BorderBrushProperty, "AccentSoftBorderBrush");
                    UpdateBannerText.Text = $"发现新版本 {latestTag}（当前 {CurrentAppVersion}），可查看下方更新日志后自由选择是否更新。";
                    RemindLaterUpdateButton.Visibility = Visibility.Visible;
                    SkipVersionButton.Visibility = Visibility.Visible;
                }

                UpdateBannerBorder.Visibility = Visibility.Visible;

                if (isCritical)
                {
                    NavTabs.SelectedIndex = 0;
                    if (!IsVisible)
                    {
                        Show();
                    }
                    if (WindowState == WindowState.Minimized)
                    {
                        WindowState = WindowState.Normal;
                    }
                    Activate();
                }
            }
            else if (!silent)
            {
                UpdateCriticalBadge.Visibility = Visibility.Collapsed;
                UpdateBannerBorder.SetResourceReference(Border.BackgroundProperty, "AccentSoftBgBrush");
                UpdateBannerBorder.SetResourceReference(Border.BorderBrushProperty, "AccentSoftBorderBrush");
                UpdateBannerText.Text = $"当前已是最新版本（{CurrentAppVersion}）。";
                UpdateNotesBorder.Visibility = Visibility.Collapsed;
                UpdateMirrorCheckBox.Visibility = Visibility.Collapsed;
                DownloadUpdateButton.Visibility = Visibility.Collapsed;
                OpenReleasePageButton.Visibility = Visibility.Collapsed;
                RemindLaterUpdateButton.Visibility = Visibility.Collapsed;
                SkipVersionButton.Visibility = Visibility.Collapsed;
                CloseUpdateBannerButton.Visibility = Visibility.Visible;
                UpdateBannerBorder.Visibility = Visibility.Visible;
            }
        }
        catch
        {
            if (!silent)
            {
                UpdateCriticalBadge.Visibility = Visibility.Collapsed;
                UpdateBannerBorder.SetResourceReference(Border.BackgroundProperty, "AccentSoftBgBrush");
                UpdateBannerBorder.SetResourceReference(Border.BorderBrushProperty, "AccentSoftBorderBrush");
                UpdateBannerText.Text = "检查更新失败（请检查网络连接，或稍后重试）。";
                UpdateNotesBorder.Visibility = Visibility.Collapsed;
                UpdateMirrorCheckBox.Visibility = Visibility.Collapsed;
                DownloadUpdateButton.Visibility = Visibility.Collapsed;
                OpenReleasePageButton.Visibility = Visibility.Collapsed;
                RemindLaterUpdateButton.Visibility = Visibility.Collapsed;
                SkipVersionButton.Visibility = Visibility.Collapsed;
                CloseUpdateBannerButton.Visibility = Visibility.Visible;
                UpdateBannerBorder.Visibility = Visibility.Visible;
            }
        }
    }

    /// <summary>
    /// Detects critical / major bugfix releases from GitHub Release title or body markers
    /// (e.g., [CRITICAL], [URGENT], [SECURITY], 【重大修复】, 【紧急更新】, 严重 bug, 强制更新).
    /// </summary>
    private static bool IsCriticalUpdate(string? releaseName, string? releaseBody)
    {
        string combined = $"{releaseName}\n{releaseBody}";
        string[] markers =
        [
            "[CRITICAL]", "[URGENT]", "[SECURITY]", "[HOTFIX]",
            "【重大修复】", "【紧急更新】", "【严重Bug】", "【严重 Bug】", "【安全更新】",
            "重大bug", "重大 bug", "严重bug", "严重 bug", "强制更新"
        ];
        foreach (string marker in markers)
        {
            if (combined.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static string FormatReleaseNotes(string? rawBody)
    {
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            return "本次更新未附带详细更新日志，可前往 GitHub 发布页查看详情。";
        }

        var lines = rawBody.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var formatted = new List<string>(lines.Length);
        bool prevEmpty = false;

        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (string.IsNullOrEmpty(line))
            {
                if (!prevEmpty && formatted.Count > 0)
                {
                    formatted.Add(string.Empty);
                    prevEmpty = true;
                }
                continue;
            }

            prevEmpty = false;
            line = line.TrimStart('#').Trim();
            if (line.StartsWith("- ") || line.StartsWith("* "))
            {
                line = "• " + line[2..].Trim();
            }
            line = line.Replace("**", string.Empty).Replace("`", string.Empty);
            formatted.Add(line);
        }

        string text = string.Join(Environment.NewLine, formatted).Trim();
        return string.IsNullOrWhiteSpace(text)
            ? "本次更新未附带详细更新日志，可前往 GitHub 发布页查看详情。"
            : text;
    }

    private void RemindLaterUpdate_Click(object sender, RoutedEventArgs e)
    {
        UpdateBannerBorder.Visibility = Visibility.Collapsed;
    }

    private void SkipVersion_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_latestTag))
        {
            _settings.SkippedUpdateTag = _latestTag;
            _settingsStore.Save(_settings);
            AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] User skipped optional update {_latestTag}.");
        }
        UpdateBannerBorder.Visibility = Visibility.Collapsed;
    }

    private static bool IsNewerVersion(string latestTag, string currentTag)
    {
        static string StripTag(string tag)
        {
            string s = tag.Trim().TrimStart('v', 'V');
            int dash = s.IndexOf('-');
            return dash > 0 ? s[..dash] : s;
        }

        if (Version.TryParse(StripTag(latestTag), out var latest) &&
            Version.TryParse(StripTag(currentTag), out var current))
        {
            return latest > current;
        }
        return false;
    }

    private async void DownloadUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_isDownloadingUpdate) return;
        if (string.IsNullOrWhiteSpace(_latestInstallerUrl))
        {
            try
            {
                Process.Start(new ProcessStartInfo(_latestReleaseUrl) { UseShellExecute = true });
            }
            catch { }
            return;
        }

        _isDownloadingUpdate = true;
        DownloadUpdateButton.IsEnabled = false;
        CheckUpdateButton.IsEnabled = false;
        RemindLaterUpdateButton.IsEnabled = false;
        SkipVersionButton.IsEnabled = false;
        OpenReleasePageButton.Visibility = Visibility.Collapsed;
        DownloadUpdateButton.Content = "下载中…";

        try
        {
            string updateDir = Path.Combine(Path.GetTempPath(), "TransIME-Update");
            Directory.CreateDirectory(updateDir);
            string fileName = !string.IsNullOrWhiteSpace(_latestInstallerName)
                ? Path.GetFileName(_latestInstallerName)
                : $"TransIME-Setup-{_latestTag}-win-x64.exe";
            string targetExe = Path.Combine(updateDir, fileName);
            string partPath = targetExe + ".part";

            string downloadUrl = UpdateMirrorCheckBox.IsChecked == true
                ? $"https://ghfast.top/{_latestInstallerUrl}"
                : _latestInstallerUrl;

            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"TransIME-Updater/{CurrentAppVersion.TrimStart('v', 'V')}");
            using var resp = await http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();

            long totalBytes = resp.Content.Headers.ContentLength ?? _latestInstallerSize;
            await using (var netStream = await resp.Content.ReadAsStreamAsync())
            await using (var fileStream = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                byte[] buffer = new byte[65536];
                long downloaded = 0;
                var lastUiUpdate = DateTime.UtcNow;

                int read;
                while ((read = await netStream.ReadAsync(buffer)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, read));
                    downloaded += read;

                    var now = DateTime.UtcNow;
                    if ((now - lastUiUpdate).TotalMilliseconds >= 250)
                    {
                        lastUiUpdate = now;
                        double dlMb = downloaded / (1024.0 * 1024.0);
                        UpdateBannerText.Text = totalBytes > 0
                            ? $"正在下载 {_latestTag} 更新包… {(int)(downloaded * 100 / totalBytes)}%（{dlMb:F1} / {totalBytes / (1024.0 * 1024.0):F1} MB）"
                            : $"正在下载 {_latestTag} 更新包… {dlMb:F1} MB";
                    }
                }
            }

            var fi = new FileInfo(partPath);
            if (!fi.Exists || fi.Length < 1024 * 1024)
            {
                throw new InvalidDataException("下载的安装包文件不完整。");
            }
            if (_latestInstallerSize > 0 && fi.Length != _latestInstallerSize)
            {
                throw new InvalidDataException($"安装包大小不匹配（预期 {_latestInstallerSize} 字节，实际 {fi.Length} 字节）。");
            }

            // Verify PE 'MZ' header before executing
            using (var checkStream = File.OpenRead(partPath))
            {
                if (checkStream.ReadByte() != 'M' || checkStream.ReadByte() != 'Z')
                {
                    throw new InvalidDataException("下载内容不是有效的 Windows 安装程序。");
                }
            }

            File.Move(partPath, targetExe, overwrite: true);
            UpdateBannerText.Text = $"下载完成，正在启动 {_latestTag} 自动更新安装程序…";
            AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Downloaded update installer -> {targetExe}");

            Process.Start(new ProcessStartInfo(targetExe)
            {
                Arguments = "/SILENT",
                UseShellExecute = true
            });
            System.Windows.Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            UpdateBannerText.Text = $"下载更新失败：{ex.Message}（可重试或点击「网页下载」）";
            DownloadUpdateButton.Content = "重试更新";
            OpenReleasePageButton.Visibility = Visibility.Visible;
            AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] In-app update download failed: {ex.Message}");
        }
        finally
        {
            _isDownloadingUpdate = false;
            DownloadUpdateButton.IsEnabled = true;
            CheckUpdateButton.IsEnabled = true;
            RemindLaterUpdateButton.IsEnabled = true;
            SkipVersionButton.IsEnabled = true;
        }
    }

    private void OpenReleasePage_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(_latestReleaseUrl) { UseShellExecute = true });
        }
        catch { }
    }

    private void UpdateMirrorCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _settings.EnableUpdateMirror = UpdateMirrorCheckBox.IsChecked == true;
        _settingsStore.Save(_settings);
    }

    private void ApplyLlmPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn || btn.Tag is not string tag) return;
        string[] parts = tag.Split('|', 2);
        if (parts.Length != 2) return;

        BaseUrlBox.Text = parts[0];
        ModelNameBox.Text = parts[1];
        _settings.ApiBaseUrl = parts[0];
        _settings.ModelName = parts[1];
        _settingsStore.Save(_settings);
        UpdateBackendStatusText();
        CloudTestResultText.Text = $"已应用 {btn.Content} 预设（{parts[1]}），填写 API Key 后点击「保存配置」或「测试连接」即可。";
    }

    private void HistoryFilterChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        RefreshHistoryList();
    }

    private void HistorySearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_initializing) return;
        RefreshHistoryList();
    }

    private void RefreshHistoryList()
    {
        HistoryListPanel.Children.Clear();
        IEnumerable<HistoryEntry> query = _historyStore.GetAll();

        if (HistoryFilterStarredRadio?.IsChecked == true)
        {
            query = query.Where(e => e.IsStarred);
        }
        else if (HistoryFilterWordRadio?.IsChecked == true)
        {
            query = query.Where(e => e.IsWord);
        }
        else if (HistoryFilterSentenceRadio?.IsChecked == true)
        {
            query = query.Where(e => !e.IsWord);
        }

        string keyword = HistorySearchBox?.Text?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(keyword))
        {
            query = query.Where(e =>
                e.Source.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                e.Translation.Contains(keyword, StringComparison.OrdinalIgnoreCase));
        }

        var items = query.ToList();
        if (items.Count == 0)
        {
            var emptyText = new TextBlock
            {
                Text = string.IsNullOrEmpty(keyword)
                    ? "暂无翻译或查词记录。使用 Tab 翻译或 Ctrl+Shift+D 划词后，记录会自动显示在这里。"
                    : $"未找到包含「{keyword}」的历史记录。",
                Margin = new Thickness(12, 16, 12, 16),
                FontSize = 12.5
            };
            emptyText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            HistoryListPanel.Children.Add(emptyText);
            return;
        }

        foreach (var entry in items)
        {
            var card = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 0, 0, 8)
            };
            card.SetResourceReference(Border.BackgroundProperty, "SubSurfaceBgBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");

            var dock = new DockPanel();
            var actions = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(actions, Dock.Right);

            var starBtn = new System.Windows.Controls.Button
            {
                Content = entry.IsStarred ? "★" : "☆",
                ToolTip = entry.IsStarred ? "移出生词本" : "收藏到生词本",
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(6, 0, 0, 0),
                Style = (Style)FindResource("SecondaryButton")
            };
            starBtn.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "WarningBrush");
            starBtn.Click += (_, _) => _historyStore.ToggleStar(entry.Source, entry.Translation, entry.Direction, entry.Engine, entry.IsWord);
            actions.Children.Add(starBtn);

            string speakText = entry.Direction == "ZH→EN" ? entry.Translation : entry.Source;
            var speakBtn = new System.Windows.Controls.Button
            {
                Content = "🔊",
                ToolTip = "朗读英文",
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(6, 0, 0, 0),
                Style = (Style)FindResource("SecondaryButton")
            };
            speakBtn.Click += (_, _) => SelectionPopupWindow.SpeakText(speakText);
            actions.Children.Add(speakBtn);

            var copyBtn = new System.Windows.Controls.Button
            {
                Content = "复制",
                Padding = new Thickness(10, 3, 10, 3),
                Margin = new Thickness(6, 0, 0, 0),
                Style = (Style)FindResource("SecondaryButton")
            };
            copyBtn.Click += (_, _) =>
            {
                try { System.Windows.Clipboard.SetText(entry.Translation); } catch { }
            };
            actions.Children.Add(copyBtn);
            dock.Children.Add(actions);

            var content = new StackPanel();
            string header = $"{entry.TimestampUtc.ToLocalTime():MM-dd HH:mm}  ·  {entry.Direction}  ·  {(entry.IsWord ? "单词" : "句子")}";
            var headerText = new TextBlock
            {
                Text = header,
                FontSize = 11,
                FontWeight = FontWeights.Medium
            };
            headerText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            content.Children.Add(headerText);

            var srcText = new TextBlock
            {
                Text = entry.Source,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 2)
            };
            srcText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            content.Children.Add(srcText);

            var dstText = new TextBlock
            {
                Text = entry.Translation,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            };
            dstText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            content.Children.Add(dstText);

            dock.Children.Add(content);
            card.Child = dock;
            HistoryListPanel.Children.Add(card);
        }
    }

    private void ExportHistory_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出翻译历史与生词本",
            Filter = "CSV 表格 (*.csv)|*.csv",
            FileName = $"TransIME-History-{DateTime.Now:yyyyMMdd}.csv"
        };
        if (dlg.ShowDialog() == true)
        {
            _historyStore.ExportCsv(dlg.FileName);
            AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Exported translation history to {dlg.FileName}");
        }
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        _historyStore.Clear();
        AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Cleared local translation history.");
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
        try
        {
            var result = await _selectionService.TranslateSelectionAsync(text, CancellationToken.None);
            _selectionPopup.ShowResult(result, CaptureMethod.None, anchorX, anchorY);
        }
        catch (Exception ex)
        {
            _selectionPopup.ShowCaptureError($"查询失败：{ex.Message}", anchorX, anchorY);
            AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Test selection lookup failed: {ex.Message}");
        }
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

        _logLines.Enqueue(line);
        if (_logLines.Count > MaxUiLogLines + 50)
        {
            while (_logLines.Count > MaxUiLogLines)
            {
                _logLines.Dequeue();
            }
            LogTextBox.Text = string.Join(Environment.NewLine, _logLines) + Environment.NewLine;
        }
        else
        {
            LogTextBox.AppendText(line + Environment.NewLine);
        }
        LogTextBox.ScrollToEnd();
    }

    private void BackendChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;

        if (BackendAzureRadio.IsChecked == true) _settings.Backend = TranslationBackendKind.AzureTranslator;
        else if (BackendCloudRadio.IsChecked == true) _settings.Backend = TranslationBackendKind.OpenAiCompatible;
        else _settings.Backend = TranslationBackendKind.LocalNmt;

        UpdateBackendStatusText();
        UpdateTargetLanguageHint();
        _settingsStore.Save(_settings);

        AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Switched translation backend -> {_settings.Backend}");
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

    private void OpenDataDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "TransIME");
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppendLog($"Failed to open data directory: {ex.Message}");
        }
    }

    public void SyncCandidateLayoutFromTray(bool vertical)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _initializing = true;
            try
            {
                LayoutVerticalRadio.IsChecked = vertical;
                LayoutHorizontalRadio.IsChecked = !vertical;
                UpdateLiveCandidatePreview();
            }
            finally
            {
                _initializing = false;
            }
        });
    }

    private void SaveDefaultEnglishApps_Click(object sender, RoutedEventArgs e)
    {
        _settings.DefaultEnglishApps = (DefaultEnglishAppsBox.Text ?? string.Empty).Trim();
        _settingsStore.Save(_settings);
        PerAppModesStatusText.Text = string.IsNullOrEmpty(_settings.DefaultEnglishApps)
            ? "已清空默认英文直出应用名单。"
            : $"已保存默认英文直出名单：{_settings.DefaultEnglishApps}";
        PerAppModesStatusText.Visibility = Visibility.Visible;
        AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Saved DefaultEnglishApps: '{_settings.DefaultEnglishApps}'");
    }

    private void ClearPerAppModes_Click(object sender, RoutedEventArgs e)
    {
        int removed = _stateMachine.ClearPerAppModes();
        PerAppModesStatusText.Text = removed > 0
            ? $"已清除 {removed} 条已记忆的应用中/英模式记录。"
            : "当前暂无已记忆的应用模式记录。";
        PerAppModesStatusText.Visibility = Visibility.Visible;
    }

    private sealed record SettingsBackupPayload(
        string Version,
        DateTime ExportedUtc,
        AppSettings Settings,
        List<HistoryEntry> History,
        Dictionary<string, bool>? PerAppModes = null,
        string? UserCustomDictYaml = null);

    private static string GetUserCustomDictPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TransIME",
        "rime-user",
        "user_custom.dict.yaml");

    private void ExportBackup_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出 TransIME 配置与生词本备份",
            Filter = "JSON 备份文件 (*.json)|*.json",
            FileName = $"TransIME-Backup-{DateTime.Now:yyyyMMdd-HHmm}.json"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var perAppModes = _stateMachine.ExportPerAppModes();
            string customDictPath = GetUserCustomDictPath();
            string? customDictYaml = File.Exists(customDictPath) ? File.ReadAllText(customDictPath) : null;
            var payload = new SettingsBackupPayload(
                CurrentAppVersion,
                DateTime.UtcNow,
                _settings,
                _historyStore.GetAll().ToList(),
                perAppModes,
                customDictYaml);
            string json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(dlg.FileName, json, new System.Text.UTF8Encoding(false));
            string dictNote = string.IsNullOrWhiteSpace(customDictYaml) ? "" : "、已含自造词库";
            BackupStatusText.Text = $"已导出备份至：{Path.GetFileName(dlg.FileName)}（含 {payload.History.Count} 条历史/生词、{perAppModes.Count} 条应用记忆{dictNote}）";
            BackupStatusText.Visibility = Visibility.Visible;
            AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Exported settings, {perAppModes.Count} app modes & vocabulary backup -> {dlg.FileName}");
        }
        catch (Exception ex)
        {
            BackupStatusText.Text = $"导出失败：{ex.Message}";
            BackupStatusText.Visibility = Visibility.Visible;
        }
    }

    private async void ImportBackup_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入 TransIME 配置与生词本备份",
            Filter = "JSON 备份文件 (*.json)|*.json"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            string json = File.ReadAllText(dlg.FileName);
            var payload = JsonSerializer.Deserialize<SettingsBackupPayload>(json);
            if (payload?.Settings == null)
            {
                BackupStatusText.Text = "导入失败：文件格式无效。";
                BackupStatusText.Visibility = Visibility.Visible;
                return;
            }

            // Copy all properties from imported settings into live _settings instance
            foreach (var prop in typeof(AppSettings).GetProperties().Where(p => p.CanRead && p.CanWrite))
            {
                prop.SetValue(_settings, prop.GetValue(payload.Settings));
            }
            _settingsStore.Save(_settings);

            int mergedCount = payload.History is { Count: > 0 }
                ? _historyStore.MergeEntries(payload.History)
                : 0;
            int importedAppModes = _stateMachine.ImportPerAppModes(payload.PerAppModes);
            bool restoredCustomDict = false;
            if (!string.IsNullOrWhiteSpace(payload.UserCustomDictYaml))
            {
                string customDictPath = GetUserCustomDictPath();
                Directory.CreateDirectory(Path.GetDirectoryName(customDictPath)!);
                File.WriteAllText(customDictPath, payload.UserCustomDictYaml, new System.Text.UTF8Encoding(false));
                restoredCustomDict = true;
            }

            _initializing = true;
            LoadSettingsToUi();
            _initializing = false;

            if (_inputEngine is RimeNativeInputEngine rime)
            {
                string schemaId = _settings.RimeSchemaId;
                bool fuzzy = _settings.EnableFuzzyPinyin;
                int pageSize = _settings.CandidatePageSize;
                await Task.Run(() =>
                {
                    rime.SwitchSchema(schemaId);
                    rime.ConfigurePreferences(fuzzy, pageSize);
                });
                EngineBadgeText.Text = _inputEngine.EngineName;
            }

            string dictRestoreNote = restoredCustomDict ? "、已恢复自造词库" : "";
            BackupStatusText.Text = $"已成功恢复配置（版本 {payload.Version}），合并 {mergedCount} 条历史/生词、{importedAppModes} 条应用记忆{dictRestoreNote}！";
            BackupStatusText.Visibility = Visibility.Visible;
            AppendLog($"[{DateTime.Now:HH:mm:ss.fff}] Imported backup from {dlg.FileName} (merged {mergedCount} history, {importedAppModes} app modes).");
        }
        catch (Exception ex)
        {
            BackupStatusText.Text = $"导入失败：{ex.Message}";
            BackupStatusText.Visibility = Visibility.Visible;
        }
    }
}
