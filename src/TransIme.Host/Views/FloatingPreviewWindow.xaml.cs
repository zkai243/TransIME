using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TransIme.Core.Config;
using TransIme.Core.StateMachine;
using TransIme.Core.Translation;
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
    private static readonly SolidColorBrush ActiveCandBgBrush = CreateFrozenBrush(0x1F, 0x6F, 0xEB);
    private static readonly SolidColorBrush InactiveCandBgBrush = CreateFrozenBrush(0x26, 0x2D, 0x3B);
    private static readonly SolidColorBrush LightInactiveCandBgBrush = CreateFrozenBrush(0xE2, 0xE8, 0xF0);
    private static readonly SolidColorBrush ActiveCandTextBrush = CreateFrozenBrush(0xFF, 0xFF, 0xFF);
    private static readonly SolidColorBrush InactiveCandTextBrush = CreateFrozenBrush(0xE6, 0xED, 0xF3);
    private static readonly SolidColorBrush LightInactiveCandTextBrush = CreateFrozenBrush(0x0F, 0x17, 0x2A);
    private static readonly SolidColorBrush CandIndexBrush = CreateFrozenBrush(0x8B, 0x98, 0xB0);
    private static readonly SolidColorBrush LightCandIndexBrush = CreateFrozenBrush(0x64, 0x74, 0x8B);
    private static readonly SolidColorBrush DarkRootBgBrush = CreateFrozenBrushA(0xF2, 0x0B, 0x11, 0x20);
    private static readonly SolidColorBrush LightRootBgBrush = CreateFrozenBrushA(0xF5, 0xFA, 0xFC, 0xFF);
    private static readonly SolidColorBrush DarkDraftBgBrush = CreateFrozenBrush(0x26, 0x2D, 0x3B);
    private static readonly SolidColorBrush LightDraftBgBrush = CreateFrozenBrush(0xEC, 0xF2, 0xF8);
    private static readonly SolidColorBrush DarkPinyinBrush = CreateFrozenBrush(0x8C, 0xC2, 0xFF);
    private static readonly SolidColorBrush LightPinyinBrush = CreateFrozenBrush(0x02, 0x84, 0xC7);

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

    private readonly InputSessionStateMachine _stateMachine;
    private readonly Func<AppSettings>? _settingsAccessor;
    private readonly DispatcherTimer _toastTimer;
    private bool _nonActivatingApplied;
    private bool _showingModeToast;
    private int _lastCaretX;
    private int _lastCaretY;
    private int _lastCaretH = 24;

    public FloatingPreviewWindow(InputSessionStateMachine stateMachine, Func<AppSettings>? settingsAccessor = null)
    {
        InitializeComponent();
        _stateMachine = stateMachine;
        _settingsAccessor = settingsAccessor;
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
        PreviewMouseWheel += (_, args) =>
        {
            if (CandidatesRow.Visibility == Visibility.Visible)
            {
                args.Handled = true;
                _stateMachine.RequestPageFromUi(next: args.Delta < 0);
            }
        };
    }

    public void ShowModeToast(bool isEnglishMode, int caretX, int caretY, int caretH)
    {
        ShowStatusToast(
            isEnglishMode ? "英 · 英文直出模式" : "中 · 中文输入模式",
            isEnglishMode ? "EN" : "中",
            isEnglishMode
                ? "当前可直接输入英文与符号（再按 Shift 或 Ctrl+Space 切回中文）"
                : "默认输出中文上屏 · 按 Tab 译英后空格上屏（Ctrl+. 切标点 · Ctrl+Shift+E 切草稿模式）",
            caretX, caretY, caretH);
    }

    public void ShowStatusToast(string title, string badge, string detail, int caretX, int caretY, int caretH)
    {
        _showingModeToast = true;
        _toastTimer.Stop();

        PinyinText.Text = title;
        PhaseText.Text = badge;
        CompactHintText.Visibility = Visibility.Collapsed;
        CandidatesRow.Visibility = Visibility.Collapsed;
        ChineseDraftBorder.Visibility = Visibility.Visible;
        SourceDraftLabel.Text = "模式提示";
        ChineseDraftText.Text = detail;
        DictionaryHintBorder.Visibility = Visibility.Collapsed;
        EnglishPreviewBorder.Visibility = Visibility.Collapsed;
        FooterBar.Visibility = Visibility.Collapsed;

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

        PinyinText.Text = string.IsNullOrEmpty(snap.PinyinBuffer)
            ? "TransIME"
            : snap.PinyinBuffer;

        bool showChineseDraft = !string.IsNullOrEmpty(snap.ChineseDraft);
        bool isCompactChineseTyping = snap.Phase == SessionPhase.Composing && !showChineseDraft;

        CompactHintText.Visibility = isCompactChineseTyping ? Visibility.Visible : Visibility.Collapsed;

        var settings = _settingsAccessor?.Invoke();
        bool verticalLayout = settings?.VerticalCandidateLayout ?? false;
        int candFontSize = Math.Clamp(settings?.CandidateFontSize ?? 14, 12, 20);
        bool isLight = Win32WindowHelper.ShouldUseLightTheme(settings?.FloatingThemeMode);

        RootBorder.Background = isLight ? LightRootBgBrush : DarkRootBgBrush;
        PinyinText.Foreground = isLight ? LightPinyinBrush : DarkPinyinBrush;
        ChineseDraftBorder.Background = isLight ? LightDraftBgBrush : DarkDraftBgBrush;
        ChineseDraftText.Foreground = isLight ? LightInactiveCandTextBrush : ActiveCandTextBrush;

        CandidatesPanel.Orientation = verticalLayout
            ? System.Windows.Controls.Orientation.Vertical
            : System.Windows.Controls.Orientation.Horizontal;
        CandidatesPanel.Children.Clear();
        if (snap.Candidates.Count > 0)
        {
            CandidatesRow.Visibility = Visibility.Visible;
            for (int i = 0; i < snap.Candidates.Count; i++)
            {
                int idx = i;
                bool isSelected = i == snap.SelectedCandidateIndex;

                var itemPanel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
                itemPanel.Children.Add(new TextBlock
                {
                    Text = $"{i + 1}.",
                    Foreground = isSelected ? ActiveCandTextBrush : (isLight ? LightCandIndexBrush : CandIndexBrush),
                    FontSize = Math.Max(11, candFontSize - 2),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 3, 0)
                });
                itemPanel.Children.Add(new TextBlock
                {
                    Text = snap.Candidates[i].Text,
                    Foreground = isSelected ? ActiveCandTextBrush : (isLight ? LightInactiveCandTextBrush : InactiveCandTextBrush),
                    FontSize = candFontSize,
                    FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal,
                    VerticalAlignment = VerticalAlignment.Center
                });

                var pill = new Border
                {
                    Background = isSelected ? ActiveCandBgBrush : (isLight ? LightInactiveCandBgBrush : InactiveCandBgBrush),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(7, 3, 7, 3),
                    Margin = verticalLayout ? new Thickness(0, 0, 0, 4) : new Thickness(0, 0, 6, 3),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Child = itemPanel
                };
                pill.MouseLeftButtonDown += (_, args) =>
                {
                    args.Handled = true;
                    _stateMachine.RequestSelectCandidateFromUi(idx);
                };
                CandidatesPanel.Children.Add(pill);
            }
        }
        else
        {
            CandidatesRow.Visibility = Visibility.Collapsed;
        }

        bool isEnToZh = snap.IsEnToZhInputMode || snap.ActiveDirection == TranslationDirection.EnToZh;
        ChineseDraftBorder.Visibility = showChineseDraft ? Visibility.Visible : Visibility.Collapsed;
        SourceDraftLabel.Text = isEnToZh ? "英文原文" : "中文原文";
        ChineseDraftText.Text = snap.ChineseDraft;

        bool hasDictHint = !string.IsNullOrWhiteSpace(snap.DictionaryHint);
        DictionaryHintBorder.Visibility = hasDictHint ? Visibility.Visible : Visibility.Collapsed;
        DictionaryHintText.Text = snap.DictionaryHint;

        string punctTag = snap.IsHalfWidthPunctuation ? " · 半角" : string.Empty;
        string tradTag = snap.IsTraditionalChinese ? " · 繁" : string.Empty;
        PhaseText.Text = snap.Phase switch
        {
            SessionPhase.Composing => snap.IsEnToZhInputMode
                ? "EN→ZH"
                : ((snap.IsPersistentDraftMode || showChineseDraft) ? $"草稿{tradTag}{punctTag}" : $"中{tradTag}{punctTag}"),
            SessionPhase.Translating => isEnToZh ? $"英译中 #{snap.ActiveRequestId}" : $"翻译中 #{snap.ActiveRequestId}",
            SessionPhase.PreviewReady => "按空格上屏",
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
                EnglishLabel.Text = "窗口/光标已变更（已拦截自动上屏 · 按 空格/Enter 重新绑定）";
                EnglishLabel.Foreground = WarnTextBrush;
            }
            else
            {
                EnglishPreviewBorder.Background = ReadyBgBrush;
                EnglishPreviewBorder.BorderBrush = ReadyBorderBrush;
                EnglishLabel.Text = isEnToZh
                    ? "中文译文预览（按 空格 确认上屏 · Tab 重译）"
                    : "英文预览（按 空格 确认上屏 · Tab 重译）";
                EnglishLabel.Foreground = ReadyTextBrush;
            }
        }

        FooterBar.Visibility = isCompactChineseTyping ? Visibility.Collapsed : Visibility.Visible;
        CancelButton.Visibility = Visibility.Visible;
        CodeCaseButton.Visibility = snap.Phase == SessionPhase.PreviewReady && !isEnToZh && !string.IsNullOrEmpty(snap.EnglishPreview)
            ? Visibility.Visible
            : Visibility.Collapsed;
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

    private void CodeCaseButton_Click(object sender, RoutedEventArgs e)
    {
        _stateMachine.RequestCycleCodeNamingFromUi();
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

    private void PrevPageButton_Click(object sender, RoutedEventArgs e)
    {
        _stateMachine.RequestPageFromUi(next: false);
    }

    private void NextPageButton_Click(object sender, RoutedEventArgs e)
    {
        _stateMachine.RequestPageFromUi(next: true);
    }
}
