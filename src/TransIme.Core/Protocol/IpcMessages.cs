using System.Text.Json.Serialization;

namespace TransIme.Core.Protocol;

public sealed class TsfRequest
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    [JsonPropertyName("vkCode")]
    public uint VkCode { get; set; }

    [JsonPropertyName("scanCode")]
    public uint ScanCode { get; set; }

    [JsonPropertyName("ctrl")]
    public bool Ctrl { get; set; }

    [JsonPropertyName("shift")]
    public bool Shift { get; set; }

    [JsonPropertyName("alt")]
    public bool Alt { get; set; }

    [JsonPropertyName("capsLock")]
    public bool CapsLock { get; set; }

    [JsonPropertyName("contextVersion")]
    public long ContextVersion { get; set; }

    [JsonPropertyName("hwnd")]
    public ulong Hwnd { get; set; }

    [JsonPropertyName("caretX")]
    public int CaretX { get; set; }

    [JsonPropertyName("caretY")]
    public int CaretY { get; set; }

    [JsonPropertyName("caretHeight")]
    public int CaretHeight { get; set; }

    [JsonPropertyName("reason")]
    public string? Reason { get; set; }
}

public sealed class HostReply
{
    [JsonPropertyName("eatKey")]
    public bool EatKey { get; set; }

    [JsonPropertyName("shouldCommit")]
    public bool ShouldCommit { get; set; }

    [JsonPropertyName("sessionActive")]
    public bool SessionActive { get; set; }

    [JsonPropertyName("asciiMode")]
    public bool AsciiMode { get; set; }

    [JsonPropertyName("enToZhMode")]
    public bool EnToZhMode { get; set; }

    [JsonPropertyName("requestId")]
    public long RequestId { get; set; }

    [JsonPropertyName("contextVersion")]
    public long ContextVersion { get; set; }

    [JsonPropertyName("commitText")]
    public string CommitText { get; set; } = string.Empty;
}
