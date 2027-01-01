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
            Case("WG01 • 筛选栏和合集分栏沿用四点步长，两端留给可读内容",()=>
            {
                for(int w=480;w<=3200;w++)
                {
                    double margin=WorkspaceLayout.Inset(w);
                    Eq(margin,w<760?8d:w<1100?12d:16d);
                    double inside=w-2*margin;
                    double filter=WorkspaceLayout.FilterWidth(w);
                    Require(filter>=128 && filter<=224 && filter%4==0 && inside-filter-12>=288);
                    if(inside>=800)
                    {
                        double sidebar=WorkspaceLayout.ShelfWidth(inside);
                        Require(sidebar>=224 && sidebar<=336 && sidebar%4==0);
                        Require(Math.Abs(sidebar-Math.Clamp((inside+12)/4-12,224,336))<=2);
                        Require(inside-sidebar-12>=556);
                    }
                }
            });
            Case("WG02 • 顶部筛选组尽量对齐窗口中线，预留展开导航与系统操作的完整空间",()=>
            {
                foreach(int width in new[]{620,680,760,840,960,1320,1760})
                {
                    var rail=new Grid{Margin=new Thickness(12,0,148,0)};
                    rail.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(240)});
                    rail.ColumnDefinitions.Add(new ColumnDefinition());
                    rail.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(72)});
                    var slot=new HeaderSlot{Margin=new Thickness(4,0,4,0)};
                    Grid.SetColumn(slot,1);rail.Children.Add(slot);
                    var options=new GlassTray{Width=width<760?136:240,Height=36,HorizontalAlignment=HorizontalAlignment.Center};
                    slot.Children.Add(options);
                    rail.Measure(new Size(width,52));rail.Arrange(new Rect(0,0,width,52));
                    double left=options.TranslatePoint(new Point(),rail).X+rail.Margin.Left;
                    double right=left+options.ActualWidth;
                    Require(left>=256-.01 && right<=width-224+.01);
                    double ideal=(width-options.Width)*.5;
                    Require(Math.Abs(left-Math.Clamp(ideal,256,width-224-options.Width))<.01);
                }
            });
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
            Case("OS02 • Win10 / 11 共用 480 DIP 窄窗下限，支持高缩放分屏", () =>
            {
                Eq(DesktopWindows.Minimum(new Size(1920, 1040)), new Size(480, 455));
                Eq(DesktopWindows.Minimum(new Size(1366, 720)), new Size(480, 455));
                Eq(DesktopWindows.Minimum(new Size(820, 460)), new Size(480, 446));
                foreach(int width in new[]{479,480,500,512,546,569,619,620,1099,1100})
                    Eq(DesktopWindows.Minimum(new Size(width, 700)), new Size(480,455));
                Eq(DesktopWindows.Minimum(new Size(1024, 400)), new Size(480,410));
            });
            Case("OS06 • 先命中标题栏缩放外缘，内侧保留系统贴靠命中", () =>
            {
                foreach(double scale in new[]{1.0,1.25,1.5,1.75,2.0})
                foreach(int width in new[]{480,620,1100})
                {
                    var size=new Size(width,510);
                    int Edge(double x,double y)=>DesktopWindows.CaptionEdge(new Point(x,y),size,new Thickness(6));
                    Eq(Edge(1/scale,1/scale),13);
                    Eq(Edge(width-1/scale,1/scale),14);
                    Eq(Edge(width-50,5),12);
                    Eq(Edge(width-50,6),0);
                    Eq(Edge(5,7),10);
                    Eq(Edge(width-6,7),11);
                    Eq(Edge(width-6-1/scale,7),0);
                    Eq(Edge(-1,3),0);
                    Eq(Edge(width,5),0);
                }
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
            Case("WA01 • 最大化后自绘内容不能被副屏边框和任务栏遮挡",()=>{
                var area=new WorkArea.Box{Left=2560,Top=192,Right=4480,Bottom=1224};
                Eq(WorkArea.ClientInset(area,new Point(2553,185),new Size(1934,1094),1,1),new Thickness(7,7,7,55));
                Eq(WorkArea.ClientInset(area,new Point(2560,192),new Size(1920,1032),1,1),new Thickness(0));
                var negative=new WorkArea.Box{Left=-1900,Top=-200,Right=0,Bottom=800};
                Eq(WorkArea.ClientInset(negative,new Point(-1925,-205),new Size(1544,808),1.25,1.25),new Thickness(20,4,4,4));
                Eq(WorkArea.ClientInset(area,new Point(-1920,0),new Size(1200,900),1,1),new Thickness(0));
            });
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
                            Require(Descendants<RadioButton>(w.ContentArea).Count(b=>b.GroupName=="SkinChoice")==0);
                            Require(Descendants<RadioButton>(w.ContentArea).Count(b=>b.GroupName=="ModeChoice")==2);
                            var editor=Descendants<FinishLayout>(w.ContentArea.Content).Single();
                            Require(!w.Shade.IsVisible && editor.IsVisible);
                            var preset=Descendants<Button>(editor).Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)=="晨曦");
                            Hit(preset);Click(preset);Pump();
                            Require(!w.Shade.IsVisible && Descendants<MapFinishSample>(editor).Single().Draft.Mode=="dawn");
                            Hit(w.PageBack);Click(w.PageBack);Pump();Eq(w.Current,PageId.Files);
                            Click(w.MoreNav);Pump();
                            var settings=w.MoreNav.ContextMenu.Items.OfType<MenuItem>().Single(item=>Equals(item.Header,"设置"));
                            settings.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                            if(w.MoreNav.ContextMenu!=null)w.MoreNav.ContextMenu.IsOpen=false;
                            Pump();Eq(w.Current,PageId.Settings);
                            var settingsPage=w.ContentArea.Content;
                            Require(settingsPage!=null && settingsPage.IsVisible && settingsPage.IsHitTestVisible);
                            Require(!Descendants<RadioButton>(settingsPage).Any(b=>b.GroupName is "SkinChoice" or "ModeChoice"));
                            // PageDeck 在切页后保留已访问页面。隐藏的个性化页不能参与交互。
                            var oldOptions=Descendants<RadioButton>(w.ContentArea)
                                .Where(b=>b.GroupName is "SkinChoice" or "ModeChoice").ToArray();
                            Require(oldOptions.Length==2 && oldOptions.All(b=>!b.IsVisible && !b.IsKeyboardFocusWithin && !b.Focus()),
                                "个性化选项不应在设置页取得焦点");
                            Require(w.ContentArea.Children.Cast<UIElement>().All(p=>p==settingsPage || p.Visibility==Visibility.Collapsed));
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
