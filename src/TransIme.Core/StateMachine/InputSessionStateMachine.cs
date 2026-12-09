using System.Globalization;
using TransIme.Core.Config;
using TransIme.Core.InputEngine;
using TransIme.Core.Protocol;
using TransIme.Core.Translation;

namespace TransIme.Core.StateMachine;

/// <summary>
/// Thread-safe asynchronous input & translation state machine.
/// Enforces all Phase 1 hard invariants:
/// 1. Chinese draft never leaks to target app before explicit confirmation.
/// 2. Single-commit guard: each RequestId can be committed at most once.
/// 3. Out-of-order guard: stale responses (RequestId != ActiveRequestId) are discarded.
/// 4. Context guard: focus/window/caret changes invalidate auto-commit until user re-confirms.
/// 5. Cancel/Error preserves Chinese draft so user can edit or retry without losing work.
/// </summary>
public sealed class InputSessionStateMachine : IDisposable
{
    // Win32 Virtual-Key constants
    private const uint VK_BACK = 0x08;
    private const uint VK_TAB = 0x09;
    private const uint VK_RETURN = 0x0D;
    private const uint VK_ESCAPE = 0x1B;
    private const uint VK_SPACE = 0x20;
    private const uint VK_0 = 0x30;
    private const uint VK_9 = 0x39;
    private const uint VK_A = 0x41;
    private const uint VK_Z = 0x5A;
    private const uint VK_OEM_1 = 0xBA;      // ; :
    private const uint VK_OEM_PLUS = 0xBB;   // = +
    private const uint VK_OEM_COMMA = 0xBC;  // , <
    private const uint VK_OEM_MINUS = 0xBD;  // - _
    private const uint VK_OEM_PERIOD = 0xBE; // . >
    private const uint VK_OEM_2 = 0xBF;      // / ?
    private const uint VK_OEM_3 = 0xC0;      // ` ~
    private const uint VK_OEM_4 = 0xDB;      // [ {
    private const uint VK_OEM_5 = 0xDC;      // \ |
    private const uint VK_OEM_6 = 0xDD;      // ] }
    private const uint VK_OEM_7 = 0xDE;      // ' "

    private readonly object _sync = new();
    private readonly IChineseInputEngine _inputEngine;
    private readonly ITranslationProvider _translator;
    private readonly Func<AppSettings>? _settingsAccessor;

    private SessionPhase _phase = SessionPhase.Idle;
    private bool _isEnglishDirectMode;
    private string _chineseDraft = string.Empty;
    private string _englishPreview = string.Empty;
    private string _statusMessage = string.Empty;

    private long _nextRequestId = 1;
    private long _activeRequestId;
    private long _lastCommittedRequestId;
    private long _currentContextVersion = 1;
    private long _boundContextVersion;
    private ulong _currentHwnd;
    private ulong _boundHwnd;

    private int _caretX = 200;
    private int _caretY = 200;
    private int _caretHeight = 24;

    private CancellationTokenSource? _activeCts;
    private PendingCommitItem? _pendingCommit;

    public event Action<TranslationSessionSnapshot>? SnapshotChanged;
    public event Action<bool, int, int, int>? ModeToggled;
    public event Action<string>? LogEvent;

    public bool IsEnglishDirectMode
    {
        get { lock (_sync) return _isEnglishDirectMode; }
    }

    private sealed record PendingCommitItem(long RequestId, long ExpectedContextVersion, ulong ExpectedHwnd, string Text);

    private bool IsBoundContextMatchLocked(long contextVersion, ulong hwnd)
    {
        if (_boundContextVersion != contextVersion) return false;
        if (_boundHwnd != 0 && hwnd != 0 && _boundHwnd != hwnd) return false;
        return true;
    }

    public InputSessionStateMachine(
        IChineseInputEngine inputEngine,
        ITranslationProvider translator,
        Func<AppSettings>? settingsAccessor = null)
    {
        _inputEngine = inputEngine;
        _translator = translator;
        _settingsAccessor = settingsAccessor;
    }

