#pragma once

#include <msctf.h>
#include <cstdint>
#include <string>

class TextService;

class CommitTextEditSession : public ITfEditSession {
public:
    CommitTextEditSession(
        TextService* pService,
        ITfContext* pContext,
        std::wstring text,
        int64_t requestId,
        int64_t expectedContextVersion);

    // IUnknown
    STDMETHODIMP QueryInterface(REFIID riid, void** ppvObj) override;
    STDMETHODIMP_(ULONG) AddRef() override;
    STDMETHODIMP_(ULONG) Release() override;

    // ITfEditSession
    STDMETHODIMP DoEditSession(TfEditCookie ec) override;

private:
    virtual ~CommitTextEditSession();

    LONG m_refCount = 1;
    TextService* m_pService = nullptr;
    ITfContext* m_pContext = nullptr;
    std::wstring m_text;
    int64_t m_requestId = 0;
    int64_t m_expectedContextVersion = 0;
};

class GetCaretRectEditSession : public ITfEditSession {
public:
    GetCaretRectEditSession(
        ITfContext* pContext,
        RECT* pOutRect,
        BOOL* pOutSuccess,
        BOOL* pOutIsPasswordScope = nullptr);

    // IUnknown
    STDMETHODIMP QueryInterface(REFIID riid, void** ppvObj) override;
    STDMETHODIMP_(ULONG) AddRef() override;
    STDMETHODIMP_(ULONG) Release() override;

    // ITfEditSession
    STDMETHODIMP DoEditSession(TfEditCookie ec) override;

private:
    virtual ~GetCaretRectEditSession();

    LONG m_refCount = 1;
    ITfContext* m_pContext = nullptr;
    RECT* m_pOutRect = nullptr;
    BOOL* m_pOutSuccess = nullptr;
    BOOL* m_pOutIsPasswordScope = nullptr;
};
