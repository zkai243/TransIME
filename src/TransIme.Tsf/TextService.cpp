#include "TextService.h"
#include "EditSession.h"
#include "Guid.h"

extern HINSTANCE g_hInst;
extern LONG g_dllRefCount;

namespace {

constexpr wchar_t kPollWindowClass[] = L"TransImeTsfPollWindowClass";
constexpr TF_PRESERVEDKEY kPreservedKeyShift = { VK_SHIFT, TF_MOD_ON_KEYUP };
constexpr TF_PRESERVEDKEY kPreservedKeyCtrlSpace = { VK_SPACE, TF_MOD_CONTROL };

bool IsKeyPressed(int vk) {
    return (GetKeyState(vk) & 0x8000) != 0;
}

} // namespace

TextService::TextService() {
    InterlockedIncrement(&g_dllRefCount);
}

TextService::~TextService() {
    UninitMessageWindow();
    InterlockedDecrement(&g_dllRefCount);
}

STDMETHODIMP TextService::QueryInterface(REFIID riid, void** ppvObj) {
    if (!ppvObj) return E_INVALIDARG;
    *ppvObj = nullptr;

    if (IsEqualIID(riid, IID_IUnknown) ||
        IsEqualIID(riid, IID_ITfTextInputProcessor)) {
        *ppvObj = static_cast<ITfTextInputProcessor*>(this);
    } else if (IsEqualIID(riid, IID_ITfThreadMgrEventSink)) {
        *ppvObj = static_cast<ITfThreadMgrEventSink*>(this);
    } else if (IsEqualIID(riid, IID_ITfKeyEventSink)) {
        *ppvObj = static_cast<ITfKeyEventSink*>(this);
    } else if (IsEqualIID(riid, IID_ITfTextEditSink)) {
        *ppvObj = static_cast<ITfTextEditSink*>(this);
    }

    if (*ppvObj) {
        AddRef();
        return S_OK;
    }
    return E_NOINTERFACE;
}

STDMETHODIMP_(ULONG) TextService::AddRef() {
    return static_cast<ULONG>(InterlockedIncrement(&m_refCount));
}

STDMETHODIMP_(ULONG) TextService::Release() {
    ULONG count = static_cast<ULONG>(InterlockedDecrement(&m_refCount));
    if (count == 0) {
        delete this;
    }
    return count;
}

STDMETHODIMP TextService::Activate(ITfThreadMgr* ptim, TfClientId tid) {
    if (!ptim) return E_INVALIDARG;

    m_pThreadMgr = ptim;
    m_pThreadMgr->AddRef();
    m_tfClientId = tid;

    if (!InitThreadMgrEventSink() || !InitKeyEventSink()) {
        Deactivate();
        return E_FAIL;
    }

    InitPreservedKeys();
    InitMessageWindow();

    ITfDocumentMgr* pDocMgrFocus = nullptr;
    if (SUCCEEDED(m_pThreadMgr->GetFocus(&pDocMgrFocus)) && pDocMgrFocus) {
        AdviseTextEditSink(pDocMgrFocus);
        ITfContext* pTopContext = nullptr;
        uint64_t hwnd = 0;
        if (SUCCEEDED(pDocMgrFocus->GetTop(&pTopContext)) && pTopContext) {
            hwnd = GetCurrentFocusHwnd(pTopContext);
            pTopContext->Release();
        } else {
            hwnd = reinterpret_cast<uint64_t>(GetFocus());
        }
        HostResponse resp = m_pipeClient.SendContextChanged(m_contextVersion, hwnd, "activate");
        SyncStateFromResponse(resp);
        pDocMgrFocus->Release();
    }

    return S_OK;
}

STDMETHODIMP TextService::Deactivate() {
    m_asciiMode = false;
    m_enToZhMode = false;
    m_lastKeyWasDigit = false;
    m_shiftTapCandidate = false;
    m_shiftUsedAsModifier = false;
    m_shiftDownTick = 0;
    m_lastToggleTick = 0;
    UpdatePollTimer(false);
    UninitMessageWindow();
    UnadviseTextEditSink();
    UninitPreservedKeys();
    UninitKeyEventSink();
    UninitThreadMgrEventSink();
    m_pipeClient.Close();

    if (m_pThreadMgr) {
        m_pThreadMgr->Release();
        m_pThreadMgr = nullptr;
    }
    m_tfClientId = 0;
    return S_OK;
}

