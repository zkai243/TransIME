#include "PipeClient.h"

#include <cinttypes>
#include <cstdio>
#include <cstdlib>
#include <sddl.h>
#include <vector>

namespace {

constexpr DWORD kPipeWriteTimeoutMs = 60;
constexpr DWORD kPipeReadTimeoutMs = 80;

std::wstring Utf8ToWide(const std::string& utf8) {
    if (utf8.empty()) return L"";
    int len = MultiByteToWideChar(CP_UTF8, 0, utf8.data(), static_cast<int>(utf8.size()), nullptr, 0);
    if (len <= 0) return L"";
    std::wstring result(static_cast<size_t>(len), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, utf8.data(), static_cast<int>(utf8.size()), result.data(), len);
    return result;
}

void AppendUtf8Codepoint(std::string& out, uint32_t cp) {
    if (cp < 0x80) {
        out.push_back(static_cast<char>(cp));
    } else if (cp < 0x800) {
        out.push_back(static_cast<char>(0xC0 | (cp >> 6)));
        out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
    } else if (cp < 0x10000) {
        out.push_back(static_cast<char>(0xE0 | (cp >> 12)));
        out.push_back(static_cast<char>(0x80 | ((cp >> 6) & 0x3F)));
        out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
    } else if (cp <= 0x10FFFF) {
        out.push_back(static_cast<char>(0xF0 | (cp >> 18)));
        out.push_back(static_cast<char>(0x80 | ((cp >> 12) & 0x3F)));
        out.push_back(static_cast<char>(0x80 | ((cp >> 6) & 0x3F)));
        out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
    }
}

bool ParseHex4(const std::string& s, size_t pos, uint32_t& outVal) {
    if (pos + 4 > s.size()) return false;
    uint32_t v = 0;
    for (size_t k = 0; k < 4; ++k) {
        char c = s[pos + k];
        v <<= 4;
        if (c >= '0' && c <= '9') v |= static_cast<uint32_t>(c - '0');
        else if (c >= 'a' && c <= 'f') v |= static_cast<uint32_t>(10 + (c - 'a'));
        else if (c >= 'A' && c <= 'F') v |= static_cast<uint32_t>(10 + (c - 'A'));
        else return false;
    }
    outVal = v;
    return true;
}

std::string UnescapeJsonString(const std::string& raw) {
    std::string out;
    out.reserve(raw.size());
    for (size_t i = 0; i < raw.size(); ++i) {
        if (raw[i] == '\\' && i + 1 < raw.size()) {
            char next = raw[++i];
            switch (next) {
                case '"': out.push_back('"'); break;
                case '\\': out.push_back('\\'); break;
                case '/': out.push_back('/'); break;
                case 'n': out.push_back('\n'); break;
                case 'r': out.push_back('\r'); break;
                case 't': out.push_back('\t'); break;
                case 'u': {
                    uint32_t cp = 0;
                    if (ParseHex4(raw, i + 1, cp)) {
                        i += 4;
                        // Combine UTF-16 surrogate pair (\uD800..\uDBFF + \uDC00..\uDFFF)
                        if (cp >= 0xD800 && cp <= 0xDBFF &&
                            i + 6 < raw.size() && raw[i + 1] == '\\' && raw[i + 2] == 'u') {
                            uint32_t low = 0;
                            if (ParseHex4(raw, i + 3, low) && low >= 0xDC00 && low <= 0xDFFF) {
                                cp = 0x10000 + (((cp - 0xD800) << 10) | (low - 0xDC00));
                                i += 6;
                            }
                        }
                        AppendUtf8Codepoint(out, cp);
                    }
                    break;
                }
                default: out.push_back(next); break;
            }
        } else {
            out.push_back(raw[i]);
        }
    }
    return out;
}

bool ExtractJsonBool(const std::string& json, const char* key, bool defaultVal = false) {
    std::string pattern = std::string("\"") + key + "\":";
    size_t pos = json.find(pattern);
    if (pos == std::string::npos) return defaultVal;
    pos += pattern.size();
    while (pos < json.size() && (json[pos] == ' ' || json[pos] == '\t')) ++pos;
    if (json.compare(pos, 4, "true") == 0) return true;
    if (json.compare(pos, 5, "false") == 0) return false;
    return defaultVal;
}

int64_t ExtractJsonInt64(const std::string& json, const char* key, int64_t defaultVal = 0) {
    std::string pattern = std::string("\"") + key + "\":";
    size_t pos = json.find(pattern);
    if (pos == std::string::npos) return defaultVal;
    pos += pattern.size();
    while (pos < json.size() && (json[pos] == ' ' || json[pos] == '\t')) ++pos;
    if (pos >= json.size()) return defaultVal;
    char* endPtr = nullptr;
    long long parsed = std::strtoll(json.c_str() + pos, &endPtr, 10);
    return (endPtr != json.c_str() + pos) ? static_cast<int64_t>(parsed) : defaultVal;
}

std::string ExtractJsonString(const std::string& json, const char* key) {
    std::string pattern = std::string("\"") + key + "\":\"";
    size_t pos = json.find(pattern);
    if (pos == std::string::npos) return "";
    pos += pattern.size();
    std::string raw;
    bool escaped = false;
    for (size_t i = pos; i < json.size(); ++i) {
        char c = json[i];
        if (escaped) {
            raw.push_back('\\');
            raw.push_back(c);
            escaped = false;
        } else if (c == '\\') {
            escaped = true;
        } else if (c == '"') {
            break;
        } else {
            raw.push_back(c);
        }
    }
    return UnescapeJsonString(raw);
}

} // namespace

