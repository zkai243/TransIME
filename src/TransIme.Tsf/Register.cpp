#include <windows.h>
#include <msctf.h>
#include <strsafe.h>
#include "Guid.h"

extern HINSTANCE g_hInst;

namespace {

bool GuidToString(REFGUID guid, wchar_t* outBuf, size_t cch) {
    return StringFromGUID2(guid, outBuf, static_cast<int>(cch)) > 0;
}

bool RegisterServer() {
    wchar_t clsidStr[64] = {};
    if (!GuidToString(CLSID_TransImeTextService, clsidStr, ARRAYSIZE(clsidStr))) {
        return false;
    }

    wchar_t keyPath[256] = {};
    StringCchPrintfW(keyPath, ARRAYSIZE(keyPath), L"CLSID\\%s", clsidStr);

    HKEY hKey = nullptr;
    if (RegCreateKeyExW(HKEY_CLASSES_ROOT, keyPath, 0, nullptr, REG_OPTION_NON_VOLATILE, KEY_WRITE, nullptr, &hKey, nullptr) != ERROR_SUCCESS) {
        return false;
    }

    RegSetValueExW(
        hKey,
        nullptr,
        0,
        REG_SZ,
        reinterpret_cast<const BYTE*>(TRANSIME_DISPLAY_NAME),
        static_cast<DWORD>((wcslen(TRANSIME_DISPLAY_NAME) + 1) * sizeof(wchar_t)));

    HKEY hInProc = nullptr;
    if (RegCreateKeyExW(hKey, L"InprocServer32", 0, nullptr, REG_OPTION_NON_VOLATILE, KEY_WRITE, nullptr, &hInProc, nullptr) != ERROR_SUCCESS) {
        RegCloseKey(hKey);
        return false;
    }

    wchar_t modulePath[1024] = {};
    DWORD len = GetModuleFileNameW(g_hInst, modulePath, ARRAYSIZE(modulePath));
    if (len == 0 || len >= ARRAYSIZE(modulePath)) {
        RegCloseKey(hInProc);
        RegCloseKey(hKey);
        return false;
    }
    RegSetValueExW(
        hInProc,
        nullptr,
        0,
        REG_SZ,
        reinterpret_cast<const BYTE*>(modulePath),
        static_cast<DWORD>((wcslen(modulePath) + 1) * sizeof(wchar_t)));

    const wchar_t threadingModel[] = L"Apartment";
    RegSetValueExW(
        hInProc,
        L"ThreadingModel",
        0,
        REG_SZ,
        reinterpret_cast<const BYTE*>(threadingModel),
        static_cast<DWORD>((wcslen(threadingModel) + 1) * sizeof(wchar_t)));

    RegCloseKey(hInProc);
    RegCloseKey(hKey);
    return true;
}

void UnregisterServer() {
    wchar_t clsidStr[64] = {};
    if (!GuidToString(CLSID_TransImeTextService, clsidStr, ARRAYSIZE(clsidStr))) {
        return;
    }

    wchar_t keyPath[256] = {};
    StringCchPrintfW(keyPath, ARRAYSIZE(keyPath), L"CLSID\\%s", clsidStr);
    RegDeleteTreeW(HKEY_CLASSES_ROOT, keyPath);
}

bool RegisterProfiles() {
    ITfInputProcessorProfileMgr* pProfileMgr = nullptr;
    HRESULT hr = CoCreateInstance(
        CLSID_TF_InputProcessorProfiles,
        nullptr,
        CLSCTX_INPROC_SERVER,
        IID_ITfInputProcessorProfileMgr,
        reinterpret_cast<void**>(&pProfileMgr));

    if (FAILED(hr) || !pProfileMgr) {
        return false;
    }

    wchar_t modulePath[1024] = {};
    DWORD len = GetModuleFileNameW(g_hInst, modulePath, ARRAYSIZE(modulePath));
    if (len == 0 || len >= ARRAYSIZE(modulePath)) {
        pProfileMgr->Release();
        return false;
    }

    hr = pProfileMgr->RegisterProfile(
        CLSID_TransImeTextService,
        TRANSIME_LANGID,
        GUID_TransImeProfile,
        TRANSIME_DISPLAY_NAME,
        static_cast<ULONG>(wcslen(TRANSIME_DISPLAY_NAME)),
        modulePath,
        static_cast<ULONG>(wcslen(modulePath)),
        0,
        nullptr,
        0,
        TRUE,
        0);

    pProfileMgr->Release();
    return SUCCEEDED(hr);
}

void UnregisterProfiles() {
    ITfInputProcessorProfileMgr* pProfileMgr = nullptr;
    HRESULT hr = CoCreateInstance(
        CLSID_TF_InputProcessorProfiles,
        nullptr,
        CLSCTX_INPROC_SERVER,
        IID_ITfInputProcessorProfileMgr,
        reinterpret_cast<void**>(&pProfileMgr));

    if (SUCCEEDED(hr) && pProfileMgr) {
        pProfileMgr->UnregisterProfile(CLSID_TransImeTextService, TRANSIME_LANGID, GUID_TransImeProfile, 0);
        pProfileMgr->Release();
    }
}

bool RegisterCategories() {
    ITfCategoryMgr* pCategoryMgr = nullptr;
    HRESULT hr = CoCreateInstance(
        CLSID_TF_CategoryMgr,
        nullptr,
        CLSCTX_INPROC_SERVER,
        IID_ITfCategoryMgr,
        reinterpret_cast<void**>(&pCategoryMgr));

    if (FAILED(hr) || !pCategoryMgr) {
        return false;
    }

    const GUID categories[] = {
        GUID_TFCAT_TIP_KEYBOARD,
        TRANSIME_GUID_TFCAT_TIPCAP_IMMERSIVESUPPORT,
        TRANSIME_GUID_TFCAT_TIPCAP_SYSTRAYSUPPORT,
        TRANSIME_GUID_TFCAT_TIPCAP_UIELEMENTENABLED,
    };

    for (const GUID& cat : categories) {
        pCategoryMgr->RegisterCategory(CLSID_TransImeTextService, cat, CLSID_TransImeTextService);
    }

    pCategoryMgr->Release();
    return true;
}

void UnregisterCategories() {
    ITfCategoryMgr* pCategoryMgr = nullptr;
    HRESULT hr = CoCreateInstance(
        CLSID_TF_CategoryMgr,
        nullptr,
        CLSCTX_INPROC_SERVER,
        IID_ITfCategoryMgr,
        reinterpret_cast<void**>(&pCategoryMgr));

    if (SUCCEEDED(hr) && pCategoryMgr) {
        const GUID categories[] = {
            GUID_TFCAT_TIP_KEYBOARD,
            TRANSIME_GUID_TFCAT_TIPCAP_IMMERSIVESUPPORT,
            TRANSIME_GUID_TFCAT_TIPCAP_SYSTRAYSUPPORT,
            TRANSIME_GUID_TFCAT_TIPCAP_UIELEMENTENABLED,
        };
        for (const GUID& cat : categories) {
            pCategoryMgr->UnregisterCategory(CLSID_TransImeTextService, cat, CLSID_TransImeTextService);
        }
        pCategoryMgr->Release();
    }
}

} // namespace

STDAPI DllRegisterServer() {
    HRESULT hrCo = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    bool ok = RegisterServer() && RegisterProfiles() && RegisterCategories();
    if (SUCCEEDED(hrCo)) {
        CoUninitialize();
    }
    return ok ? S_OK : E_FAIL;
}

STDAPI DllUnregisterServer() {
    HRESULT hrCo = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    UnregisterCategories();
    UnregisterProfiles();
    UnregisterServer();
    if (SUCCEEDED(hrCo)) {
        CoUninitialize();
    }
    return S_OK;
}
