using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using TransIme.Core.Selection;
using TransIme.Core.StateMachine;
using TransIme.Host.Native;
using Clipboard = System.Windows.Clipboard;

namespace TransIme.Host.Views;

public partial class SelectionPopupWindow : Window
{
    private readonly DispatcherTimer _outsideClickTimer;
    private readonly Func<bool>? _enableReplaceAccessor;
    private readonly Func<bool>? _autoSpeakAccessor;
    private bool _nonActivatingApplied;
    private string _latestTranslation = string.Empty;
    private string _latestReplaceText = string.Empty;
    private string _latestSpeakText = string.Empty;
    private int _lastAnchorX;
    private int _lastAnchorY;
    private DateTime _shownUtc;
    private bool _wasMouseDown;

    public event Action<bool, bool>? PopupVisibilityChanged;

    public SelectionPopupWindow(Func<bool>? enableReplaceAccessor = null, Func<bool>? autoSpeakAccessor = null)
    {
        InitializeComponent();
        _enableReplaceAccessor = enableReplaceAccessor;
        _autoSpeakAccessor = autoSpeakAccessor;
        _outsideClickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        _outsideClickTimer.Tick += CheckOutsideClick;

        SourceInitialized += (_, _) => ApplyNoActivate();
        SizeChanged += (_, _) =>
        {
            if (IsVisible)
            {
                Win32WindowHelper.PositionNearCaret(this, _lastAnchorX, _lastAnchorY, 18);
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
        string text = _latestReplaceText;
        DismissPopup();
        await SelectionTextCapturer.ReplaceSelectionWithTextAsync(text);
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
        _latestTranslation = string.Empty;
        _latestReplaceText = string.Empty;
        _latestSpeakText = string.Empty;
        SourceText.Text = sourceEnglish.Length > 120 ? sourceEnglish[..120] + "…" : sourceEnglish;
        EngineBadge.Text = "翻译中…";
        PhoneticText.Visibility = Visibility.Collapsed;
        SpeakButton.Visibility = Visibility.Collapsed;
        ResultText.Text = "正在查询译文…";
        MetaText.Text = method == CaptureMethod.UiAutomation ? "取文：UI Automation" : "取文：安全剪贴板回退";
        ReplaceButton.Visibility = Visibility.Collapsed;
        CopyButton.Visibility = Visibility.Collapsed;

        ShowAt(anchorX, anchorY);
    }

    public void ShowResult(SelectionTranslationResult result, CaptureMethod method, int anchorX, int anchorY)
    {
        _latestTranslation = result.Success ? result.ChineseResult : string.Empty;
        _latestReplaceText = result.Success
            ? (result.Engine == SelectionSourceEngine.LocalEcdict
                ? InputSessionStateMachine.ExtractConciseChineseFromEcdict(result.ChineseResult)
                : result.ChineseResult)
            : string.Empty;
        SourceText.Text = result.SourceEnglish.Length > 120
            ? result.SourceEnglish[..120] + "…"
            : result.SourceEnglish;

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
        _latestTranslation = string.Empty;
        _latestReplaceText = string.Empty;
        _latestSpeakText = string.Empty;
        SourceText.Text = "划词取文提示";
        EngineBadge.Text = "未取到文本";
        PhoneticText.Visibility = Visibility.Collapsed;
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

        if (!IsVisible)
        {
            Show();
            ApplyNoActivate();
        }
        PopupVisibilityChanged?.Invoke(true, canReplace);
        Win32WindowHelper.PositionNearCaret(this, anchorX, anchorY, 18);
        _outsideClickTimer.Start();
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
            try
            {
                Type? sapiType = Type.GetTypeFromProgID("SAPI.SpVoice");
                if (sapiType != null)
                {
                    dynamic? voice = Activator.CreateInstance(sapiType);
                    // SVSFlagsAsync (1) | SVSFPurgeBeforeSpeak (2) = 3
                    voice?.Speak(toSpeak, 3);
                }
            }
            catch { }
        });
    }

    private async void ReplaceButton_Click(object sender, RoutedEventArgs e)
    {
        string text = _latestReplaceText;
        if (string.IsNullOrEmpty(text)) return;
        DismissPopup();
        await SelectionTextCapturer.ReplaceSelectionWithTextAsync(text);
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_latestTranslation))
        {
            try
            {
                Clipboard.SetText(_latestTranslation);
                MetaText.Text = "已复制中文译文到剪贴板";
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