bool TextService::InitThreadMgrEventSink() {
    ITfSource* pSource = nullptr;
    if (FAILED(m_pThreadMgr->QueryInterface(IID_ITfSource, reinterpret_cast<void**>(&pSource))) || !pSource) {
        return false;
    }
    HRESULT hr = pSource->AdviseSink(
        IID_ITfThreadMgrEventSink,
        static_cast<ITfThreadMgrEventSink*>(this),
        &m_threadMgrEventSinkCookie);
    pSource->Release();
    return SUCCEEDED(hr);
}

void TextService::UninitThreadMgrEventSink() {
    if (!m_pThreadMgr || m_threadMgrEventSinkCookie == TF_INVALID_COOKIE) return;
    ITfSource* pSource = nullptr;
    if (SUCCEEDED(m_pThreadMgr->QueryInterface(IID_ITfSource, reinterpret_cast<void**>(&pSource))) && pSource) {
        pSource->UnadviseSink(m_threadMgrEventSinkCookie);
        pSource->Release();
    }
    m_threadMgrEventSinkCookie = TF_INVALID_COOKIE;
}

bool TextService::InitKeyEventSink() {
    ITfKeystrokeMgr* pKeystrokeMgr = nullptr;
    if (FAILED(m_pThreadMgr->QueryInterface(IID_ITfKeystrokeMgr, reinterpret_cast<void**>(&pKeystrokeMgr))) || !pKeystrokeMgr) {
        return false;
    }
    HRESULT hr = pKeystrokeMgr->AdviseKeyEventSink(m_tfClientId, static_cast<ITfKeyEventSink*>(this), TRUE);
    pKeystrokeMgr->Release();
    return SUCCEEDED(hr);
}

void TextService::UninitKeyEventSink() {
    if (!m_pThreadMgr) return;
    ITfKeystrokeMgr* pKeystrokeMgr = nullptr;
    if (SUCCEEDED(m_pThreadMgr->QueryInterface(IID_ITfKeystrokeMgr, reinterpret_cast<void**>(&pKeystrokeMgr))) && pKeystrokeMgr) {
        pKeystrokeMgr->UnadviseKeyEventSink(m_tfClientId);
        pKeystrokeMgr->Release();
    }
}

void TextService::InitPreservedKeys() {
    if (!m_pThreadMgr) return;
    ITfKeystrokeMgr* pKeystrokeMgr = nullptr;
    if (FAILED(m_pThreadMgr->QueryInterface(IID_ITfKeystrokeMgr, reinterpret_cast<void**>(&pKeystrokeMgr))) || !pKeystrokeMgr) {
        return;
    }

    static constexpr wchar_t kShiftDesc[] = L"Toggle Chinese/English (Shift)";
    HRESULT hrShift = pKeystrokeMgr->PreserveKey(
        m_tfClientId,
        GUID_TransImePreservedKey_Shift,
        &kPreservedKeyShift,
        kShiftDesc,
        static_cast<ULONG>((sizeof(kShiftDesc) / sizeof(kShiftDesc[0])) - 1));
    m_preservedShift = SUCCEEDED(hrShift);

    static constexpr wchar_t kCtrlSpaceDesc[] = L"Toggle Chinese/English (Ctrl+Space)";
    HRESULT hrCtrlSpace = pKeystrokeMgr->PreserveKey(
        m_tfClientId,
        GUID_TransImePreservedKey_CtrlSpace,
        &kPreservedKeyCtrlSpace,
        kCtrlSpaceDesc,
        static_cast<ULONG>((sizeof(kCtrlSpaceDesc) / sizeof(kCtrlSpaceDesc[0])) - 1));
    m_preservedCtrlSpace = SUCCEEDED(hrCtrlSpace);

    pKeystrokeMgr->Release();
}