PipeClient::PipeClient() {
    m_pipeName = BuildCurrentUserPipeName();
    m_hIoEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
}

PipeClient::~PipeClient() {
    Close();
    if (m_hIoEvent) {
        CloseHandle(m_hIoEvent);
        m_hIoEvent = nullptr;
    }
}

std::wstring PipeClient::BuildCurrentUserPipeName() {
    std::wstring pipeName = L"\\\\.\\pipe\\TransImePipe_default";
    HANDLE hToken = nullptr;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &hToken)) {
        return pipeName;
    }

    DWORD len = 0;
    GetTokenInformation(hToken, TokenUser, nullptr, 0, &len);
    if (len > 0) {
        std::vector<BYTE> buffer(len);
        if (GetTokenInformation(hToken, TokenUser, buffer.data(), len, &len)) {
            auto* tokenUser = reinterpret_cast<TOKEN_USER*>(buffer.data());
            LPWSTR sidStr = nullptr;
            if (ConvertSidToStringSidW(tokenUser->User.Sid, &sidStr) && sidStr != nullptr) {
                pipeName = std::wstring(L"\\\\.\\pipe\\TransImePipe_") + sidStr;
                LocalFree(sidStr);
            }
        }
    }
    CloseHandle(hToken);
    return pipeName;
}

void PipeClient::Close() {
    m_rxCarry.clear();
    if (m_hPipe != INVALID_HANDLE_VALUE) {
        CloseHandle(m_hPipe);
        m_hPipe = INVALID_HANDLE_VALUE;
    }
}

bool PipeClient::EnsureConnected() {
    if (m_hPipe != INVALID_HANDLE_VALUE) {
        return true;
    }
    if (!m_hIoEvent) {
        return false;
    }

    // Backoff 300ms after failed connection so typing never stutters if Host is closed.
    ULONGLONG now = GetTickCount64();
    if (m_lastConnectFailTick != 0 && (now - m_lastConnectFailTick) < 300) {
        return false;
    }

    HANDLE hPipe = CreateFileW(
        m_pipeName.c_str(),
        GENERIC_READ | GENERIC_WRITE,
        0,
        nullptr,
        OPEN_EXISTING,
        FILE_FLAG_OVERLAPPED,
        nullptr);

    if (hPipe == INVALID_HANDLE_VALUE) {
        if (GetLastError() == ERROR_PIPE_BUSY) {
            if (WaitNamedPipeW(m_pipeName.c_str(), 40)) {
                hPipe = CreateFileW(
                    m_pipeName.c_str(),
                    GENERIC_READ | GENERIC_WRITE,
                    0,
                    nullptr,
                    OPEN_EXISTING,
                    FILE_FLAG_OVERLAPPED,
                    nullptr);
            }
        }
    }

    if (hPipe == INVALID_HANDLE_VALUE) {
        m_lastConnectFailTick = now;
        return false;
    }

    DWORD mode = PIPE_READMODE_BYTE;
    SetNamedPipeHandleState(hPipe, &mode, nullptr, nullptr);
    m_hPipe = hPipe;
    m_rxCarry.clear();
    m_lastConnectFailTick = 0;
    return true;
}

