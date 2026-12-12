using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TransIme.Core.Config;
using TransIme.Core.History;
using TransIme.Core.Selection;
using TransIme.Core.StateMachine;
using TransIme.Host.Native;
using Clipboard = System.Windows.Clipboard;
using Color = System.Windows.Media.Color;

namespace TransIme.Host.Views;

public partial class SelectionPopupWindow : Window
{
    private static readonly object TtsSync = new();
    private static dynamic? _sharedSapiVoice;

    private readonly DispatcherTimer _outsideClickTimer;
    private readonly Func<bool>? _enableReplaceAccessor;
    private readonly Func<bool>? _autoSpeakAccessor;
    private readonly TranslationHistoryStore? _historyStore;
    private readonly Func<AppSettings>? _settingsAccessor;
    private bool _nonActivatingApplied;
    private bool _userDraggedPopup;
    private string _latestSource = string.Empty;
    private string _latestTranslation = string.Empty;
    private string _latestReplaceText = string.Empty;
    private string _latestSpeakText = string.Empty;
    private string _latestDirection = "EN→ZH";
    private string _latestEngine = string.Empty;
    private bool _latestIsWord;
    private int _lastAnchorX;
    private int _lastAnchorY;
    private DateTime _shownUtc;
    private bool _wasMouseDown;

    public event Action<bool, bool>? PopupVisibilityChanged;

    public SelectionPopupWindow(
        Func<bool>? enableReplaceAccessor = null,
        Func<bool>? autoSpeakAccessor = null,
        TranslationHistoryStore? historyStore = null,
        Func<AppSettings>? settingsAccessor = null)
    {
        InitializeComponent();
        _enableReplaceAccessor = enableReplaceAccessor;
        _autoSpeakAccessor = autoSpeakAccessor;
        _historyStore = historyStore;
        _settingsAccessor = settingsAccessor;
        _outsideClickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        _outsideClickTimer.Tick += CheckOutsideClick;

        SourceInitialized += (_, _) => ApplyNoActivate();
        SizeChanged += (_, _) =>
        {
            if (IsVisible && !_userDraggedPopup)
            {
                Win32WindowHelper.PositionNearCaret(this, _lastAnchorX, _lastAnchorY, 18);
            }
        };
        MouseLeftButtonDown += (_, args) =>
        {
            if (args.ButtonState == System.Windows.Input.MouseButtonState.Pressed)
            {
                _userDraggedPopup = true;
                _outsideClickTimer.Stop();
                try { DragMove(); } catch { }
                _shownUtc = DateTime.UtcNow;
                _wasMouseDown = false;
                if (IsVisible) _outsideClickTimer.Start();
            }
        };
    }

