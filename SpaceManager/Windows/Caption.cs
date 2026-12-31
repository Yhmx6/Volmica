using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Shell;

namespace SpaceManager
{
    public partial class MainWindow
    {
        private void ConfigureDesktopFrame()
        {
            if (!DesktopWindows.ModernFrame || source == null || SystemParameters.HighContrast) return;
            if (!DesktopWindows.TryFrame(source.Handle, Desk.Dark, true)) return;
            // 零厚度会使 WindowChrome 为窗口设置矩形区域，覆盖 DWM 圆角。
            // 仅在系统接受圆角请求后交还外缘，贴靠或最大化时由系统决定形状。
            var chrome = WindowChrome.GetWindowChrome(this);
            if (chrome == null) return;
            var frame = (WindowChrome)chrome.CloneCurrentValue();
            frame.GlassFrameThickness = new Thickness(1);
            WindowChrome.SetWindowChrome(this, frame);
        }

        private void RefreshFrameColor()
        {
            if (DesktopWindows.ModernFrame && source != null && !source.IsDisposed)
                DesktopWindows.TryFrame(source.Handle, !SystemParameters.HighContrast && Desk.Dark, false);
        }

        // 通过当前控件做 DPI 转换。移动到另一块屏幕、窄窗或更换主题后不复用旧矩形。
        internal bool OverMaximize(Point screen)
        {
            if (!IsVisible || !IsEnabled || !Maxi.IsVisible || !Maxi.IsEnabled || !Maxi.IsHitTestVisible ||
                WindowState == WindowState.Minimized || ResizeMode is ResizeMode.NoResize or ResizeMode.CanMinimize ||
                PresentationSource.FromVisual(Maxi) == null) return false;
            return DesktopWindows.InButton(Maxi.PointFromScreen(screen), Maxi.RenderSize);
        }

        private const int HtMaxButton = 9;
        private int CaptionEdge(Point screen)
        {
            if (WindowState != WindowState.Normal || !IsVisible || !IsEnabled ||
                ResizeMode is ResizeMode.NoResize or ResizeMode.CanMinimize ||
                source == null || source.IsDisposed) return 0;
            var p = PointFromScreen(screen);
            if (p.Y >= WindowButtons.ActualHeight || WindowChrome.GetWindowChrome(this) is not { } chrome) return 0;
            return DesktopWindows.CaptionEdge(p, RenderSize, chrome.ResizeBorderThickness);
        }
        private bool captionPressed;
        [StructLayout(LayoutKind.Sequential)]
        private struct MouseTracking { public int Size, Flags; public IntPtr Hwnd; public int HoverTime; }
        [DllImport("user32.dll")] private static extern bool TrackMouseEvent(ref MouseTracking tracking);

        private IntPtr CaptionMessage(IntPtr hwnd, int message, IntPtr w, IntPtr l, ref bool handled)
        {
            switch (message)
            {
                case 0x0084: // WM_NCHITTEST
                    if (Mouse.Captured == null)
                    {
                        var point = DesktopWindows.Coordinates(l);
                        int hit = CaptionEdge(point);
                        if (hit == 0 && OverMaximize(point)) hit = HtMaxButton;
                        if (hit != 0)
                        {
                            handled = true;
                            return new IntPtr(hit);
                        }
                    }
                    break;
                case 0x00A0: // WM_NCMOUSEMOVE
                    if (w.ToInt64() == HtMaxButton && !captionPressed)
                    {
                        if (Maxi.Tag == null)
                        {
                            var track = new MouseTracking { Size = Marshal.SizeOf<MouseTracking>(),
                                Flags = 0x12, Hwnd = hwnd }; // TME_LEAVE | TME_NONCLIENT
                            if (TrackMouseEvent(ref track)) Maxi.Tag = "SnapHover";
                        }
                    }
                    else if (!captionPressed) Maxi.Tag = null;
                    break;
                case 0x02A2: // WM_NCMOUSELEAVE
                    if (!captionPressed) Maxi.Tag = null;
                    break;
                case 0x00A1: // WM_NCLBUTTONDOWN
                case 0x00A3: // WM_NCLBUTTONDBLCLK
                    // 自绘按钮收到非客户区消息，按下后交给 WPF 捕获，移出松开不触发。
                    if (w.ToInt64() == HtMaxButton && CaptionEdge(DesktopWindows.Coordinates(l)) == 0 &&
                        OverMaximize(DesktopWindows.Coordinates(l)) &&
                        Mouse.Captured == null && Maxi.CaptureMouse())
                    {
                        captionPressed = handled = true;
                        Maxi.Tag = "SnapPressed";
                    }
                    break;
                case 0x001F: // WM_CANCELMODE
                case 0x001C when w == IntPtr.Zero: // WM_ACTIVATEAPP
                    CancelCaptionPress();
                    break;
                case 0x031A: // WM_THEMECHANGED
                case 0x001A: // WM_SETTINGCHANGE
                    RefreshFrameColor();
                    break;
            }
            return IntPtr.Zero;
        }

        private void CancelCaptionPress()
        {
            Maxi.Tag = null;
            if (!captionPressed) return;
            captionPressed = false;
            if (Maxi.IsMouseCaptured) Maxi.ReleaseMouseCapture();
        }

        private void CaptionMove(object sender, MouseEventArgs e)
        {
            if (captionPressed)
                Maxi.Tag = DesktopWindows.InButton(e.GetPosition(Maxi), Maxi.RenderSize) ? "SnapPressed" : null;
        }

        private void CaptionRelease(object sender, MouseButtonEventArgs e)
        {
            if (!captionPressed) return;
            e.Handled = true;
            bool invoke = Maxi.IsEnabled && DesktopWindows.InButton(e.GetPosition(Maxi), Maxi.RenderSize);
            CancelCaptionPress();
            if (invoke) MaximizeClick(sender, e);
        }
    }
}
