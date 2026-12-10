#include "EditSession.h"
#include "TextService.h"
#include <oleauto.h>

// MUST be at global (external-linkage) scope! Placing an external COM interface inside an
// anonymous namespace allows GCC -O2 devirtualization to assume no concrete implementation
// exists and replace virtual calls with a trap (crashing Chromium/Electron apps on first key!).
MIDL_INTERFACE("fde1eaee-6924-4cdf-91e7-da38cff5559d")
ITfInputScopeExternal : public IUnknown {
public:
    virtual HRESULT STDMETHODCALLTYPE GetInputScopes(int** pprgInputScopes, UINT* pcCount) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetPhrase(BSTR** ppbstrPhrases, UINT* pcCount) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetRegularExpression(BSTR* pbstrRegExp) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetSRGS(BSTR* pbstrSRGS) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetXML(BSTR* pbstrXML) = 0;
};

namespace {

// Standard Windows SDK <inputscope.h> definitions for modern browser / WPF / WinUI / Electron password fields
// GUID_PROP_INPUTSCOPE = {1713DD5A-68E7-4A5B-9AF6-592A595C778D}
constexpr GUID kGuidPropInputScope = {
    0x1713dd5a, 0x68e7, 0x4a5b, { 0x9a, 0xf6, 0x59, 0x2a, 0x59, 0x5c, 0x77, 0x8d }
};

// IID_ITfInputScope = {FDE1EAEE-6924-4CDF-91E7-DA38CFF5559D}
constexpr GUID kIidITfInputScope = {
    0xfde1eaee, 0x6924, 0x4cdf, { 0x91, 0xe7, 0xda, 0x38, 0xcf, 0xf5, 0x55, 0x9d }
};

constexpr int kIsPassword = 31;
constexpr int kIsPrivate = 62;
constexpr int kIsNumericPin = 64;
constexpr int kIsAlphanumericPin = 65;

bool IsRangePasswordOrPinScope(ITfContext* pContext, TfEditCookie ec, ITfRange* pRange) {
    if (!pContext || !pRange) return false;

    ITfReadOnlyProperty* pProp = nullptr;
    if (FAILED(pContext->GetAppProperty(kGuidPropInputScope, &pProp)) || !pProp) {
        ITfProperty* pRwProp = nullptr;
        if (SUCCEEDED(pContext->GetProperty(kGuidPropInputScope, &pRwProp)) && pRwProp) {
            pProp = pRwProp;
        } else {
            return false;
        }
    }

    bool isSensitive = false;
    VARIANT var;
    VariantInit(&var);
    if (SUCCEEDED(pProp->GetValue(ec, pRange, &var)) && var.vt == VT_UNKNOWN && var.punkVal) {
        ITfInputScopeExternal* pScope = nullptr;
        if (SUCCEEDED(var.punkVal->QueryInterface(kIidITfInputScope, reinterpret_cast<void**>(&pScope))) && pScope) {
            int* pScopes = nullptr;
            UINT count = 0;
            if (SUCCEEDED(pScope->GetInputScopes(&pScopes, &count)) && pScopes) {
                for (UINT i = 0; i < count; ++i) {
                    int s = pScopes[i];
                    if (s == kIsPassword || s == kIsPrivate || s == kIsNumericPin || s == kIsAlphanumericPin) {
                        isSensitive = true;
                        break;
                    }
                }
                CoTaskMemFree(pScopes);
            }
            pScope->Release();
        }
    }
    VariantClear(&var);
    pProp->Release();
    return isSensitive;
}

} // namespace

CommitTextEditSession::CommitTextEditSession(
    TextService* pService,
    ITfContext* pContext,
    std::wstring text,
    int64_t requestId,
    int64_t expectedContextVersion)
    : m_pService(pService),
      m_pContext(pContext),
      m_text(std::move(text)),
      m_requestId(requestId),
      m_expectedContextVersion(expectedContextVersion) {
    if (m_pService) m_pService->AddRef();
    if (m_pContext) m_pContext->AddRef();
}

CommitTextEditSession::~CommitTextEditSession() {
    if (m_pContext) m_pContext->Release();
    if (m_pService) m_pService->Release();
}

STDMETHODIMP CommitTextEditSession::QueryInterface(REFIID riid, void** ppvObj) {
    if (!ppvObj) return E_INVALIDARG;
    *ppvObj = nullptr;
    if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_ITfEditSession)) {
        *ppvObj = static_cast<ITfEditSession*>(this);
        AddRef();
        return S_OK;
    }
    return E_NOINTERFACE;
}

STDMETHODIMP_(ULONG) CommitTextEditSession::AddRef() {
    return static_cast<ULONG>(InterlockedIncrement(&m_refCount));
}

STDMETHODIMP_(ULONG) CommitTextEditSession::Release() {
    ULONG count = static_cast<ULONG>(InterlockedDecrement(&m_refCount));
    if (count == 0) {
        delete this;
    }
    return count;
}

