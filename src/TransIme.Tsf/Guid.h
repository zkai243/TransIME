#pragma once

#include <windows.h>
#include <guiddef.h>

// {7F4B2C91-5E8A-4D3B-9C12-6A7E8F90B101}
static const CLSID CLSID_TransImeTextService = {
    0x7f4b2c91, 0x5e8a, 0x4d3b, { 0x9c, 0x12, 0x6a, 0x7e, 0x8f, 0x90, 0xb1, 0x01 }
};

// {7F4B2C91-5E8A-4D3B-9C12-6A7E8F90B102}
static const GUID GUID_TransImeProfile = {
    0x7f4b2c91, 0x5e8a, 0x4d3b, { 0x9c, 0x12, 0x6a, 0x7e, 0x8f, 0x90, 0xb1, 0x02 }
};

// {7F4B2C91-5E8A-4D3B-9C12-6A7E8F90B103}
static const GUID GUID_TransImePreservedKey_Shift = {
    0x7f4b2c91, 0x5e8a, 0x4d3b, { 0x9c, 0x12, 0x6a, 0x7e, 0x8f, 0x90, 0xb1, 0x03 }
};

// {7F4B2C91-5E8A-4D3B-9C12-6A7E8F90B104}
static const GUID GUID_TransImePreservedKey_CtrlSpace = {
    0x7f4b2c91, 0x5e8a, 0x4d3b, { 0x9c, 0x12, 0x6a, 0x7e, 0x8f, 0x90, 0xb1, 0x04 }
};

// TSF preserved key modifier flags (define if missing in MinGW headers)
#ifndef TF_MOD_CONTROL
#define TF_MOD_CONTROL 0x0002
#endif
#ifndef TF_MOD_ON_KEYUP
#define TF_MOD_ON_KEYUP 0x0200
#endif

// Windows 8+ / Windows 11 TSF capability category GUIDs (define if missing in MinGW headers)
#ifndef GUID_TFCAT_TIPCAP_IMMERSIVESUPPORT
static const GUID TRANSIME_GUID_TFCAT_TIPCAP_IMMERSIVESUPPORT = {
    0x13a016df, 0x560b, 0x46cd, { 0x94, 0x7a, 0x4c, 0x3a, 0xf1, 0xe0, 0xe3, 0x5d }
};
#else
#define TRANSIME_GUID_TFCAT_TIPCAP_IMMERSIVESUPPORT GUID_TFCAT_TIPCAP_IMMERSIVESUPPORT
#endif

#ifndef GUID_TFCAT_TIPCAP_SYSTRAYSUPPORT
static const GUID TRANSIME_GUID_TFCAT_TIPCAP_SYSTRAYSUPPORT = {
    0x25504fb4, 0x7bab, 0x4bc1, { 0x9c, 0x69, 0xcf, 0x81, 0x89, 0x0f, 0x0e, 0xf5 }
};
#else
#define TRANSIME_GUID_TFCAT_TIPCAP_SYSTRAYSUPPORT GUID_TFCAT_TIPCAP_SYSTRAYSUPPORT
#endif

#ifndef GUID_TFCAT_TIPCAP_UIELEMENTENABLED
static const GUID TRANSIME_GUID_TFCAT_TIPCAP_UIELEMENTENABLED = {
    0x49d2f9ce, 0x1f5e, 0x11d7, { 0xa6, 0xd3, 0x00, 0x06, 0x5b, 0x84, 0x43, 0x5c }
};
#else
#define TRANSIME_GUID_TFCAT_TIPCAP_UIELEMENTENABLED GUID_TFCAT_TIPCAP_UIELEMENTENABLED
#endif

static constexpr LANGID TRANSIME_LANGID = MAKELANGID(LANG_CHINESE, SUBLANG_CHINESE_SIMPLIFIED);
static constexpr wchar_t TRANSIME_DISPLAY_NAME[] = L"TransIME \u4e2d\u6587\u8bd1\u82f1\u8f93\u5165\u6cd5";
