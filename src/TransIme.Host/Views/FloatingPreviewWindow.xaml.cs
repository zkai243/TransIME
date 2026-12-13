using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using TransIme.Core.Config;
using TransIme.Core.StateMachine;
using TransIme.Core.Translation;
using TransIme.Host.Native;
using Color = System.Windows.Media.Color;

namespace TransIme.Host.Views;

public partial class FloatingPreviewWindow : Window
{
    // Light theme Apple brushes
    private static readonly SolidColorBrush LightRootBgBrush = CreateFrozenBrushA(0xF6, 0xFF, 0xFF, 0xFF);
    private static readonly SolidColorBrush LightRootBorderBrush = CreateFrozenBrush(0xD8, 0xD8, 0xDE);
    private static readonly SolidColorBrush LightPinyinBrush = CreateFrozenBrush(0x00, 0x7A, 0xFF);
    private static readonly SolidColorBrush LightPhaseBadgeBgBrush = CreateFrozenBrush(0xEF, 0xEF, 0xF4);
    private static readonly SolidColorBrush LightPhaseBadgeTextBrush = CreateFrozenBrush(0x51, 0x51, 0x54);
    private static readonly SolidColorBrush LightSubSurfaceBgBrush = CreateFrozenBrush(0xF2, 0xF2, 0xF7);
    private static readonly SolidColorBrush LightSubBorderBrush = CreateFrozenBrush(0xE5, 0xE5, 0xEA);
    private static readonly SolidColorBrush LightTextPrimaryBrush = CreateFrozenBrush(0x1D, 0x1D, 0x1F);
    private static readonly SolidColorBrush LightTextSecondaryBrush = CreateFrozenBrush(0x6E, 0x6E, 0x73);
    private static readonly SolidColorBrush LightTextTertiaryBrush = CreateFrozenBrush(0x8E, 0x8E, 0x93);
    private static readonly SolidColorBrush LightActiveCandBgBrush = CreateFrozenBrush(0x00, 0x7A, 0xFF);
    private static readonly SolidColorBrush LightInactiveCandBgBrush = CreateFrozenBrush(0xF2, 0xF2, 0xF7);
    private static readonly SolidColorBrush LightReadyBgBrush = CreateFrozenBrush(0xEA, 0xF9, 0xEE);
    private static readonly SolidColorBrush LightReadyBorderBrush = CreateFrozenBrush(0xA6, 0xE3, 0xB7);
    private static readonly SolidColorBrush LightReadyTextBrush = CreateFrozenBrush(0x1D, 0x83, 0x38);
    private static readonly SolidColorBrush LightWarnBgBrush = CreateFrozenBrush(0xFF, 0xF4, 0xE5);
    private static readonly SolidColorBrush LightWarnBorderBrush = CreateFrozenBrush(0xFF, 0xCC, 0x80);
    private static readonly SolidColorBrush LightWarnTextBrush = CreateFrozenBrush(0xB2, 0x5E, 0x00);
    private static readonly SolidColorBrush LightStreamBgBrush = CreateFrozenBrush(0xED, 0xF4, 0xFF);
    private static readonly SolidColorBrush LightStreamBorderBrush = CreateFrozenBrush(0xB8, 0xD7, 0xFF);
    private static readonly SolidColorBrush LightErrorBadgeBgBrush = CreateFrozenBrush(0xFF, 0xF0, 0xEF);
    private static readonly SolidColorBrush LightErrorBadgeTextBrush = CreateFrozenBrush(0xFF, 0x3B, 0x30);

