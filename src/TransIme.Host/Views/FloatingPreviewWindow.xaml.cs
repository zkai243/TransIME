using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using TransIme.Core.StateMachine;
using TransIme.Host.Native;
using Color = System.Windows.Media.Color;

namespace TransIme.Host.Views;

public partial class FloatingPreviewWindow : Window
{
    private static readonly SolidColorBrush WarnBgBrush = CreateFrozenBrush(0x3B, 0x26, 0x16);
    private static readonly SolidColorBrush WarnBorderBrush = CreateFrozenBrush(0xD2, 0x99, 0x22);
    private static readonly SolidColorBrush WarnTextBrush = CreateFrozenBrush(0xF2, 0xCC, 0x60);
    private static readonly SolidColorBrush ReadyBgBrush = CreateFrozenBrush(0x1B, 0x33, 0x28);
    private static readonly SolidColorBrush ReadyBorderBrush = CreateFrozenBrush(0x3F, 0xB9, 0x50);
    private static readonly SolidColorBrush ReadyTextBrush = CreateFrozenBrush(0x7E, 0xE7, 0x87);

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private readonly InputSessionStateMachine _stateMachine;
    private readonly DispatcherTimer _toastTimer;
    private bool _nonActivatingApplied;
    private bool _showingModeToast;
    private int _lastCaretX;
    private int _lastCaretY;
    private int _lastCaretH = 24;

    public FloatingPreviewWindow(InputSessionStateMachine stateMachine)
    {
        InitializeComponent();
        _stateMachine = stateMachine;
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            if (_showingModeToast)
            {
                _showingModeToast = false;
                Hide();
            }
        };
        SourceInitialized += (_, _) =>
        {
            if (!_nonActivatingApplied)
            {
                Win32WindowHelper.MakeNonActivating(this);
                _nonActivatingApplied = true;
            }
        };
        SizeChanged += (_, _) =>
        {
            if (IsVisible)
            {
                Win32WindowHelper.PositionNearCaret(this, _lastCaretX, _lastCaretY, _lastCaretH);
            }
        };
    }

    public void ShowModeToast(bool isEnglishMode, int caretX, int caretY, int caretH)
    {
        _showingModeToast = true;
        _toastTimer.Stop();

        PinyinText.Text = isEnglishMode ? "英 · 英文直出模式" : "中 · 中文译英模式";
        PhaseText.Text = isEnglishMode ? "EN" : "ZH→EN";
        CandidatesText.Visibility = Visibility.Collapsed;
        ChineseDraftText.Text = isEnglishMode
            ? "当前可直接输入英文与符号（再按 Shift 或 Ctrl+Space 切回中文译英）"
            : "当前为中文整句译英模式（单击 Shift 或 Ctrl+Space 切换英文直出）";
        EnglishPreviewBorder.Visibility = Visibility.Collapsed;
        ConfirmButton.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Collapsed;
        CancelButton.Visibility = Visibility.Collapsed;
        StatusText.Text = string.Empty;

        if (!IsVisible)
        {
            Show();
            if (!_nonActivatingApplied)
            {
                Win32WindowHelper.MakeNonActivating(this);
                _nonActivatingApplied = true;
            }
        }

        _lastCaretX = caretX;
        _lastCaretY = caretY;
        _lastCaretH = caretH;
        Win32WindowHelper.PositionNearCaret(this, caretX, caretY, caretH);
        _toastTimer.Start();
    }

    public void ApplySnapshot(TranslationSessionSnapshot snap)
    {
        if (!snap.IsVisible)
        {
            if (!_showingModeToast && IsVisible) Hide();
            return;
        }

        _showingModeToast = false;
        _toastTimer.Stop();
        CancelButton.Visibility = Visibility.Visible;

        PinyinText.Text = string.IsNullOrEmpty(snap.PinyinBuffer)
            ? "TransIME"
            : snap.PinyinBuffer;

        if (snap.Candidates.Count > 0)
        {
            CandidatesText.Visibility = Visibility.Visible;
            CandidatesText.Text = string.Join("   ", snap.Candidates.Select((c, i) => $"{i + 1}.{c.Text}"));
        }
        else
        {
            CandidatesText.Visibility = Visibility.Collapsed;
        }

        ChineseDraftText.Text = string.IsNullOrEmpty(snap.ChineseDraft)
            ? "（等待选词…）"
            : snap.ChineseDraft;

        PhaseText.Text = snap.Phase switch
        {
            SessionPhase.Composing => "输入草稿",
            SessionPhase.Translating => $"翻译中 #{snap.ActiveRequestId}",
            SessionPhase.PreviewReady => "预览就绪",
            SessionPhase.Error => "翻译失败",
            SessionPhase.ContextInvalidated => "上下文已变更",
            _ => snap.Phase.ToString()
        };

        bool showEnglish = snap.Phase is SessionPhase.PreviewReady or SessionPhase.ContextInvalidated
            && !string.IsNullOrEmpty(snap.EnglishPreview);

        EnglishPreviewBorder.Visibility = showEnglish ? Visibility.Visible : Visibility.Collapsed;
        if (showEnglish)
        {
            EnglishPreviewText.Text = snap.EnglishPreview;
            if (snap.Phase == SessionPhase.ContextInvalidated)
            {
                EnglishPreviewBorder.Background = WarnBgBrush;
                EnglishPreviewBorder.BorderBrush = WarnBorderBrush;
                EnglishLabel.Text = "窗口/光标已变更（已拦截自动上屏 · 按 Enter 重新绑定）";
                EnglishLabel.Foreground = WarnTextBrush;
            }
            else
            {
                EnglishPreviewBorder.Background = ReadyBgBrush;
                EnglishPreviewBorder.BorderBrush = ReadyBorderBrush;
                EnglishLabel.Text = "英文预览（按 Enter 确认上屏）";
                EnglishLabel.Foreground = ReadyTextBrush;
            }
        }

        ConfirmButton.Visibility = snap.Phase is SessionPhase.PreviewReady or SessionPhase.ContextInvalidated
            ? Visibility.Visible
            : Visibility.Collapsed;
        ConfirmButton.Content = snap.Phase == SessionPhase.ContextInvalidated ? "重新绑定" : "确认上屏";

        RetryButton.Visibility = snap.Phase == SessionPhase.Error ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Text = snap.StatusMessage;

        if (!IsVisible)
        {
            Show();
            if (!_nonActivatingApplied)
            {
                Win32WindowHelper.MakeNonActivating(this);
                _nonActivatingApplied = true;
            }
        }

        _lastCaretX = snap.CaretX;
        _lastCaretY = snap.CaretY;
        _lastCaretH = snap.CaretHeight;
        Win32WindowHelper.PositionNearCaret(this, snap.CaretX, snap.CaretY, snap.CaretHeight);
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        _stateMachine.RequestConfirmFromUi();
    }

    private void RetryButton_Click(object sender, RoutedEventArgs e)
    {
        _stateMachine.RequestRetryFromUi();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        _stateMachine.RequestCancelFromUi();
    }
}
