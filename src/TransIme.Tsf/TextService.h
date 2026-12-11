#pragma once

#include <msctf.h>
#include <cstdint>
#include <string>
#include "PipeClient.h"

class TextService :
    public ITfTextInputProcessor,
    public ITfThreadMgrEventSink,
    public ITfKeyEventSink,
    public ITfTextEditSink {
public:
    TextService();
    virtual ~TextService();

    // IUnknown
    STDMETHODIMP QueryInterface(REFIID riid, void** ppvObj) override;
    STDMETHODIMP_(ULONG) AddRef() override;
    STDMETHODIMP_(ULONG) Release() override;

    // ITfTextInputProcessor
    STDMETHODIMP Activate(ITfThreadMgr* ptim, TfClientId tid) override;
    STDMETHODIMP Deactivate() override;

    // ITfThreadMgrEventSink
    STDMETHODIMP OnInitDocumentMgr(ITfDocumentMgr* pdim) override;
    STDMETHODIMP OnUninitDocumentMgr(ITfDocumentMgr* pdim) override;
    STDMETHODIMP OnSetFocus(ITfDocumentMgr* pdimFocus, ITfDocumentMgr* pdimPrevFocus) override;
    STDMETHODIMP OnPushContext(ITfContext* pic) override;
    STDMETHODIMP OnPopContext(ITfContext* pic) override;

    // ITfKeyEventSink
    STDMETHODIMP OnSetFocus(BOOL fForeground) override;
    STDMETHODIMP OnTestKeyDown(ITfContext* pic, WPARAM wParam, LPARAM lParam, BOOL* pfEaten) override;
    STDMETHODIMP OnTestKeyUp(ITfContext* pic, WPARAM wParam, LPARAM lParam, BOOL* pfEaten) override;
    STDMETHODIMP OnKeyDown(ITfContext* pic, WPARAM wParam, LPARAM lParam, BOOL* pfEaten) override;
    STDMETHODIMP OnKeyUp(ITfContext* pic, WPARAM wParam, LPARAM lParam, BOOL* pfEaten) override;
    STDMETHODIMP OnPreservedKey(ITfContext* pic, REFGUID rguid, BOOL* pfEaten) override;

    // ITfTextEditSink
    STDMETHODIMP OnEndEdit(ITfContext* pic, TfEditCookie ecReadOnly, ITfEditRecord* pEditRecord) override;

    // Internal helpers for EditSession
    bool TryMarkCommit(int64_t requestId, int64_t expectedContextVersion);
    void SetInternalEdit(bool value) { m_isInternalEdit = value; }
    void OnPollTimer();

private:
    bool InitThreadMgrEventSink();
    void UninitThreadMgrEventSink();
    bool InitKeyEventSink();
    void UninitKeyEventSink();
    void InitPreservedKeys();
    void UninitPreservedKeys();
    bool TryToggleAsciiMode(ITfContext* pic, bool eatOnDebounce, BOOL* pfEaten);
    void HandleShiftKeyUp(ITfContext* pic);
    void AdviseTextEditSink(ITfDocumentMgr* pDocMgr);
    void UnadviseTextEditSink();

    void InitMessageWindow();
    void UninitMessageWindow();
    void UpdatePollTimer(bool sessionActive);
    void SyncStateFromResponse(const HostResponse& resp);
    void TriggerCommitIfNeeded(ITfContext* pic, const HostResponse& resp);
    void QueryCaretPosition(ITfContext* pic, int& outX, int& outY, int& outH, bool& outIsPassword);
    void QueryCaretPositionCached(ITfContext* pic, int& outX, int& outY, int& outH, bool& outIsPassword);
    uint64_t GetCurrentFocusHwnd(ITfContext* pic);
    static bool IsPasswordFocusWindow();

    static LRESULT CALLBACK PollWndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam);

    LONG m_refCount = 1;
    ITfThreadMgr* m_pThreadMgr = nullptr;
    TfClientId m_tfClientId = 0;
    DWORD m_threadMgrEventSinkCookie = TF_INVALID_COOKIE;

    ITfContext* m_pTextEditSinkContext = nullptr;
    DWORD m_textEditSinkCookie = TF_INVALID_COOKIE;

    PipeClient m_pipeClient;
    int64_t m_contextVersion = 1;
    int64_t m_lastCommittedRequestId = 0;
    bool m_isInternalEdit = false;
    bool m_sessionActive = false;
    bool m_asciiMode = false;
    bool m_enToZhMode = false;
    bool m_preservedShift = false;
    bool m_preservedCtrlSpace = false;
    bool m_shiftTapCandidate = false;
    bool m_shiftUsedAsModifier = false;
    ULONGLONG m_shiftDownTick = 0;
    ULONGLONG m_lastToggleTick = 0;
    bool m_lastKeyWasDigit = false;

    ULONGLONG m_lastCaretQueryTick = 0;
    int m_cachedCaretX = 200;
    int m_cachedCaretY = 200;
    int m_cachedCaretH = 24;
    bool m_cachedIsPasswordScope = false;

    HWND m_pollHwnd = nullptr;
    static constexpr UINT_PTR kPollTimerId = 0x5449;
    static constexpr ULONGLONG kShiftTapMaxDurationMs = 500;
    static constexpr ULONGLONG kToggleDebounceMs = 120;
};