bool PipeClient::WriteAllOverlapped(const char* data, DWORD len, DWORD timeoutMs) {
    ResetEvent(m_hIoEvent);
    OVERLAPPED ov = {};
    ov.hEvent = m_hIoEvent;
    DWORD written = 0;

    if (!WriteFile(m_hPipe, data, len, &written, &ov)) {
        if (GetLastError() != ERROR_IO_PENDING) {
            return false;
        }
        DWORD wait = WaitForSingleObject(m_hIoEvent, timeoutMs);
        if (wait != WAIT_OBJECT_0) {
            CancelIoEx(m_hPipe, &ov);
            GetOverlappedResult(m_hPipe, &ov, &written, TRUE);
            return false;
        }
        if (!GetOverlappedResult(m_hPipe, &ov, &written, FALSE)) {
            return false;
        }
    }
    return written == len;
}

bool PipeClient::ReadChunkOverlapped(char* buf, DWORD bufSize, DWORD& outRead, DWORD timeoutMs) {
    ResetEvent(m_hIoEvent);
    OVERLAPPED ov = {};
    ov.hEvent = m_hIoEvent;
    outRead = 0;

    if (!ReadFile(m_hPipe, buf, bufSize, &outRead, &ov)) {
        if (GetLastError() != ERROR_IO_PENDING) {
            return false;
        }
        DWORD wait = WaitForSingleObject(m_hIoEvent, timeoutMs);
        if (wait != WAIT_OBJECT_0) {
            CancelIoEx(m_hPipe, &ov);
            GetOverlappedResult(m_hPipe, &ov, &outRead, TRUE);
            return false;
        }
        if (!GetOverlappedResult(m_hPipe, &ov, &outRead, FALSE)) {
            return false;
        }
    }
    return outRead > 0;
}

bool PipeClient::SendAndReceiveLine(const char* payload, DWORD payloadLen, std::string& outLine) {
    if (!payload || payloadLen == 0) {
        return false;
    }
    if (!EnsureConnected()) {
        return false;
    }

    if (!WriteAllOverlapped(payload, payloadLen, kPipeWriteTimeoutMs)) {
        m_lastConnectFailTick = GetTickCount64();
        Close();
        return false;
    }

    outLine.clear();
    char chunk[512];
    while (true) {
        size_t nlPos = m_rxCarry.find('\n');
        if (nlPos != std::string::npos) {
            outLine.assign(m_rxCarry.data(), nlPos);
            if (!outLine.empty() && outLine.back() == '\r') {
                outLine.pop_back();
            }
            m_rxCarry.erase(0, nlPos + 1);
            return true;
        }

        if (m_rxCarry.size() > 65536) {
            Close();
            return false;
        }

        DWORD bytesRead = 0;
        if (!ReadChunkOverlapped(chunk, sizeof(chunk), bytesRead, kPipeReadTimeoutMs)) {
            m_lastConnectFailTick = GetTickCount64();
            Close();
            return false;
        }
        m_rxCarry.append(chunk, bytesRead);
    }
}

HostResponse PipeClient::ParseResponse(const std::string& jsonLine) {
    HostResponse resp;
    resp.connected = true;
    resp.eatKey = ExtractJsonBool(jsonLine, "eatKey", false);
    resp.shouldCommit = ExtractJsonBool(jsonLine, "shouldCommit", false);
    resp.sessionActive = ExtractJsonBool(jsonLine, "sessionActive", false);
    resp.asciiMode = ExtractJsonBool(jsonLine, "asciiMode", false);
    resp.enToZhMode = ExtractJsonBool(jsonLine, "enToZhMode", false);
    resp.requestId = ExtractJsonInt64(jsonLine, "requestId", 0);
    resp.contextVersion = ExtractJsonInt64(jsonLine, "contextVersion", 0);
    std::string textUtf8 = ExtractJsonString(jsonLine, "commitText");
    if (!textUtf8.empty()) {
        resp.commitText = Utf8ToWide(textUtf8);
    }
    return resp;
}