void TextService::UninitPreservedKeys() {
    if (!m_pThreadMgr) {
        m_preservedShift = false;
        m_preservedCtrlSpace = false;
        return;
    }
    if (!m_preservedShift && !m_preservedCtrlSpace) return;

    ITfKeystrokeMgr* pKeystrokeMgr = nullptr;
    if (SUCCEEDED(m_pThreadMgr->QueryInterface(IID_ITfKeystrokeMgr, reinterpret_cast<void**>(&pKeystrokeMgr))) && pKeystrokeMgr) {
        if (m_preservedShift) {
            pKeystrokeMgr->UnpreserveKey(GUID_TransImePreservedKey_Shift, &kPreservedKeyShift);
        }
        if (m_preservedCtrlSpace) {
            pKeystrokeMgr->UnpreserveKey(GUID_TransImePreservedKey_CtrlSpace, &kPreservedKeyCtrlSpace);
        }
        pKeystrokeMgr->Release();
    }
    m_preservedShift = false;
    m_preservedCtrlSpace = false;
}

void TextService::AdviseTextEditSink(ITfDocumentMgr* pDocMgr) {
    UnadviseTextEditSink();
    if (!pDocMgr) return;

    ITfContext* pContext = nullptr;
    if (FAILED(pDocMgr->GetTop(&pContext)) || !pContext) return;

    ITfSource* pSource = nullptr;
    if (SUCCEEDED(pContext->QueryInterface(IID_ITfSource, reinterpret_cast<void**>(&pSource))) && pSource) {
        if (SUCCEEDED(pSource->AdviseSink(IID_ITfTextEditSink, static_cast<ITfTextEditSink*>(this), &m_textEditSinkCookie))) {
            m_pTextEditSinkContext = pContext;
            m_pTextEditSinkContext->AddRef();
        }
        pSource->Release();
    }
    pContext->Release();
}

void TextService::UnadviseTextEditSink() {
    if (m_pTextEditSinkContext && m_textEditSinkCookie != TF_INVALID_COOKIE) {
        ITfSource* pSource = nullptr;
        if (SUCCEEDED(m_pTextEditSinkContext->QueryInterface(IID_ITfSource, reinterpret_cast<void**>(&pSource))) && pSource) {
            pSource->UnadviseSink(m_textEditSinkCookie);
            pSource->Release();
        }
    }
    if (m_pTextEditSinkContext) {
        m_pTextEditSinkContext->Release();
        m_pTextEditSinkContext = nullptr;
    }
    m_textEditSinkCookie = TF_INVALID_COOKIE;
}

void TextService::InitMessageWindow() {
    WNDCLASSW wc = {};
    wc.lpfnWndProc = PollWndProc;
    wc.hInstance = g_hInst;
    wc.lpszClassName = kPollWindowClass;
    RegisterClassW(&wc);

    m_pollHwnd = CreateWindowExW(
        0,
        kPollWindowClass,
        L"",
        0,
        0, 0, 0, 0,
        HWND_MESSAGE,
        nullptr,
        g_hInst,
        this);
}

void TextService::UninitMessageWindow() {
    if (m_pollHwnd) {
        KillTimer(m_pollHwnd, kPollTimerId);
        DestroyWindow(m_pollHwnd);
        m_pollHwnd = nullptr;
    }
}

void TextService::UpdatePollTimer(bool sessionActive) {
    if (m_sessionActive == sessionActive) return;
    m_sessionActive = sessionActive;
    if (!m_pollHwnd) return;

    if (sessionActive) {
        SetTimer(m_pollHwnd, kPollTimerId, 50, nullptr);
    } else {
        KillTimer(m_pollHwnd, kPollTimerId);
    }
}

void TextService::SyncStateFromResponse(const HostResponse& resp) {
    if (resp.connected) {
        m_asciiMode = resp.asciiMode;
        m_enToZhMode = resp.enToZhMode;
        UpdatePollTimer(resp.sessionActive);
    } else {
        m_asciiMode = false;
        m_enToZhMode = false;
        UpdatePollTimer(false);
    }
}

LRESULT CALLBACK TextService::PollWndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam) {
    if (msg == WM_NCCREATE) {
        auto* cs = reinterpret_cast<CREATESTRUCTW*>(lParam);
        SetWindowLongPtrW(hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(cs->lpCreateParams));
        return TRUE;
    }

    auto* pSelf = reinterpret_cast<TextService*>(GetWindowLongPtrW(hwnd, GWLP_USERDATA));
    if (msg == WM_TIMER && wParam == kPollTimerId && pSelf) {
        pSelf->OnPollTimer();
        return 0;
    }
    return DefWindowProcW(hwnd, msg, wParam, lParam);
}

