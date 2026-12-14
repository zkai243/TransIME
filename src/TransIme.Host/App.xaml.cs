using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows;
using TransIme.Core.Config;
using TransIme.Core.History;
using TransIme.Core.InputEngine;
using TransIme.Core.Ipc;
using TransIme.Core.Security;
using TransIme.Core.Selection;
using TransIme.Core.StateMachine;
using TransIme.Core.Translation;
using TransIme.Host.Native;
using TransIme.Host.Views;
using Forms = System.Windows.Forms;

namespace TransIme.Host;

public partial class App : System.Windows.Application
{
    private const long MaxLogFileBytes = 2 * 1024 * 1024; // 2 MB auto-rotation threshold

    private Mutex? _singleInstanceMutex;
    private bool _ownsSingleInstanceMutex;
    private EventWaitHandle? _showPanelEvent;
    private RegisteredWaitHandle? _showPanelWaitRegistration;

    private IChineseInputEngine? _inputEngine;
    private MockTranslationProvider? _mockTranslator;
    private OpenAiCompatibleTranslationProvider? _openAiTranslator;
    private AzureTranslatorProvider? _azureTranslator;
    private LocalNmtTranslationProvider? _localNmtTranslator;
    private SwitchableTranslationProvider? _switchableTranslator;
    private InputSessionStateMachine? _stateMachine;
    private NamedPipeServer? _pipeServer;
    private FloatingPreviewWindow? _floatingWindow;
    private ControlPanelWindow? _controlPanel;
    private Forms.NotifyIcon? _trayIcon;
    private bool _isExplicitExit;

    private readonly EcdictLocalDictionary _ecdict = new();
    private SelectionTranslationService? _selectionService;
    private SelectionPopupWindow? _selectionPopup;
    private GlobalHotkeyManager? _hotkeyManager;
    private CancellationTokenSource? _selectionCts;
    private bool _isCapturingScreenshot;