    private bool MatchesDirectChineseShortcut(TsfRequest req)
    {
        if (req.Alt) return false;
        uint mods = _settingsAccessor?.Invoke().DirectChineseModifiers ?? 0x0004u; // default Shift
        uint vk = _settingsAccessor?.Invoke().DirectChineseVk ?? VK_RETURN;      // default Enter
        bool needCtrl = (mods & 0x0002u) != 0;
        bool needShift = (mods & 0x0004u) != 0;
        return req.VkCode == vk && req.Ctrl == needCtrl && req.Shift == needShift;
    }

    public TranslationSessionSnapshot GetSnapshot()
    {
        lock (_sync)
        {
            return CreateSnapshotLocked();
        }
    }

    public HostReply HandleRequest(TsfRequest req)
    {
        HostReply reply = req.Type switch
        {
            "test_key_down" => HandleKey(req, commitMutation: false),
            "key_down" => HandleKey(req, commitMutation: true),
            "context_changed" => HandleContextChanged(req),
            "toggle_ascii_mode" => HandleToggleAsciiMode(req),
            "poll_commit" => HandlePollCommit(req),
            _ => new HostReply { EatKey = false, SessionActive = IsSessionActive() }
        };
        reply.AsciiMode = IsEnglishDirectMode;
        return reply;
    }

    private HostReply HandleToggleAsciiMode(TsfRequest req)
    {
        HostReply reply;
        bool newEnglishMode;
        int cx, cy, ch;

        lock (_sync)
        {
            _currentContextVersion = req.ContextVersion;
            _currentHwnd = req.Hwnd;
            if (req.CaretX != 0 || req.CaretY != 0)
            {
                _caretX = req.CaretX;
                _caretY = req.CaretY;
                _caretHeight = req.CaretHeight > 0 ? req.CaretHeight : 24;
            }

            reply = ToggleEnglishModeLocked(req.ContextVersion);
            newEnglishMode = _isEnglishDirectMode;
            cx = _caretX;
            cy = _caretY;
            ch = _caretHeight;
        }

        NotifySnapshot();
        ModeToggled?.Invoke(newEnglishMode, cx, cy, ch);
        return reply;
    }

    private HostReply ToggleEnglishModeLocked(long contextVersion)
    {
        _isEnglishDirectMode = !_isEnglishDirectMode;
        LogLocked($"Switched input mode -> {(_isEnglishDirectMode ? "English Direct" : "Chinese->English")}");

        if (_isEnglishDirectMode)
        {
            // If user typed raw ASCII letters in PinyinBuffer with empty ChineseDraft, commit them as English
            string rawAscii = (_phase == SessionPhase.Composing && string.IsNullOrEmpty(_chineseDraft))
                ? _inputEngine.PinyinBuffer
                : string.Empty;

            ResetSessionToIdleLocked();
            if (!string.IsNullOrEmpty(rawAscii))
            {
                long reqId = ++_nextRequestId;
                _lastCommittedRequestId = reqId;
                return new HostReply
                {
                    EatKey = true,
                    ShouldCommit = true,
                    SessionActive = false,
                    RequestId = reqId,
                    ContextVersion = contextVersion,
                    CommitText = rawAscii
                };
            }
        }

        return new HostReply { EatKey = true, SessionActive = false };
    }

    public bool IsSessionActive()
    {
        lock (_sync)
        {
            return _phase != SessionPhase.Idle || _pendingCommit != null;
        }
    }