void TextService::OnPollTimer() {
    if (!m_pThreadMgr || !m_sessionActive) return;

    ITfDocumentMgr* pDocMgr = nullptr;
    if (FAILED(m_pThreadMgr->GetFocus(&pDocMgr)) || !pDocMgr) return;

    ITfContext* pContext = nullptr;
    if (SUCCEEDED(pDocMgr->GetTop(&pContext)) && pContext) {
        uint64_t hwnd = GetCurrentFocusHwnd(pContext);
        HostResponse resp = m_pipeClient.PollPendingCommit(m_contextVersion, hwnd);
        if (resp.connected) {
            TriggerCommitIfNeeded(pContext, resp);
        }
        SyncStateFromResponse(resp);
        pContext->Release();
    }
    pDocMgr->Release();
}

STDMETHODIMP TextService::OnInitDocumentMgr(ITfDocumentMgr* /*pdim*/) { return S_OK; }
STDMETHODIMP TextService::OnUninitDocumentMgr(ITfDocumentMgr* /*pdim*/) { return S_OK; }

STDMETHODIMP TextService::OnSetFocus(ITfDocumentMgr* pdimFocus, ITfDocumentMgr* /*pdimPrevFocus*/) {
    AdviseTextEditSink(pdimFocus);
    ++m_contextVersion;
    m_lastCaretQueryTick = 0;
    m_lastKeyWasDigit = false;
    m_shiftTapCandidate = false;
    m_shiftUsedAsModifier = false;
    m_shiftDownTick = 0;
    uint64_t hwnd = reinterpret_cast<uint64_t>(GetFocus());
    HostResponse resp = m_pipeClient.SendContextChanged(m_contextVersion, hwnd, "focus_changed");
    SyncStateFromResponse(resp);
    return S_OK;
}

STDMETHODIMP TextService::OnPushContext(ITfContext* /*pic*/) { return S_OK; }
STDMETHODIMP TextService::OnPopContext(ITfContext* /*pic*/) { return S_OK; }

STDMETHODIMP TextService::OnSetFocus(BOOL fForeground) {
    ++m_contextVersion;
    m_lastCaretQueryTick = 0;
    m_shiftTapCandidate = false;
    m_shiftUsedAsModifier = false;
    m_shiftDownTick = 0;
    uint64_t hwnd = reinterpret_cast<uint64_t>(GetFocus());
    HostResponse resp = m_pipeClient.SendContextChanged(m_contextVersion, hwnd, fForeground ? "key_focus_gain" : "key_focus_lost");
    SyncStateFromResponse(resp);
    return S_OK;
}

STDMETHODIMP TextService::OnEndEdit(ITfContext* pic, TfEditCookie /*ecReadOnly*/, ITfEditRecord* pEditRecord) {
    if (m_isInternalEdit || !pEditRecord) {
        return S_OK;
    }

    BOOL selChanged = FALSE;
    pEditRecord->GetSelectionStatus(&selChanged);
    if (selChanged) {
        ++m_contextVersion;
        m_lastCaretQueryTick = 0;
        uint64_t hwnd = GetCurrentFocusHwnd(pic);
        HostResponse resp = m_pipeClient.SendContextChanged(m_contextVersion, hwnd, "selection_changed");
        SyncStateFromResponse(resp);
    }
    return S_OK;
}

bool TextService::TryMarkCommit(int64_t requestId, int64_t expectedContextVersion) {
    if (requestId <= 0 || requestId == m_lastCommittedRequestId) {
        return false;
    }
    if (expectedContextVersion != m_contextVersion) {
        return false;
    }
    m_lastCommittedRequestId = requestId;
    return true;
}

void TextService::TriggerCommitIfNeeded(ITfContext* pic, const HostResponse& resp) {
    if (!pic || !resp.shouldCommit || resp.commitText.empty()) {
        return;
    }
    if (resp.contextVersion != m_contextVersion || resp.requestId == m_lastCommittedRequestId) {
        return;
    }

    auto* pSession = new CommitTextEditSession(
        this,
        pic,
        resp.commitText,
        resp.requestId,
        resp.contextVersion);

    HRESULT hrSession = S_OK;
    pic->RequestEditSession(m_tfClientId, pSession, TF_ES_SYNC | TF_ES_READWRITE, &hrSession);
    pSession->Release();
}