    private readonly SettingsStore _settingsStore = new();
    private readonly DpapiSecretStore _secretStore = new();
    private AppSettings _settings = new();
    private readonly object _logFileLock = new();
    private readonly string _logPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TransIME",
        "host.log");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        string sid = WindowsIdentity.GetCurrent().User?.Value ?? "default";
        string mutexName = $@"Local\TransIME_SingleInstance_{sid}";
        string eventName = $@"Local\TransIME_ShowPanel_{sid}";

        _singleInstanceMutex = new Mutex(initiallyOwned: true, mutexName, out _ownsSingleInstanceMutex);
        if (!_ownsSingleInstanceMutex)
        {
            if (!startMinimized)
            {
                try
                {
                    using var existingEvent = EventWaitHandle.OpenExisting(eventName);
                    existingEvent.Set();
                }
                catch { }
            }
            Shutdown();
            return;
        }

        _showPanelEvent = new EventWaitHandle(initialState: false, EventResetMode.AutoReset, eventName);
        _showPanelWaitRegistration = ThreadPool.RegisterWaitForSingleObject(
            _showPanelEvent,
            (_, _) => ShowControlPanel(),
            state: null,
            millisecondsTimeOutInterval: -1,
            executeOnlyOnce: false);

        _settings = _settingsStore.Load();
        _inputEngine = CreateInputEngine(_settings);

        _mockTranslator = new MockTranslationProvider();
        _openAiTranslator = new OpenAiCompatibleTranslationProvider(() => _settings, _secretStore);
        _azureTranslator = new AzureTranslatorProvider(() => _settings, _secretStore);
        _localNmtTranslator = new LocalNmtTranslationProvider();

        // Out-of-the-box experience: default to LocalNmt when models are bundled; fall back to Mock only in bare dev builds
        if (_settings.Backend == TranslationBackendKind.LocalNmt && !_localNmtTranslator.IsModelAvailable)
        {
            _settings.Backend = TranslationBackendKind.Mock;
        }

        _switchableTranslator = new SwitchableTranslationProvider(
            () => _settings, _mockTranslator, _openAiTranslator, _azureTranslator, _localNmtTranslator);

        _historyStore = new TranslationHistoryStore();
        _perAppModeStore = new PerAppModeStore();

        _stateMachine = new InputSessionStateMachine(
            _inputEngine, _switchableTranslator, () => _settings, _ecdict, ResolveProcessName, _perAppModeStore);
        _stateMachine.TranslationCommitted += (src, dst, dir, isWord) =>
        {
            if (_settings.EnableHistoryRecording)
            {
                string dirLabel = dir == TranslationDirection.EnToZh ? "EN→ZH" : "ZH→EN";
                _historyStore.Add(src, dst, dirLabel, _switchableTranslator.ProviderName, isWord);
            }
        };
        _pipeServer = new NamedPipeServer(_stateMachine.HandleRequest);

        _selectionService = new SelectionTranslationService(_ecdict, _switchableTranslator);
        _selectionPopup = new SelectionPopupWindow(
            () => _settings.EnableSelectionReplace,
            () => _settings.AutoSpeakSelectionWord,
            _historyStore,
            () => _settings);
        _hotkeyManager = new GlobalHotkeyManager();

        _selectionPopup.PopupVisibilityChanged += (visible, canReplace) =>
            _hotkeyManager.SetPopupHotkeysActive(visible, canReplace);
        _hotkeyManager.EscapePressed += () => _selectionPopup.DismissPopup();
        _hotkeyManager.EnterPressed += () => _selectionPopup.TriggerReplaceFromKeyboard();

        _floatingWindow = new FloatingPreviewWindow(_stateMachine, () => _settings);
        _controlPanel = new ControlPanelWindow(
            _mockTranslator,
            _openAiTranslator,
            _azureTranslator,
            _localNmtTranslator,
            _selectionService,
            _selectionPopup,
            _hotkeyManager,
            _inputEngine,
            _stateMachine,
            _settingsStore,
            _secretStore,
            _historyStore,
            _settings,
            _pipeServer.PipeName,
            TriggerScreenshotTranslate);
        MainWindow = _controlPanel;
        ApplyWindowIcon(_controlPanel);

        // Clicking X hides Control Panel to System Tray instead of killing IME/Hotkey host
        _controlPanel.Closing += (_, args) =>
        {
            if (!_isExplicitExit)
            {
                args.Cancel = true;
                _controlPanel.Hide();
                Log("ControlPanel hidden to System Tray (IME & selection hotkey remain active).");
            }
        };

        InitTrayIcon();

        _stateMachine.SnapshotChanged += snapshot =>
        {
            _ = Dispatcher.BeginInvoke(() =>
            {
                _floatingWindow.ApplySnapshot(snapshot);
                UpdateDynamicTrayIcon();
            });
        };

        _stateMachine.ModeToggled += (isEnglish, cx, cy, ch) =>
        {
            _ = Dispatcher.BeginInvoke(() =>
            {
                _floatingWindow.ShowModeToast(isEnglish, cx, cy, ch);
                UpdateDynamicTrayIcon();
            });
        };

        _stateMachine.StatusToastRequested += (title, badge, detail, cx, cy, ch) =>
        {
            _ = Dispatcher.BeginInvoke(() =>
            {
                _floatingWindow.ShowStatusToast(title, badge, detail, cx, cy, ch);
                UpdateDynamicTrayIcon();
            });
        };

        _stateMachine.LogEvent += Log;
        _pipeServer.LogEvent += Log;

        _pipeServer.Start();

        if (!startMinimized)
        {
            _controlPanel.Show();
        }
        else
        {
            Log("Started silently in System Tray (--minimized).");
        }

        // Always wire HotkeyPressed & ScreenshotHotkeyPressed so enabling later in Control Panel works without restarting
        _hotkeyManager.HotkeyPressed += OnSelectionHotkeyPressed;
        _hotkeyManager.ScreenshotHotkeyPressed += TriggerScreenshotTranslate;

        // Register global EN->ZH selection hotkey from user settings on a dedicated persistent HWND
        if (_settings.EnableSelectionHotkey)
        {
            bool ok = _hotkeyManager.Register(_settings.SelectionHotkeyModifiers, _settings.SelectionHotkeyVk);
            string statusGesture = ok
                ? _hotkeyManager.DisplayGesture
                : $"{_hotkeyManager.DisplayGesture}（注册失败 Win32={_hotkeyManager.LastWin32Error}）";
            _controlPanel.UpdateHotkeyStatus(ok, statusGesture);
            Log($"Global hotkey {_hotkeyManager.DisplayGesture} registered={ok} (err={_hotkeyManager.LastWin32Error})");
        }
        else
        {
            _controlPanel.UpdateHotkeyStatus(false, _hotkeyManager.DisplayGesture + "（已禁用）");
        }

        if (_settings.EnableScreenshotHotkey)
        {
            bool okShot = _hotkeyManager.RegisterScreenshotHotkey(_settings.ScreenshotHotkeyModifiers, _settings.ScreenshotHotkeyVk);
            Log($"Screenshot hotkey {_hotkeyManager.ScreenshotDisplayGesture} registered={okShot} (err={_hotkeyManager.LastWin32Error})");
        }

        // Load ECDICT local dictionary asynchronously
        _ = Task.Run(async () =>
        {
            try
            {
                string csvPath = Path.Combine(AppContext.BaseDirectory, "ecdict", "ecdict-core.csv");
                int count = _ecdict.LoadFromCsv(csvPath);
                _ = Dispatcher.BeginInvoke(() =>
                {
                    _controlPanel.UpdateDictionaryStatus(count);
                    Log($"Loaded ECDICT local dictionary ({count:N0} entries)");
                });
            }
            catch (Exception ex)
            {
                _ = Dispatcher.BeginInvoke(() =>
                {
                    _controlPanel.UpdateDictionaryStatus(0);
                    Log($"Failed to load ECDICT local dictionary: {ex.Message}");
                });
            }

            // Silently pre-warm offline NMT worker so first Tab translation responds in ~60ms
            if (_settings.Backend == TranslationBackendKind.LocalNmt && _settings.EnableOfflineWarmup && _localNmtTranslator != null)
            {
                await Task.Delay(2500);
                await _localNmtTranslator.WarmupAsync();
                Log("Pre-warmed local offline NMT worker in background.");
            }
        });
    }

    private void InitTrayIcon()
    {
        var menu = new Forms.ContextMenuStrip
        {
            ShowImageMargin = true,
            Font = new Font("Microsoft YaHei UI", 9.5f, System.Drawing.FontStyle.Regular),
            Padding = new Forms.Padding(4, 6, 4, 6)
        };
        menu.Items.Add("打开 TransIME 控制台", null, (_, _) => ShowControlPanel());
        menu.Items.Add(new Forms.ToolStripSeparator());

        var modeZhItem = new Forms.ToolStripMenuItem("默认中文模式（空格上屏中文）");
        var modeDraftItem = new Forms.ToolStripMenuItem("整句中译英草稿模式 (Ctrl+Shift+E)");
        var modeEnToZhItem = new Forms.ToolStripMenuItem("英译中模式 (Ctrl+Shift+Q)");
        var modeEnDirectItem = new Forms.ToolStripMenuItem("纯英文直出模式 (Shift)");
        var halfPunctItem = new Forms.ToolStripMenuItem("英文半角标点 (Ctrl+.)");
        var tradItem = new Forms.ToolStripMenuItem("繁体中文输出 (Ctrl+Shift+F)");
        var verticalLayoutItem = new Forms.ToolStripMenuItem("竖排候选列表");
        var selectionHotkeyItem = new Forms.ToolStripMenuItem("启用划词翻译快捷键");
        var screenshotTranslateItem = new Forms.ToolStripMenuItem("截图翻译 (OCR)");
        var translateClipboardItem = new Forms.ToolStripMenuItem("翻译剪贴板文本");

        modeZhItem.Click += (_, _) => _stateMachine?.SetInputModeFromUi(englishDirect: false, persistentDraft: false, enToZh: false);
        modeDraftItem.Click += (_, _) => _stateMachine?.SetInputModeFromUi(englishDirect: false, persistentDraft: true, enToZh: false);
        modeEnToZhItem.Click += (_, _) => _stateMachine?.SetInputModeFromUi(englishDirect: false, persistentDraft: false, enToZh: true);
        modeEnDirectItem.Click += (_, _) => _stateMachine?.SetInputModeFromUi(englishDirect: true, persistentDraft: false, enToZh: false);
        halfPunctItem.Click += (_, _) =>
        {
            if (_stateMachine != null)
            {
                _stateMachine.SetHalfWidthPunctuationFromUi(!_stateMachine.IsHalfWidthPunctuation);
            }
        };
        tradItem.Click += (_, _) =>
        {
            if (_stateMachine != null)
            {
                _stateMachine.SetTraditionalChineseFromUi(!_stateMachine.IsTraditionalChinese);
            }
        };
        verticalLayoutItem.Click += (_, _) =>
        {
            _settings.VerticalCandidateLayout = !_settings.VerticalCandidateLayout;
            _settingsStore.Save(_settings);
            _controlPanel?.SyncCandidateLayoutFromTray(_settings.VerticalCandidateLayout);
            Log($"Toggled candidate layout from tray -> {(_settings.VerticalCandidateLayout ? "Vertical" : "Horizontal")}");
        };
        selectionHotkeyItem.Click += (_, _) =>
        {
            _settings.EnableSelectionHotkey = !_settings.EnableSelectionHotkey;
            _settingsStore.Save(_settings);
            if (_hotkeyManager != null)
            {
                if (_settings.EnableSelectionHotkey)
                {
                    bool ok = _hotkeyManager.Register(_settings.SelectionHotkeyModifiers, _settings.SelectionHotkeyVk);
                    string status = ok
                        ? _hotkeyManager.DisplayGesture
                        : $"{_hotkeyManager.DisplayGesture}（注册失败 Win32={_hotkeyManager.LastWin32Error}）";
                    _controlPanel?.UpdateHotkeyStatus(ok, status);
                }
                else
                {
                    _hotkeyManager.Unregister();
                    _controlPanel?.UpdateHotkeyStatus(false, _hotkeyManager.DisplayGesture + "（已暂停）");
                }
            }
            Log($"Toggled selection hotkey from tray -> {_settings.EnableSelectionHotkey}");
        };
        screenshotTranslateItem.Click += (_, _) => TriggerScreenshotTranslate();
        translateClipboardItem.Click += (_, _) => TranslateClipboardFromTray();

        menu.Opening += (_, _) =>
        {
            bool isLight = Win32WindowHelper.ShouldUseLightTheme(_settings.FloatingThemeMode);
            menu.Renderer = new AppleTrayMenuRenderer(isLight);
            menu.BackColor = isLight ? Color.FromArgb(255, 250, 250, 252) : Color.FromArgb(255, 36, 36, 40);
            menu.ForeColor = isLight ? Color.FromArgb(255, 29, 29, 31) : Color.FromArgb(255, 245, 245, 247);
            foreach (Forms.ToolStripItem item in menu.Items)
            {
                item.ForeColor = menu.ForeColor;
            }

            if (_stateMachine == null) return;
            bool en = _stateMachine.IsEnglishDirectMode;
            bool draft = _stateMachine.IsPersistentDraftMode;
            bool en2zh = _stateMachine.IsEnToZhInputMode;
            modeZhItem.Checked = !en && !draft && !en2zh;
            modeDraftItem.Checked = !en && draft;
            modeEnToZhItem.Checked = !en && en2zh;
            modeEnToZhItem.Enabled = _settings.EnableEnToZhInputMode;
            modeEnDirectItem.Checked = en;
            halfPunctItem.Checked = _stateMachine.IsHalfWidthPunctuation;
            tradItem.Checked = _stateMachine.IsTraditionalChinese;
            verticalLayoutItem.Checked = _settings.VerticalCandidateLayout;
            selectionHotkeyItem.Checked = _settings.EnableSelectionHotkey;
        };

        menu.Items.Add(modeZhItem);
        menu.Items.Add(modeDraftItem);
        menu.Items.Add(modeEnToZhItem);
        menu.Items.Add(modeEnDirectItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(halfPunctItem);
        menu.Items.Add(tradItem);
        menu.Items.Add(verticalLayoutItem);
        menu.Items.Add(selectionHotkeyItem);
        menu.Items.Add(screenshotTranslateItem);
        menu.Items.Add(translateClipboardItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("彻底退出 TransIME", null, (_, _) => ExitApplication());

        Icon trayIconImage = SystemIcons.Application;
        string icoPath = Path.Combine(AppContext.BaseDirectory, "transime.ico");
        if (File.Exists(icoPath))
        {
            try { trayIconImage = new Icon(icoPath); } catch { }
        }

        _trayIcon = new Forms.NotifyIcon
        {
            Icon = trayIconImage,
            Text = "TransIME（默认中文 · Ctrl+Shift+D 划词翻译）",
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => ShowControlPanel();
        UpdateDynamicTrayIcon();
    }

    private TranslationHistoryStore? _historyStore;
    private PerAppModeStore? _perAppModeStore;
    private string _lastTrayModeKey = string.Empty;
    private readonly Dictionary<string, Icon> _trayIconCache = new(StringComparer.Ordinal);

    private static readonly object HwndCacheLock = new();
    private static readonly Dictionary<ulong, (uint Pid, string Name)> HwndProcessCache = new();

    private static string? ResolveProcessName(ulong hwndValue)
    {
        if (hwndValue == 0) return null;
        try
        {
            GetWindowThreadProcessId(new IntPtr((long)hwndValue), out uint pid);
            if (pid == 0) return null;

            lock (HwndCacheLock)
            {
                if (HwndProcessCache.TryGetValue(hwndValue, out var cached) && cached.Pid == pid)
                {
                    return cached.Name;
                }
            }

            using var proc = Process.GetProcessById((int)pid);
            string name = proc.ProcessName;

            lock (HwndCacheLock)
            {
                if (HwndProcessCache.Count >= 64)
                {
                    HwndProcessCache.Clear();
                }
                HwndProcessCache[hwndValue] = (pid, name);
            }
            return name;
        }
        catch
        {
            return null;
        }
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    private void UpdateDynamicTrayIcon()
    {
        if (_trayIcon == null || _stateMachine == null) return;

        string label;
        Color accent;
        string tooltip;

        if (_stateMachine.IsEnglishDirectMode)
        {
            label = "EN";
            accent = Color.FromArgb(255, 52, 199, 89); // Apple Green
            tooltip = "TransIME · 英文直出模式（Shift 切回中文）";
        }
        else if (_stateMachine.IsEnToZhInputMode)
        {
            label = "译";
            accent = Color.FromArgb(255, 88, 86, 214); // Apple Indigo
            tooltip = "TransIME · 英译中模式（Ctrl+Shift+Q 退出）";
        }
        else if (_stateMachine.IsPersistentDraftMode)
        {
            label = "草";
            accent = Color.FromArgb(255, 255, 149, 0); // Apple Orange
            tooltip = "TransIME · 整句中译英草稿模式（Ctrl+Shift+E 退出）";
        }
        else if (_stateMachine.IsTraditionalChinese)
        {
            label = "繁";
            accent = Color.FromArgb(255, 48, 176, 199); // Apple Teal
            tooltip = "TransIME · 繁体中文模式（Ctrl+Shift+F 切回简体）";
        }
        else
        {
            label = "中";
            accent = Color.FromArgb(255, 0, 122, 255); // Apple System Blue
            tooltip = "TransIME · 默认中文模式（Tab 译英 · Ctrl+Shift+D 划词）";
        }

        if (_lastTrayModeKey == label) return;
        _lastTrayModeKey = label;

        try
        {
            if (!_trayIconCache.TryGetValue(label, out Icon? cachedIcon))
            {
                using var bmp = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.Transparent);

                    using var roundedPath = CreateRoundedRectPath(new RectangleF(1.5f, 1.5f, 29f, 29f), 8f);
                    using var bgBrush = new SolidBrush(accent);
                    g.FillPath(bgBrush, roundedPath);

                    float fontSize = label.Length > 1 ? 14f : 18.5f;
                    using var font = new Font("Microsoft YaHei UI", fontSize, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
                    using var textBrush = new SolidBrush(Color.White);
                    using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    g.DrawString(label, font, textBrush, new RectangleF(0, 1, 32, 32), sf);
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    cachedIcon = (Icon)Icon.FromHandle(hIcon).Clone();
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
                _trayIconCache[label] = cachedIcon;
            }

            _trayIcon.Icon = cachedIcon;
            _trayIcon.Text = tooltip;
        }
        catch { }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private static GraphicsPath CreateRoundedRectPath(RectangleF bounds, float radius)
    {
        float d = radius * 2f;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private sealed class AppleTrayMenuRenderer : Forms.ToolStripProfessionalRenderer
    {
        private readonly bool _isLight;

        public AppleTrayMenuRenderer(bool isLight) : base(new AppleTrayColorTable(isLight))
        {
            _isLight = isLight;
            RoundedEdges = false;
        }

        protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new RectangleF(4, 1, e.Item.Width - 8, e.Item.Height - 2);
            if (e.Item.Selected && e.Item.Enabled)
            {
                using var path = CreateRoundedRectPath(rect, 6f);
                using var brush = new SolidBrush(_isLight ? Color.FromArgb(255, 0, 122, 255) : Color.FromArgb(255, 10, 132, 255));
                g.FillPath(brush, path);
            }
        }

        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
        {
            if (e.Item.Selected && e.Item.Enabled)
            {
                e.TextColor = Color.White;
            }
            else if (!e.Item.Enabled)
            {
                e.TextColor = _isLight ? Color.FromArgb(255, 142, 142, 147) : Color.FromArgb(255, 124, 124, 130);
            }
            else
            {
                e.TextColor = _isLight ? Color.FromArgb(255, 29, 29, 31) : Color.FromArgb(255, 245, 245, 247);
            }
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(Forms.ToolStripItemImageRenderEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var color = e.Item.Selected
                ? Color.White
                : (_isLight ? Color.FromArgb(255, 0, 122, 255) : Color.FromArgb(255, 10, 132, 255));
            using var pen = new Pen(color, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            int cx = e.ImageRectangle.X + e.ImageRectangle.Width / 2;
            int cy = e.ImageRectangle.Y + e.ImageRectangle.Height / 2;
            g.DrawLines(pen, new System.Drawing.Point[] { new(cx - 4, cy), new(cx - 1, cy + 3), new(cx + 5, cy - 3) });
        }

        protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(_isLight ? Color.FromArgb(255, 229, 229, 234) : Color.FromArgb(255, 56, 56, 61));
            int y = e.Item.Height / 2;
            e.Graphics.DrawLine(pen, 12, y, e.Item.Width - 12, y);
        }
    }

    private sealed class AppleTrayColorTable : Forms.ProfessionalColorTable
    {
        private readonly Color _bg;
        private readonly Color _border;

        public AppleTrayColorTable(bool isLight)
        {
            _bg = isLight ? Color.FromArgb(255, 250, 250, 252) : Color.FromArgb(255, 36, 36, 40);
            _border = isLight ? Color.FromArgb(255, 214, 214, 220) : Color.FromArgb(255, 70, 70, 76);
        }

        public override Color ToolStripDropDownBackground => _bg;
        public override Color ImageMarginGradientBegin => _bg;
        public override Color ImageMarginGradientMiddle => _bg;
        public override Color ImageMarginGradientEnd => _bg;
        public override Color MenuBorder => _border;
    }

    private static void ApplyWindowIcon(Window window)
    {
        string pngPath = Path.Combine(AppContext.BaseDirectory, "transime-icon-512.png");
        string icoPath = Path.Combine(AppContext.BaseDirectory, "transime.ico");
        Win32WindowHelper.ApplyWindowTaskbarIcon(window, pngPath, icoPath);
    }

    private void ShowControlPanel()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_controlPanel == null) return;
            _controlPanel.Show();
            if (_controlPanel.WindowState == WindowState.Minimized)
            {
                _controlPanel.WindowState = WindowState.Normal;
            }
            _controlPanel.Activate();
        });
    }

    private void ExitApplication()
    {
        _isExplicitExit = true;
        Shutdown();
    }

    private void TriggerScreenshotTranslate()
    {
        Dispatcher.BeginInvoke(async () =>
        {
            if (_isCapturingScreenshot || _selectionService == null || _selectionPopup == null) return;
            _isCapturingScreenshot = true;
            _selectionPopup.DismissPopup();

            ScreenshotCaptureResult? shot = null;
            try
            {
                // Brief pause so tray menu or control panel click settles before capturing screen
                await Task.Delay(120);
                var overlay = new ScreenshotOverlayWindow();
                overlay.ShowDialog();
                shot = overlay.CaptureResult;
            }
            catch (Exception ex)
            {
                Log($"Screenshot overlay error: {ex.Message}");
            }
            finally
            {
                _isCapturingScreenshot = false;
            }

            if (shot == null) return;

            using var bmp = shot.CroppedBitmap;
            _selectionCts?.Cancel();
            _selectionCts?.Dispose();
            _selectionCts = new CancellationTokenSource();
            var ct = _selectionCts.Token;

            _selectionPopup.ShowLoading("正在识别截图文字…", CaptureMethod.ScreenshotOcr, shot.AnchorX, shot.AnchorY);
            try
            {
                Func<string, bool>? isKnownWord = _ecdict.IsLoaded
                    ? word => _ecdict.LookupWord(word) != null
                    : null;
                var ocr = await Task.Run(() => WindowsOcrService.RecognizeAsync(bmp, isKnownWord, ct), ct);
                if (ct.IsCancellationRequested) return;

                if (!ocr.Success || string.IsNullOrWhiteSpace(ocr.Text))
                {
                    _selectionPopup.ShowCaptureError(
                        ocr.ErrorMessage ?? "未在截图中识别到文字。",
                        shot.AnchorX,
                        shot.AnchorY,
                        isScreenshotOcr: true);
                    Log($"Screenshot OCR empty/failed ({ocr.Diagnostics}): {ocr.ErrorMessage}");
                    return;
                }

                _selectionPopup.ShowLoading(ocr.Text, CaptureMethod.ScreenshotOcr, shot.AnchorX, shot.AnchorY);
                var result = await _selectionService.TranslateSelectionAsync(ocr.Text, ct);
                if (!ct.IsCancellationRequested)
                {
                    _selectionPopup.ShowResult(result, CaptureMethod.ScreenshotOcr, shot.AnchorX, shot.AnchorY);
                    if (result.Success && _settings.EnableHistoryRecording)
                    {
                        string dir = result.Engine == SelectionSourceEngine.CloudOrMockZhToEn ? "ZH→EN" : "EN→ZH";
                        bool isWord = result.Engine == SelectionSourceEngine.LocalEcdict;
                        _historyStore?.Add(result.SourceEnglish, result.ChineseResult, dir, "OCR+" + result.Engine, isWord);
                    }
                    Log($"Screenshot OCR+translate completed ({ocr.Diagnostics}, chars={ocr.Text.Length}, success={result.Success})");
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _selectionPopup.ShowCaptureError($"截图翻译失败：{ex.Message}", shot.AnchorX, shot.AnchorY, isScreenshotOcr: true);
                Log($"Screenshot translate error: {ex.Message}");
            }
        });
    }

    private void TranslateClipboardFromTray()
    {
        Dispatcher.BeginInvoke(async () =>
        {
            if (_selectionService == null || _selectionPopup == null) return;
            var pos = Forms.Cursor.Position;
            string clipText = string.Empty;
            try
            {
                if (System.Windows.Clipboard.ContainsText())
                {
                    clipText = System.Windows.Clipboard.GetText().Trim();
                }
            }
            catch { }

            if (string.IsNullOrWhiteSpace(clipText))
            {
                _selectionPopup.ShowCaptureError("剪贴板中暂无可翻译的文本。", pos.X, pos.Y);
                return;
            }

            _selectionCts?.Cancel();
            _selectionCts?.Dispose();
            _selectionCts = new CancellationTokenSource();
            var ct = _selectionCts.Token;

            _selectionPopup.ShowLoading(clipText, CaptureMethod.None, pos.X, pos.Y);
            try
            {
                var result = await _selectionService.TranslateSelectionAsync(clipText, ct);
                if (!ct.IsCancellationRequested)
                {
                    _selectionPopup.ShowResult(result, CaptureMethod.None, pos.X, pos.Y);
                    if (result.Success && _settings.EnableHistoryRecording)
                    {
                        string dir = result.Engine == SelectionSourceEngine.CloudOrMockZhToEn ? "ZH→EN" : "EN→ZH";
                        bool isWord = result.Engine == SelectionSourceEngine.LocalEcdict;
                        _historyStore?.Add(result.SourceEnglish, result.ChineseResult, dir, result.Engine.ToString(), isWord);
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Log($"Tray clipboard translate error: {ex.Message}");
            }
        });
    }

    private async void OnSelectionHotkeyPressed(uint triggeredVk)
    {
        if (_selectionService == null || _selectionPopup == null || _controlPanel == null) return;
        Log($"Selection hotkey triggered (vk=0x{triggeredVk:X2})");

        try
        {
            _selectionCts?.Cancel();
            _selectionCts?.Dispose();
            _selectionCts = new CancellationTokenSource();
            var ct = _selectionCts.Token;

            var capture = await SelectionTextCapturer.CaptureAsync(_settings.EnableClipboardFallback, triggeredVk);
            if (!capture.Success)
            {
                _selectionPopup.ShowCaptureError(capture.FailureReason ?? "未检测到选中文字", capture.AnchorX, capture.AnchorY);
                Log($"Selection capture failed ({capture.Method})");
                return;
            }

            _selectionPopup.ShowLoading(capture.Text, capture.Method, capture.AnchorX, capture.AnchorY);
            Log($"Selection captured via {capture.Method} (len={capture.Text.Length})");

            var result = await _selectionService.TranslateSelectionAsync(capture.Text, ct);
            if (!ct.IsCancellationRequested)
            {
                _selectionPopup.ShowResult(result, capture.Method, capture.AnchorX, capture.AnchorY);
                if (result.Success && _settings.EnableHistoryRecording)
                {
                    string dir = result.Engine == SelectionSourceEngine.CloudOrMockZhToEn ? "ZH→EN" : "EN→ZH";
                    bool isWord = result.Engine == SelectionSourceEngine.LocalEcdict;
                    _historyStore?.Add(result.SourceEnglish, result.ChineseResult, dir, result.Engine.ToString(), isWord);
                }
                Log($"Selection translated via {result.Engine} (success={result.Success})");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log($"Selection hotkey error: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void OnDispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs args)
    {
        Log($"[FATAL UI] {args.Exception}");
        if (_controlPanel == null)
        {
            try
            {
                System.Windows.MessageBox.Show(
                    $"TransIME 启动时发生异常：\n{args.Exception.Message}\n\n详细日志已保存至：\n{_logPath}",
                    "TransIME 启动失败",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch { }
        }
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs args)
    {
        Log($"[FATAL DOMAIN] terminating={args.IsTerminating} {args.ExceptionObject}");
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs args)
    {
        Log($"[TASK ERROR] {args.Exception}");
        args.SetObserved();
    }

    private void Log(string message)
    {
        string line = message.StartsWith('[') ? message : $"[{DateTime.Now:HH:mm:ss.fff}] {message}";
        _controlPanel?.AppendLog(line);
        try
        {
            lock (_logFileLock)
            {
                string dir = Path.GetDirectoryName(_logPath)!;
                Directory.CreateDirectory(dir);

                var fi = new FileInfo(_logPath);
                if (fi.Exists && fi.Length >= MaxLogFileBytes)
                {
                    string rotatedPath = Path.Combine(dir, "host.old.log");
                    File.Move(_logPath, rotatedPath, overwrite: true);
                }

                File.AppendAllText(_logPath, line + Environment.NewLine);
            }
        }
        catch { }
    }

    private static IChineseInputEngine CreateInputEngine(AppSettings settings)
    {
        string baseDir = AppContext.BaseDirectory;
        string sharedDataDir = Path.Combine(baseDir, "rime-data");
        string userDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TransIME",
            "rime-user");

        if (settings.PreferLibrime &&
            RimeNativeInputEngine.IsAvailable(baseDir) &&
            Directory.Exists(sharedDataDir))
        {
            try
            {
                return new RimeNativeInputEngine(sharedDataDir, userDataDir, settings.RimeSchemaId, settings.CandidatePageSize);
            }
            catch
            {
            }
        }

        return new BuiltinPinyinEngine();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }
        foreach (var icon in _trayIconCache.Values)
        {
            try { icon.Dispose(); } catch { }
        }
        _trayIconCache.Clear();
        _selectionCts?.Cancel();
        _selectionCts?.Dispose();
        _hotkeyManager?.Dispose();
        _selectionPopup?.Close();
        _pipeServer?.Dispose();
        _stateMachine?.Dispose();
        _openAiTranslator?.Dispose();
        _azureTranslator?.Dispose();
        _localNmtTranslator?.Dispose();
        _floatingWindow?.Close();

        _showPanelWaitRegistration?.Unregister(null);
        _showPanelEvent?.Dispose();

        if (_singleInstanceMutex != null)
        {
            if (_ownsSingleInstanceMutex)
            {
                try { _singleInstanceMutex.ReleaseMutex(); } catch { }
            }
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }

        base.OnExit(e);
        if (_ownsSingleInstanceMutex)
        {
            Environment.Exit(0);
        }
    }
}