    /// <summary>
    /// Called when user clicks "确认上屏" in the non-activating WPF preview window.
    /// Queues a context-bound commit for the TSF thread to execute safely.
    /// </summary>
    public void RequestConfirmFromUi()
    {
        TranslationSessionSnapshot? snapshot = null;
        lock (_sync)
        {
            if (_phase == SessionPhase.ContextInvalidated)
            {
                _boundContextVersion = _currentContextVersion;
                _boundHwnd = _currentHwnd;
                _phase = SessionPhase.PreviewReady;
                _statusMessage = "已重新绑定当前输入位置，再次确认即可上屏";
                snapshot = CreateSnapshotLocked();
                LogLocked($"Context re-bound to v{_boundContextVersion} hwnd=0x{_boundHwnd:X} via UI.");
            }
            else if (_phase == SessionPhase.PreviewReady &&
                     !string.IsNullOrEmpty(_englishPreview) &&
                     _activeRequestId > 0 &&
                     _activeRequestId != _lastCommittedRequestId &&
                     IsBoundContextMatchLocked(_currentContextVersion, _currentHwnd))
            {
                _lastCommittedRequestId = _activeRequestId;
                _pendingCommit = new PendingCommitItem(_activeRequestId, _currentContextVersion, _currentHwnd, _englishPreview);
                LogLocked($"Queued UI commit req#{_activeRequestId} ctx=v{_currentContextVersion} len={_englishPreview.Length}");
                ResetSessionToIdleLocked();
                snapshot = CreateSnapshotLocked();
            }
        }

        if (snapshot != null)
        {
            SnapshotChanged?.Invoke(snapshot);
        }
    }

    public void RequestRetryFromUi()
    {
        lock (_sync)
        {
            if (!string.IsNullOrEmpty(_chineseDraft))
            {
                StartTranslationLocked();
            }
        }
        NotifySnapshot();
    }

    public void RequestCancelFromUi()
    {
        lock (_sync)
        {
            CancelCurrentStepLocked();
        }
        NotifySnapshot();
    }

    private HostReply HandlePollCommit(TsfRequest req)
    {
        lock (_sync)
        {
            _currentContextVersion = req.ContextVersion;
            _currentHwnd = req.Hwnd;

            if (_pendingCommit != null)
            {
                var item = _pendingCommit;
                _pendingCommit = null;

                bool hwndMatches = item.ExpectedHwnd == 0 || req.Hwnd == 0 || item.ExpectedHwnd == req.Hwnd;
                if (item.ExpectedContextVersion == req.ContextVersion && hwndMatches)
                {
                    LogLocked($"Dispatched polled commit req#{item.RequestId} ctx=v{req.ContextVersion}");
                    return new HostReply
                    {
                        EatKey = false,
                        ShouldCommit = true,
                        SessionActive = _phase != SessionPhase.Idle,
                        RequestId = item.RequestId,
                        ContextVersion = item.ExpectedContextVersion,
                        CommitText = item.Text
                    };
                }

                LogLocked($"Dropped polled commit req#{item.RequestId}: expected ctx=v{item.ExpectedContextVersion} != actual v{req.ContextVersion}");
            }

            return new HostReply
            {
                EatKey = false,
                ShouldCommit = false,
                SessionActive = _phase != SessionPhase.Idle
            };
        }
    }

    private HostReply HandleContextChanged(TsfRequest req)
    {
        bool changed = false;
        lock (_sync)
        {
            _currentContextVersion = req.ContextVersion;
            _currentHwnd = req.Hwnd;
            _pendingCommit = null;

            if ((_phase == SessionPhase.Translating || _phase == SessionPhase.PreviewReady) &&
                !IsBoundContextMatchLocked(req.ContextVersion, req.Hwnd))
            {
                _phase = SessionPhase.ContextInvalidated;
                _statusMessage = $"窗口或光标已变化 ({req.Reason})，已暂停自动上屏；按 Enter 重新绑定并确认，或按 Esc 取消";
                changed = true;
                LogLocked($"Context invalidated ({req.Reason}): bound=v{_boundContextVersion}, now=v{req.ContextVersion}");
            }
        }

        if (changed)
        {
            NotifySnapshot();
        }

        return new HostReply
        {
            EatKey = false,
            SessionActive = IsSessionActive()
        };
    }

