using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;
using WpfPoint = System.Windows.Point;
using WpfRect = System.Windows.Rect;

namespace TransIme.Host.Views;

public sealed record ScreenshotCaptureResult(Bitmap CroppedBitmap, int AnchorX, int AnchorY);

public partial class ScreenshotOverlayWindow : Window
{
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

    private readonly Rectangle _virtualBoundsPhys;
    private Bitmap? _frozenDesktopBitmap;
    private bool _isDragging;
    private WpfPoint _dragStartDip;
    private WpfPoint _dragCurrentDip;

    public ScreenshotCaptureResult? CaptureResult { get; private set; }

    public ScreenshotOverlayWindow()
    {
        InitializeComponent();

        _virtualBoundsPhys = Forms.SystemInformation.VirtualScreen;
        _frozenDesktopBitmap = CaptureVirtualDesktop(_virtualBoundsPhys);

        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;
        FullScreenGeom.Rect = new WpfRect(0, 0, Width, Height);

        FrozenDesktopImage.Source = BitmapToImageSource(_frozenDesktopBitmap);
        SourceInitialized += (_, _) =>
        {
            // Enforce exact physical virtual-screen coverage on mixed-DPI multi-monitor setups
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                SetWindowPos(
                    hwnd,
                    IntPtr.Zero,
                    _virtualBoundsPhys.Left,
                    _virtualBoundsPhys.Top,
                    _virtualBoundsPhys.Width,
                    _virtualBoundsPhys.Height,
                    SWP_NOZORDER | SWP_NOACTIVATE);
            }
        };
        SizeChanged += (_, _) =>
        {
            if (ActualWidth > 0 && ActualHeight > 0)
            {
                FullScreenGeom.Rect = new WpfRect(0, 0, ActualWidth, ActualHeight);
            }
        };
        Loaded += (_, _) =>
        {
            FullScreenGeom.Rect = new WpfRect(0, 0, ActualWidth, ActualHeight);
            Activate();
            Focus();
        };
        Closed += (_, _) =>
        {
            _frozenDesktopBitmap?.Dispose();
            _frozenDesktopBitmap = null;
        };
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    private static Bitmap CaptureVirtualDesktop(Rectangle bounds)
    {
        var bmp = new Bitmap(Math.Max(1, bounds.Width), Math.Max(1, bounds.Height), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
        return bmp;
    }

    private static BitmapSource BitmapToImageSource(Bitmap bmp)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Bmp);
        ms.Position = 0;
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.StreamSource = ms;
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.EndInit();
        bi.Freeze();
        return bi;
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CaptureResult = null;
            Close();
        }
    }

    private void Window_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        CaptureResult = null;
        Close();
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _isDragging = true;
        _dragStartDip = e.GetPosition(RootGrid);
        _dragCurrentDip = _dragStartDip;
        CaptureMouse();
        UpdateSelectionVisual();
    }

    private void Window_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDragging) return;
        _dragCurrentDip = e.GetPosition(RootGrid);
        UpdateSelectionVisual();
    }

    private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        ReleaseMouseCapture();
        _dragCurrentDip = e.GetPosition(RootGrid);

        var rectDip = GetNormalizedSelectionDip();
        if (rectDip.Width < 6 || rectDip.Height < 6 || _frozenDesktopBitmap == null || ActualWidth <= 0 || ActualHeight <= 0)
        {
            CaptureResult = null;
            Close();
            return;
        }

        // Convert DIP coordinates relative to RootGrid into exact physical pixels in _frozenDesktopBitmap
        double scaleX = _virtualBoundsPhys.Width / ActualWidth;
        double scaleY = _virtualBoundsPhys.Height / ActualHeight;

        int px = Math.Clamp((int)Math.Round(rectDip.X * scaleX), 0, _frozenDesktopBitmap.Width - 1);
        int py = Math.Clamp((int)Math.Round(rectDip.Y * scaleY), 0, _frozenDesktopBitmap.Height - 1);
        int pw = Math.Clamp((int)Math.Round(rectDip.Width * scaleX), 1, _frozenDesktopBitmap.Width - px);
        int ph = Math.Clamp((int)Math.Round(rectDip.Height * scaleY), 1, _frozenDesktopBitmap.Height - py);

        if (pw < 8 || ph < 8)
        {
            CaptureResult = null;
            Close();
            return;
        }

        var cropRect = new Rectangle(px, py, pw, ph);
        var cropped = _frozenDesktopBitmap.Clone(cropRect, _frozenDesktopBitmap.PixelFormat);
        int anchorX = _virtualBoundsPhys.Left + px;
        int anchorY = _virtualBoundsPhys.Top + py + ph;

        CaptureResult = new ScreenshotCaptureResult(cropped, anchorX, anchorY);
        Close();
    }

    private WpfRect GetNormalizedSelectionDip()
    {
        double x = Math.Min(_dragStartDip.X, _dragCurrentDip.X);
        double y = Math.Min(_dragStartDip.Y, _dragCurrentDip.Y);
        double w = Math.Abs(_dragCurrentDip.X - _dragStartDip.X);
        double h = Math.Abs(_dragCurrentDip.Y - _dragStartDip.Y);
        return new WpfRect(x, y, w, h);
    }

    private void UpdateSelectionVisual()
    {
        var rect = GetNormalizedSelectionDip();
        SelectionCutoutGeom.Rect = rect;

        if (rect.Width < 2 || rect.Height < 2)
        {
            SelectionFrame.Visibility = Visibility.Collapsed;
            SizeBadge.Visibility = Visibility.Collapsed;
            return;
        }

        // Place the 2px border outside the cutout so it never visually covers edge characters
        Canvas.SetLeft(SelectionFrame, rect.X - 2);
        Canvas.SetTop(SelectionFrame, rect.Y - 2);
        SelectionFrame.Width = rect.Width + 4;
        SelectionFrame.Height = rect.Height + 4;
        SelectionFrame.Visibility = Visibility.Visible;

        double scaleX = ActualWidth > 0 ? _virtualBoundsPhys.Width / ActualWidth : 1.0;
        double scaleY = ActualHeight > 0 ? _virtualBoundsPhys.Height / ActualHeight : 1.0;
        SizeBadgeText.Text = $"{(int)Math.Round(rect.Width * scaleX)} × {(int)Math.Round(rect.Height * scaleY)}";

        double badgeY = rect.Y >= 30 ? rect.Y - 28 : rect.Bottom + 6;
        Canvas.SetLeft(SizeBadge, rect.X);
        Canvas.SetTop(SizeBadge, badgeY);
        SizeBadge.Visibility = Visibility.Visible;
    }
}