STDMETHODIMP CommitTextEditSession::DoEditSession(TfEditCookie ec) {
    if (!m_pService || !m_pContext || m_text.empty()) {
        return S_OK;
    }

    // Hard safety guard: never commit stale context or duplicate requestId
    if (!m_pService->TryMarkCommit(m_requestId, m_expectedContextVersion)) {
        return S_OK;
    }

    ITfInsertAtSelection* pInsertAtSelection = nullptr;
    HRESULT hr = m_pContext->QueryInterface(IID_ITfInsertAtSelection, reinterpret_cast<void**>(&pInsertAtSelection));
    if (SUCCEEDED(hr) && pInsertAtSelection) {
        m_pService->SetInternalEdit(true);
        ITfRange* pInsertedRange = nullptr;
        hr = pInsertAtSelection->InsertTextAtSelection(
            ec,
            0,
            m_text.c_str(),
            static_cast<LONG>(m_text.size()),
            &pInsertedRange);

        if (SUCCEEDED(hr) && pInsertedRange) {
            // Collapse selection to the end of inserted English text
            pInsertedRange->Collapse(ec, TF_ANCHOR_END);
            TF_SELECTION sel = {};
            sel.range = pInsertedRange;
            sel.style.ase = TF_AE_NONE;
            sel.style.fInterimChar = FALSE;
            m_pContext->SetSelection(ec, 1, &sel);
            pInsertedRange->Release();
        }
        m_pService->SetInternalEdit(false);
        pInsertAtSelection->Release();
        return hr;
    }

    // Fallback via ITfContext::GetSelection
    TF_SELECTION sel = {};
    ULONG fetched = 0;
    if (SUCCEEDED(m_pContext->GetSelection(ec, TF_DEFAULT_SELECTION, 1, &sel, &fetched)) &&
        fetched > 0 && sel.range) {
        m_pService->SetInternalEdit(true);
        hr = sel.range->SetText(ec, 0, m_text.c_str(), static_cast<LONG>(m_text.size()));
        if (SUCCEEDED(hr)) {
            sel.range->Collapse(ec, TF_ANCHOR_END);
            sel.style.ase = TF_AE_NONE;
            sel.style.fInterimChar = FALSE;
            m_pContext->SetSelection(ec, 1, &sel);
        }
        m_pService->SetInternalEdit(false);
        sel.range->Release();
    }

    return hr;
}

GetCaretRectEditSession::GetCaretRectEditSession(
    ITfContext* pContext,
    RECT* pOutRect,
    BOOL* pOutSuccess,
    BOOL* pOutIsPasswordScope)
    : m_pContext(pContext),
      m_pOutRect(pOutRect),
      m_pOutSuccess(pOutSuccess),
      m_pOutIsPasswordScope(pOutIsPasswordScope) {
    if (m_pContext) m_pContext->AddRef();
}

GetCaretRectEditSession::~GetCaretRectEditSession() {
    if (m_pContext) m_pContext->Release();
}

STDMETHODIMP GetCaretRectEditSession::QueryInterface(REFIID riid, void** ppvObj) {
    if (!ppvObj) return E_INVALIDARG;
    *ppvObj = nullptr;
    if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_ITfEditSession)) {
        *ppvObj = static_cast<ITfEditSession*>(this);
        AddRef();
        return S_OK;
    }
    return E_NOINTERFACE;
}

STDMETHODIMP_(ULONG) GetCaretRectEditSession::AddRef() {
    return static_cast<ULONG>(InterlockedIncrement(&m_refCount));
}

STDMETHODIMP_(ULONG) GetCaretRectEditSession::Release() {
    ULONG count = static_cast<ULONG>(InterlockedDecrement(&m_refCount));
    if (count == 0) {
        delete this;
    }
    return count;
}

STDMETHODIMP GetCaretRectEditSession::DoEditSession(TfEditCookie ec) {
    if (!m_pContext || !m_pOutRect || !m_pOutSuccess) return E_INVALIDARG;
    *m_pOutSuccess = FALSE;
    if (m_pOutIsPasswordScope) {
        *m_pOutIsPasswordScope = FALSE;
    }

    TF_SELECTION sel = {};
    ULONG fetched = 0;
    if (FAILED(m_pContext->GetSelection(ec, TF_DEFAULT_SELECTION, 1, &sel, &fetched)) ||
        fetched == 0 || !sel.range) {
        return S_OK;
    }

    if (m_pOutIsPasswordScope && IsRangePasswordOrPinScope(m_pContext, ec, sel.range)) {
        *m_pOutIsPasswordScope = TRUE;
        sel.range->Release();
        return S_OK;
    }

    ITfContextView* pView = nullptr;
    if (SUCCEEDED(m_pContext->GetActiveView(&pView)) && pView) {
        RECT rc = {};
        BOOL clipped = FALSE;
        if (SUCCEEDED(pView->GetTextExt(ec, sel.range, &rc, &clipped))) {
            *m_pOutRect = rc;
            *m_pOutSuccess = TRUE;
        }
        pView->Release();
    }

    sel.range->Release();
    return S_OK;
}