uint64_t TextService::GetCurrentFocusHwnd(ITfContext* pic) {
    if (pic) {
        ITfContextView* pView = nullptr;
        if (SUCCEEDED(pic->GetActiveView(&pView)) && pView) {
            HWND hwnd = nullptr;
            if (SUCCEEDED(pView->GetWnd(&hwnd)) && hwnd) {
                pView->Release();
                return reinterpret_cast<uint64_t>(hwnd);
            }
            pView->Release();
        }
    }
    return reinterpret_cast<uint64_t>(GetFocus());
}

bool TextService::IsPasswordFocusWindow() {
    HWND focusHwnd = GetFocus();
    return focusHwnd && ((GetWindowLongPtrW(focusHwnd, GWL_STYLE) & ES_PASSWORD) != 0);
}

void TextService::QueryCaretPositionCached(ITfContext* pic, int& outX, int& outY, int& outH, bool& outIsPassword) {
    ULONGLONG now = GetTickCount64();
    if (m_lastCaretQueryTick != 0 && (now - m_lastCaretQueryTick) <= 15) {
        outX = m_cachedCaretX;
        outY = m_cachedCaretY;
        outH = m_cachedCaretH;
        outIsPassword = m_cachedIsPasswordScope;
        return;
    }

    QueryCaretPosition(pic, outX, outY, outH, outIsPassword);
    m_cachedCaretX = outX;
    m_cachedCaretY = outY;
    m_cachedCaretH = outH;
    m_cachedIsPasswordScope = outIsPassword;
    m_lastCaretQueryTick = now;
}

void TextService::QueryCaretPosition(ITfContext* pic, int& outX, int& outY, int& outH, bool& outIsPassword) {
    outX = 200;
    outY = 200;
    outH = 24;
    outIsPassword = false;

    if (pic) {
        RECT rc = {};
        BOOL ok = FALSE;
        BOOL isPwd = FALSE;
        auto* pSession = new GetCaretRectEditSession(pic, &rc, &ok, &isPwd);
        HRESULT hrSession = S_OK;
        pic->RequestEditSession(m_tfClientId, pSession, TF_ES_SYNC | TF_ES_READ, &hrSession);
        pSession->Release();

        if (isPwd) {
            outIsPassword = true;
            return;
        }

        if (ok && (rc.left != 0 || rc.top != 0 || rc.bottom != 0)) {
            outX = rc.left;
            outY = rc.top;
            outH = (rc.bottom > rc.top) ? (rc.bottom - rc.top) : 24;
            return;
        }
    }

    GUITHREADINFO gti = {};
    gti.cbSize = sizeof(gti);
    if (GetGUIThreadInfo(GetCurrentThreadId(), &gti) && gti.hwndCaret) {
        POINT pt = { gti.rcCaret.left, gti.rcCaret.top };
        ClientToScreen(gti.hwndCaret, &pt);
        outX = pt.x;
        outY = pt.y;
        outH = (gti.rcCaret.bottom > gti.rcCaret.top) ? (gti.rcCaret.bottom - gti.rcCaret.top) : 24;
        return;
    }

    // Smart fallback for custom-drawn / Canvas / Electron / terminal apps that don't expose caret rect:
    // Anchor near cursor if inside foreground window, otherwise bottom-center of foreground window.
    HWND fg = GetFocus();
    if (!fg) fg = GetForegroundWindow();
    if (fg) {
        RECT winRc = {};
        if (GetWindowRect(fg, &winRc) && (winRc.right > winRc.left) && (winRc.bottom > winRc.top)) {
            POINT curPt = {};
            if (GetCursorPos(&curPt) && PtInRect(&winRc, curPt)) {
                outX = curPt.x;
                outY = curPt.y;
                outH = 24;
                return;
            }
            outX = winRc.left + (winRc.right - winRc.left) / 2 - 160;
            outY = winRc.bottom - 140;
            outH = 24;
        }
    }
}

