using System.Runtime.InteropServices;
using System.Windows;
using TransIme.Core.Selection;
using Application = System.Windows.Application;
using Clipboard = System.Windows.Clipboard;
using DataFormats = System.Windows.DataFormats;
using DataObject = System.Windows.DataObject;

namespace TransIme.Host.Native;

public enum CaptureMethod
{
    None,
    UiAutomation,
    ClipboardFallback,
    ScreenshotOcr
}

public sealed record SelectionCaptureResult(
    bool Success,
    string Text,
    CaptureMethod Method,
    int AnchorX,
    int AnchorY,
    string? FailureReason = null);

/// <summary>
/// Captures user-selected text ONLY when explicitly triggered by the translation hotkey.
/// Strategy:
/// 1. Direct COM IUIAutomation8 (UIAutomationCore.dll) TextPattern.GetSelection on an MTA thread
///    (avoids the .NET 8 WPF UIAutomationClient RawTextRange_GetText AccessViolationException bug).
/// 2. Optional explicit clipboard fallback guarded by GetClipboardSequenceNumber(), multi-format
///    clipboard backup (text, HTML, RTF, images, file drop lists), and dynamic hotkey release.
/// </summary>
public static class SelectionTextCapturer
{
    private static readonly string[] RestorableTextFormats =
    [
        DataFormats.UnicodeText,
        DataFormats.Text,
        DataFormats.Html,
        DataFormats.Rtf,
        DataFormats.CommaSeparatedValue
    ];

    public static async Task<SelectionCaptureResult> CaptureAsync(bool allowClipboardFallback, uint triggeredVk = 0)
    {
        GetCursorPos(out var cursorPt);

        // 1. Try direct COM IUIAutomation8 with short timeout
        var uiaTask = Task.Run(() => TryCaptureViaComUiAutomation(cursorPt));
        var completed = await Task.WhenAny(uiaTask, Task.Delay(300));
        if (completed == uiaTask && uiaTask.Result != null)
        {
            return uiaTask.Result;
        }

        if (!allowClipboardFallback)
        {
            return new SelectionCaptureResult(
                false,
                string.Empty,
                CaptureMethod.None,
                cursorPt.X,
                cursorPt.Y,
                "当前应用不支持 UI Automation 直接取文，且未开启剪贴板回退（可在控制台开启回退）。");
        }

        // 2. Explicit clipboard fallback with dynamic modifier release + sequence-number safety guard
        return await TryCaptureViaSafeClipboardFallbackAsync(cursorPt, triggeredVk);
    }

    private static SelectionCaptureResult? TryCaptureViaComUiAutomation(POINT fallbackPt)
    {
        try
        {
            char[] buffer = new char[4096];
            int len = GetFocusedSelectionText(buffer, buffer.Length);
            if (len <= 0) return null;

            string selected = new string(buffer, 0, len).Trim();
            if (string.IsNullOrEmpty(selected)) return null;

            return new SelectionCaptureResult(true, selected, CaptureMethod.UiAutomation, fallbackPt.X, fallbackPt.Y);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<SelectionCaptureResult> TryCaptureViaSafeClipboardFallbackAsync(POINT cursorPt, uint triggeredVk)
    {
        // Wait briefly for user's Alt / Shift / trigger key to release (up to 160ms) so target app receives clean Ctrl+C
        for (int i = 0; i < 8; i++)
        {
            bool altDown = (GetAsyncKeyState(0x12) & 0x8000) != 0;
            bool shiftDown = (GetAsyncKeyState(0x10) & 0x8000) != 0;
            bool triggerDown = triggeredVk != 0 && (GetAsyncKeyState((int)triggeredVk) & 0x8000) != 0;
            if (!altDown && !shiftDown && !triggerDown) break;
            await Task.Delay(20);
        }

        uint seqBefore = GetClipboardSequenceNumber();
        DataObject? priorSnapshot = null;
        bool hadAnyPriorContent = false;

        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            priorSnapshot = SnapshotClipboardSafe(out hadAnyPriorContent);
        });

        SendCleanCtrlC(triggeredVk);

        uint seqAfterCopy = seqBefore;
        for (int i = 0; i < 15; i++)
        {
            await Task.Delay(20);
            uint now = GetClipboardSequenceNumber();
            if (now != seqBefore)
            {
                seqAfterCopy = now;
                break;
            }
        }

        if (seqAfterCopy == seqBefore)
        {
            return new SelectionCaptureResult(
                false,
                string.Empty,
                CaptureMethod.None,
                cursorPt.X,
                cursorPt.Y,
                "未能读取到选中文字（请确认已选中文本，或目标窗口属于管理员权限应用）。");
        }

        string captured = string.Empty;
        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    captured = Clipboard.GetText().Trim();
                }