    private HostReply HandleKey(TsfRequest req, bool commitMutation)
    {
        bool shouldNotify = false;
        bool didToggleMode = false;
        bool newEnglishMode = false;
        int toastX = 200, toastY = 200, toastH = 24;
        HostReply reply;

        lock (_sync)
        {
            _currentContextVersion = req.ContextVersion;
            _currentHwnd = req.Hwnd;
            if (req.CaretX != 0 || req.CaretY != 0)
            {
                _caretX = req.CaretX;
                _caretY = req.CaretY;
                _caretHeight = req.CaretHeight > 0 ? req.CaretHeight : 24;
            }

            // Ctrl + Space toggles Chinese/English mode universally (even without Shift-tap TSF update)
            bool isCtrlSpaceToggle = req.Ctrl && !req.Alt && !req.Shift && req.VkCode == VK_SPACE;
            if (isCtrlSpaceToggle)
            {
                if (!commitMutation)
                {
                    return new HostReply { EatKey = true, SessionActive = _phase != SessionPhase.Idle };
                }

                reply = ToggleEnglishModeLocked(req.ContextVersion);
                didToggleMode = true;
                newEnglishMode = _isEnglishDirectMode;
                toastX = _caretX;
                toastY = _caretY;
                toastH = _caretHeight;
                shouldNotify = true;
            }
            else if (_isEnglishDirectMode)
            {
                // English direct mode: pass ALL normal keys straight through to target application!
                return new HostReply { EatKey = false, SessionActive = false };
            }
            else
            {
                bool isDirectChineseCommit = MatchesDirectChineseShortcut(req);
                bool isLetter = !req.Ctrl && !req.Alt && req.VkCode >= VK_A && req.VkCode <= VK_Z;
                bool isDigit1To5 = !req.Ctrl && !req.Alt && !req.Shift && req.VkCode >= (VK_0 + 1) && req.VkCode <= (VK_0 + 5);
                string? symbolText = (!req.Ctrl && !req.Alt) ? MapSymbolKey(req.VkCode, req.Shift) : null;
                bool isTriggerTranslate =
                    !isDirectChineseCommit &&
                    ((req.VkCode == VK_TAB && !req.Ctrl && !req.Alt) ||
                     (req.VkCode == VK_RETURN && req.Ctrl && !req.Alt));

                // When Idle: only capture ASCII letters (without Ctrl/Alt) to start Pinyin composing.
                if (_phase == SessionPhase.Idle)
                {
                    if (!isLetter)
                    {
                        return new HostReply { EatKey = false, SessionActive = false };
                    }

                    if (!commitMutation)
                    {
                        return new HostReply { EatKey = true, SessionActive = true };
                    }

                    char ch = (char)('a' + (req.VkCode - VK_A));
                    _inputEngine.FeedAsciiLetter(ch);
                    _phase = SessionPhase.Composing;
                    _statusMessage = "拼音输入中 · 空格/1-5选词 · Tab或Ctrl+Enter翻译 · Shift切英文";
                    shouldNotify = true;
                    reply = new HostReply { EatKey = true, SessionActive = true };
                }
                else
                {
                    // Active session: decide whether to eat the key
                    bool shouldEat =
                        isDirectChineseCommit ||
                        isLetter ||
                        isDigit1To5 ||
                        symbolText != null ||
                        isTriggerTranslate ||
                        req.VkCode == VK_SPACE ||
                        req.VkCode == VK_BACK ||
                        req.VkCode == VK_RETURN ||
                        req.VkCode == VK_ESCAPE;

                    if (!shouldEat)
                    {
                        return new HostReply { EatKey = false, SessionActive = true };
                    }

                    if (!commitMutation)
                    {
                        return new HostReply { EatKey = true, SessionActive = true };
                    }

                    reply = ProcessActiveKeyMutationLocked(req, isDirectChineseCommit, isLetter, isDigit1To5, symbolText, isTriggerTranslate);
                    shouldNotify = true;
                }
            }
        }

        if (shouldNotify)
        {
            NotifySnapshot();
        }
        if (didToggleMode)
        {
            ModeToggled?.Invoke(newEnglishMode, toastX, toastY, toastH);
        }

        return reply;
    }

