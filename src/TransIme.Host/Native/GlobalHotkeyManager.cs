using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace TransIme.Host.Native;

/// <summary>
/// Manages global Win32 hotkeys on a dedicated persistent hidden HWND.
/// Supports user-configurable primary selection hotkey + optional secondary fallback + dynamic Esc dismissal.
/// </summary>
public sealed class GlobalHotkeyManager : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    private const uint MOD_NOREPEAT = 0x4000;
    private const uint VK_T = 0x54;
    private const uint VK_ESCAPE = 0x1B;
    private const uint VK_RETURN = 0x0D;

    private const int HotkeyIdPrimary = 0x5451;
    private const int HotkeyIdSecondary = 0x5452;
    private const int HotkeyIdEscape = 0x5453;
    private const int HotkeyIdEnter = 0x5454;
    private const int HotkeyIdScreenshot = 0x5455;

    private HwndSource? _hwndSource;
    private bool _primaryRegistered;
    private bool _secondaryRegistered;
    private bool _escapeRegistered;
    private bool _enterRegistered;
    private bool _screenshotRegistered;
    private uint _primaryMods = MOD_CONTROL | MOD_SHIFT;
    private uint _primaryVk = 0x44; // 'D'
    private uint _screenshotMods = MOD_CONTROL | MOD_ALT;
    private uint _screenshotVk = 0x53; // 'S'

    public bool IsRegistered => _primaryRegistered || _secondaryRegistered;
    public bool IsScreenshotRegistered => _screenshotRegistered;
    public int LastWin32Error { get; private set; }
    public event Action<uint>? HotkeyPressed;
    public event Action? ScreenshotHotkeyPressed;
    public event Action? EscapePressed;
    public event Action? EnterPressed;

    public string ScreenshotDisplayGesture => FormatHotkey(_screenshotMods, _screenshotVk);

    public string DisplayGesture
    {
        get
        {
            var list = new List<string>();
            if (_primaryRegistered) list.Add(FormatHotkey(_primaryMods, _primaryVk));
            if (_secondaryRegistered) list.Add("Ctrl + Alt + T");
            return list.Count > 0 ? string.Join(" / ", list) : FormatHotkey(_primaryMods, _primaryVk);
        }
    }

    public static string FormatHotkey(uint mods, uint vk)
    {
        var parts = new List<string>();
        if ((mods & MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((mods & MOD_ALT) != 0) parts.Add("Alt");
        if ((mods & MOD_SHIFT) != 0) parts.Add("Shift");

        string keyName = vk switch
        {
            0x09 => "Tab",
            0x0D => "Enter",
            0x20 => "Space",
            >= 0x41 and <= 0x5A => ((char)vk).ToString(),
            >= 0x30 and <= 0x39 => ((char)vk).ToString(),
            >= 0x70 and <= 0x7B => $"F{vk - 0x6F}",
            _ => $"0x{vk:X2}"
        };
        parts.Add(keyName);
        return string.Join(" + ", parts);
    }

    private void EnsureHwndSource()
    {
        if (_hwndSource != null && _hwndSource.Handle != IntPtr.Zero) return;

        var parameters = new HwndSourceParameters("TransImeHotkeySink")
        {
            Width = 0,
            Height = 0,
            PositionX = 0,
            PositionY = 0,
            WindowStyle = 0,
            ParentWindow = IntPtr.Zero
        };

        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);
    }

    public bool Register(uint primaryModifiers = MOD_CONTROL | MOD_SHIFT, uint primaryVk = 0x44)
    {
        Unregister();
        _primaryMods = primaryModifiers;
        _primaryVk = primaryVk;

        EnsureHwndSource();

        _primaryRegistered = RegisterHotKey(_hwndSource!.Handle, HotkeyIdPrimary, _primaryMods | MOD_NOREPEAT, _primaryVk);
        int err1 = _primaryRegistered ? 0 : Marshal.GetLastWin32Error();

        // Register Ctrl+Alt+T as secondary convenience hotkey unless it is already the primary
        bool sameAsSecondary = (_primaryMods == (MOD_CONTROL | MOD_ALT)) && (_primaryVk == VK_T);
        if (!sameAsSecondary)
        {
            _secondaryRegistered = RegisterHotKey(_hwndSource.Handle, HotkeyIdSecondary, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, VK_T);
        }
        int err2 = _secondaryRegistered ? 0 : Marshal.GetLastWin32Error();

        LastWin32Error = IsRegistered ? 0 : (err1 != 0 ? err1 : err2);
        return IsRegistered;
    }

    public bool RegisterScreenshotHotkey(uint modifiers = MOD_CONTROL | MOD_ALT, uint vk = 0x53)
    {
        UnregisterScreenshotHotkey();
        _screenshotMods = modifiers;
        _screenshotVk = vk;
        EnsureHwndSource();

        _screenshotRegistered = RegisterHotKey(_hwndSource!.Handle, HotkeyIdScreenshot, _screenshotMods | MOD_NOREPEAT, _screenshotVk);
        LastWin32Error = _screenshotRegistered ? 0 : Marshal.GetLastWin32Error();
        return _screenshotRegistered;
    }

    public void UnregisterScreenshotHotkey()
    {
        if (_hwndSource != null && _hwndSource.Handle != IntPtr.Zero && _screenshotRegistered)
        {
            UnregisterHotKey(_hwndSource.Handle, HotkeyIdScreenshot);
        }
        _screenshotRegistered = false;
    }

    public void SetPopupHotkeysActive(bool active, bool enableEnterReplace)
    {
        if (active)
        {
            EnsureHwndSource();
        }
        if (_hwndSource == null || _hwndSource.Handle == IntPtr.Zero) return;

        if (active && !_escapeRegistered)
        {
            _escapeRegistered = RegisterHotKey(_hwndSource.Handle, HotkeyIdEscape, MOD_NOREPEAT, VK_ESCAPE);
        }
        else if (!active && _escapeRegistered)
        {
            UnregisterHotKey(_hwndSource.Handle, HotkeyIdEscape);
            _escapeRegistered = false;
        }

        bool wantEnter = active && enableEnterReplace;
        if (wantEnter && !_enterRegistered)
        {
            _enterRegistered = RegisterHotKey(_hwndSource.Handle, HotkeyIdEnter, MOD_NOREPEAT, VK_RETURN);
        }
        else if (!wantEnter && _enterRegistered)
        {
            UnregisterHotKey(_hwndSource.Handle, HotkeyIdEnter);
            _enterRegistered = false;
        }
    }

    public void Unregister()
    {
        if (_hwndSource != null && _hwndSource.Handle != IntPtr.Zero)
        {
            if (_primaryRegistered) UnregisterHotKey(_hwndSource.Handle, HotkeyIdPrimary);
            if (_secondaryRegistered) UnregisterHotKey(_hwndSource.Handle, HotkeyIdSecondary);
            if (_escapeRegistered) UnregisterHotKey(_hwndSource.Handle, HotkeyIdEscape);
            if (_enterRegistered) UnregisterHotKey(_hwndSource.Handle, HotkeyIdEnter);
        }
        _primaryRegistered = false;
        _secondaryRegistered = false;
        _escapeRegistered = false;
        _enterRegistered = false;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (id == HotkeyIdPrimary)
            {
                handled = true;
                HotkeyPressed?.Invoke(_primaryVk);
            }
            else if (id == HotkeyIdSecondary)
            {
                handled = true;
                HotkeyPressed?.Invoke(VK_T);
            }
            else if (id == HotkeyIdEscape)
            {
                handled = true;
                EscapePressed?.Invoke();
            }
            else if (id == HotkeyIdEnter)
            {
                handled = true;
                EnterPressed?.Invoke();
            }
            else if (id == HotkeyIdScreenshot)
            {
                handled = true;
                ScreenshotHotkeyPressed?.Invoke();
            }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        Unregister();
        UnregisterScreenshotHotkey();
        if (_hwndSource != null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource.Dispose();
            _hwndSource = null;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
