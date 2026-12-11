#pragma once

#include <windows.h>
#include <cstdint>
#include <string>

struct HostResponse {
    bool connected = false;
    bool eatKey = false;
    bool shouldCommit = false;
    bool sessionActive = false;
    bool asciiMode = false;
    bool enToZhMode = false;
    int64_t requestId = 0;
    int64_t contextVersion = 0;
    std::wstring commitText;
};

class PipeClient {
public:
    PipeClient();
    ~PipeClient();

    std::wstring GetPipeName() const { return m_pipeName; }

    HostResponse SendKeyEvent(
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
        int caretHeight);

    HostResponse SendContextChanged(
        int64_t contextVersion,
        uint64_t hwnd,
        const char* reason);

    HostResponse SendToggleAsciiMode(
        int64_t contextVersion,
        uint64_t hwnd,
        int caretX,
        int caretY,
        int caretHeight);

    HostResponse PollPendingCommit(
        int64_t contextVersion,
        uint64_t hwnd);

    void Close();

private:
    bool EnsureConnected();
    bool WriteAllOverlapped(const char* data, DWORD len, DWORD timeoutMs);
    bool ReadChunkOverlapped(char* buf, DWORD bufSize, DWORD& outRead, DWORD timeoutMs);
    bool SendAndReceiveLine(const char* payload, DWORD payloadLen, std::string& outLine);
    static HostResponse ParseResponse(const std::string& jsonLine);
    static std::wstring BuildCurrentUserPipeName();

    std::wstring m_pipeName;
    HANDLE m_hPipe = INVALID_HANDLE_VALUE;
    HANDLE m_hIoEvent = nullptr;
    std::string m_rxCarry;
    ULONGLONG m_lastConnectFailTick = 0;
};