    private HostReply ProcessActiveKeyMutationLocked(
        TsfRequest req,
        bool isDirectChineseCommit,
        bool isLetter,
        bool isDigit1To5,
        string? symbolText,
        bool isTriggerTranslate)
    {
        // 0. Direct raw Chinese commit (user-configurable shortcut, default Shift + Enter)
        if (isDirectChineseCommit)
        {
            if (!string.IsNullOrEmpty(_inputEngine.PinyinBuffer))
            {
                var first = _inputEngine.SelectCandidate(0);
                _chineseDraft += !string.IsNullOrEmpty(first) ? first : _inputEngine.PinyinBuffer;
                _inputEngine.Clear();
            }

            if (!string.IsNullOrEmpty(_chineseDraft))
            {
                long reqId = ++_nextRequestId;
                long ctxVer = _currentContextVersion;
                string rawChinese = _chineseDraft;
                _lastCommittedRequestId = reqId;
                LogLocked($"Direct Chinese commit req#{reqId} ctx=v{ctxVer} len={rawChinese.Length}");
                ResetSessionToIdleLocked();
                return new HostReply
                {
                    EatKey = true,
                    ShouldCommit = true,
                    SessionActive = false,
                    RequestId = reqId,
                    ContextVersion = ctxVer,
                    CommitText = rawChinese
                };
            }

            return new HostReply { EatKey = true, SessionActive = false };
        }

        // 1. Escape: step-back cancellation (never loses draft on first Esc from preview/translating/error)
        if (req.VkCode == VK_ESCAPE)
        {
            CancelCurrentStepLocked();
            return new HostReply { EatKey = true, SessionActive = _phase != SessionPhase.Idle };
        }

        // 2. Trigger translation (Tab or Ctrl+Enter)
        if (isTriggerTranslate)
        {
            // Auto-commit first candidate if pinyin buffer is non-empty before translating
            if (!string.IsNullOrEmpty(_inputEngine.PinyinBuffer))
            {
                var first = _inputEngine.SelectCandidate(0);
                if (!string.IsNullOrEmpty(first))
                {
                    _chineseDraft += first;
                }
            }

            if (!string.IsNullOrEmpty(_chineseDraft))
            {
                StartTranslationLocked();
            }
            else
            {
                _statusMessage = "请先输入中文短句再触发翻译";
            }

            return new HostReply { EatKey = true, SessionActive = true };
        }

        // 3. Enter key
        if (req.VkCode == VK_RETURN && !req.Ctrl)
        {
            if (_phase == SessionPhase.PreviewReady && !string.IsNullOrEmpty(_englishPreview))
            {
                // Hard guard: verify contextVersion + Hwnd and single-commit lock
                if (!IsBoundContextMatchLocked(_currentContextVersion, _currentHwnd))
                {
                    _phase = SessionPhase.ContextInvalidated;
                    _statusMessage = "输入上下文已变化，请再次按 Enter 确认在当前位置上屏";
                    return new HostReply { EatKey = true, SessionActive = true };
                }

                if (_activeRequestId > 0 && _activeRequestId != _lastCommittedRequestId)
                {
                    long reqId = _activeRequestId;
                    long ctxVer = _currentContextVersion;
                    string textToCommit = _englishPreview;
                    _lastCommittedRequestId = reqId;
                    LogLocked($"Commit confirmed req#{reqId} ctx=v{ctxVer} len={textToCommit.Length}");
                    ResetSessionToIdleLocked();
                    return new HostReply
                    {
                        EatKey = true,
                        ShouldCommit = true,
                        SessionActive = false,
                        RequestId = reqId,
                        ContextVersion = ctxVer,
                        CommitText = textToCommit
                    };
                }

                // Duplicate Enter ignored cleanly
                return new HostReply { EatKey = true, SessionActive = _phase != SessionPhase.Idle };
            }

            if (_phase == SessionPhase.ContextInvalidated)
            {
                // Explicit user re-confirmation binds to the new context + Hwnd; next Enter commits.
                _boundContextVersion = _currentContextVersion;
                _boundHwnd = _currentHwnd;
                _phase = SessionPhase.PreviewReady;
                _statusMessage = "已重新绑定当前输入位置，再次按 Enter 确认上屏";
                LogLocked($"Context re-bound to v{_boundContextVersion} hwnd=0x{_boundHwnd:X} via Enter.");
                return new HostReply { EatKey = true, SessionActive = true };
            }

            if (_phase == SessionPhase.Error && !string.IsNullOrEmpty(_chineseDraft))
            {
                StartTranslationLocked();
                return new HostReply { EatKey = true, SessionActive = true };
            }

            // In Composing mode: Enter selects raw pinyin or triggers translation if pinyin is empty
            if (!string.IsNullOrEmpty(_inputEngine.PinyinBuffer))
            {
                _chineseDraft += _inputEngine.PinyinBuffer;
                _inputEngine.Clear();
                _statusMessage = "已加入草稿 · 按 Tab 或 Ctrl+Enter 翻译";
            }
            else if (!string.IsNullOrEmpty(_chineseDraft))
            {
                StartTranslationLocked();
            }

            return new HostReply { EatKey = true, SessionActive = true };
        }

        // 4. Backspace
        if (req.VkCode == VK_BACK)
        {
            InvalidateInFlightTranslationLocked();
            _englishPreview = string.Empty;

            if (_inputEngine.Backspace())
            {
                _phase = SessionPhase.Composing;
            }
            else if (_chineseDraft.Length > 0)
            {
                _chineseDraft = RemoveLastTextElement(_chineseDraft);
                _phase = (_chineseDraft.Length == 0 && string.IsNullOrEmpty(_inputEngine.PinyinBuffer))
                    ? SessionPhase.Idle
                    : SessionPhase.Composing;
            }
            else
            {
                _phase = SessionPhase.Idle;
            }

            _statusMessage = _phase == SessionPhase.Idle
                ? string.Empty
                : "拼音输入中 · 空格/1-5选词 · Tab或Ctrl+Enter翻译";
            return new HostReply { EatKey = true, SessionActive = _phase != SessionPhase.Idle };
        }

        // 5. Space or 1-5 candidate selection (when pinyin buffer is active)
        if (req.VkCode == VK_SPACE || (isDigit1To5 && !string.IsNullOrEmpty(_inputEngine.PinyinBuffer)))
        {
            if (!string.IsNullOrEmpty(_inputEngine.PinyinBuffer))
            {
                int idx = req.VkCode == VK_SPACE ? 0 : (int)(req.VkCode - VK_0 - 1);
                var selected = _inputEngine.SelectCandidate(idx);
                if (!string.IsNullOrEmpty(selected))
                {
                    InvalidateInFlightTranslationLocked();
                    _englishPreview = string.Empty;
                    _chineseDraft += selected;
                    _phase = SessionPhase.Composing;
                    _statusMessage = "已加入短句草稿 · 继续输入或按 Tab / Ctrl+Enter 翻译";
                }
            }
            else if (req.VkCode == VK_SPACE && _phase == SessionPhase.Composing)
            {
                // Ignore stray space when pinyin buffer is empty (never triggers translation on Space!)
                _statusMessage = "按 Tab 或 Ctrl+Enter 主动触发翻译（空格不触发请求）";
            }

            return new HostReply { EatKey = true, SessionActive = true };
        }

        // 6. Symbols / Punctuation / Digits while session is active -> NEVER leak to target app!
        if (symbolText != null)
        {
            // While typing Pinyin, '=' and '-' (without Shift) flip candidate pages instead of leaking symbols
            if (!string.IsNullOrEmpty(_inputEngine.PinyinBuffer) && !req.Shift)
            {
                if (req.VkCode == VK_OEM_PLUS)
                {
                    _inputEngine.PageNext();
                    return new HostReply { EatKey = true, SessionActive = true };
                }
                if (req.VkCode == VK_OEM_MINUS)
                {
                    _inputEngine.PagePrev();
                    return new HostReply { EatKey = true, SessionActive = true };
                }

                // Auto-commit first candidate before appending punctuation to Chinese draft
                var first = _inputEngine.SelectCandidate(0);
                if (!string.IsNullOrEmpty(first))
                {
                    _chineseDraft += first;
                }
            }

            InvalidateInFlightTranslationLocked();
            _englishPreview = string.Empty;
            _chineseDraft += symbolText;
            _phase = SessionPhase.Composing;
            _statusMessage = "已加入草稿（Backspace 可直接删除）· Tab或Ctrl+Enter翻译";
            return new HostReply { EatKey = true, SessionActive = true };
        }

        // 7. Typing ASCII letters while in Composing/Translating/PreviewReady/Error -> edit Chinese draft
        if (isLetter)
        {
            InvalidateInFlightTranslationLocked();
            _englishPreview = string.Empty;
            char ch = (char)('a' + (req.VkCode - VK_A));
            _inputEngine.FeedAsciiLetter(ch);
            _phase = SessionPhase.Composing;
            _statusMessage = "继续编辑中文草稿 · Tab或Ctrl+Enter翻译";
            return new HostReply { EatKey = true, SessionActive = true };
        }

        return new HostReply { EatKey = true, SessionActive = true };
    }

