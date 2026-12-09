#include <windows.h>
#include <uiautomationclient.h>
#include <cwchar>
#include <string>

namespace {

// CLSID_CUIAutomation8 = {E22AD333-B25F-460C-83D0-0581107395C9} (Windows 8/10/11 modern UIA root)
constexpr CLSID kClsidCUIAutomation8 = {
    0xe22ad333, 0xb25f, 0x460c, { 0x83, 0xd0, 0x05, 0x81, 0x10, 0x73, 0x95, 0xc9 }
};

struct ThreadLocalUiaHolder {
    bool comInitialized = false;
    IUIAutomation* pAutomation = nullptr;

    IUIAutomation* Get() {
        if (pAutomation) return pAutomation;

        HRESULT hrCo = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        if (SUCCEEDED(hrCo)) {
            comInitialized = true;
        }

        HRESULT hr = CoCreateInstance(
            kClsidCUIAutomation8,
            nullptr,
            CLSCTX_INPROC_SERVER,
            IID_IUIAutomation,
            reinterpret_cast<void**>(&pAutomation));

        if (FAILED(hr) || !pAutomation) {
            CoCreateInstance(
                CLSID_CUIAutomation,
                nullptr,
                CLSCTX_INPROC_SERVER,
                IID_IUIAutomation,
                reinterpret_cast<void**>(&pAutomation));
        }
        return pAutomation;
    }

    ~ThreadLocalUiaHolder() {
        if (pAutomation) {
            pAutomation->Release();
            pAutomation = nullptr;
        }
        if (comInitialized) {
            CoUninitialize();
            comInitialized = false;
        }
    }
};

thread_local ThreadLocalUiaHolder tls_uia;

} // namespace

extern "C" __declspec(dllexport) int __stdcall GetFocusedSelectionText(wchar_t* outBuf, int maxChars) {
    if (!outBuf || maxChars <= 1) return 0;
    outBuf[0] = L'\0';

    IUIAutomation* pAutomation = tls_uia.Get();
    if (!pAutomation) return 0;

    int copied = 0;
    IUIAutomationElement* pFocused = nullptr;
    if (SUCCEEDED(pAutomation->GetFocusedElement(&pFocused)) && pFocused) {
        IUnknown* pPatternUnk = nullptr;
        if (SUCCEEDED(pFocused->GetCurrentPattern(UIA_TextPatternId, &pPatternUnk)) && pPatternUnk) {
            IUIAutomationTextPattern* pTextPattern = nullptr;
            if (SUCCEEDED(pPatternUnk->QueryInterface(IID_IUIAutomationTextPattern, reinterpret_cast<void**>(&pTextPattern))) && pTextPattern) {
                IUIAutomationTextRangeArray* pRanges = nullptr;
                if (SUCCEEDED(pTextPattern->GetSelection(&pRanges)) && pRanges) {
                    int count = 0;
                    if (SUCCEEDED(pRanges->get_Length(&count)) && count > 0) {
                        std::wstring joined;
                        int remainingBudget = maxChars - 1;
                        for (int idx = 0; idx < count && remainingBudget > 0; ++idx) {
                            IUIAutomationTextRange* pRange = nullptr;
                            if (SUCCEEDED(pRanges->GetElement(idx, &pRange)) && pRange) {
                                BSTR bstr = nullptr;
                                if (SUCCEEDED(pRange->GetText(remainingBudget, &bstr)) && bstr) {
                                    UINT len = SysStringLen(bstr);
                                    if (len > 0) {
                                        if (!joined.empty() && joined.back() != L'\n') {
                                            joined.push_back(L' ');
                                            --remainingBudget;
                                        }
                                        int take = static_cast<int>(len);
                                        if (take > remainingBudget) take = remainingBudget;
                                        if (take > 0) {
                                            joined.append(bstr, static_cast<size_t>(take));
                                            remainingBudget -= take;
                                        }
                                    }
                                    SysFreeString(bstr);
                                }
                                pRange->Release();
                            }
                        }

                        if (!joined.empty()) {
                            int toCopy = static_cast<int>(joined.size());
                            if (toCopy >= maxChars) toCopy = maxChars - 1;
                            wmemcpy(outBuf, joined.data(), static_cast<size_t>(toCopy));
                            outBuf[toCopy] = L'\0';
                            copied = toCopy;
                        }
                    }
                    pRanges->Release();
                }
                pTextPattern->Release();
            }
            pPatternUnk->Release();
        }
        pFocused->Release();
    }

    return copied;
}
