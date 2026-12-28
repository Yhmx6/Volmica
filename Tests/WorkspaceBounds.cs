using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Runtime.InteropServices;
using Forms=System.Windows.Forms;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        [DllImport("user32.dll",EntryPoint="SendMessageW")]
        private static extern IntPtr WindowMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hwnd,out TestRect r);
        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out TestRect rect, int size);

        private static void DesktopChecks()
        {
            Case("OS01 • 系统下限、64 位与共用版本号", () =>
            {
                Require(!DesktopWindows.CanStart(new Version(6, 3, 9600), true));
                Require(!DesktopWindows.CanStart(new Version(10, 0, 19044), true));
                foreach (int build in new[] { 19045, 21999, 22000, 22631, 26100, 26200 })
                {
                    var version = new Version(10, 0, build);
                    Require(DesktopWindows.CanStart(version, true));
                    Require(!DesktopWindows.CanStart(version, false));
                    Eq(DesktopWindows.HasModernFrame(version), build >= 22000);
                }
                Require(!DesktopWindows.TryFrame(IntPtr.Zero, true, true));
            });
            Case("OS02 • Win10 支持 480 窄窗，保留现代窗框既有尺寸", () =>
            {
                Eq(DesktopWindows.Minimum(new Size(1920, 1040), false), new Size(480, 455));
                Eq(DesktopWindows.Minimum(new Size(1366, 720), true), new Size(620, 455));
                Eq(DesktopWindows.Minimum(new Size(820, 460), false), new Size(480, 446));
                foreach(int width in new[]{479,480,500,619,620,1099,1100})
                    Eq(DesktopWindows.Minimum(new Size(width, 700), false), new Size(480,455));
                Eq(DesktopWindows.Minimum(new Size(1024, 400), false), new Size(480,410));
                Eq(DesktopWindows.Minimum(new Size(820, 460), true), new Size(620, 446));
            });
            Case("OS03 • 副屏上的负坐标按有符号值拆解", () =>
            {
                Eq(DesktopWindows.Coordinates(new IntPtr(unchecked((int)0xffb0f880))), new Point(-1920, -80));
                Eq(DesktopWindows.Coordinates(new IntPtr(0x0020ffff)), new Point(-1, 32));
                Eq(DesktopWindows.Coordinates(new IntPtr(0x01800100)), new Point(256, 384));
            });
            Case("OS04 • 窄窗与普通窗口的最大化按钮不抢相邻区域", () =>
            {
                foreach (int width in new[] { 35, 46 })
                {
                    var button = new Size(width, 52);
                    Require(DesktopWindows.InButton(new Point(0, 0), button));
                    Require(DesktopWindows.InButton(new Point(width - .1, 51.9), button));
                    foreach (var point in new[] { new Point(-.1, 0), new Point(width, 0), new Point(1, -1), new Point(0, 52) })
                        Require(!DesktopWindows.InButton(point, button));
                }
            });
        }
        private static void WorkAreaChecks()
        {
            Case("WA00 • 负坐标与四边任务栏、自动隐藏及已预留边界",()=>
            {
                var r=new WorkArea.Box{Left=-1920,Top=-80,Right=0,Bottom=1000};
                var margin=new WorkArea.Box{Left=-1875,Top=-40,Right=-41,Bottom=940};
                Eq(WorkArea.Fit(r,margin,_=>true),margin);
                foreach(uint side in new uint[]{0,1,2,3})
                {
                    var a=WorkArea.Fit(r,r,i=>i==side);
                    Eq(a.Width,r.Width-(side%2==0?2:0));Eq(a.Height,r.Height-(side%2==1?2:0));
                    Eq(a.Left,r.Left+(side==0?2:0));Eq(a.Top,r.Top+(side==1?2:0));
                }
            });
        }
        // 只操作测试进程的窗口，保持后台，不发送桌面键鼠输入。
        private static void WorkspaceBounds()
        {
            WorkAreaChecks();
            var app=IsolatedApp();
            var db=new Store(Dir("工作区边界"));
            var seed=ReferenceData();AttachPreviewIcons(seed);db.SaveSnapshot(seed);
            var w=QAWindow(db);
            try
            {
                var hwnd=new WindowInteropHelper(w).Handle;
                foreach(var display in Forms.Screen.AllScreens)
                {
                    var work=display.WorkingArea;
                    Require(SetWindowPos(hwnd,new IntPtr(1),work.Left+18,work.Top+10,
                        Math.Min(work.Width-40,1280),Math.Min(work.Height-22,800),0x10));
                    Pump(120);
                    var normal=w.RestoreBounds;
                    foreach(var way in new[]{"标题栏按钮","系统最大化命令","标题栏双击消息"})
                    {
                        if(way=="标题栏按钮")Click(w.Maxi);
                        else if(way=="系统最大化命令")WindowMessage(hwnd,0x112,new IntPtr(0xf030),IntPtr.Zero);
                        else WindowMessage(hwnd,0x00A3,new IntPtr(2),new IntPtr(((work.Top+25)<<16)|((work.Left+120)&65535)));
                        Pump(230);
                        Require(SetWindowPos(hwnd,new IntPtr(1),0,0,0,0,0x13));
                        Case("WA01 • 最大化 "+way+" 实际工作区与内容边界",()=>
                        {
                            Eq(w.WindowState,WindowState.Maximized);
                            GetWindowRect(hwnd,out var rect);GetClientRect(hwnd,out var client);
                            DwmGetWindowAttribute(hwnd,9,out var dwm,Marshal.SizeOf<TestRect>());
                            Point top=w.Frame.PointToScreen(new Point()),bottom=w.Frame.PointToScreen(new Point(w.Frame.ActualWidth,w.Frame.ActualHeight));
                            Console.WriteLine($"DPI={GetDpiForWindow(hwnd)} work={work} window=({rect.Left},{rect.Top})..({rect.Right},{rect.Bottom}) client={client.Right}x{client.Bottom} dwm=({dwm.Left},{dwm.Top})..({dwm.Right},{dwm.Bottom}) frame={top}..{bottom}");
                            Require(top.X>=work.Left-0.5&&top.Y>=work.Top-0.5&&bottom.X<=work.Right+0.5&&bottom.Y<=work.Bottom+0.5,"内容超出工作区");
                            Require(work.Bottom-bottom.Y<4&&work.Right-bottom.X<4,"重复预留工作区");
                        });
                        Case("WA02 • 最大化 "+way+" 底部点击与弹层",()=>
                        {
                            void Visible(FrameworkElement control)
                            {
                                var screen=control.PointToScreen(new Point(control.ActualWidth,control.ActualHeight));
                                Console.WriteLine($"  {w.Current} {control.Name} bottom-right={screen}");
                                Require(control.IsVisible&&control.ActualHeight>0&&screen.Y<=work.Bottom+0.5&&screen.X<=work.Right+0.5,"底部超出工作区");
                            }
                            void Hit(FrameworkElement control)
                            {
                                Visible(control);
                                var p=control.TranslatePoint(new Point(control.ActualWidth/2,control.ActualHeight/2),w);
                                var hit=w.InputHitTest(p) as DependencyObject;
                                var actual=Ui.Parent<System.Windows.Controls.Primitives.ButtonBase>(hit);
                                Require(actual==control,$"{w.Current} {control.Name} 中心 {p} 未命中，实际 {hit?.GetType().Name} {actual?.Name}，布局 {control.IsMeasureValid}/{control.IsArrangeValid}");
                                Require(control.Focusable&&control.IsEnabled);
                            }
                            foreach(var page in new[]{PageId.Home,PageId.Apps,PageId.Stats,PageId.Files})
                            {
                                w.Navigate(page);Pump(90);
                                w.ShowNavigation(true);Pump(260);Visible(w.ContentArea);Hit(w.MoreNav);
                            }
                            w.ShowNavigation(false);Pump(260);Hit(w.MoreNav);
                            Click(w.MoreNav);Pump();
                            var entries=w.MoreNav.ContextMenu.Items.OfType<MenuItem>().ToArray();
                            Require(!entries.Any(item=>Equals(item.Header,"地图背景与玻璃")));
                            var personal=entries.Single(item=>Equals(item.Header,"个性化"));
                            personal.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                            if(w.MoreNav.ContextMenu!=null)w.MoreNav.ContextMenu.IsOpen=false;
                            Pump();Eq(w.Current,PageId.Personalization);
                            Require(Descendants<RadioButton>(w.ContentArea).Count(b=>b.GroupName=="SkinChoice")==3);
                            Require(Descendants<RadioButton>(w.ContentArea).Count(b=>b.GroupName=="ModeChoice")==2);
                            var background=Descendants<Button>(w.ContentArea).Single(b=>
                                System.Windows.Automation.AutomationProperties.GetName(b).StartsWith("壁纸设置"));
                            Hit(background);Click(background);Pump();Require(w.PaneTitle.Text=="壁纸设置" && w.Shade.IsVisible);
                            Require(w.TryBack());Pump();Eq(w.Current,PageId.Personalization);
                            Hit(w.PageBack);Click(w.PageBack);Pump();Eq(w.Current,PageId.Files);
                            Click(w.MoreNav);Pump();
                            var settings=w.MoreNav.ContextMenu.Items.OfType<MenuItem>().Single(item=>Equals(item.Header,"设置"));
                            settings.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                            if(w.MoreNav.ContextMenu!=null)w.MoreNav.ContextMenu.IsOpen=false;
                            Pump();Eq(w.Current,PageId.Settings);
                            Require(!Descendants<RadioButton>(w.ContentArea).Any(b=>b.GroupName is "SkinChoice" or "ModeChoice"));
                            foreach(var key in new[]{"details","sheet:confirm"})
                            {
                                bool invoked=false;
                                var button=new Button{Name="ConfirmTest",Content="确认",MinHeight=36};
                                button.Click+=(s,e)=>invoked=true;
                                w.ShowPanel("仅测试界面",new Border{Height=2400},button,520,key);Pump();
                                Hit(button);Click(button);Require(invoked);
                                w.HideDrawer();
                            }
                            w.Navigate(PageId.Home);
                        });
                        if(way=="系统最大化命令")Case("WA04 • 工作区变更消息后复核内容边界",()=>{
                            WindowMessage(hwnd,0x001A,new IntPtr(0x002F),IntPtr.Zero);Pump(100);
                            var pos=w.Frame.PointToScreen(new Point(w.Frame.ActualWidth,w.Frame.ActualHeight));
                            Require(pos.X<=work.Right+.5 && pos.Y<=work.Bottom+.5);
                        });
                        if(w.WindowState==WindowState.Maximized)Click(w.Maxi);Pump(100);
                        Case("WA03 • 还原 "+way,()=>
                        {
                            Eq(w.WindowState,WindowState.Normal);
                            Require(Math.Abs(normal.Width-w.ActualWidth)<2&&Math.Abs(normal.Height-w.ActualHeight)<2,"还原尺寸改变");
                        });
                    }
                }
            }
            finally {w.Close();app.Shutdown();}
        }
    }
}