    private static string RemoveLastTextElement(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        int[] indices = StringInfo.ParseCombiningCharacters(text);
        return indices.Length <= 1 ? string.Empty : text[..indices[^1]];
    }

    private static string? MapSymbolKey(uint vk, bool shift)
    {
        if (vk >= VK_0 && vk <= VK_9)
        {
            if (shift)
            {
                return (vk - VK_0) switch
                {
                    0 => "）",
                    1 => "！",
                    2 => "@",
                    3 => "#",
                    4 => "￥",
                    5 => "%",
                    6 => "……",
                    7 => "&",
                    8 => "*",
                    9 => "（",
                    _ => null
                };
            }
            // Digits 0, 6-9 (1-5 handled as candidate selection when pinyin is active; if pinyin empty, append digit)
            return ((char)('0' + (vk - VK_0))).ToString();
        }

        return vk switch
        {
            VK_OEM_COMMA => shift ? "《" : "，",
            VK_OEM_PERIOD => shift ? "》" : "。",
            VK_OEM_2 => shift ? "？" : "/",
            VK_OEM_1 => shift ? "：" : "；",
            VK_OEM_7 => shift ? "”" : "’",
            VK_OEM_4 => shift ? "{" : "【",
            VK_OEM_6 => shift ? "}" : "】",
            VK_OEM_5 => shift ? "|" : "、",
            VK_OEM_MINUS => shift ? "—" : "-",
            VK_OEM_PLUS => shift ? "+" : "=",
            VK_OEM_3 => shift ? "~" : "`",
            _ => null
        };
    }

