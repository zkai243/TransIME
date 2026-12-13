using System.Globalization;
using TransIme.Core.Config;
using TransIme.Core.InputEngine;
using TransIme.Core.Protocol;
using TransIme.Core.Selection;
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
    private const uint VK_PRIOR = 0x21;      // PageUp
    private const uint VK_NEXT = 0x22;       // PageDown
    private const uint VK_LEFT = 0x25;
    private const uint VK_UP = 0x26;
    private const uint VK_RIGHT = 0x27;
    private const uint VK_DOWN = 0x28;
    private const uint VK_0 = 0x30;
    private const uint VK_9 = 0x39;
    private const uint VK_A = 0x41;
    private const uint VK_E = 0x45;
    private const uint VK_F = 0x46;
    private const uint VK_K = 0x4B;
    private const uint VK_Q = 0x51;
    private const uint VK_Z = 0x5A;
    private const uint VK_NUMPAD0 = 0x60;
    private const uint VK_NUMPAD9 = 0x69;
    private const uint VK_MULTIPLY = 0x6A;   // Numpad *
    private const uint VK_ADD = 0x6B;        // Numpad +
    private const uint VK_SUBTRACT = 0x6D;   // Numpad -
    private const uint VK_DECIMAL = 0x6E;    // Numpad .
    private const uint VK_DIVIDE = 0x6F;     // Numpad /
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
    private readonly EcdictLocalDictionary? _ecdict;
    private readonly Func<ulong, string?>? _processNameResolver;
    private readonly PerAppModeStore? _perAppModeStore;
    private readonly Dictionary<string, bool> _perAppEnglishMode = new(StringComparer.OrdinalIgnoreCase);
    private string? _lastAppProcessName;

    private SessionPhase _phase = SessionPhase.Idle;
    private bool _isEnglishDirectMode;
    private bool _isTranslationDraftMode;
    private bool _isPersistentDraftMode;
    private bool _isEnToZhInputMode;
    private bool _isTraditionalChinese;
    private bool _isHalfWidthPunctuation;
    private bool _lastIdleKeyWasDigit;
    private int _selectedCandidateIndex;
    private bool _nextOpenDoubleQuote = true;
    private bool _nextOpenSingleQuote = true;
    private string _chineseDraft = string.Empty;
    private string _vModeBuffer = string.Empty;
    private string _englishPreview = string.Empty;
    private string _rawEnglishPreview = string.Empty;
    private CodeNamingStyle _codeNamingStyle = CodeNamingStyle.Original;
    private string _dictionaryHint = string.Empty;
    private string _statusMessage = string.Empty;
    private TranslationDirection _activeDirection = TranslationDirection.ZhToEn;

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
    public event Action<string, string, string, int, int, int>? StatusToastRequested;
    public event Action<string, string, TranslationDirection, bool>? TranslationCommitted;
    public event Action<string>? LogEvent;

    public bool IsEnglishDirectMode
    {
        get { lock (_sync) return _isEnglishDirectMode; }
    }

    public bool IsHalfWidthPunctuation
    {
        get { lock (_sync) return _isHalfWidthPunctuation; }
    }

    public bool IsPersistentDraftMode
    {
        get { lock (_sync) return _isPersistentDraftMode; }
    }

    public bool IsEnToZhInputMode
    {
        get { lock (_sync) return _isEnToZhInputMode; }
    }

    public bool IsTraditionalChinese
    {
        get { lock (_sync) return _isTraditionalChinese; }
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
        Func<AppSettings>? settingsAccessor = null,
        EcdictLocalDictionary? ecdict = null,
        Func<ulong, string?>? processNameResolver = null,
        PerAppModeStore? perAppModeStore = null)
    {
        _inputEngine = inputEngine;
        _translator = translator;
        _settingsAccessor = settingsAccessor;
        _ecdict = ecdict;
        _processNameResolver = processNameResolver;
        _perAppModeStore = perAppModeStore;

        if (_perAppModeStore != null)
        {
            foreach (var kv in _perAppModeStore.Load())
            {
                _perAppEnglishMode[kv.Key] = kv.Value;
            }
        }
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

    private bool MatchesTranslateShortcut(TsfRequest req)
    {
        if (req.Alt) return false;

        // Built-in secondary convenience shortcut: Ctrl + Enter
        if (req.VkCode == VK_RETURN && req.Ctrl && !req.Shift) return true;

        uint mods = _settingsAccessor?.Invoke().TranslateModifiers ?? 0x0000u; // default None
        uint vk = _settingsAccessor?.Invoke().TranslateVk ?? VK_TAB;           // default Tab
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
        reply.EnToZhMode = IsEnToZhInputMode && !IsEnglishDirectMode;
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
        RememberAppModeLocked(_currentHwnd, _isEnglishDirectMode);
        LogLocked($"Switched input mode -> {(_isEnglishDirectMode ? "English Direct" : "Chinese->English")}");

        if (_isEnglishDirectMode)
        {
            // If user typed raw ASCII letters in PinyinBuffer or v-mode with empty ChineseDraft, commit them as English
            string rawAscii = (_phase == SessionPhase.Composing && string.IsNullOrEmpty(_chineseDraft))
                ? (!string.IsNullOrEmpty(_vModeBuffer) ? _vModeBuffer : _inputEngine.PinyinBuffer)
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
                string src = _chineseDraft;
                string commitText = FormatCommitTextLocked(_englishPreview);
                var dir = _activeDirection;
                bool isWord = !string.IsNullOrEmpty(_dictionaryHint);
                _lastCommittedRequestId = _activeRequestId;
                _pendingCommit = new PendingCommitItem(_activeRequestId, _currentContextVersion, _currentHwnd, commitText);
                LogLocked($"Queued UI commit req#{_activeRequestId} ctx=v{_currentContextVersion} len={commitText.Length}");
                ResetSessionToIdleLocked();
                snapshot = CreateSnapshotLocked();
                TranslationCommitted?.Invoke(src, commitText, dir, isWord);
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

    public void RequestSelectCandidateFromUi(int index)
    {
        TranslationSessionSnapshot? snapshot = null;
        lock (_sync)
        {
            if (_phase != SessionPhase.Composing || (string.IsNullOrEmpty(_inputEngine.PinyinBuffer) && string.IsNullOrEmpty(_vModeBuffer)))
            {
                return;
            }

            var selected = SelectEffectiveCandidateLocked(index);
            _selectedCandidateIndex = 0;
            if (!string.IsNullOrEmpty(selected))
            {
                InvalidateInFlightTranslationLocked();
                _englishPreview = string.Empty;
                _chineseDraft += selected;
            }

            if (!IsDraftAccumulationActiveLocked() && string.IsNullOrEmpty(_inputEngine.PinyinBuffer) && string.IsNullOrEmpty(_vModeBuffer))
            {
                if (!string.IsNullOrEmpty(_chineseDraft))
                {
                    long reqId = ++_nextRequestId;
                    _lastCommittedRequestId = reqId;
                    string commitText = FormatChineseCommitLocked(_chineseDraft);
                    _pendingCommit = new PendingCommitItem(reqId, _currentContextVersion, _currentHwnd, commitText);
                    LogLocked($"Queued UI candidate commit req#{reqId} ctx=v{_currentContextVersion} len={commitText.Length}");
                }
                ResetSessionToIdleLocked();
            }
            snapshot = CreateSnapshotLocked();
        }

        if (snapshot != null)
        {
            SnapshotChanged?.Invoke(snapshot);
        }
    }

    public void RequestPageFromUi(bool next)
    {
        lock (_sync)
        {
            if (_phase != SessionPhase.Composing || string.IsNullOrEmpty(_inputEngine.PinyinBuffer))
            {
                return;
            }
            if (next) _inputEngine.PageNext();
            else _inputEngine.PagePrev();
            _selectedCandidateIndex = 0;
        }
        NotifySnapshot();
    }

    public void SetInputModeFromUi(bool englishDirect, bool persistentDraft, bool enToZh)
    {
        lock (_sync)
        {
            _isEnglishDirectMode = englishDirect;
            _isPersistentDraftMode = !englishDirect && persistentDraft;
            _isEnToZhInputMode = !englishDirect && !persistentDraft && enToZh;
            RememberAppModeLocked(_currentHwnd, _isEnglishDirectMode);
            ResetSessionToIdleLocked();
            LogLocked($"Tray mode switch -> English={_isEnglishDirectMode}, Draft={_isPersistentDraftMode}, EnToZh={_isEnToZhInputMode}");
        }
        NotifySnapshot();
    }

    public void SetHalfWidthPunctuationFromUi(bool halfWidth)
    {
        lock (_sync)
        {
            _isHalfWidthPunctuation = halfWidth;
            LogLocked($"Tray punctuation switch -> {(_isHalfWidthPunctuation ? "Half-width" : "Full-width")}");
        }
        NotifySnapshot();
    }

    public void SetTraditionalChineseFromUi(bool traditional)
    {
        lock (_sync)
        {
            _isTraditionalChinese = traditional;
            LogLocked($"Tray traditional switch -> {(_isTraditionalChinese ? "Traditional" : "Simplified")}");
        }
        NotifySnapshot();
    }

    public void RequestCycleCodeNamingFromUi()
    {
        bool changed = false;
        lock (_sync)
        {
            changed = TryCycleCodeNamingLocked();
        }
        if (changed) NotifySnapshot();
    }

    private bool TryCycleCodeNamingLocked()
    {
        if (_phase != SessionPhase.PreviewReady ||
            _activeDirection != TranslationDirection.ZhToEn ||
            string.IsNullOrWhiteSpace(_rawEnglishPreview))
        {
            return false;
        }

        int next = ((int)_codeNamingStyle + 1) % 6;
        _codeNamingStyle = (CodeNamingStyle)next;
        _englishPreview = CodeNamingFormatter.Format(_rawEnglishPreview, _codeNamingStyle);
        string styleName = CodeNamingFormatter.GetStyleDisplayName(_codeNamingStyle);
        _statusMessage = $"命名格式：{styleName} · 空格确认上屏 · Ctrl+K 继续切换 · Esc 返回";
        LogLocked($"Cycled code naming style -> {styleName}: '{_englishPreview}'");
        return true;
    }

    private bool IsDraftAccumulationActiveLocked()
    {
        bool directByDefault = _settingsAccessor?.Invoke().DirectChineseCommitByDefault ?? true;
        return _isTranslationDraftMode || _isPersistentDraftMode || !directByDefault;
    }

    private string FormatChineseCommitLocked(string text)
    {
        string result = _isTraditionalChinese ? ChineseTextHelper.ToTraditionalChinese(text) : text;
        return FormatCommitTextLocked(result);
    }

    private IReadOnlyList<CandidateItem> GetEffectiveCandidatesLocked()
    {
        int maxCount = Math.Clamp(_settingsAccessor?.Invoke().CandidatePageSize ?? 5, 5, 9);
        if (!string.IsNullOrEmpty(_vModeBuffer))
        {
            var vCands = ChineseTextHelper.GetVModeCandidates(_vModeBuffer);
            return vCands.Count <= maxCount ? vCands : vCands.Take(maxCount).ToList();
        }

        var baseCands = _inputEngine.Candidates;
        var dynamicCands = ChineseTextHelper.GetDynamicCandidates(_inputEngine.PinyinBuffer);
        if (dynamicCands.Count == 0)
        {
            return baseCands.Count <= maxCount ? baseCands : baseCands.Take(maxCount).ToList();
        }

        var merged = new List<CandidateItem>(Math.Min(maxCount, baseCands.Count + dynamicCands.Count));
        merged.AddRange(baseCands);
        foreach (var dc in dynamicCands)
        {
            if (!merged.Any(c => c.Text == dc.Text))
            {
                merged.Add(dc);
            }
        }
        return merged.Count <= maxCount ? merged : merged.Take(maxCount).ToList();
    }

    private string? SelectEffectiveCandidateLocked(int index)
    {
        if (!string.IsNullOrEmpty(_vModeBuffer))
        {
            var vAll = GetEffectiveCandidatesLocked();
            if (index >= 0 && index < vAll.Count)
            {
                string text = vAll[index].Text;
                _vModeBuffer = string.Empty;
                return text;
            }
            return null;
        }

        var baseCands = _inputEngine.Candidates;
        if (index >= 0 && index < baseCands.Count)
        {
            return _inputEngine.SelectCandidate(index);
        }

        var all = GetEffectiveCandidatesLocked();
        if (index >= 0 && index < all.Count)
        {
            string text = all[index].Text;
            _inputEngine.Clear();
            return text;
        }

        // Fallback when native Rime produces 0 candidates for raw English letters (e.g. "github"):
        // pressing Space commits the raw ASCII buffer instead of getting stuck!
        if (all.Count == 0 && !string.IsNullOrEmpty(_inputEngine.PinyinBuffer))
        {
            string raw = _inputEngine.PinyinBuffer;
            _inputEngine.Clear();
            return raw;
        }
        return null;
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
            ulong prevHwnd = _currentHwnd;
            _currentContextVersion = req.ContextVersion;
            _currentHwnd = req.Hwnd;
            _pendingCommit = null;

            // If user switches to a different window while mid-pinyin Composing (non-draft), dismiss stale composing popup cleanly
            if (_phase == SessionPhase.Composing &&
                !IsDraftAccumulationActiveLocked() &&
                prevHwnd != 0 &&
                req.Hwnd != 0 &&
                req.Hwnd != prevHwnd)
            {
                ResetSessionToIdleLocked();
                changed = true;
                LogLocked($"Dismissed unfinished Composing session on window switch (0x{prevHwnd:X} -> 0x{req.Hwnd:X})");
            }

            if (req.Hwnd != 0 && (_settingsAccessor?.Invoke().EnablePerAppModeMemory ?? true) && _processNameResolver != null)
            {
                string? appName = _processNameResolver(req.Hwnd);
                if (!string.IsNullOrEmpty(appName) &&
                    !string.Equals(appName, _lastAppProcessName, StringComparison.OrdinalIgnoreCase))
                {
                    _lastAppProcessName = appName;
                    bool hasTargetMode = _perAppEnglishMode.TryGetValue(appName, out bool targetMode);
                    if (!hasTargetMode && IsDefaultEnglishAppLocked(appName))
                    {
                        hasTargetMode = true;
                        targetMode = true;
                    }

                    if (hasTargetMode && targetMode != _isEnglishDirectMode)
                    {
                        _isEnglishDirectMode = targetMode;
                        changed = true;
                        LogLocked($"Auto-restored mode for '{appName}' -> {(_isEnglishDirectMode ? "English Direct" : "Chinese")}");
                    }
                }
            }

            if ((_phase == SessionPhase.Translating || _phase == SessionPhase.PreviewReady) &&
                !IsBoundContextMatchLocked(req.ContextVersion, req.Hwnd))
            {
                _phase = SessionPhase.ContextInvalidated;
                _statusMessage = $"窗口或光标已变化 ({req.Reason})，已暂停自动上屏；按 空格/Enter 重新绑定并确认，或按 Esc 取消";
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

    private bool IsDefaultEnglishAppLocked(string appName)
    {
        string? configured = _settingsAccessor?.Invoke().DefaultEnglishApps;
        if (string.IsNullOrWhiteSpace(configured)) return false;

        foreach (string rawEntry in configured.Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string entry = rawEntry.Trim();
            if (entry.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                entry = entry[..^4];
            }
            if (entry.Length > 0 && string.Equals(entry, appName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public Dictionary<string, bool> ExportPerAppModes()
    {
        lock (_sync)
        {
            return new Dictionary<string, bool>(_perAppEnglishMode, StringComparer.OrdinalIgnoreCase);
        }
    }

    public int ImportPerAppModes(IReadOnlyDictionary<string, bool>? modes)
    {
        if (modes == null || modes.Count == 0) return 0;
        int imported = 0;
        lock (_sync)
        {
            foreach (var kv in modes)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key))
                {
                    _perAppEnglishMode[kv.Key.Trim()] = kv.Value;
                    imported++;
                }
            }
            if (imported > 0 && _perAppModeStore != null)
            {
                _perAppModeStore.Save(_perAppEnglishMode);
            }
        }
        return imported;
    }

    public int ClearPerAppModes()
    {
        int removed;
        lock (_sync)
        {
            removed = _perAppEnglishMode.Count;
            _perAppEnglishMode.Clear();
            _perAppModeStore?.Save(_perAppEnglishMode);
            LogLocked($"Cleared {removed} remembered per-app input modes.");
        }
        return removed;
    }

    private void RememberAppModeLocked(ulong hwnd, bool isEnglishMode)
    {
        if (!(_settingsAccessor?.Invoke().EnablePerAppModeMemory ?? true) || _processNameResolver == null) return;
        string? appName = hwnd != 0 ? _processNameResolver(hwnd) : _lastAppProcessName;
        if (!string.IsNullOrEmpty(appName))
        {
            _lastAppProcessName = appName;
            bool changed = !_perAppEnglishMode.TryGetValue(appName, out bool existing) || existing != isEnglishMode;
            _perAppEnglishMode[appName] = isEnglishMode;
            if (changed && _perAppModeStore != null)
            {
                _perAppModeStore.Save(_perAppEnglishMode);
            }
        }
    }

    private string FormatCommitTextLocked(string text)
    {
        bool pangu = _settingsAccessor?.Invoke().EnablePanguSpacing ?? false;
        return pangu ? PanguSpacingHelper.Apply(text) : text;
    }

    private HostReply HandleKey(TsfRequest req, bool commitMutation)
    {
        bool shouldNotify = false;
        bool didToggleMode = false;
        bool newEnglishMode = false;
        (string Title, string Badge, string Detail)? toast = null;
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
            bool isCtrlPeriodToggle = !_isEnglishDirectMode && req.Ctrl && !req.Alt && !req.Shift && req.VkCode == VK_OEM_PERIOD;
            bool isDraftModeToggle = !_isEnglishDirectMode && req.Ctrl && req.Shift && !req.Alt && req.VkCode == VK_E;
            bool allowEnToZhMode = _settingsAccessor?.Invoke().EnableEnToZhInputMode ?? true;
            bool isEnToZhModeToggle = !_isEnglishDirectMode && allowEnToZhMode && req.Ctrl && req.Shift && !req.Alt && req.VkCode == VK_Q;
            bool isTraditionalToggle = !_isEnglishDirectMode && req.Ctrl && req.Shift && !req.Alt && req.VkCode == VK_F;

            // If user disabled EnToZh mode in settings while it was active, cleanly exit it
            if (!allowEnToZhMode && _isEnToZhInputMode)
            {
                _isEnToZhInputMode = false;
            }

            if (isCtrlSpaceToggle)
            {
                if (!commitMutation)
                {
                    return new HostReply { EatKey = true, SessionActive = _phase != SessionPhase.Idle };
                }

                _lastIdleKeyWasDigit = false;
                reply = ToggleEnglishModeLocked(req.ContextVersion);
                didToggleMode = true;
                newEnglishMode = _isEnglishDirectMode;
                toastX = _caretX;
                toastY = _caretY;
                toastH = _caretHeight;
                shouldNotify = true;
            }
            else if (isCtrlPeriodToggle)
            {
                if (!commitMutation)
                {
                    return new HostReply { EatKey = true, SessionActive = _phase != SessionPhase.Idle };
                }

                _isHalfWidthPunctuation = !_isHalfWidthPunctuation;
                _lastIdleKeyWasDigit = false;
                LogLocked($"Toggled punctuation mode -> {(_isHalfWidthPunctuation ? "Half-width (EN)" : "Full-width (ZH)")}");
                toast = _isHalfWidthPunctuation
                    ? ("标点 · 英文半角标点", ".,", "当前中文模式下输出英文半角标点（Ctrl + . 切回中文全角）")
                    : ("标点 · 中文全角标点", "。，", "当前中文模式下输出中文全角标点（Ctrl + . 切换英文半角）");
                toastX = _caretX;
                toastY = _caretY;
                toastH = _caretHeight;
                reply = new HostReply { EatKey = true, SessionActive = _phase != SessionPhase.Idle };
            }
            else if (isDraftModeToggle)
            {
                if (!commitMutation)
                {
                    return new HostReply { EatKey = true, SessionActive = _phase != SessionPhase.Idle };
                }

                _isPersistentDraftMode = !_isPersistentDraftMode;
                if (_isPersistentDraftMode) _isEnToZhInputMode = false;
                _lastIdleKeyWasDigit = false;
                LogLocked($"Toggled persistent draft mode -> {_isPersistentDraftMode}");
                toast = _isPersistentDraftMode
                    ? ("模式 · 整句译英草稿模式", "草稿", "中文与标点将累积在草稿区，按 Tab 整句译英后空格上屏（Ctrl+Shift+E 退出）")
                    : ("模式 · 默认中文输入模式", "中", "按空格 / 1–5 直接上屏中文，按 Tab 译英后空格上屏（Ctrl+Shift+E 切草稿模式）");
                toastX = _caretX;
                toastY = _caretY;
                toastH = _caretHeight;
                shouldNotify = _phase != SessionPhase.Idle;
                reply = new HostReply { EatKey = true, SessionActive = _phase != SessionPhase.Idle };
            }
            else if (isEnToZhModeToggle)
            {
                if (!commitMutation)
                {
                    return new HostReply { EatKey = true, SessionActive = _phase != SessionPhase.Idle };
                }

                _isEnToZhInputMode = !_isEnToZhInputMode;
                if (_isEnToZhInputMode) _isPersistentDraftMode = false;
                _lastIdleKeyWasDigit = false;
                ResetSessionToIdleLocked();
                LogLocked($"Toggled En->Zh input mode -> {_isEnToZhInputMode}");
                toast = _isEnToZhInputMode
                    ? ("模式 · 英译中模式", "EN→ZH", "输入英文句子，按 Tab 译为中文预览，按空格上屏中文（Ctrl+Shift+Q 退出）")
                    : ("模式 · 默认中文输入模式", "中", "按空格 / 1–5 直接上屏中文，按 Tab 译英后空格上屏（Ctrl+Shift+Q 进英译中）");
                toastX = _caretX;
                toastY = _caretY;
                toastH = _caretHeight;
                shouldNotify = true;
                reply = new HostReply { EatKey = true, SessionActive = false };
            }
            else if (isTraditionalToggle)
            {
                if (!commitMutation)
                {
                    return new HostReply { EatKey = true, SessionActive = _phase != SessionPhase.Idle };
                }

                _isTraditionalChinese = !_isTraditionalChinese;
                _lastIdleKeyWasDigit = false;
                LogLocked($"Toggled Traditional Chinese -> {_isTraditionalChinese}");
                toast = _isTraditionalChinese
                    ? ("字形 · 繁体中文模式", "繁", "中文输出与译文将自动转为繁体中文（Ctrl+Shift+F 切回简体）")
                    : ("字形 · 简体中文模式", "简", "已恢复简体中文输出（Ctrl+Shift+F 切换繁体）");
                toastX = _caretX;
                toastY = _caretY;
                toastH = _caretHeight;
                shouldNotify = _phase != SessionPhase.Idle;
                reply = new HostReply { EatKey = true, SessionActive = _phase != SessionPhase.Idle };
            }
            else if (_isEnglishDirectMode)
            {
                // English direct mode: pass ALL normal keys straight through to target application!
                return new HostReply { EatKey = false, SessionActive = false };
            }
            else
            {
                bool isDirectChineseCommit = MatchesDirectChineseShortcut(req);
                bool isTriggerTranslate = MatchesTranslateShortcut(req);
                if (isTriggerTranslate)
                {
                    // Translate shortcut takes priority if user configured the same combo
                    isDirectChineseCommit = false;
                }
                bool isPlainLowerLetter = !req.Ctrl && !req.Alt && !req.Shift && req.VkCode >= VK_A && req.VkCode <= VK_Z;
                bool isAnyLetter = !req.Ctrl && !req.Alt && req.VkCode >= VK_A && req.VkCode <= VK_Z;
                int maxCandDigits = Math.Clamp(_settingsAccessor?.Invoke().CandidatePageSize ?? 5, 5, 9);
                bool isDigitSelect = !req.Ctrl && !req.Alt && !req.Shift && req.VkCode >= (VK_0 + 1) && req.VkCode <= (VK_0 + (uint)maxCandDigits);
                bool isIdleDigit = !req.Ctrl && !req.Alt && !req.Shift &&
                    ((req.VkCode >= VK_0 && req.VkCode <= VK_9) || (req.VkCode >= VK_NUMPAD0 && req.VkCode <= VK_NUMPAD9));
                bool isNavigationKey = !req.Ctrl && !req.Alt &&
                    (req.VkCode == VK_UP || req.VkCode == VK_DOWN || req.VkCode == VK_LEFT || req.VkCode == VK_RIGHT ||
                     req.VkCode == VK_PRIOR || req.VkCode == VK_NEXT);
                string? symbolText = (!req.Ctrl && !req.Alt) ? MapSymbolKey(req.VkCode, req.Shift, commitMutation && _phase != SessionPhase.Idle) : null;

                // When Idle: capture plain lowercase letters to start Pinyin composing (Shift+A passes through as uppercase 'A'!),
                // or in EnToZh input mode capture any English letter to start English draft composing.
                if (_phase == SessionPhase.Idle)
                {
                    bool isEnToZhDigitStart = _isEnToZhInputMode && !req.Ctrl && !req.Alt && !req.Shift &&
                        req.VkCode >= VK_0 && req.VkCode <= VK_9;
                    if (_isEnToZhInputMode && (isAnyLetter || isEnToZhDigitStart))
                    {
                        if (!commitMutation)
                        {
                            return new HostReply { EatKey = true, SessionActive = true };
                        }

                        _lastIdleKeyWasDigit = false;
                        char ch = isAnyLetter
                            ? (char)(((req.Shift ^ req.CapsLock) ? 'A' : 'a') + (req.VkCode - VK_A))
                            : (char)('0' + (req.VkCode - VK_0));
                        _chineseDraft = ch.ToString();
                        _activeDirection = TranslationDirection.EnToZh;
                        _phase = SessionPhase.Composing;
                        _statusMessage = "英译中输入 · 按 Tab 译为中文 · Shift+Enter 原样上屏英文";
                        shouldNotify = true;
                        reply = new HostReply { EatKey = true, SessionActive = true };
                    }
                    else if (!_isEnToZhInputMode && isPlainLowerLetter)
                    {
                        if (!commitMutation)
                        {
                            return new HostReply { EatKey = true, SessionActive = true };
                        }

                        _lastIdleKeyWasDigit = false;
                        char ch = (char)('a' + (req.VkCode - VK_A));
                        _inputEngine.FeedAsciiLetter(ch);
                        _selectedCandidateIndex = 0;
                        _isTranslationDraftMode = false;
                        _phase = SessionPhase.Composing;
                        _statusMessage = _isPersistentDraftMode
                            ? "整句草稿模式 · 空格选词入草稿 · Tab 整句译英 · Ctrl+Shift+E 退出"
                            : "空格/1-5 上屏中文 · Enter 上屏拼音 · Tab 译英";
                        shouldNotify = true;
                        reply = new HostReply { EatKey = true, SessionActive = true };
                    }
                    else
                    {
                        // Smart half-width '.' or ':' immediately after a digit (e.g., 3.14, 19:30)
                        bool isSmartHalfWidthAfterDigit = _lastIdleKeyWasDigit && !req.Ctrl && !req.Alt &&
                            ((!req.Shift && req.VkCode == VK_OEM_PERIOD) || (req.Shift && req.VkCode == VK_OEM_1));

                        if (isSmartHalfWidthAfterDigit)
                        {
                            if (commitMutation) _lastIdleKeyWasDigit = false;
                            return new HostReply { EatKey = false, SessionActive = false };
                        }

                        string? idlePunct = (!req.Ctrl && !req.Alt && !_isHalfWidthPunctuation)
                            ? MapIdleChinesePunctuation(req.VkCode, req.Shift, commitMutation)
                            : null;
                        if (idlePunct == null)
                        {
                            if (commitMutation)
                            {
                                _lastIdleKeyWasDigit = isIdleDigit;
                            }
                            return new HostReply { EatKey = false, SessionActive = false };
                        }

                        if (!commitMutation)
                        {
                            return new HostReply { EatKey = true, SessionActive = false };
                        }

                        _lastIdleKeyWasDigit = false;
                        long reqId = ++_nextRequestId;
                        _lastCommittedRequestId = reqId;
                        reply = new HostReply
                        {
                            EatKey = true,
                            ShouldCommit = true,
                            SessionActive = false,
                            RequestId = reqId,
                            ContextVersion = req.ContextVersion,
                            CommitText = idlePunct
                        };
                    }
                }
                else
                {
                    // Active session: decide whether to eat the key
                    bool isCycleCodeNaming = req.Ctrl && !req.Alt && !req.Shift && req.VkCode == VK_K &&
                                             _phase == SessionPhase.PreviewReady &&
                                             _activeDirection == TranslationDirection.ZhToEn;
                    bool isVModeKey = (!string.IsNullOrEmpty(_vModeBuffer) ||
                                       string.Equals(_inputEngine.PinyinBuffer, "v", StringComparison.OrdinalIgnoreCase)) &&
                                      !req.Ctrl && !req.Alt &&
                                      MapAsciiSymbolKey(req.VkCode, req.Shift) is { Length: 1 } vm &&
                                      IsVModeExpressionChar(vm[0]);
                    bool shouldEat =
                        isDirectChineseCommit ||
                        isTriggerTranslate ||
                        isCycleCodeNaming ||
                        isAnyLetter ||
                        isDigitSelect ||
                        isNavigationKey ||
                        isVModeKey ||
                        symbolText != null ||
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

                    _lastIdleKeyWasDigit = false;
                    if (isCycleCodeNaming)
                    {
                        shouldNotify = TryCycleCodeNamingLocked();
                        reply = new HostReply { EatKey = true, SessionActive = true };
                    }
                    else
                    {
                        reply = ProcessActiveKeyMutationLocked(req, isDirectChineseCommit, isAnyLetter, isDigitSelect, isNavigationKey, symbolText, isTriggerTranslate);
                        shouldNotify = true;
                    }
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
        else if (toast.HasValue)
        {
            StatusToastRequested?.Invoke(toast.Value.Title, toast.Value.Badge, toast.Value.Detail, toastX, toastY, toastH);
        }

        return reply;
    }

    private HostReply ProcessActiveKeyMutationLocked(
        TsfRequest req,
        bool isDirectChineseCommit,
        bool isLetter,
        bool isDigit1To5,
        bool isNavigationKey,
        string? symbolText,
        bool isTriggerTranslate)
    {
        // 0. Direct raw Chinese commit (user-configurable shortcut, default Shift + Enter)
        if (isDirectChineseCommit)
        {
            FinalizePinyinBufferToDraftLocked();

            if (!string.IsNullOrEmpty(_chineseDraft))
            {
                return CommitTextAndResetLocked(FormatChineseCommitLocked(_chineseDraft), "Direct Chinese commit");
            }

            ResetSessionToIdleLocked();
            return new HostReply { EatKey = true, SessionActive = false };
        }

        // 1. Escape: step-back cancellation (never loses draft on first Esc from preview/translating/error)
        if (req.VkCode == VK_ESCAPE)
        {
            CancelCurrentStepLocked();
            return new HostReply { EatKey = true, SessionActive = _phase != SessionPhase.Idle };
        }

        // 2. Trigger translation (default Tab or Ctrl+Enter, or custom shortcut)
        if (isTriggerTranslate)
        {
            FinalizePinyinBufferToDraftLocked();

            if (!string.IsNullOrEmpty(_chineseDraft))
            {
                _isTranslationDraftMode = true;
                StartTranslationLocked();
            }
            else
            {
                _statusMessage = "请先输入中文再触发翻译";
            }

            return new HostReply { EatKey = true, SessionActive = true };
        }

        // 3. Space or Enter while in translation preview / context invalidated / error / translating
        bool isConfirmKey = req.VkCode == VK_SPACE || (req.VkCode == VK_RETURN && !req.Ctrl);
        if (isConfirmKey && _phase is SessionPhase.PreviewReady or SessionPhase.ContextInvalidated or SessionPhase.Error or SessionPhase.Translating)
        {
            if (_phase == SessionPhase.PreviewReady && !string.IsNullOrEmpty(_englishPreview))
            {
                // Hard guard: verify contextVersion + Hwnd and single-commit lock
                if (!IsBoundContextMatchLocked(_currentContextVersion, _currentHwnd))
                {
                    _phase = SessionPhase.ContextInvalidated;
                    _statusMessage = "输入上下文已变化，请再次按 空格 或 Enter 确认在当前位置上屏";
                    return new HostReply { EatKey = true, SessionActive = true };
                }

                if (_activeRequestId > 0 && _activeRequestId != _lastCommittedRequestId)
                {
                    long reqId = _activeRequestId;
                    long ctxVer = _currentContextVersion;
                    string src = _chineseDraft;
                    string textToCommit = FormatCommitTextLocked(_englishPreview);
                    var dir = _activeDirection;
                    bool isWord = !string.IsNullOrEmpty(_dictionaryHint);
                    _lastCommittedRequestId = reqId;
                    LogLocked($"Commit confirmed req#{reqId} ctx=v{ctxVer} len={textToCommit.Length}");
                    ResetSessionToIdleLocked();
                    TranslationCommitted?.Invoke(src, textToCommit, dir, isWord);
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

                // Duplicate confirm ignored cleanly
                return new HostReply { EatKey = true, SessionActive = _phase != SessionPhase.Idle };
            }

            if (_phase == SessionPhase.ContextInvalidated)
            {
                // Explicit user re-confirmation binds to the new context + Hwnd; next Space/Enter commits.
                _boundContextVersion = _currentContextVersion;
                _boundHwnd = _currentHwnd;
                _phase = SessionPhase.PreviewReady;
                _statusMessage = "已重新绑定当前输入位置，再次按 空格 或 Enter 确认上屏";
                LogLocked($"Context re-bound to v{_boundContextVersion} hwnd=0x{_boundHwnd:X}.");
                return new HostReply { EatKey = true, SessionActive = true };
            }

            if (_phase == SessionPhase.Error && !string.IsNullOrEmpty(_chineseDraft))
            {
                StartTranslationLocked();
                return new HostReply { EatKey = true, SessionActive = true };
            }

            // Translating: eat Space/Enter to prevent premature leak while waiting for translation
            return new HostReply { EatKey = true, SessionActive = true };
        }

        // 3b. Active 'v' mode (inline calculator & Chinese number/RMB uppercase)
        if (!string.IsNullOrEmpty(_vModeBuffer))
        {
            if (req.VkCode == VK_RETURN && !req.Ctrl)
            {
                string rawExpr = _vModeBuffer.Length > 1 ? _vModeBuffer[1..] : _vModeBuffer;
                _vModeBuffer = string.Empty;
                if (!IsDraftAccumulationActiveLocked())
                {
                    return CommitTextAndResetLocked(_chineseDraft + rawExpr, "v-mode raw commit");
                }
                _chineseDraft += rawExpr;
                return new HostReply { EatKey = true, SessionActive = true };
            }

            if (req.VkCode == VK_BACK)
            {
                _vModeBuffer = _vModeBuffer.Length > 2 ? _vModeBuffer[..^1] : string.Empty;
                _selectedCandidateIndex = 0;
                if (string.IsNullOrEmpty(_vModeBuffer) && string.IsNullOrEmpty(_chineseDraft))
                {
                    ResetSessionToIdleLocked();
                    return new HostReply { EatKey = true, SessionActive = false };
                }
                return new HostReply { EatKey = true, SessionActive = true };
            }

            if (isNavigationKey)
            {
                int vCount = GetEffectiveCandidatesLocked().Count;
                if (vCount > 0)
                {
                    if (req.VkCode is VK_DOWN or VK_RIGHT)
                        _selectedCandidateIndex = (_selectedCandidateIndex + 1) % vCount;
                    else if (req.VkCode is VK_UP or VK_LEFT)
                        _selectedCandidateIndex = (_selectedCandidateIndex - 1 + vCount) % vCount;
                }
                return new HostReply { EatKey = true, SessionActive = true };
            }

            if (req.VkCode == VK_SPACE)
            {
                var vCands = GetEffectiveCandidatesLocked();
                int idx = vCands.Count > 0 ? Math.Clamp(_selectedCandidateIndex, 0, vCands.Count - 1) : 0;
                string? selected = SelectEffectiveCandidateLocked(idx);
                _selectedCandidateIndex = 0;
                if (!string.IsNullOrEmpty(selected))
                {
                    _chineseDraft += selected;
                }
                if (!IsDraftAccumulationActiveLocked())
                {
                    if (!string.IsNullOrEmpty(_chineseDraft))
                    {
                        return CommitTextAndResetLocked(FormatChineseCommitLocked(_chineseDraft), "v-mode candidate commit");
                    }
                    ResetSessionToIdleLocked();
                    return new HostReply { EatKey = true, SessionActive = false };
                }
                return new HostReply { EatKey = true, SessionActive = true };
            }

            string? vChar = MapAsciiSymbolKey(req.VkCode, req.Shift);
            if (!string.IsNullOrEmpty(vChar) && IsVModeExpressionChar(vChar[0]))
            {
                if (_vModeBuffer.Length < 64)
                {
                    _vModeBuffer += vChar[0];
                    _selectedCandidateIndex = 0;
                }
                return new HostReply { EatKey = true, SessionActive = true };
            }

            return new HostReply { EatKey = true, SessionActive = true };
        }

        // Transition into 'v' mode when PinyinBuffer == "v" and user types a digit 0-9 or '('
        if (!_isEnToZhInputMode &&
            string.Equals(_inputEngine.PinyinBuffer, "v", StringComparison.OrdinalIgnoreCase))
        {
            string? triggerChar = MapAsciiSymbolKey(req.VkCode, req.Shift);
            if (!string.IsNullOrEmpty(triggerChar) && (char.IsAsciiDigit(triggerChar[0]) || triggerChar[0] == '('))
            {
                _vModeBuffer = "v" + triggerChar[0];
                _inputEngine.Clear();
                _selectedCandidateIndex = 0;
                _phase = SessionPhase.Composing;
                _statusMessage = "v 模式（计算器 / 中文大写数字）· 方向键切换 · 空格上屏 · Enter 上屏原式";
                return new HostReply { EatKey = true, SessionActive = true };
            }
        }

        // 4. Enter key in Composing mode
        if (req.VkCode == VK_RETURN && !req.Ctrl)
        {
            if (_isEnToZhInputMode)
            {
                if (!string.IsNullOrEmpty(_chineseDraft))
                {
                    StartTranslationLocked();
                }
                return new HostReply { EatKey = true, SessionActive = true };
            }

            if (!IsDraftAccumulationActiveLocked())
            {
                // Mainland China IME behavior: Enter commits raw English/pinyin letters immediately
                string raw = _chineseDraft + _inputEngine.PinyinBuffer;
                if (!string.IsNullOrEmpty(raw))
                {
                    return CommitTextAndResetLocked(raw, "Enter raw pinyin commit");
                }
                ResetSessionToIdleLocked();
                return new HostReply { EatKey = true, SessionActive = false };
            }

            // In translation draft mode: Enter appends raw pinyin to draft, or triggers translation if pinyin is empty
            if (!string.IsNullOrEmpty(_inputEngine.PinyinBuffer))
            {
                _chineseDraft += _inputEngine.PinyinBuffer;
                _inputEngine.Clear();
                _selectedCandidateIndex = 0;
                _statusMessage = "已加入草稿 · 按 Tab 或 Ctrl+Enter 翻译";
            }
            else if (!string.IsNullOrEmpty(_chineseDraft))
            {
                StartTranslationLocked();
            }

            return new HostReply { EatKey = true, SessionActive = true };
        }

        // 4b. Candidate navigation (Up/Down/Left/Right) and paging (PageUp/PageDown)
        if (isNavigationKey)
        {
            if (_phase == SessionPhase.Composing && !string.IsNullOrEmpty(_inputEngine.PinyinBuffer))
            {
                int count = GetEffectiveCandidatesLocked().Count;
                bool verticalLayout = _settingsAccessor?.Invoke().VerticalCandidateLayout ?? false;
                if (req.VkCode == VK_NEXT || (verticalLayout && req.VkCode == VK_RIGHT))
                {
                    _inputEngine.PageNext();
                    _selectedCandidateIndex = 0;
                }
                else if (req.VkCode == VK_PRIOR || (verticalLayout && req.VkCode == VK_LEFT))
                {
                    _inputEngine.PagePrev();
                    _selectedCandidateIndex = 0;
                }
                else if (req.VkCode == VK_DOWN || req.VkCode == VK_RIGHT)
                {
                    if (count > 0)
                    {
                        if (_selectedCandidateIndex + 1 < count)
                        {
                            _selectedCandidateIndex++;
                        }
                        else if (_inputEngine.PageNext())
                        {
                            _selectedCandidateIndex = 0;
                        }
                    }
                }
                else if (req.VkCode == VK_UP || req.VkCode == VK_LEFT)
                {
                    if (_selectedCandidateIndex > 0)
                    {
                        _selectedCandidateIndex--;
                    }
                    else if (_inputEngine.PagePrev())
                    {
                        int newCount = _inputEngine.Candidates.Count;
                        _selectedCandidateIndex = newCount > 0 ? newCount - 1 : 0;
                    }
                }
            }
            return new HostReply { EatKey = true, SessionActive = true };
        }

        // 5. Backspace
        if (req.VkCode == VK_BACK)
        {
            InvalidateInFlightTranslationLocked();
            _englishPreview = string.Empty;
            _dictionaryHint = string.Empty;
            _selectedCandidateIndex = 0;

            if (_inputEngine.Backspace())
            {
                _phase = (string.IsNullOrEmpty(_inputEngine.PinyinBuffer) && string.IsNullOrEmpty(_chineseDraft))
                    ? SessionPhase.Idle
                    : SessionPhase.Composing;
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

            if (_phase == SessionPhase.Idle)
            {
                _isTranslationDraftMode = false;
                _statusMessage = string.Empty;
            }
            else
            {
                _statusMessage = IsDraftAccumulationActiveLocked()
                    ? "编辑中文草稿 · Tab/Ctrl+Enter 翻译 · Shift+Enter 上屏中文"
                    : "空格/1-5 上屏中文 · Enter 上屏拼音 · Tab 译英";
            }
            return new HostReply { EatKey = true, SessionActive = _phase != SessionPhase.Idle };
        }

        // 6. Space or 1-5 candidate selection in Composing mode
        if (req.VkCode == VK_SPACE || (isDigit1To5 && !string.IsNullOrEmpty(_inputEngine.PinyinBuffer)))
        {
            if (_isEnToZhInputMode && req.VkCode == VK_SPACE)
            {
                InvalidateInFlightTranslationLocked();
                _englishPreview = string.Empty;
                _dictionaryHint = string.Empty;
                _chineseDraft += " ";
                _phase = SessionPhase.Composing;
                _statusMessage = "英译中输入 · 按 Tab 译为中文 · Shift+Enter 原样上屏英文";
                return new HostReply { EatKey = true, SessionActive = true };
            }

            if (!string.IsNullOrEmpty(_inputEngine.PinyinBuffer))
            {
                var effCands = GetEffectiveCandidatesLocked();
                int candCount = effCands.Count;
                int idx = req.VkCode == VK_SPACE
                    ? Math.Clamp(_selectedCandidateIndex, 0, Math.Max(0, candCount - 1))
                    : (int)(req.VkCode - VK_0 - 1);
                var selected = SelectEffectiveCandidateLocked(idx);
                _selectedCandidateIndex = 0;
                if (!string.IsNullOrEmpty(selected))
                {
                    InvalidateInFlightTranslationLocked();
                    _englishPreview = string.Empty;
                    _dictionaryHint = string.Empty;
                    _chineseDraft += selected;
                }

                // Default Mainland China IME behavior: commit Chinese immediately once pinyin buffer is consumed!
                if (!IsDraftAccumulationActiveLocked() && string.IsNullOrEmpty(_inputEngine.PinyinBuffer))
                {
                    if (!string.IsNullOrEmpty(_chineseDraft))
                    {
                        return CommitTextAndResetLocked(FormatChineseCommitLocked(_chineseDraft), "Chinese candidate commit");
                    }
                    ResetSessionToIdleLocked();
                    return new HostReply { EatKey = true, SessionActive = false };
                }

                _phase = SessionPhase.Composing;
                _statusMessage = IsDraftAccumulationActiveLocked()
                    ? "已加入中文草稿 · 继续输入或按 Tab / Ctrl+Enter 翻译"
                    : "继续选词 · 空格/1-5 上屏中文 · Tab 译英";
            }
            else if (req.VkCode == VK_SPACE && _phase == SessionPhase.Composing)
            {
                _statusMessage = "按 Tab 或 Ctrl+Enter 翻译为英文 · Shift+Enter 直接上屏中文";
            }

            return new HostReply { EatKey = true, SessionActive = true };
        }

        // 7. Symbols / Punctuation / Digits while session is active
        if (symbolText != null)
        {
            if (_isEnToZhInputMode)
            {
                string? asciiSym = MapAsciiSymbolKey(req.VkCode, req.Shift);
                if (asciiSym != null)
                {
                    InvalidateInFlightTranslationLocked();
                    _englishPreview = string.Empty;
                    _dictionaryHint = string.Empty;
                    _chineseDraft += asciiSym;
                    _phase = SessionPhase.Composing;
                    _statusMessage = "英译中输入 · 按 Tab 译为中文 · Shift+Enter 原样上屏英文";
                }
                return new HostReply { EatKey = true, SessionActive = true };
            }

            // While typing Pinyin with real Chinese candidates, '=' and '-' (plus optional ',' and '.') flip candidate pages
            var activeCands = !string.IsNullOrEmpty(_inputEngine.PinyinBuffer) ? GetEffectiveCandidatesLocked() : [];
            bool hasChineseCandidates = activeCands.Any(c => c.Text.Any(ch => ch >= 0x4E00 && ch <= 0x9FFF));
            bool allowCommaPeriodPaging = _settingsAccessor?.Invoke().EnableCommaPeriodPaging ?? false;
            if (hasChineseCandidates && !req.Shift)
            {
                if (req.VkCode == VK_OEM_PLUS || (allowCommaPeriodPaging && req.VkCode == VK_OEM_PERIOD))
                {
                    _inputEngine.PageNext();
                    _selectedCandidateIndex = 0;
                    return new HostReply { EatKey = true, SessionActive = true };
                }
                if (req.VkCode == VK_OEM_MINUS || (allowCommaPeriodPaging && req.VkCode == VK_OEM_COMMA))
                {
                    _inputEngine.PagePrev();
                    _selectedCandidateIndex = 0;
                    return new HostReply { EatKey = true, SessionActive = true };
                }

                // 以词定字: '[' commits 1st character of highlighted candidate, ']' commits last character
                if ((req.VkCode == VK_OEM_4 || req.VkCode == VK_OEM_6) && activeCands.Count > 0)
                {
                    int candIdx = Math.Clamp(_selectedCandidateIndex, 0, activeCands.Count - 1);
                    string word = activeCands[candIdx].Text;
                    string? pickedChar = ExtractSingleCharFromWord(word, first: req.VkCode == VK_OEM_4);
                    if (!string.IsNullOrEmpty(pickedChar))
                    {
                        _inputEngine.Clear();
                        _selectedCandidateIndex = 0;
                        InvalidateInFlightTranslationLocked();
                        _englishPreview = string.Empty;
                        _dictionaryHint = string.Empty;
                        _chineseDraft += pickedChar;

                        if (!IsDraftAccumulationActiveLocked())
                        {
                            return CommitTextAndResetLocked(FormatChineseCommitLocked(_chineseDraft), "Select-char-from-word commit");
                        }

                        _phase = SessionPhase.Composing;
                        _statusMessage = "已取单字加入草稿 · Tab或Ctrl+Enter翻译";
                        return new HostReply { EatKey = true, SessionActive = true };
                    }
                }
            }

            // If user typed raw English letters with 0 Chinese candidates (e.g. "github"), keep ASCII punctuation (e.g. "github.")
            string effectiveSymbol = symbolText;
            if (!string.IsNullOrEmpty(_inputEngine.PinyinBuffer) && !hasChineseCandidates)
            {
                string? asciiSym = MapAsciiSymbolKey(req.VkCode, req.Shift);
                if (!string.IsNullOrEmpty(asciiSym))
                {
                    effectiveSymbol = asciiSym;
                }
            }

            if (!string.IsNullOrEmpty(_inputEngine.PinyinBuffer))
            {
                FinalizePinyinBufferToDraftLocked();
            }

            InvalidateInFlightTranslationLocked();
            _englishPreview = string.Empty;
            _chineseDraft += effectiveSymbol;

            // Default Mainland China IME behavior: typing punctuation while composing commits Chinese + punctuation immediately!
            if (!IsDraftAccumulationActiveLocked())
            {
                return CommitTextAndResetLocked(FormatChineseCommitLocked(_chineseDraft), "Chinese + punctuation commit");
            }

            _phase = SessionPhase.Composing;
            _statusMessage = "已加入草稿（Backspace 可直接删除）· Tab或Ctrl+Enter翻译";
            return new HostReply { EatKey = true, SessionActive = true };
        }

        // 8. Typing ASCII letters while active -> continue Pinyin / edit Chinese or English draft
        if (isLetter)
        {
            InvalidateInFlightTranslationLocked();
            _englishPreview = string.Empty;
            _dictionaryHint = string.Empty;
            if (_isEnToZhInputMode)
            {
                char ch = (char)(((req.Shift ^ req.CapsLock) ? 'A' : 'a') + (req.VkCode - VK_A));
                _chineseDraft += ch;
                _phase = SessionPhase.Composing;
                _statusMessage = "英译中输入 · 按 Tab 译为中文 · Shift+Enter 原样上屏英文";
                return new HostReply { EatKey = true, SessionActive = true };
            }

            char lower = (char)('a' + (req.VkCode - VK_A));
            _inputEngine.FeedAsciiLetter(lower);
            _selectedCandidateIndex = 0;
            _phase = SessionPhase.Composing;
            _statusMessage = IsDraftAccumulationActiveLocked()
                ? "继续编辑中文草稿 · Tab/Ctrl+Enter 翻译"
                : "空格/1-5 上屏中文 · Enter 上屏拼音 · Tab 译英";
            return new HostReply { EatKey = true, SessionActive = true };
        }

        return new HostReply { EatKey = true, SessionActive = true };
    }

    private static string? ExtractSingleCharFromWord(string word, bool first)
    {
        if (string.IsNullOrEmpty(word)) return null;
        var si = new System.Globalization.StringInfo(word);
        if (si.LengthInTextElements == 0) return null;
        return si.SubstringByTextElements(first ? 0 : si.LengthInTextElements - 1, 1);
    }

    private void FinalizePinyinBufferToDraftLocked()
    {
        int guard = 0;
        while (!string.IsNullOrEmpty(_inputEngine.PinyinBuffer) && guard++ < 20)
        {
            string before = _inputEngine.PinyinBuffer;
            var first = _inputEngine.SelectCandidate(0);
            if (!string.IsNullOrEmpty(first))
            {
                _chineseDraft += first;
            }
            if (_inputEngine.PinyinBuffer == before)
            {
                _chineseDraft += _inputEngine.PinyinBuffer;
                _inputEngine.Clear();
                break;
            }
        }
    }

    private HostReply CommitTextAndResetLocked(string text, string logPrefix)
    {
        long reqId = ++_nextRequestId;
        long ctxVer = _currentContextVersion;
        _lastCommittedRequestId = reqId;
        LogLocked($"{logPrefix} req#{reqId} ctx=v{ctxVer} len={text.Length}");
        ResetSessionToIdleLocked();
        return new HostReply
        {
            EatKey = true,
            ShouldCommit = true,
            SessionActive = false,
            RequestId = reqId,
            ContextVersion = ctxVer,
            CommitText = text
        };
    }

    private static string RemoveLastTextElement(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        int[] indices = StringInfo.ParseCombiningCharacters(text);
        return indices.Length <= 1 ? string.Empty : text[..indices[^1]];
    }

    private string? MapIdleChinesePunctuation(uint vk, bool shift, bool toggleQuote)
    {
        if (vk >= VK_0 && vk <= VK_9)
        {
            if (!shift) return null;
            return (vk - VK_0) switch
            {
                0 => "）",
                1 => "！",
                4 => "￥",
                6 => "……",
                9 => "（",
                _ => null
            };
        }

        return vk switch
        {
            VK_OEM_COMMA => shift ? "《" : "，",
            VK_OEM_PERIOD => shift ? "》" : "。",
            VK_OEM_2 => shift ? "？" : null,
            VK_OEM_1 => shift ? "：" : "；",
            VK_OEM_7 => GetChineseQuote(shift, toggleQuote),
            VK_OEM_4 => shift ? null : "【",
            VK_OEM_6 => shift ? null : "】",
            VK_OEM_5 => shift ? null : "、",
            VK_OEM_MINUS => shift ? "——" : null,
            _ => null
        };
    }

    private string GetChineseQuote(bool isDouble, bool toggle)
    {
        if (isDouble)
        {
            string q = _nextOpenDoubleQuote ? "“" : "”";
            if (toggle) _nextOpenDoubleQuote = !_nextOpenDoubleQuote;
            return q;
        }
        else
        {
            string q = _nextOpenSingleQuote ? "‘" : "’";
            if (toggle) _nextOpenSingleQuote = !_nextOpenSingleQuote;
            return q;
        }
    }

    private string? MapSymbolKey(uint vk, bool shift, bool toggleQuote)
    {
        if (vk >= VK_0 && vk <= VK_9)
        {
            if (shift)
            {
                if (_isHalfWidthPunctuation)
                {
                    return (vk - VK_0) switch
                    {
                        0 => ")",
                        1 => "!",
                        2 => "@",
                        3 => "#",
                        4 => "$",
                        5 => "%",
                        6 => "^",
                        7 => "&",
                        8 => "*",
                        9 => "(",
                        _ => null
                    };
                }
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

        // Numpad digits & operators must never leak out of an active composing session
        if (vk >= VK_NUMPAD0 && vk <= VK_NUMPAD9)
        {
            return ((char)('0' + (vk - VK_NUMPAD0))).ToString();
        }
        if (vk is VK_DECIMAL or VK_ADD or VK_SUBTRACT or VK_MULTIPLY or VK_DIVIDE)
        {
            return vk switch
            {
                VK_DECIMAL => ".",
                VK_ADD => "+",
                VK_SUBTRACT => "-",
                VK_MULTIPLY => "*",
                VK_DIVIDE => "/",
                _ => null
            };
        }

        if (_isHalfWidthPunctuation)
        {
            return vk switch
            {
                VK_OEM_COMMA => shift ? "<" : ",",
                VK_OEM_PERIOD => shift ? ">" : ".",
                VK_OEM_2 => shift ? "?" : "/",
                VK_OEM_1 => shift ? ":" : ";",
                VK_OEM_7 => shift ? "\"" : "'",
                VK_OEM_4 => shift ? "{" : "[",
                VK_OEM_6 => shift ? "}" : "]",
                VK_OEM_5 => shift ? "|" : "\\",
                VK_OEM_MINUS => shift ? "_" : "-",
                VK_OEM_PLUS => shift ? "+" : "=",
                VK_OEM_3 => shift ? "~" : "`",
                _ => null
            };
        }

        return vk switch
        {
            VK_OEM_COMMA => shift ? "《" : "，",
            VK_OEM_PERIOD => shift ? "》" : "。",
            VK_OEM_2 => shift ? "？" : "/",
            VK_OEM_1 => shift ? "：" : "；",
            VK_OEM_7 => GetChineseQuote(shift, toggleQuote),
            VK_OEM_4 => shift ? "{" : "【",
            VK_OEM_6 => shift ? "}" : "】",
            VK_OEM_5 => shift ? "|" : "、",
            VK_OEM_MINUS => shift ? "——" : "-",
            VK_OEM_PLUS => shift ? "+" : "=",
            VK_OEM_3 => shift ? "~" : "`",
            _ => null
        };
    }

    private static string? MapAsciiSymbolKey(uint vk, bool shift)
    {
        if (vk >= VK_0 && vk <= VK_9)
        {
            if (shift)
            {
                return (vk - VK_0) switch
                {
                    0 => ")",
                    1 => "!",
                    2 => "@",
                    3 => "#",
                    4 => "$",
                    5 => "%",
                    6 => "^",
                    7 => "&",
                    8 => "*",
                    9 => "(",
                    _ => null
                };
            }
            return ((char)('0' + (vk - VK_0))).ToString();
        }

        if (vk >= VK_NUMPAD0 && vk <= VK_NUMPAD9)
        {
            return ((char)('0' + (vk - VK_NUMPAD0))).ToString();
        }

        return vk switch
        {
            VK_DECIMAL => ".",
            VK_ADD => "+",
            VK_SUBTRACT => "-",
            VK_MULTIPLY => "*",
            VK_DIVIDE => "/",
            VK_OEM_COMMA => shift ? "<" : ",",
            VK_OEM_PERIOD => shift ? ">" : ".",
            VK_OEM_2 => shift ? "?" : "/",
            VK_OEM_1 => shift ? ":" : ";",
            VK_OEM_7 => shift ? "\"" : "'",
            VK_OEM_4 => shift ? "{" : "[",
            VK_OEM_6 => shift ? "}" : "]",
            VK_OEM_5 => shift ? "|" : "\\",
            VK_OEM_MINUS => shift ? "_" : "-",
            VK_OEM_PLUS => shift ? "+" : "=",
            VK_OEM_3 => shift ? "~" : "`",
            _ => null
        };
    }

    private static bool IsVModeExpressionChar(char c) =>
        (c >= '0' && c <= '9') || c is '+' or '-' or '*' or '/' or '(' or ')' or '.' or '^' or '%';

    private static bool LooksLikePureEnglish(string text)
    {
        bool hasAsciiLetter = false;
        foreach (char c in text)
        {
            if (c >= 0x4E00 && c <= 0x9FFF) return false;
            if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')) hasAsciiLetter = true;
        }
        return hasAsciiLetter;
    }

    /// <summary>
    /// Extracts a clean, concise Chinese word/phrase from an ECDICT multi-line definition
    /// (e.g. "n. 算法；运算法则\n[计] 算法" -> "算法") for direct commit / replace.
    /// </summary>
    public static string ExtractConciseChineseFromEcdict(string ecdictTranslation)
    {
        if (string.IsNullOrWhiteSpace(ecdictTranslation)) return string.Empty;

        string firstLine = ecdictTranslation
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?.Trim() ?? string.Empty;

        // Strip leading part-of-speech prefix like "n. ", "vt. ", "adj. ", "a. "
        int dotIdx = firstLine.IndexOf('.');
        if (dotIdx > 0 && dotIdx <= 6 && firstLine[..dotIdx].All(c => char.IsAsciiLetter(c) || c == '&'))
        {
            firstLine = firstLine[(dotIdx + 1)..].Trim();
        }

        // Strip leading bracketed domain tag like "[计] "
        if (firstLine.StartsWith('['))
        {
            int close = firstLine.IndexOf(']');
            if (close > 0 && close < firstLine.Length - 1)
            {
                firstLine = firstLine[(close + 1)..].Trim();
            }
        }

        // Take first meaning before ',', '，', ';', '；'
        int sep = firstLine.IndexOfAny([',', '，', ';', '；']);
        if (sep > 0)
        {
            firstLine = firstLine[..sep].Trim();
        }

        return string.IsNullOrWhiteSpace(firstLine) ? ecdictTranslation.Trim() : firstLine;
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
        _dictionaryHint = string.Empty;

        bool allowEnToZh = _settingsAccessor?.Invoke().EnableEnToZhInputMode ?? true;
        _activeDirection = (_isEnToZhInputMode || (allowEnToZh && !SelectionTranslationService.IsPrimarilyChinese(_chineseDraft) && _chineseDraft.Any(char.IsAsciiLetter)))
            ? TranslationDirection.EnToZh
            : TranslationDirection.ZhToEn;

        string sourceText = _chineseDraft.Trim();
        bool showEcdict = _settingsAccessor?.Invoke().ShowEcdictInSingleWordTranslate ?? true;

        // Fast-path: single English word with ECDICT dictionary mode enabled -> instant offline lookup!
        if (_activeDirection == TranslationDirection.EnToZh && showEcdict && _ecdict != null)
        {
            var entry = _ecdict.LookupWord(sourceText);
            if (entry != null)
            {
                string phonetic = string.IsNullOrWhiteSpace(entry.Phonetic) ? string.Empty : $"/{entry.Phonetic}/  ";
                _dictionaryHint = $"{phonetic}{entry.Translation}".Trim();
                _englishPreview = ExtractConciseChineseFromEcdict(entry.Translation);
                _phase = SessionPhase.PreviewReady;
                _statusMessage = "词典就绪 · 按 空格 上屏简洁译词 · Esc 取消并保留原文";
                LogLocked($"Instant ECDICT En->Zh req#{reqId} word='{sourceText}' commit='{_englishPreview}'");
                return;
            }
        }

        bool isRetranslate = _phase is SessionPhase.PreviewReady or SessionPhase.Error or SessionPhase.ContextInvalidated;
        _phase = SessionPhase.Translating;
        _statusMessage = _activeDirection == TranslationDirection.EnToZh
            ? $"正在英译中 (#{reqId})… 可按 Esc 取消"
            : $"正在翻译 (#{reqId})… 可按 Esc 取消";

        var cts = new CancellationTokenSource();
        _activeCts = cts;
        var request = new TranslationRequest(reqId, sourceText, _boundContextVersion, _activeDirection, BypassCache: isRetranslate);

        LogLocked($"Start translate ({_activeDirection}) req#{reqId} ctx=v{_boundContextVersion} hwnd=0x{boundHwndSnapshot:X} draftLen={sourceText.Length}");

        _ = Task.Run(async () =>
        {
            TranslationResult result;
            try
            {
                if (_translator is IStreamingTranslationProvider streaming)
                {
                    result = await streaming.TranslateStreamingAsync(
                        request,
                        partial => OnTranslationPartial(reqId, partial),
                        cts.Token);
                }
                else
                {
                    result = await _translator.TranslateAsync(request, cts.Token);
                }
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

    private void OnTranslationPartial(long requestId, string partialText)
    {
        bool shouldNotify = false;
        lock (_sync)
        {
            if (requestId == _activeRequestId &&
                _phase == SessionPhase.Translating &&
                !string.IsNullOrWhiteSpace(partialText))
            {
                _englishPreview = partialText;
                shouldNotify = true;
            }
        }
        if (shouldNotify)
        {
            NotifySnapshot();
        }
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
                _rawEnglishPreview = result.TranslatedEnglish;
                _codeNamingStyle = CodeNamingStyle.Original;
                _englishPreview = result.TranslatedEnglish;
                _phase = SessionPhase.ContextInvalidated;
                _statusMessage = "译文已到达，但窗口/光标已变化；请按 空格/Enter 重新绑定并确认，或按 Esc 取消";
                LogLocked($"Translate arrived after context change req#{result.RequestId}");
                shouldNotify = true;
            }
            else
            {
                _rawEnglishPreview = result.TranslatedEnglish;
                _codeNamingStyle = CodeNamingStyle.Original;
                _englishPreview = result.TranslatedEnglish;
                _phase = SessionPhase.PreviewReady;
                _statusMessage = _activeDirection == TranslationDirection.ZhToEn
                    ? "预览就绪 · 空格确认 · Ctrl+K 切驼峰/下划线 · Tab 重译 · Esc 取消"
                    : "预览就绪 · 按 空格 确认上屏 · Tab 重译 · Esc 取消并保留草稿";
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
            _dictionaryHint = string.Empty;
            _phase = (!string.IsNullOrEmpty(_chineseDraft) || !string.IsNullOrEmpty(_inputEngine.PinyinBuffer))
                ? SessionPhase.Composing
                : SessionPhase.Idle;
            _isTranslationDraftMode = _phase == SessionPhase.Composing && !string.IsNullOrEmpty(_chineseDraft);
            _statusMessage = _phase == SessionPhase.Composing
                ? "已取消预览，中文草稿已保留（可继续修改、按 Tab 重译或 Shift+Enter 上屏中文）"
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
        _vModeBuffer = string.Empty;
        _isTranslationDraftMode = false;
        _selectedCandidateIndex = 0;
        _chineseDraft = string.Empty;
        _englishPreview = string.Empty;
        _rawEnglishPreview = string.Empty;
        _codeNamingStyle = CodeNamingStyle.Original;
        _dictionaryHint = string.Empty;
        _statusMessage = string.Empty;
        _activeDirection = _isEnToZhInputMode ? TranslationDirection.EnToZh : TranslationDirection.ZhToEn;
        _phase = SessionPhase.Idle;
        _boundContextVersion = 0;
        _boundHwnd = 0;
    }

    private TranslationSessionSnapshot CreateSnapshotLocked()
    {
        var cands = GetEffectiveCandidatesLocked();
        int selIdx = cands.Count > 0 ? Math.Clamp(_selectedCandidateIndex, 0, cands.Count - 1) : 0;
        return new TranslationSessionSnapshot(
            Phase: _phase,
            PinyinBuffer: !string.IsNullOrEmpty(_vModeBuffer) ? _vModeBuffer : _inputEngine.PinyinBuffer,
            Candidates: cands,
            ChineseDraft: _chineseDraft,
            EnglishPreview: _englishPreview,
            StatusMessage: _statusMessage,
            ActiveRequestId: _activeRequestId,
            CurrentContextVersion: _currentContextVersion,
            BoundContextVersion: _boundContextVersion,
            CaretX: _caretX,
            CaretY: _caretY,
            CaretHeight: _caretHeight,
            IsVisible: _phase != SessionPhase.Idle,
            SelectedCandidateIndex: selIdx,
            IsPersistentDraftMode: _isPersistentDraftMode,
            IsHalfWidthPunctuation: _isHalfWidthPunctuation,
            IsEnToZhInputMode: _isEnToZhInputMode,
            ActiveDirection: _activeDirection,
            DictionaryHint: _dictionaryHint,
            IsTraditionalChinese: _isTraditionalChinese);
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
