using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace TransIme.Host.Native;

public static class Win32WindowHelper
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int MA_NOACTIVATE = 3;
    private const int WM_SETICON = 0x0080;
    private static readonly IntPtr ICON_SMALL = IntPtr.Zero;
    private static readonly IntPtr ICON_BIG = new(1);

    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    private const int MDT_EFFECTIVE_DPI = 0;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(IntPtr hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    public static void ApplyWindowTaskbarIcon(Window window, string? pngPath, string? icoPath)
    {
        try
        {
            if (!string.IsNullOrEmpty(pngPath) && System.IO.File.Exists(pngPath))
            {
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri(pngPath, UriKind.Absolute);
                bmp.DecodePixelWidth = 256;
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                window.Icon = bmp;
            }
            else if (!string.IsNullOrEmpty(icoPath) && System.IO.File.Exists(icoPath))
            {
                var decoder = System.Windows.Media.Imaging.BitmapDecoder.Create(
                    new Uri(icoPath, UriKind.Absolute),
                    System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
                    System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                window.Icon = decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
            }

            void SetNativeIcon()
            {
                try
                {
                    IntPtr hwnd = new WindowInteropHelper(window).Handle;
                    if (hwnd == IntPtr.Zero) return;

                    if (!string.IsNullOrEmpty(pngPath) && System.IO.File.Exists(pngPath))
                    {
                        using var src = new System.Drawing.Bitmap(pngPath);
                        using var bigBmp = new System.Drawing.Bitmap(src, new System.Drawing.Size(48, 48));
                        using var smallBmp = new System.Drawing.Bitmap(src, new System.Drawing.Size(24, 24));
                        IntPtr hBig = bigBmp.GetHicon();
                        IntPtr hSmall = smallBmp.GetHicon();
                        SendMessage(hwnd, WM_SETICON, ICON_BIG, hBig);
                        SendMessage(hwnd, WM_SETICON, ICON_SMALL, hSmall);
                    }
                    else if (!string.IsNullOrEmpty(icoPath) && System.IO.File.Exists(icoPath))
                    {
                        using var bigIco = new System.Drawing.Icon(icoPath, 48, 48);
                        using var smallIco = new System.Drawing.Icon(icoPath, 24, 24);
                        SendMessage(hwnd, WM_SETICON, ICON_BIG, bigIco.Handle);
                        SendMessage(hwnd, WM_SETICON, ICON_SMALL, smallIco.Handle);
                    }
                }
                catch { }
            }

            if (new WindowInteropHelper(window).Handle != IntPtr.Zero)
            {
                SetNativeIcon();
            }
            else
            {
                window.SourceInitialized += (_, _) => SetNativeIcon();
            }
        }
        catch { }
    }

    public static void ApplyDarkTitleBar(Window window)
    {
        ApplyTitleBarTheme(window, isDark: true);
    }

    public static void ApplyTitleBarTheme(Window window, bool isDark)
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(window).EnsureHandle();
            int useDark = isDark ? 1 : 0;
            // DWMWA_USE_IMMERSIVE_DARK_MODE = 20 (Win11 / Win10 20H1+), fallback 19 for older Win10
            if (DwmSetWindowAttribute(hwnd, 20, ref useDark, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(hwnd, 19, ref useDark, sizeof(int));
            }

            // DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_ROUND = 2 (Windows 11)
            int cornerPref = 2;
            DwmSetWindowAttribute(hwnd, 33, ref cornerPref, sizeof(int));

            // DWMWA_CAPTION_COLOR = 35 (Windows 11, COLORREF = 0x00BBGGRR)
            // Light: #F5F5F7 -> 0x00F7F5F5, Dark: #1E1E20 -> 0x00201E1E
            int captionColor = isDark ? 0x00201E1E : 0x00F7F5F5;
            DwmSetWindowAttribute(hwnd, 35, ref captionColor, sizeof(int));
        }
        catch { }
    }

    public static void MakeNonActivating(Window window)
    {
        var helper = new WindowInteropHelper(window);
        IntPtr hwnd = helper.EnsureHandle();
        nint exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, exStyle | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST);

        var source = HwndSource.FromHwnd(hwnd);
        source?.AddHook(NoActivateWndProc);
    }

    private static IntPtr NoActivateWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(MA_NOACTIVATE);
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// PerMonitorV2-accurate popup placement: queries the TARGET monitor's effective DPI directly via
    /// MonitorFromPoint + GetDpiForMonitor and moves the HWND in physical screen pixels via SetWindowPos,
    /// avoiding first-frame cross-monitor DPI mismatch and strictly avoiding the Windows Taskbar WorkingArea.
    /// </summary>
    public static void PositionNearCaret(Window window, int caretX, int caretY, int caretHeight)
    {
        window.UpdateLayout();

        double scaleX = 1.0;
        double scaleY = 1.0;
        IntPtr hMon = MonitorFromPoint(new POINT { X = caretX, Y = caretY }, MONITOR_DEFAULTTONEAREST);
        if (hMon != IntPtr.Zero && GetDpiForMonitor(hMon, MDT_EFFECTIVE_DPI, out uint dpiX, out uint dpiY) == 0 && dpiX > 0 && dpiY > 0)
        {
            scaleX = dpiX / 96.0;
            scaleY = dpiY / 96.0;
        }
        else
        {
            var dpi = VisualTreeHelper.GetDpi(window);
            if (dpi.DpiScaleX > 0) scaleX = dpi.DpiScaleX;
            if (dpi.DpiScaleY > 0) scaleY = dpi.DpiScaleY;
        }

        // Query the exact monitor WorkArea in physical pixels (excludes Windows Taskbar on any edge)
        var screen = Forms.Screen.FromPoint(new System.Drawing.Point(caretX, caretY));
        var wa = screen.WorkingArea;

        double dipWidth = window.ActualWidth > 0 ? window.ActualWidth : 380;
        double dipHeight = window.ActualHeight > 0 ? window.ActualHeight : 160;
        int physWidth = (int)Math.Round(dipWidth * scaleX);
        int physHeight = (int)Math.Round(dipHeight * scaleY);

        int marginX = (int)Math.Round(12 * scaleX);
        int marginY = (int)Math.Round(12 * scaleY);
        int gapBelow = (int)Math.Round(6 * scaleY);
        int gapAbove = (int)Math.Round(10 * scaleY);
        int minCaretH = (int)Math.Round(20 * scaleY);

        int physX = caretX;
        int physY = caretY + Math.Max(caretHeight, minCaretH) + gapBelow;

        // Flip above caret if placing below would clip past the WorkArea bottom (taskbar)
        if (physY + physHeight > wa.Bottom - marginY)
        {
            int aboveY = caretY - physHeight - gapAbove;
            physY = aboveY >= wa.Top + marginY
                ? aboveY
                : Math.Max(wa.Top + marginY, wa.Bottom - physHeight - marginY);
        }

        int maxLeft = Math.Max(wa.Left + marginX, wa.Right - physWidth - marginX);
        int maxTop = Math.Max(wa.Top + marginY, wa.Bottom - physHeight - marginY);
        physX = Math.Clamp(physX, wa.Left + marginX, maxLeft);
        physY = Math.Clamp(physY, wa.Top + marginY, maxTop);

        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero)
        {
            SetWindowPos(hwnd, IntPtr.Zero, physX, physY, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        }
        else
        {
            window.Left = physX / scaleX;
            window.Top = physY / scaleY;
        }
    }

    private static long _lastThemeCheckTick;
    private static bool _cachedSystemLightTheme;

    public static void InvalidateSystemThemeCache()
    {
        _lastThemeCheckTick = 0;
    }

    public static bool ShouldUseLightTheme(string? floatingThemeMode)
    {
        if (string.Equals(floatingThemeMode, "Dark", StringComparison.OrdinalIgnoreCase)) return false;
        if (string.Equals(floatingThemeMode, "Auto", StringComparison.OrdinalIgnoreCase))
        {
            long now = Environment.TickCount64;
            if (_lastThemeCheckTick != 0 && (now - _lastThemeCheckTick) < 3000)
            {
                return _cachedSystemLightTheme;
            }

            bool isLight = true;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                if (key?.GetValue("AppsUseLightTheme") is int val)
                {
                    isLight = val == 1;
                }
            }
            catch { }

            _cachedSystemLightTheme = isLight;
            _lastThemeCheckTick = now;
            return isLight;
        }
        return true;
    }
}
