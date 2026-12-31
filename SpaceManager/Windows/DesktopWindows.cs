using System;
using System.Runtime.InteropServices;
using System.Windows;

namespace SpaceManager
{
    // 清单为 Win10 / 11 声明同一 supportedOS，两者的主版本号都是 10。
    internal static class DesktopWindows
    {
        internal static bool CanStart(Version os, bool x64) =>
            x64 && os.Major >= 10 && os.Build >= 19045;

        internal static bool HasModernFrame(Version os) => os.Major >= 10 && os.Build >= 22000;
        internal static readonly Version Current = Environment.OSVersion.Version;
        internal static readonly bool ModernFrame = HasModernFrame(Current);

        // 两套窗框都可在 620 DIP 以下将工具栏移到第二行，兼容高缩放下的分屏。
        internal static Size Minimum(Size work) => new Size(
            480,
            Math.Min(455, Math.Max(410, work.Height - 14)));

        // 标题栏子控件启用了 IsHitTestVisibleInChrome，外缘必须先归还给系统调宽。
        // 输入为窗口内的 DIP。其余位置由原 WindowChrome 处理。
        internal static int CaptionEdge(Point p, Size size, Thickness border)
        {
            if(!InButton(p,size))return 0;
            bool left=p.X<border.Left,right=p.X>=size.Width-border.Right;
            if(p.Y<border.Top)return left ? 13 : right ? 14 : 12; // HTTOPLEFT / HTTOPRIGHT / HTTOP
            return left ? 10 : right ? 11 : 0; // HTLEFT / HTRIGHT
        }

        // WM_NCHITTEST 的屏幕坐标和捕获期间的客户区坐标都可能为负。
        internal static Point Coordinates(IntPtr value)
        {
            long packed = value.ToInt64();
            return new Point(unchecked((short)packed), unchecked((short)(packed >> 16)));
        }

        internal static bool InButton(Point p, Size size) =>
            p.X >= 0 && p.Y >= 0 && p.X < size.Width && p.Y < size.Height;

        private const int DarkFrame = 20, CornerPreference = 33, Round = 2;
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        internal static bool TryFrame(IntPtr hwnd, bool dark, bool corners)
        {
            if (!ModernFrame || hwnd == IntPtr.Zero) return false;
            try
            {
                int mode = dark ? 1 : 0;
                DwmSetWindowAttribute(hwnd, DarkFrame, ref mode, sizeof(int));
                int preference = Round;
                return corners && DwmSetWindowAttribute(hwnd, CornerPreference, ref preference, sizeof(int)) >= 0;
            }
            catch (DllNotFoundException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
        }
    }
}