bool TextService::TryToggleAsciiMode(ITfContext* pic, bool eatOnDebounce, BOOL* pfEaten) {
    if (IsPasswordFocusWindow()) {
        return false;
    }

    ULONGLONG now = GetTickCount64();
    if (m_lastToggleTick != 0 && (now - m_lastToggleTick) < kToggleDebounceMs) {
        if (eatOnDebounce && pfEaten) {
            *pfEaten = TRUE;
        }
        return false;
    }

    ITfContext* pOwnedContext = nullptr;
    if (!pic && m_pThreadMgr) {
        ITfDocumentMgr* pDocMgr = nullptr;
        if (SUCCEEDED(m_pThreadMgr->GetFocus(&pDocMgr)) && pDocMgr) {
            pDocMgr->GetTop(&pOwnedContext);
            pDocMgr->Release();
            pic = pOwnedContext;
        }
    }

    int cx = 0, cy = 0, ch = 0;
    bool isPwdScope = false;
    QueryCaretPositionCached(pic, cx, cy, ch, isPwdScope);
    if (isPwdScope) {
        if (pOwnedContext) pOwnedContext->Release();
        return false;
    }

    uint64_t hwnd = GetCurrentFocusHwnd(pic);
    HostResponse resp = m_pipeClient.SendToggleAsciiMode(m_contextVersion, hwnd, cx, cy, ch);
    if (resp.connected) {
        m_lastToggleTick = now;
        TriggerCommitIfNeeded(pic, resp);
        if (pfEaten) {
            *pfEaten = TRUE;
        }
    }
    SyncStateFromResponse(resp);

    if (pOwnedContext) {
        pOwnedContext->Release();
    }
    return resp.connected;
}

void TextService::HandleShiftKeyUp(ITfContext* pic) {
    ULONGLONG now = GetTickCount64();
    bool wasCandidate = m_shiftTapCandidate;
    bool usedAsMod = m_shiftUsedAsModifier;
    ULONGLONG downTick = m_shiftDownTick;
    m_shiftTapCandidate = false;
    m_shiftUsedAsModifier = false;
    m_shiftDownTick = 0;

    if (!wasCandidate || usedAsMod) {
        return;
    }
    if (IsKeyPressed(VK_CONTROL) || IsKeyPressed(VK_MENU) || IsKeyPressed(VK_LWIN) || IsKeyPressed(VK_RWIN)) {
        return;
    }
    if (downTick != 0 && (now - downTick) > kShiftTapMaxDurationMs) {
        return;
    }

    TryToggleAsciiMode(pic, /*eatOnDebounce=*/false, nullptr);
}