HostResponse PipeClient::SendKeyEvent(
    const char* eventType,
    uint32_t vkCode,
    uint32_t scanCode,
    bool ctrl,
    bool shift,
    bool alt,
    bool capsLock,
    int64_t contextVersion,
    uint64_t hwnd,
    int caretX,
    int caretY,
    int caretHeight) {
    char buf[384];
    int n = std::snprintf(
        buf, sizeof(buf),
        "{\"type\":\"%s\",\"vkCode\":%" PRIu32 ",\"scanCode\":%" PRIu32
        ",\"ctrl\":%s,\"shift\":%s,\"alt\":%s,\"capsLock\":%s"
        ",\"contextVersion\":%" PRId64 ",\"hwnd\":%" PRIu64
        ",\"caretX\":%d,\"caretY\":%d,\"caretHeight\":%d}\n",
        eventType ? eventType : "",
        vkCode,
        scanCode,
        ctrl ? "true" : "false",
        shift ? "true" : "false",
        alt ? "true" : "false",
        capsLock ? "true" : "false",
        contextVersion,
        hwnd,
        caretX,
        caretY,
        caretHeight);
    if (n <= 0 || static_cast<size_t>(n) >= sizeof(buf)) {
        return HostResponse{};
    }

    std::string reply;
    if (!SendAndReceiveLine(buf, static_cast<DWORD>(n), reply)) {
        return HostResponse{};
    }
    return ParseResponse(reply);
}

HostResponse PipeClient::SendContextChanged(
    int64_t contextVersion,
    uint64_t hwnd,
    const char* reason) {
    char buf[256];
    int n = std::snprintf(
        buf, sizeof(buf),
        "{\"type\":\"context_changed\",\"contextVersion\":%" PRId64
        ",\"hwnd\":%" PRIu64 ",\"reason\":\"%s\"}\n",
        contextVersion,
        hwnd,
        reason ? reason : "");
    if (n <= 0 || static_cast<size_t>(n) >= sizeof(buf)) {
        return HostResponse{};
    }

    std::string reply;
    if (!SendAndReceiveLine(buf, static_cast<DWORD>(n), reply)) {
        return HostResponse{};
    }
    return ParseResponse(reply);
}

HostResponse PipeClient::SendToggleAsciiMode(
    int64_t contextVersion,
    uint64_t hwnd,
    int caretX,
    int caretY,
    int caretHeight) {
    char buf[256];
    int n = std::snprintf(
        buf, sizeof(buf),
        "{\"type\":\"toggle_ascii_mode\",\"contextVersion\":%" PRId64
        ",\"hwnd\":%" PRIu64 ",\"caretX\":%d,\"caretY\":%d,\"caretHeight\":%d}\n",
        contextVersion,
        hwnd,
        caretX,
        caretY,
        caretHeight);
    if (n <= 0 || static_cast<size_t>(n) >= sizeof(buf)) {
        return HostResponse{};
    }

    std::string reply;
    if (!SendAndReceiveLine(buf, static_cast<DWORD>(n), reply)) {
        return HostResponse{};
    }
    return ParseResponse(reply);
}

HostResponse PipeClient::PollPendingCommit(
    int64_t contextVersion,
    uint64_t hwnd) {
    char buf[192];
    int n = std::snprintf(
        buf, sizeof(buf),
        "{\"type\":\"poll_commit\",\"contextVersion\":%" PRId64
        ",\"hwnd\":%" PRIu64 "}\n",
        contextVersion,
        hwnd);
    if (n <= 0 || static_cast<size_t>(n) >= sizeof(buf)) {
        return HostResponse{};
    }

    std::string reply;
    if (!SendAndReceiveLine(buf, static_cast<DWORD>(n), reply)) {
        return HostResponse{};
    }
    return ParseResponse(reply);
}