    // Dark theme Apple brushes
    private static readonly SolidColorBrush DarkRootBgBrush = CreateFrozenBrushA(0xF2, 0x22, 0x22, 0x26);
    private static readonly SolidColorBrush DarkRootBorderBrush = CreateFrozenBrush(0x46, 0x46, 0x4C);
    private static readonly SolidColorBrush DarkPinyinBrush = CreateFrozenBrush(0x0A, 0x84, 0xFF);
    private static readonly SolidColorBrush DarkPhaseBadgeBgBrush = CreateFrozenBrush(0x36, 0x36, 0x3B);
    private static readonly SolidColorBrush DarkPhaseBadgeTextBrush = CreateFrozenBrush(0xD1, 0xD1, 0xD6);
    private static readonly SolidColorBrush DarkSubSurfaceBgBrush = CreateFrozenBrush(0x2C, 0x2C, 0x30);
    private static readonly SolidColorBrush DarkSubBorderBrush = CreateFrozenBrush(0x3E, 0x3E, 0x44);
    private static readonly SolidColorBrush DarkTextPrimaryBrush = CreateFrozenBrush(0xF5, 0xF5, 0xF7);
    private static readonly SolidColorBrush DarkTextSecondaryBrush = CreateFrozenBrush(0xA1, 0xA1, 0xA6);
    private static readonly SolidColorBrush DarkTextTertiaryBrush = CreateFrozenBrush(0x7C, 0x7C, 0x82);
    private static readonly SolidColorBrush DarkActiveCandBgBrush = CreateFrozenBrush(0x0A, 0x84, 0xFF);
    private static readonly SolidColorBrush DarkInactiveCandBgBrush = CreateFrozenBrush(0x2E, 0x2E, 0x33);
    private static readonly SolidColorBrush DarkReadyBgBrush = CreateFrozenBrush(0x19, 0x33, 0x23);
    private static readonly SolidColorBrush DarkReadyBorderBrush = CreateFrozenBrush(0x2E, 0x6B, 0x42);
    private static readonly SolidColorBrush DarkReadyTextBrush = CreateFrozenBrush(0x5E, 0xE0, 0x7E);
    private static readonly SolidColorBrush DarkWarnBgBrush = CreateFrozenBrush(0x3A, 0x2B, 0x16);
    private static readonly SolidColorBrush DarkWarnBorderBrush = CreateFrozenBrush(0x7A, 0x56, 0x1D);
    private static readonly SolidColorBrush DarkWarnTextBrush = CreateFrozenBrush(0xFF, 0xB3, 0x40);
    private static readonly SolidColorBrush DarkStreamBgBrush = CreateFrozenBrush(0x1A, 0x2E, 0x47);
    private static readonly SolidColorBrush DarkStreamBorderBrush = CreateFrozenBrush(0x2A, 0x4D, 0x78);
    private static readonly SolidColorBrush DarkErrorBadgeBgBrush = CreateFrozenBrush(0x3D, 0x20, 0x20);
    private static readonly SolidColorBrush DarkErrorBadgeTextBrush = CreateFrozenBrush(0xFF, 0x45, 0x3A);

    private static readonly SolidColorBrush ActiveCandTextBrush = CreateFrozenBrush(0xFF, 0xFF, 0xFF);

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