                // Hard safety check: only restore prior clipboard if user has NOT updated clipboard meanwhile
                uint currentSeq = GetClipboardSequenceNumber();
                if (SelectionTranslationService.ShouldRestoreClipboard(seqAfterCopy, currentSeq))
                {
                    if (hadAnyPriorContent && priorSnapshot != null)
                    {
                        Clipboard.SetDataObject(priorSnapshot, copy: true);
                    }
                    else if (!hadAnyPriorContent)
                    {
                        Clipboard.Clear();
                    }
                }
            }
            catch { }
        });

        if (string.IsNullOrEmpty(captured))
        {
            return new SelectionCaptureResult(
                false,
                string.Empty,
                CaptureMethod.None,
                cursorPt.X,
                cursorPt.Y,
                "剪贴板回退未获取到文本内容。");
        }

        return new SelectionCaptureResult(true, captured, CaptureMethod.ClipboardFallback, cursorPt.X, cursorPt.Y);
    }

    /// <summary>
    /// Clones text, rich text, HTML, bitmap screenshots, and Explorer file-drop lists into a detached
    /// DataObject so non-text clipboard items are never lost during temporary Ctrl+C fallback.
    /// </summary>
    private static DataObject? SnapshotClipboardSafe(out bool hadContent)
    {
        hadContent = false;
        try
        {
            var raw = Clipboard.GetDataObject();
            if (raw == null) return null;

            var clone = new DataObject();
            foreach (string fmt in RestorableTextFormats)
            {
                if (raw.GetDataPresent(fmt))
                {
                    object? data = raw.GetData(fmt);
                    if (data != null)
                    {
                        clone.SetData(fmt, data);
                        hadContent = true;
                    }
                }
            }

            if (Clipboard.ContainsImage())
            {
                var img = Clipboard.GetImage();
                if (img != null)
                {
                    clone.SetImage(img);
                    hadContent = true;
                }
            }

            if (Clipboard.ContainsFileDropList())
            {
                var files = Clipboard.GetFileDropList();
                if (files is { Count: > 0 })
                {
                    clone.SetFileDropList(files);
                    hadContent = true;
                }
            }

            return hadContent ? clone : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsKeyDown(ushort vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private static void AddKeyUpIfPressed(List<INPUT> list, ushort vk)
    {
        if (IsKeyDown(vk))
        {
            list.Add(MakeKeyInput(vk, keyUp: true));
        }
    }

    private static void SendCleanCtrlC(uint triggeredVk)
    {
        var list = new List<INPUT>(12);
        // Only release modifiers/trigger keys that are actually held down so we never inject
        // spurious Shift/D/T key-ups into target apps or TSF PreservedKey handlers.
        AddKeyUpIfPressed(list, 0xA4); // VK_LMENU
        AddKeyUpIfPressed(list, 0xA5); // VK_RMENU
        AddKeyUpIfPressed(list, 0xA0); // VK_LSHIFT
        AddKeyUpIfPressed(list, 0xA1); // VK_RSHIFT
        AddKeyUpIfPressed(list, 0x5B); // VK_LWIN
        AddKeyUpIfPressed(list, 0x5C); // VK_RWIN

        if (triggeredVk is > 0 and <= 0xFF and not (0x10 or 0x11 or 0x12 or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5))
        {
            AddKeyUpIfPressed(list, (ushort)triggeredVk);
        }

        bool ctrlAlreadyDown = IsKeyDown(0xA2) || IsKeyDown(0xA3);
        if (!ctrlAlreadyDown)
        {
            list.Add(MakeKeyInput(0xA2, keyUp: false)); // VK_LCONTROL down
        }
        list.Add(MakeKeyInput(0x43, keyUp: false)); // VK_C down
        list.Add(MakeKeyInput(0x43, keyUp: true));  // VK_C up
        if (!ctrlAlreadyDown)
        {
            list.Add(MakeKeyInput(0xA2, keyUp: true));  // VK_LCONTROL up
        }

        var inputs = list.ToArray();
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    public static async Task ReplaceSelectionWithTextAsync(string text)
    {
        if (string.IsNullOrEmpty(text)) return;

        DataObject? priorSnapshot = null;
        bool hadAnyPriorContent = false;
        bool clipboardWritten = false;
        uint seqAfterSet = 0;

        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            priorSnapshot = SnapshotClipboardSafe(out hadAnyPriorContent);
        });

        // Retry briefly in case Windows Clipboard History or another app momentarily holds the clipboard lock.
        for (int attempt = 0; attempt < 3 && !clipboardWritten; attempt++)
        {
            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                try
                {
                    Clipboard.SetText(text);
                    seqAfterSet = GetClipboardSequenceNumber();
                    clipboardWritten = true;
                }
                catch { }
            });
            if (!clipboardWritten && attempt < 2)
            {
                await Task.Delay(15);
            }
        }

        // Never paste if Clipboard.SetText failed (prevents pasting unrelated prior clipboard data!)
        if (!clipboardWritten) return;

        SendCleanCtrlV();
        await Task.Delay(180);

        uint seqNow = GetClipboardSequenceNumber();
        if (SelectionTranslationService.ShouldRestoreClipboard(seqAfterSet, seqNow))
        {
            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                try
                {
                    if (hadAnyPriorContent && priorSnapshot != null)
                    {
                        Clipboard.SetDataObject(priorSnapshot, true);
                    }
                    else
                    {
                        Clipboard.Clear();
                    }
                }
                catch { }
            });
        }
    }

    private static void SendCleanCtrlV()
    {
        var list = new List<INPUT>(10);
        AddKeyUpIfPressed(list, 0xA4); // VK_LMENU
        AddKeyUpIfPressed(list, 0xA5); // VK_RMENU
        AddKeyUpIfPressed(list, 0xA0); // VK_LSHIFT
        AddKeyUpIfPressed(list, 0xA1); // VK_RSHIFT
        AddKeyUpIfPressed(list, 0x5B); // VK_LWIN
        AddKeyUpIfPressed(list, 0x5C); // VK_RWIN
        list.Add(MakeKeyInput(0xA2, keyUp: false)); // VK_LCONTROL down
        list.Add(MakeKeyInput(0x56, keyUp: false)); // VK_V down
        list.Add(MakeKeyInput(0x56, keyUp: true));  // VK_V up
        list.Add(MakeKeyInput(0xA2, keyUp: true));  // VK_LCONTROL up

        var inputs = list.ToArray();
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static INPUT MakeKeyInput(ushort vk, bool keyUp)
    {
        ushort scan = (ushort)MapVirtualKey(vk, 0);
        return new INPUT
        {
            type = 1,
            u = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = scan,
                    dwFlags = keyUp ? 0x0002u : 0u
                }
            }
        };
    }

    [DllImport("TransImeUia.dll", CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    private static extern int GetFocusedSelectionText([Out] char[] outBuf, int maxChars);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
}