    private void CheckOutsideClick(object? sender, EventArgs e)
    {
        if (!IsVisible)
        {
            _outsideClickTimer.Stop();
            return;
        }

        // Brief grace window after opening so release of mouse/hotkey doesn't dismiss immediately
        if ((DateTime.UtcNow - _shownUtc).TotalMilliseconds < 250) return;

        bool isDown = ((GetAsyncKeyState(0x01) & 0x8000) != 0) || ((GetAsyncKeyState(0x02) & 0x8000) != 0);
        if (isDown && !_wasMouseDown)
        {
            _wasMouseDown = true;
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var rect) && GetCursorPos(out var pt))
            {
                bool inside = pt.X >= rect.Left && pt.X <= rect.Right && pt.Y >= rect.Top && pt.Y <= rect.Bottom;
                if (!inside)
                {
                    DismissPopup();
                }
            }
        }
        else if (!isDown)
        {
            _wasMouseDown = false;
        }
    }

    public void DismissPopup()
    {
        _outsideClickTimer.Stop();
        if (IsVisible)
        {
            Hide();
            PopupVisibilityChanged?.Invoke(false, false);
        }
    }

    public async void TriggerReplaceFromKeyboard()
    {
        if (!IsVisible || ReplaceButton.Visibility != Visibility.Visible || string.IsNullOrEmpty(_latestReplaceText))
        {
            return;
        }
        await ReplaceSelectionAsync(_latestReplaceText);
    }

    private void ApplyNoActivate()
    {
        if (!_nonActivatingApplied)
        {
            Win32WindowHelper.MakeNonActivating(this);
            _nonActivatingApplied = true;
        }
    }

    public void ShowLoading(string sourceEnglish, CaptureMethod method, int anchorX, int anchorY)
    {
        ApplyCurrentTheme();
        _latestSource = sourceEnglish;
        _latestTranslation = string.Empty;
        _latestReplaceText = string.Empty;
        _latestSpeakText = string.Empty;
        SourceText.Text = sourceEnglish.Length > 120 ? sourceEnglish[..120] + "…" : sourceEnglish;
        EngineBadge.Text = "翻译中…";
        PhoneticText.Visibility = Visibility.Collapsed;
        StarButton.Visibility = Visibility.Collapsed;
        SpeakButton.Visibility = Visibility.Collapsed;
        ResultText.Text = "正在查询译文…";
        MetaText.Text = method == CaptureMethod.UiAutomation ? "取文：UI Automation" : "取文：安全剪贴板回退";
        ReplaceButton.Visibility = Visibility.Collapsed;
        CopyButton.Visibility = Visibility.Collapsed;

        ShowAt(anchorX, anchorY);
    }

    public void ShowResult(SelectionTranslationResult result, CaptureMethod method, int anchorX, int anchorY)
    {
        ApplyCurrentTheme();
        _latestSource = result.SourceEnglish;
        _latestTranslation = result.Success ? result.ChineseResult : string.Empty;
        _latestDirection = result.Engine == SelectionSourceEngine.CloudOrMockZhToEn ? "ZH→EN" : "EN→ZH";
        _latestEngine = result.Engine == SelectionSourceEngine.LocalEcdict ? "ECDICT" : "Selection";
        _latestIsWord = result.Engine == SelectionSourceEngine.LocalEcdict;
        _latestReplaceText = result.Success
            ? (result.Engine == SelectionSourceEngine.LocalEcdict
                ? InputSessionStateMachine.ExtractConciseChineseFromEcdict(result.ChineseResult)
                : result.ChineseResult)
            : string.Empty;
        SourceText.Text = result.SourceEnglish.Length > 120
            ? result.SourceEnglish[..120] + "…"
            : result.SourceEnglish;

        if (result.Success && _historyStore != null)
        {
            bool starred = _historyStore.IsStarred(_latestSource);
            StarButton.Content = starred ? "★" : "☆";
            StarButton.ToolTip = starred ? "已收藏到生词本（点击取消）" : "收藏到生词本";
            StarButton.Visibility = Visibility.Visible;
        }
        else
        {
            StarButton.Visibility = Visibility.Collapsed;
        }

        EngineBadge.Text = result.Engine switch
        {
            SelectionSourceEngine.LocalEcdict => "ECDICT 本地词典",
            SelectionSourceEngine.CloudOrMockEnToZh => "英译中服务",
            SelectionSourceEngine.CloudOrMockZhToEn => "中译英服务",
            _ => "提示"
        };

        // Offer offline TTS pronunciation for English source or English translated result
        _latestSpeakText = result.Engine == SelectionSourceEngine.CloudOrMockZhToEn
            ? (result.Success ? result.ChineseResult : string.Empty)
            : result.SourceEnglish;
        SpeakButton.Visibility = result.Success && !string.IsNullOrWhiteSpace(_latestSpeakText)
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (!string.IsNullOrWhiteSpace(result.Phonetic) || !string.IsNullOrWhiteSpace(result.Tag))
        {
            string phoneticPart = string.IsNullOrWhiteSpace(result.Phonetic) ? "" : $"/{result.Phonetic}/";
            string tagPart = string.IsNullOrWhiteSpace(result.Tag) ? "" : $"  [{result.Tag}]";
            PhoneticText.Text = (phoneticPart + tagPart).Trim();
            PhoneticText.Visibility = Visibility.Visible;
        }
        else
        {
            PhoneticText.Visibility = Visibility.Collapsed;
        }

        ResultText.Text = result.Success
            ? result.ChineseResult
            : (result.ErrorMessage ?? "翻译失败");

        MetaText.Text = method switch
        {
            CaptureMethod.UiAutomation => "取文：UI Automation（未动剪贴板）",
            CaptureMethod.ClipboardFallback => "取文：安全剪贴板回退",
            _ => "英汉划词"
        };

        bool canReplace = result.Success && method != CaptureMethod.None && (_enableReplaceAccessor?.Invoke() ?? true);
        ReplaceButton.Visibility = canReplace ? Visibility.Visible : Visibility.Collapsed;
        CopyButton.Visibility = result.Success ? Visibility.Visible : Visibility.Collapsed;
        ShowAt(anchorX, anchorY, canReplace);

        if (result.Success && result.Engine == SelectionSourceEngine.LocalEcdict && (_autoSpeakAccessor?.Invoke() ?? false))
        {
            SpeakText(_latestSpeakText);
        }
    }

    public void ShowCaptureError(string message, int anchorX, int anchorY)
    {
        ApplyCurrentTheme();
        _latestSource = string.Empty;
        _latestTranslation = string.Empty;
        _latestReplaceText = string.Empty;
        _latestSpeakText = string.Empty;
        SourceText.Text = "划词取文提示";
        EngineBadge.Text = "未取到文本";
        PhoneticText.Visibility = Visibility.Collapsed;
        StarButton.Visibility = Visibility.Collapsed;
        SpeakButton.Visibility = Visibility.Collapsed;
        ResultText.Text = message;
        MetaText.Text = "点击「关闭」可退出浮窗";
        ReplaceButton.Visibility = Visibility.Collapsed;
        CopyButton.Visibility = Visibility.Collapsed;
        ShowAt(anchorX, anchorY);
    }

    private void ShowAt(int anchorX, int anchorY, bool canReplace = false)
    {
        _lastAnchorX = anchorX;
        _lastAnchorY = anchorY;
        _shownUtc = DateTime.UtcNow;
        _wasMouseDown = false;
        _userDraggedPopup = false;

        if (!IsVisible)
        {
            Show();
            ApplyNoActivate();
        }
        PopupVisibilityChanged?.Invoke(true, canReplace);
        Win32WindowHelper.PositionNearCaret(this, anchorX, anchorY, 18);
        _outsideClickTimer.Start();
    }

    private void StarButton_Click(object sender, RoutedEventArgs e)
    {
        if (_historyStore == null || string.IsNullOrWhiteSpace(_latestSource) || string.IsNullOrWhiteSpace(_latestTranslation))
        {
            return;
        }

        bool nowStarred = _historyStore.ToggleStar(_latestSource, _latestTranslation, _latestDirection, _latestEngine, _latestIsWord);
        StarButton.Content = nowStarred ? "★" : "☆";
        StarButton.ToolTip = nowStarred ? "已收藏到生词本（点击取消）" : "收藏到生词本";
    }

    private static readonly SolidColorBrush LightRootBgBrush = CreateFrozenBrushA(0xF6, 0xFA, 0xFC, 0xFF);
    private static readonly SolidColorBrush LightResultBgBrush = CreateFrozenBrush(0xF1, 0xF5, 0xF9);
    private static readonly SolidColorBrush LightResultBorderBrush = CreateFrozenBrush(0xCB, 0xD5, 0xE1);
    private static readonly SolidColorBrush LightSourceTextBrush = CreateFrozenBrush(0x0F, 0x17, 0x2A);
    private static readonly SolidColorBrush LightResultTextBrush = CreateFrozenBrush(0x1E, 0x29, 0x3B);
    private static readonly SolidColorBrush LightPhoneticTextBrush = CreateFrozenBrush(0x02, 0x84, 0xC7);

    private static readonly SolidColorBrush DarkRootBgBrush = CreateFrozenBrushA(0xF5, 0x0B, 0x11, 0x20);
    private static readonly SolidColorBrush DarkResultBgBrush = CreateFrozenBrush(0x11, 0x1A, 0x2E);
    private static readonly SolidColorBrush DarkResultBorderBrush = CreateFrozenBrush(0x1E, 0x2E, 0x4A);
    private static readonly SolidColorBrush DarkSourceTextBrush = CreateFrozenBrush(0xE0, 0xF2, 0xFE);
    private static readonly SolidColorBrush DarkResultTextBrush = CreateFrozenBrush(0xF8, 0xFA, 0xFC);
    private static readonly SolidColorBrush DarkPhoneticTextBrush = CreateFrozenBrush(0x7D, 0xD3, 0xFC);

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush CreateFrozenBrushA(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private void ApplyCurrentTheme()
    {
        bool isLight = Win32WindowHelper.ShouldUseLightTheme(_settingsAccessor?.Invoke().FloatingThemeMode);
        if (isLight)
        {
            RootBorder.Background = LightRootBgBrush;
            ResultBorder.Background = LightResultBgBrush;
            ResultBorder.BorderBrush = LightResultBorderBrush;
            SourceText.Foreground = LightSourceTextBrush;
            ResultText.Foreground = LightResultTextBrush;
            PhoneticText.Foreground = LightPhoneticTextBrush;
        }
        else
        {
            RootBorder.Background = DarkRootBgBrush;
            ResultBorder.Background = DarkResultBgBrush;
            ResultBorder.BorderBrush = DarkResultBorderBrush;
            SourceText.Foreground = DarkSourceTextBrush;
            ResultText.Foreground = DarkResultTextBrush;
            PhoneticText.Foreground = DarkPhoneticTextBrush;
        }
    }

    private void SpeakButton_Click(object sender, RoutedEventArgs e)
    {
        SpeakText(_latestSpeakText);
    }

    public static void SpeakText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        string toSpeak = text.Length > 200 ? text[..200] : text;

        _ = Task.Run(() =>
        {
            lock (TtsSync)
            {
                try
                {
                    if (_sharedSapiVoice == null)
                    {
                        Type? sapiType = Type.GetTypeFromProgID("SAPI.SpVoice");
                        if (sapiType != null)
                        {
                            _sharedSapiVoice = Activator.CreateInstance(sapiType);
                        }
                    }
                    // SVSFlagsAsync (1) | SVSFPurgeBeforeSpeak (2) = 3
                    _sharedSapiVoice?.Speak(toSpeak, 3);
                }
                catch
                {
                    _sharedSapiVoice = null;
                }
            }
        });
    }

    private async void ReplaceButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_latestReplaceText)) return;
        await ReplaceSelectionAsync(_latestReplaceText);
    }

    private async Task ReplaceSelectionAsync(string text)
    {
        DismissPopup();
        try
        {
            await SelectionTextCapturer.ReplaceSelectionWithTextAsync(text);
        }
        catch { }
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_latestTranslation))
        {
            try
            {
                Clipboard.SetText(_latestTranslation);
                MetaText.Text = _latestDirection == "ZH→EN" ? "已复制英文译文到剪贴板" : "已复制中文译文到剪贴板";
            }
            catch { }
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        DismissPopup();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
}