    private void StartTranslationLocked()
    {
        CancelActiveCtsLocked();
        long reqId = ++_nextRequestId;
        _activeRequestId = reqId;
        _boundContextVersion = _currentContextVersion;
        _boundHwnd = _currentHwnd;
        ulong boundHwndSnapshot = _boundHwnd;
        _englishPreview = string.Empty;
        _phase = SessionPhase.Translating;
        _statusMessage = $"正在翻译 (#{reqId})… 可按 Esc 取消";

        var cts = new CancellationTokenSource();
        _activeCts = cts;
        var request = new TranslationRequest(reqId, _chineseDraft, _boundContextVersion);

        LogLocked($"Start translate req#{reqId} ctx=v{_boundContextVersion} hwnd=0x{boundHwndSnapshot:X} draftLen={_chineseDraft.Length}");

        _ = Task.Run(async () =>
        {
            TranslationResult result;
            try
            {
                result = await _translator.TranslateAsync(request, cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                result = new TranslationResult(reqId, false, string.Empty, ex.Message);
            }

            OnTranslationCompleted(result, request.ContextVersion, boundHwndSnapshot);
        });
    }

    private void OnTranslationCompleted(TranslationResult result, long requestContextVersion, ulong requestHwnd)
    {
        bool shouldNotify = false;
        lock (_sync)
        {
            // Out-of-order & post-cancel guard: discard any stale response!
            if (result.RequestId != _activeRequestId)
            {
                LogLocked($"Discarded stale response req#{result.RequestId} (active=#{_activeRequestId})");
                return;
            }

            if (_phase != SessionPhase.Translating && _phase != SessionPhase.ContextInvalidated)
            {
                LogLocked($"Discarded response req#{result.RequestId} because phase={_phase}");
                return;
            }

            if (!result.Success)
            {
                _phase = SessionPhase.Error;
                _englishPreview = string.Empty;
                _statusMessage = result.ErrorMessage ?? "翻译失败（草稿已保留，按 Enter 重试或 Esc 返回编辑）";
                LogLocked($"Translate failed req#{result.RequestId}: {_statusMessage}");
                shouldNotify = true;
            }
            else if (requestContextVersion != _currentContextVersion ||
                     (requestHwnd != 0 && _currentHwnd != 0 && requestHwnd != _currentHwnd) ||
                     _phase == SessionPhase.ContextInvalidated)
            {
                _englishPreview = result.TranslatedEnglish;
                _phase = SessionPhase.ContextInvalidated;
                _statusMessage = "译文已到达，但窗口/光标已变化；请按 Enter 重新绑定并确认，或按 Esc 取消";
                LogLocked($"Translate arrived after context change req#{result.RequestId}");
                shouldNotify = true;
            }
            else
            {
                _englishPreview = result.TranslatedEnglish;
                _phase = SessionPhase.PreviewReady;
                _statusMessage = "预览就绪 · 按 Enter 确认上屏 · Esc 取消并保留草稿";
                LogLocked($"Preview ready req#{result.RequestId} len={_englishPreview.Length}");
                shouldNotify = true;
            }
        }

        if (shouldNotify)
        {
            NotifySnapshot();
        }
    }

    private void CancelCurrentStepLocked()
    {
        if (_phase is SessionPhase.Translating or SessionPhase.PreviewReady or SessionPhase.Error or SessionPhase.ContextInvalidated)
        {
            InvalidateInFlightTranslationLocked();
            _englishPreview = string.Empty;
            _phase = (!string.IsNullOrEmpty(_chineseDraft) || !string.IsNullOrEmpty(_inputEngine.PinyinBuffer))
                ? SessionPhase.Composing
                : SessionPhase.Idle;
            _statusMessage = _phase == SessionPhase.Composing
                ? "已取消预览，中文草稿已保留（可继续修改或重译）"
                : string.Empty;
            LogLocked("Cancelled preview/translation; Chinese draft preserved.");
        }
        else if (_phase == SessionPhase.Composing)
        {
            LogLocked("Cleared draft and returned to Idle.");
            ResetSessionToIdleLocked();
        }
    }

    private void InvalidateInFlightTranslationLocked()
    {
        CancelActiveCtsLocked();
        // Bump activeRequestId so any already-completing result from an old request is rejected
        _activeRequestId = ++_nextRequestId;
    }

    private void CancelActiveCtsLocked()
    {
        if (_activeCts != null)
        {
            try { _activeCts.Cancel(); } catch { }
            _activeCts.Dispose();
            _activeCts = null;
        }
    }

    private void ResetSessionToIdleLocked()
    {
        CancelActiveCtsLocked();
        _inputEngine.Clear();
        _chineseDraft = string.Empty;
        _englishPreview = string.Empty;
        _statusMessage = string.Empty;
        _phase = SessionPhase.Idle;
        _boundContextVersion = 0;
        _boundHwnd = 0;
    }

    private TranslationSessionSnapshot CreateSnapshotLocked()
    {
        return new TranslationSessionSnapshot(
            Phase: _phase,
            PinyinBuffer: _inputEngine.PinyinBuffer,
            Candidates: _inputEngine.Candidates.ToList(),
            ChineseDraft: _chineseDraft,
            EnglishPreview: _englishPreview,
            StatusMessage: _statusMessage,
            ActiveRequestId: _activeRequestId,
            CurrentContextVersion: _currentContextVersion,
            BoundContextVersion: _boundContextVersion,
            CaretX: _caretX,
            CaretY: _caretY,
            CaretHeight: _caretHeight,
            IsVisible: _phase != SessionPhase.Idle);
    }

    private void NotifySnapshot()
    {
        SnapshotChanged?.Invoke(GetSnapshot());
    }

    private void LogLocked(string message)
    {
        LogEvent?.Invoke($"[{DateTime.Now:HH:mm:ss.fff}] {message}");
    }

    public void Dispose()
    {
        lock (_sync)
        {
            CancelActiveCtsLocked();
        }
        _inputEngine.Dispose();
    }
}