STDMETHODIMP TextService::OnTestKeyDown(ITfContext* pic, WPARAM wParam, LPARAM lParam, BOOL* pfEaten) {
    if (!pfEaten) return E_INVALIDARG;
    *pfEaten = FALSE;

    uint32_t vk = static_cast<uint32_t>(wParam);
    bool alt = IsKeyPressed(VK_MENU);
    bool win = IsKeyPressed(VK_LWIN) || IsKeyPressed(VK_RWIN);
    bool ctrl = IsKeyPressed(VK_CONTROL);

    // Track pure single Shift tap (no other keys pressed) to toggle Chinese/English mode
    if (vk == VK_SHIFT || vk == VK_LSHIFT || vk == VK_RSHIFT) {
        bool isRepeat = (lParam & 0x40000000) != 0;
        if (!isRepeat && !ctrl && !alt && !win) {
            if (!m_shiftTapCandidate) {
                m_shiftTapCandidate = true;
                m_shiftUsedAsModifier = false;
                m_shiftDownTick = GetTickCount64();
            }
        } else if (ctrl || alt || win) {
            m_shiftTapCandidate = false;
            m_shiftUsedAsModifier = true;
        }
        return S_OK;
    } else {
        m_shiftTapCandidate = false;
        m_shiftUsedAsModifier = IsKeyPressed(VK_SHIFT);
    }

    // Never swallow Windows key / Alt combinations (system shortcuts like Win+Space, Alt+Tab)
    if (alt || win) {
        return S_OK;
    }

    // Privacy guard: automatically bypass standard Win32 password fields (ES_PASSWORD)
    if (IsPasswordFocusWindow()) {
        return S_OK;
    }

    bool shift = IsKeyPressed(VK_SHIFT);
    bool capsLock = (GetKeyState(VK_CAPITAL) & 0x0001) != 0;
    bool isCtrlSpaceToggle = ctrl && !shift && !alt && (vk == VK_SPACE);
    bool isCtrlPeriodToggle = !m_asciiMode && ctrl && !shift && !alt && (vk == VK_OEM_PERIOD);
    bool isDraftModeToggle = !m_asciiMode && ctrl && shift && !alt && (vk == 'E');
    bool isEnToZhModeToggle = !m_asciiMode && ctrl && shift && !alt && (vk == 'Q');
    bool isTraditionalToggle = !m_asciiMode && ctrl && shift && !alt && (vk == 'F');
    bool isEnToZhStartKey = m_enToZhMode && !ctrl && !alt &&
        ((vk >= 'A' && vk <= 'Z') || (!shift && vk >= '0' && vk <= '9'));
    bool isPlainLetter = !ctrl && !alt && !shift && !capsLock && (vk >= 'A' && vk <= 'Z');
    bool isIdleDigit = !ctrl && !alt && !shift &&
        ((vk >= '0' && vk <= '9') || (vk >= VK_NUMPAD0 && vk <= VK_NUMPAD9));
    bool isIdleChinesePunct = false;
    if (!ctrl && !alt && !capsLock && !m_enToZhMode) {
        if (!shift) {
            isIdleChinesePunct = (vk == VK_OEM_COMMA || vk == VK_OEM_PERIOD || vk == VK_OEM_1 ||
                                  vk == VK_OEM_7 || vk == VK_OEM_4 || vk == VK_OEM_6 || vk == VK_OEM_5);
        } else {
            isIdleChinesePunct = (vk == VK_OEM_COMMA || vk == VK_OEM_PERIOD || vk == VK_OEM_2 ||
                                  vk == VK_OEM_1 || vk == VK_OEM_7 || vk == VK_OEM_MINUS ||
                                  vk == '0' || vk == '1' || vk == '4' || vk == '6' || vk == '9');
        }
    }

    // Hot-path optimization: zero TSF EditSession & zero IPC when in English mode or Idle on non-composing keys!
    if (m_asciiMode && !isCtrlSpaceToggle) {
        m_lastKeyWasDigit = false;
        return S_OK;
    }
    if (!m_sessionActive) {
        // Smart half-width '.' or ':' right after a digit (e.g., 3.14, 19:30)
        if (!m_enToZhMode && m_lastKeyWasDigit && !ctrl && !alt &&
            ((!shift && vk == VK_OEM_PERIOD) || (shift && vk == VK_OEM_1))) {
            m_lastKeyWasDigit = false;
            return S_OK;
        }
        if (!isPlainLetter && !isEnToZhStartKey && !isIdleChinesePunct && !isCtrlSpaceToggle && !isCtrlPeriodToggle && !isDraftModeToggle && !isEnToZhModeToggle && !isTraditionalToggle) {
            m_lastKeyWasDigit = isIdleDigit;
            return S_OK;
        }
        m_lastKeyWasDigit = false;
    }

    uint32_t scan = static_cast<uint32_t>((lParam >> 16) & 0xFF);
    int cx = 0, cy = 0, ch = 0;
    bool isPwdScope = false;
    QueryCaretPositionCached(pic, cx, cy, ch, isPwdScope);
    if (isPwdScope) {
        return S_OK;
    }
    uint64_t hwnd = GetCurrentFocusHwnd(pic);

    HostResponse resp = m_pipeClient.SendKeyEvent(
        "test_key_down", vk, scan, ctrl, shift, alt, capsLock, m_contextVersion, hwnd, cx, cy, ch);

    if (resp.connected) {
        *pfEaten = resp.eatKey ? TRUE : FALSE;
    }
    SyncStateFromResponse(resp);
    return S_OK;
}

STDMETHODIMP TextService::OnTestKeyUp(ITfContext* pic, WPARAM wParam, LPARAM /*lParam*/, BOOL* pfEaten) {
    if (!pfEaten) return E_INVALIDARG;
    *pfEaten = FALSE;

    uint32_t vk = static_cast<uint32_t>(wParam);
    if (vk == VK_SHIFT || vk == VK_LSHIFT || vk == VK_RSHIFT) {
        HandleShiftKeyUp(pic);
    }
    return S_OK;
}

