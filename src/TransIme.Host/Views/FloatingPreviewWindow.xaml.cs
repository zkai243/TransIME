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

    private sealed record CandidatePillSlot(Border Pill, TextBlock IndexText, TextBlock WordText);

    private static readonly Thickness HorizontalPillMargin = new(0, 0, 6, 3);
    private static readonly Thickness VerticalPillMargin = new(0, 0, 0, 4);
    private const int MaxCandidateSlots = 9;

    private readonly InputSessionStateMachine _stateMachine;
    private readonly Func<AppSettings>? _settingsAccessor;
    private readonly DispatcherTimer _toastTimer;
    private readonly CandidatePillSlot[] _candidateSlots = new CandidatePillSlot[MaxCandidateSlots];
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
        InitCandidatePillPool();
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

    private void InitCandidatePillPool()
    {
        CandidatesPanel.Children.Clear();
        for (int i = 0; i < MaxCandidateSlots; i++)
        {
            int idx = i;
            var indexText = new TextBlock
            {
                Text = $"{i + 1}.",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 3, 0)
            };
            var wordText = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center
            };
            var itemPanel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            itemPanel.Children.Add(indexText);
            itemPanel.Children.Add(wordText);

            var pill = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 3, 7, 3),
                Cursor = System.Windows.Input.Cursors.Hand,
                Visibility = Visibility.Collapsed,
                Child = itemPanel
            };
            pill.MouseLeftButtonDown += (_, args) =>
            {
                args.Handled = true;
                _stateMachine.RequestSelectCandidateFromUi(idx);
            };

            _candidateSlots[i] = new CandidatePillSlot(pill, indexText, wordText);
            CandidatesPanel.Children.Add(pill);
        }
    }

    private bool ApplyFloatingTheme()
    {
        var settings = _settingsAccessor?.Invoke();
        bool isLight = Win32WindowHelper.ShouldUseLightTheme(settings?.FloatingThemeMode);
        RootBorder.Background = isLight ? LightRootBgBrush : DarkRootBgBrush;
        PinyinText.Foreground = isLight ? LightPinyinBrush : DarkPinyinBrush;
        ChineseDraftBorder.Background = isLight ? LightDraftBgBrush : DarkDraftBgBrush;
        ChineseDraftText.Foreground = isLight ? LightInactiveCandTextBrush : ActiveCandTextBrush;
        return isLight;
    }

    public void ShowModeToast(bool isEnglishMode, int caretX, int caretY, int caretH)
    {
        ShowStatusToast(
            isEnglishMode ? "英" : "中",
            isEnglishMode ? "EN" : "中文",
            string.Empty,
            caretX, caretY, caretH);
    }

    public void ShowStatusToast(string title, string badge, string detail, int caretX, int caretY, int caretH)
    {
        _showingModeToast = true;
        _toastTimer.Stop();
        ApplyFloatingTheme();

        bool compact = string.IsNullOrWhiteSpace(detail);
        MinWidth = compact ? 0 : 260;
        RootBorder.Padding = compact ? new Thickness(9, 5, 9, 5) : new Thickness(12, 9, 12, 9);
        HeaderDock.Margin = compact ? new Thickness(0) : new Thickness(0, 0, 0, 5);
        _toastTimer.Interval = TimeSpan.FromMilliseconds(compact ? 700 : 1100);

        PinyinText.Text = title;
        PhaseText.Text = badge;
        CompactHintText.Visibility = Visibility.Collapsed;
        CandidatesRow.Visibility = Visibility.Collapsed;
        if (compact)
        {
            ChineseDraftBorder.Visibility = Visibility.Collapsed;
        }
        else
        {
            ChineseDraftBorder.Visibility = Visibility.Visible;
            SourceDraftLabel.Text = "模式提示";
            ChineseDraftText.Text = detail;
        }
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
        MinWidth = 260;
        RootBorder.Padding = new Thickness(12, 9, 12, 9);
        HeaderDock.Margin = new Thickness(0, 0, 0, 5);

        PinyinText.Text = string.IsNullOrEmpty(snap.PinyinBuffer)
            ? "TransIME"
            : snap.PinyinBuffer;

        bool showChineseDraft = !string.IsNullOrEmpty(snap.ChineseDraft);
        bool isCompactChineseTyping = snap.Phase == SessionPhase.Composing && !showChineseDraft;

        CompactHintText.Visibility = isCompactChineseTyping ? Visibility.Visible : Visibility.Collapsed;

        var settings = _settingsAccessor?.Invoke();
        bool verticalLayout = settings?.VerticalCandidateLayout ?? false;
        int candFontSize = Math.Clamp(settings?.CandidateFontSize ?? 14, 12, 20);
        int idxFontSize = Math.Max(11, candFontSize - 2);
        bool isLight = ApplyFloatingTheme();

        CandidatesPanel.Orientation = verticalLayout
            ? System.Windows.Controls.Orientation.Vertical
            : System.Windows.Controls.Orientation.Horizontal;

        int visibleCount = Math.Min(snap.Candidates.Count, MaxCandidateSlots);
        if (visibleCount > 0)
        {
            CandidatesRow.Visibility = Visibility.Visible;
            var pillMargin = verticalLayout ? VerticalPillMargin : HorizontalPillMargin;
            var inactiveBg = isLight ? LightInactiveCandBgBrush : InactiveCandBgBrush;
            var inactiveText = isLight ? LightInactiveCandTextBrush : InactiveCandTextBrush;
            var inactiveIdx = isLight ? LightCandIndexBrush : CandIndexBrush;

            for (int i = 0; i < MaxCandidateSlots; i++)
            {
                var slot = _candidateSlots[i];
                if (i < visibleCount)
                {
                    bool isSelected = i == snap.SelectedCandidateIndex;
                    slot.IndexText.Foreground = isSelected ? ActiveCandTextBrush : inactiveIdx;
                    slot.IndexText.FontSize = idxFontSize;

                    slot.WordText.Text = snap.Candidates[i].Text;
                    slot.WordText.Foreground = isSelected ? ActiveCandTextBrush : inactiveText;
                    slot.WordText.FontSize = candFontSize;
                    slot.WordText.FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal;

                    slot.Pill.Background = isSelected ? ActiveCandBgBrush : inactiveBg;
                    slot.Pill.Margin = pillMargin;
                    slot.Pill.Visibility = Visibility.Visible;
                }
                else
                {
                    slot.Pill.Visibility = Visibility.Collapsed;
                }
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