    private static readonly Thickness HorizontalPillMargin = new(0, 0, 5, 3);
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
                Text = $"{i + 1}",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0)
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
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 3.5, 8, 3.5),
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
        RootBorder.BorderBrush = isLight ? LightRootBorderBrush : DarkRootBorderBrush;
        RootShadow.Opacity = isLight ? 0.16 : 0.48;

        PinyinText.Foreground = isLight ? LightPinyinBrush : DarkPinyinBrush;
        CompactHintText.Foreground = isLight ? LightTextTertiaryBrush : DarkTextTertiaryBrush;
        PhaseBadge.Background = isLight ? LightPhaseBadgeBgBrush : DarkPhaseBadgeBgBrush;
        PhaseText.Foreground = isLight ? LightPhaseBadgeTextBrush : DarkPhaseBadgeTextBrush;

        PrevPageButton.Background = isLight ? LightSubSurfaceBgBrush : DarkSubSurfaceBgBrush;
        PrevPageButton.Foreground = isLight ? LightTextSecondaryBrush : DarkTextSecondaryBrush;
        NextPageButton.Background = isLight ? LightSubSurfaceBgBrush : DarkSubSurfaceBgBrush;
        NextPageButton.Foreground = isLight ? LightTextSecondaryBrush : DarkTextSecondaryBrush;

        ChineseDraftBorder.Background = isLight ? LightSubSurfaceBgBrush : DarkSubSurfaceBgBrush;
        SourceDraftLabel.Foreground = isLight ? LightTextTertiaryBrush : DarkTextTertiaryBrush;
        ChineseDraftText.Foreground = isLight ? LightTextPrimaryBrush : DarkTextPrimaryBrush;

        DictionaryHintBorder.Background = isLight ? LightSubSurfaceBgBrush : DarkSubSurfaceBgBrush;
        DictionaryHintBorder.BorderBrush = isLight ? LightSubBorderBrush : DarkSubBorderBrush;
        DictionaryHintLabel.Foreground = isLight ? LightPinyinBrush : DarkPinyinBrush;
        DictionaryHintText.Foreground = isLight ? LightTextPrimaryBrush : DarkTextPrimaryBrush;

        EnglishPreviewText.Foreground = isLight ? LightTextPrimaryBrush : DarkTextPrimaryBrush;

        ConfirmButton.Background = isLight ? LightActiveCandBgBrush : DarkActiveCandBgBrush;
        CancelButton.Background = isLight ? LightPhaseBadgeBgBrush : DarkPhaseBadgeBgBrush;
        CancelButton.Foreground = isLight ? LightTextPrimaryBrush : DarkTextPrimaryBrush;
        StatusText.Foreground = isLight ? LightTextTertiaryBrush : DarkTextTertiaryBrush;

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
        RootBorder.Padding = compact ? new Thickness(10, 6, 10, 6) : new Thickness(12, 10, 12, 10);
        HeaderDock.Margin = compact ? new Thickness(0) : new Thickness(0, 0, 0, 6);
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
            ShowWithFadeIn();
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
        RootBorder.Padding = new Thickness(12, 10, 12, 10);
        HeaderDock.Margin = new Thickness(0, 0, 0, 6);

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
            var activeBg = isLight ? LightActiveCandBgBrush : DarkActiveCandBgBrush;
            var inactiveBg = isLight ? LightInactiveCandBgBrush : DarkInactiveCandBgBrush;
            var inactiveText = isLight ? LightTextPrimaryBrush : DarkTextPrimaryBrush;
            var inactiveIdx = isLight ? LightTextTertiaryBrush : DarkTextTertiaryBrush;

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

                    slot.Pill.Background = isSelected ? activeBg : inactiveBg;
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

        if (snap.Phase == SessionPhase.Error)
        {
            PhaseBadge.Background = isLight ? LightErrorBadgeBgBrush : DarkErrorBadgeBgBrush;
            PhaseText.Foreground = isLight ? LightErrorBadgeTextBrush : DarkErrorBadgeTextBrush;
        }
        else if (snap.Phase is SessionPhase.Translating or SessionPhase.PreviewReady)
        {
            PhaseBadge.Background = isLight ? LightStreamBgBrush : DarkStreamBgBrush;
            PhaseText.Foreground = isLight ? LightPinyinBrush : DarkPinyinBrush;
        }

        bool showEnglish = snap.Phase is SessionPhase.PreviewReady or SessionPhase.ContextInvalidated or SessionPhase.Translating
            && !string.IsNullOrEmpty(snap.EnglishPreview);

        EnglishPreviewBorder.Visibility = showEnglish ? Visibility.Visible : Visibility.Collapsed;
        if (showEnglish)
        {
            EnglishPreviewText.Text = snap.EnglishPreview;
            if (snap.Phase == SessionPhase.Translating)
            {
                EnglishPreviewBorder.Background = isLight ? LightStreamBgBrush : DarkStreamBgBrush;
                EnglishPreviewBorder.BorderBrush = isLight ? LightStreamBorderBrush : DarkStreamBorderBrush;
                EnglishLabel.Text = isEnToZh ? "正在实时生成中文译文…" : "正在实时生成英文译文…";
                EnglishLabel.Foreground = isLight ? LightPinyinBrush : DarkPinyinBrush;
            }
            else if (snap.Phase == SessionPhase.ContextInvalidated)
            {
                EnglishPreviewBorder.Background = isLight ? LightWarnBgBrush : DarkWarnBgBrush;
                EnglishPreviewBorder.BorderBrush = isLight ? LightWarnBorderBrush : DarkWarnBorderBrush;
                EnglishLabel.Text = "窗口/光标已变更（已拦截自动上屏 · 按 空格/Enter 重新绑定）";
                EnglishLabel.Foreground = isLight ? LightWarnTextBrush : DarkWarnTextBrush;
            }
            else
            {
                EnglishPreviewBorder.Background = isLight ? LightReadyBgBrush : DarkReadyBgBrush;
                EnglishPreviewBorder.BorderBrush = isLight ? LightReadyBorderBrush : DarkReadyBorderBrush;
                EnglishLabel.Text = isEnToZh
                    ? "中文译文预览（按 空格 确认上屏 · Tab 重译）"
                    : "英文预览（按 空格 确认上屏 · Tab 重译）";
                EnglishLabel.Foreground = isLight ? LightReadyTextBrush : DarkReadyTextBrush;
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
            ShowWithFadeIn();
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

    private void ShowWithFadeIn()
    {
        RootBorder.BeginAnimation(OpacityProperty, null);
        RootBorder.Opacity = 0;
        Show();
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(85))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        RootBorder.BeginAnimation(OpacityProperty, fade);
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