STDMETHODIMP TextService::OnKeyDown(ITfContext* pic, WPARAM wParam, LPARAM lParam, BOOL* pfEaten) {
    if (!pfEaten) return E_INVALIDARG;
    *pfEaten = FALSE;

    uint32_t vk = static_cast<uint32_t>(wParam);
    bool alt = IsKeyPressed(VK_MENU);
    bool win = IsKeyPressed(VK_LWIN) || IsKeyPressed(VK_RWIN);
    bool ctrl = IsKeyPressed(VK_CONTROL);
    bool shift = IsKeyPressed(VK_SHIFT);

    // Fallback Shift tap tracking for hosts that dispatch OnKeyDown directly without OnTestKeyDown
    if (vk == VK_SHIFT || vk == VK_LSHIFT || vk == VK_RSHIFT) {
        bool isRepeat = (lParam & 0x40000000) != 0;
        if (!isRepeat && !ctrl && !alt && !win) {
            if (!m_shiftTapCandidate) {
                m_shiftTapCandidate = true;
                m_shiftUsedAsModifier = false;
                m_shiftDownTick = GetTickCount64();
            }
        } else if (ctrl || alt || win) {
            m_shiftTapCandidate = false;
            m_shiftUsedAsModifier = true;
        }
        return S_OK;
    } else {
        m_shiftTapCandidate = false;
        m_shiftUsedAsModifier = shift;
    }

    if (alt || win || IsPasswordFocusWindow()) {
        return S_OK;
    }

    // Fallback Ctrl+Space handling (deduplicated with OnPreservedKey via m_lastToggleTick)
    if (ctrl && !shift && !alt && (vk == VK_SPACE)) {
        TryToggleAsciiMode(pic, /*eatOnDebounce=*/true, pfEaten);
        return S_OK;
    }

    uint32_t scan = static_cast<uint32_t>((lParam >> 16) & 0xFF);
    bool capsLock = (GetKeyState(VK_CAPITAL) & 0x0001) != 0;

    int cx = 0, cy = 0, ch = 0;
    bool isPwdScope = false;
    QueryCaretPositionCached(pic, cx, cy, ch, isPwdScope);
    if (isPwdScope) {
        return S_OK;
    }
    uint64_t hwnd = GetCurrentFocusHwnd(pic);

    HostResponse resp = m_pipeClient.SendKeyEvent(
        "key_down", vk, scan, ctrl, shift, alt, capsLock, m_contextVersion, hwnd, cx, cy, ch);

    if (resp.connected) {
        *pfEaten = resp.eatKey ? TRUE : FALSE;
        TriggerCommitIfNeeded(pic, resp);
    }
    SyncStateFromResponse(resp);
    return S_OK;
}

STDMETHODIMP TextService::OnKeyUp(ITfContext* pic, WPARAM wParam, LPARAM /*lParam*/, BOOL* pfEaten) {
    if (!pfEaten) return E_INVALIDARG;
    *pfEaten = FALSE;

    uint32_t vk = static_cast<uint32_t>(wParam);
    if (vk == VK_SHIFT || vk == VK_LSHIFT || vk == VK_RSHIFT) {
        HandleShiftKeyUp(pic);
    }
    return S_OK;
}

STDMETHODIMP TextService::OnPreservedKey(ITfContext* pic, REFGUID rguid, BOOL* pfEaten) {
    if (!pfEaten) return E_INVALIDARG;
    *pfEaten = FALSE;

    if (IsEqualGUID(rguid, GUID_TransImePreservedKey_Shift)) {
        ULONGLONG now = GetTickCount64();
        bool usedAsMod = m_shiftUsedAsModifier;
        ULONGLONG downTick = m_shiftDownTick;
        m_shiftTapCandidate = false;
        m_shiftUsedAsModifier = false;
        m_shiftDownTick = 0;

        bool ctrl = IsKeyPressed(VK_CONTROL);
        bool alt = IsKeyPressed(VK_MENU);
        bool win = IsKeyPressed(VK_LWIN) || IsKeyPressed(VK_RWIN);
        bool withinTapWindow = (downTick == 0) || ((now - downTick) <= kShiftTapMaxDurationMs);

        if (!usedAsMod && !ctrl && !alt && !win && withinTapWindow) {
            TryToggleAsciiMode(pic, /*eatOnDebounce=*/false, pfEaten);
        }
        return S_OK;
    }

    if (IsEqualGUID(rguid, GUID_TransImePreservedKey_CtrlSpace)) {
        bool alt = IsKeyPressed(VK_MENU);
        bool win = IsKeyPressed(VK_LWIN) || IsKeyPressed(VK_RWIN);
        if (!alt && !win) {
            TryToggleAsciiMode(pic, /*eatOnDebounce=*/true, pfEaten);
        }
        return S_OK;
    }

    return S_OK;
}
