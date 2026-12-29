using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void MotionChecks(bool frames)
        {
            Captures=Path.Combine(Environment.CurrentDirectory,"frames");
            if(frames)Directory.CreateDirectory(Captures);
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/"+typeof(MainWindow).Assembly.GetName().Name+";component/Theme.xaml",UriKind.Relative)});
            var snapshot=ReferenceData();
            AttachPreviewIcons(snapshot);
            var db=new Store(Dir("动效验收"));
            db.SaveSnapshot(snapshot);
            var win=QAWindow(db);
            try
            {
                win.Width=1360;win.Height=720;Pump(300);
                var view=win.Home.Surface;
                var chart=view.Map;
                Case("M13 • 实时吸附、关闭动画、层级转场及尺寸稳定性",()=>
                {
                    chart.Bind(chart.Data,DiskBreakdown.Apps,false,null,"",true);
                    win.UpdateLayout();Pump(35);
                    var layer=chart.Layer;
                    var before=layer.Spots.Select(s=>s.Slot).ToArray();
                    Require(layer.Motion!=null && layer.Motion.Duration<.80);
                    Require(layer.Playing);
                    Require(layer.Children.OfType<SpaceTile>().Any(t=>t.Opacity<1 || !t.RenderTransform.Value.IsIdentity));
                    SpinUntil(()=>!layer.Playing,4000);
                    Require(layer.Children.OfType<SpaceTile>().All(t=>t.Opacity==1 && t.RenderTransform.Value.IsIdentity));
                    Require(before.SequenceEqual(layer.Spots.Select(s=>s.Slot)));
                    chart.Bind(chart.Data,DiskBreakdown.Apps,false,null,"",false);
                    Pump(80);
                    Require(!chart.Layer.Playing && chart.Layer.Children.OfType<SpaceTile>().All(t=>t.Opacity==1));
                    CheckMap(view,3);
                });
                Case("M15 • 透光、颜色保留、渐变和缓存",()=>
                {
                    foreach(string tint in new[]{"#485AD7","#8842B8","#17945B","#2285DE","#CA4330"})
                    {
                        var f=new Frost(null,MapPaint.Brush(tint).Color);
                        var surface=f.Surface(162,296,false);
                        Require(surface.IsFrozen && ReferenceEquals(surface,f.Surface(162,296,false)));
                        var raw=new byte[surface.PixelWidth*surface.PixelHeight*4];
                        surface.CopyPixels(raw,surface.PixelWidth*4,0);
                        int peak=0,amin=255,amax=0;
                        for(int i=0;i<raw.Length;i+=4)
                        {
                            int min=Math.Min(raw[i],Math.Min(raw[i+1],raw[i+2]));
                            int max=Math.Max(raw[i],Math.Max(raw[i+1],raw[i+2]));
                            peak=Math.Max(peak,max-min);
                            amin=Math.Min(amin,raw[i+3]);amax=Math.Max(amax,raw[i+3]);
                        }
                        Require(peak>=80 && amin>=150 && amax<255 && amax>amin);
                        Require(!ReferenceEquals(surface,f.Surface(162,296,true)));
                    }
                });
                Case("M21 • 玻璃从点击处展开，按新布局收回，连点和禁用动效不留遮罩",()=>
                {
                    win.SetSkin(SkinKind.Glass);
                    view.SelectDrive(view.Selected);Pump(135);
                    win.TestTimeline=true;
                    try
                    {
                        var tile=chart.Tiles.First(t=>t.Node.IsGroup && t.Node.Name==Kind.App);
                        var spot=tile.Spot.Square;
                        view.Open(tile.Node);
                        Require(view.Reveal.Playing && !view.Reveal.Closing && !view.Reveal.IsHitTestVisible);
                        Require(Math.Abs(view.Reveal.Origin.Width-spot.Width)<1);
                        Pump(55);
                        Require(!chart.Layer.Playing && chart.Tiles.All(t=>t.Opacity==1));
                        SpinUntil(()=>!view.Reveal.Playing,1500);
                        win.Width=980;Pump(180);
                        Require(view.Back() && view.Reveal.Playing && view.Reveal.Closing);
                        Pump(45);
                        var root=chart.Tiles.Single(t=>t.Node.Name==Kind.App);
                        Require(Math.Abs(view.Reveal.Origin.Width-root.Spot.Square.Width)<1,"返回目标没有使用当前布局");
                        view.Open(root.Node);
                        Require(view.Reveal.Playing && !view.Reveal.Closing);
                        win.Navigate(PageId.Settings);
                        Require(!view.Reveal.Playing);
                        win.Navigate(PageId.Home);Pump(180);
                        Eq(view.Level,Kind.App);
                        db.Toggle("disableMotion",true);
                        Require(view.Back() && !view.Reveal.Playing);
                        view.Open(chart.Tiles.First(t=>t.Node.Name==Kind.App).Node);
                        Require(!view.Reveal.Playing && !chart.Layer.Playing);
                    }
                    finally{db.Toggle("disableMotion",false);win.TestTimeline=false;win.Width=1360;view.SelectDrive(view.Selected);Pump(120);}
                });
                Case("M25 • 缓动收放、中途反转、关闭动效与警告命中",()=>
                {
                    bool disabled=db.Flag("disableMotion");
                    try
                    {
                        db.Toggle("disableMotion",false);win.TestTimeline=true;
                        win.ShowNavigation(false);Pump(240);
                        double start=win.NavigationTray.Width;
                        Point disk=view.AllDisks.TranslatePoint(new Point(),win);
                        Point more=win.MoreNav.TranslatePoint(new Point(),win);
                        win.HomeNav.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0){RoutedEvent=Mouse.MouseEnterEvent});
                        win.MoreNav.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0){RoutedEvent=Mouse.MouseEnterEvent});
                        Pump(115);Eq(win.NavigationTray.Width,start);
                        win.HomeNav.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0){RoutedEvent=Mouse.MouseEnterEvent});
                        Pump(115);
                        Require(win.NavigationTray.HasAnimatedProperties,"展开未使用动画");
                        Pump(70);
                        Require(win.NavigationTray.Width>start && win.NavigationTail.IsHitTestVisible);
                        Require(win.MoreNav.TranslatePoint(new Point(),win).X>more.X);
                        win.NavigationIsland.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0){RoutedEvent=Mouse.MouseLeaveEvent});
                        Pump(70);Require(win.NavigationTail.IsHitTestVisible,"离开等待时间不足");
                        Pump(180);Require(!win.NavigationTail.IsHitTestVisible);
                        win.ShowNavigation(true);Pump(310);
                        Require(win.NavigationTail.Opacity==1 && win.NavigationTray.Width>start);
                        Eq(view.AllDisks.TranslatePoint(new Point(),win),disk);
                        Require(win.MoreNav.TranslatePoint(new Point(),win).X>=win.AppsShortcut.TranslatePoint(new Point(win.AppsShortcut.ActualWidth,0),win).X-.5);
                        Require(win.NavigationIsland.ActualWidth-win.MoreNav.TranslatePoint(new Point(win.MoreNav.ActualWidth,0),win.NavigationIsland).X<6);
                        win.ShowNavigation(false);db.Toggle("disableMotion",true);win.MotionPreferenceChanged();
                        Eq(win.NavigationTray.Width,start);
                        win.Toast("关闭检查",true);Pump(100);
                        var b=win.ToastClose;
                        var p=b.TranslatePoint(new Point(b.ActualWidth/2,b.ActualHeight/2),win);
                        Require(Ui.Parent<Button>(win.InputHitTest(p) as DependencyObject)==b && b.ActualWidth>=32);
                        Click(b);Require(!win.ToastBox.IsVisible);
                    }
                    finally{db.Toggle("disableMotion",disabled);win.TestTimeline=false;win.ShowNavigation(false);}
                });
                Case("M22 • 底色连续切页、缩放和切盘不影响命中，关闭动效立即落位", () =>
                {
                    if (!GlassArt.Active) return;
                    void Check(SelectionRail rail, FrameworkElement target)
                    {
                        var center = target.TranslatePoint(new Point(target.ActualWidth / 2, target.ActualHeight / 2), rail);
                        var box = rail.Destination;
                        Require(!box.IsEmpty && Math.Abs(center.X - box.X - box.Width / 2) < .5 &&
                            Math.Abs(target.ActualWidth - box.Width) < 2, "页签底色未对准 " + target.Name + " " + box);
                        var hit = rail.InputHitTest(center) as DependencyObject;
                        Require(hit == target || target.IsAncestorOf(hit), "页签的点击区域受动效影响");
                    }

                    string initial = view.Selected;
                    win.TestTimeline = true;
                    try
                    {
                        win.ShowNavigation(true);Pump(270);
                        var pages = win.PageSelection;
                        Check(pages, win.HomeNav);
                        win.Navigate(PageId.Apps);
                        win.UpdateLayout();
                        Require(pages.Moving && win.AppsShortcut.IsChecked == true,
                            $"未启动页签切换。动效 {win.GlassMotion} 位置 {pages.Destination} 选中 {win.AppsShortcut.IsChecked}");
                        Check(pages, win.AppsShortcut);
                        win.Navigate(PageId.Jobs);
                        win.UpdateLayout();
                        Check(pages, win.JobsNav);
                        win.Width = 945;
                        Pump(120);
                        Check(pages, win.JobsNav);
                        win.Navigate(PageId.Settings);
                        win.UpdateLayout();
                        Require(pages.Destination.IsEmpty && !pages.Moving && win.SetNav.IsChecked == true,
                            $"设置页面仍有左侧选中项 {pages.Destination} {pages.Moving}");
                        win.Navigate(PageId.Home);
                        view.SelectDrive(VolumeScreen.EveryDisk);
                        Pump(210);
                        Check(pages, win.HomeNav);
                        Check(view.DiskContainer, view.AllDisks);
                        var tab = view.DiskTabs.Children.OfType<MapButton>().First();
                        var disk = (Volume)tab.Tag;
                        view.SelectDrive(disk.Id);
                        win.UpdateLayout();
                        Require(tab == view.DiskTabs.Children[0], "切盘时丢失原盘签");
                        Require(view.DiskContainer.Moving, $"未启动盘符切换 {view.Selected} {view.DiskContainer.Destination} {tab.RenderSize} 可见 {tab.IsVisible}");
                        Check(view.DiskContainer, view.DiskTabs.Children.OfType<MapButton>().First());
                        db.Toggle("disableMotion", true);
                        win.MotionPreferenceChanged();
                        Require(!view.DiskContainer.Moving, "关闭动效后盘符仍在移动");
                        win.Navigate(PageId.Apps);
                        win.UpdateLayout();
                        Check(pages, win.AppsShortcut);
                        Require(!pages.Moving, "关闭动效后页签仍在移动");
                    }
                    finally
                    {
                        db.Toggle("disableMotion", false);
                        win.TestTimeline = false;
                        win.Width = 1360;
                        win.Navigate(PageId.Home);
                        view.SelectDrive(initial);
                        Pump(120);
                    }
                });
                if (!frames)
                {
                    GelMotionChecks(win, view, db);
                    return;
                }
                // Render the production WPF controls, using their actual motion curve
                // with a deterministic clock so the video is independent of machine load.
                Case("M14 • 真实渲染的浅色、深色、拖动和返回过程",()=>
                {
                    const int fps=30;
                    int frame=0;
                    void Record(int n, Action<double> action=null)
                    {
                        byte[] still=null;
                        for(int i=0;i<n;i++)
                        {
                            action?.Invoke(i/(double)fps);
                            if(i==0 || action!=null)
                            {
                                win.UpdateLayout();
                                Pump(2);
                                var surface=new RenderTargetBitmap(1360,720,96,96,PixelFormats.Pbgra32);
                                surface.Render(win.Frame);
                                var png=new PngBitmapEncoder();
                                png.Frames.Add(BitmapFrame.Create(surface));
                                using var bytes=new MemoryStream();
                                png.Save(bytes);
                                still=bytes.ToArray();
                            }
                            File.WriteAllBytes(Path.Combine(Captures,"s"+frame.ToString("D4")+".png"),still);
                            frame++;
                        }
                    }
                    void Scene(string name)
                    {
                        view.Level=name;view.Render(false);Pump(125);
                        var layer=chart.Layer;
                        Record(23,t=>layer.Pose(t));
                        layer.Stop();
                        Record(24);
                    }
                    Scene("");
                    Scene(DiskBreakdown.Apps);
                    var tile=chart.Tiles[2];
                    var p=tile.TranslatePoint(new Point(tile.ActualWidth/2,tile.ActualHeight/2),view);
                    view.ShowLift(tile,p);
                    Record(18,t=>
                    {
                        var k=Math.Min(1,t/.56);
                        k=k*k*(3-2*k);
                        view.MoveGhost(p+(new Point(684,54)-p)*k);
                        view.HoverTarget(k>.88?view.DiskTabs.Children.OfType<MapButton>().Skip(1).FirstOrDefault():null);
                    });
                    Record(18);
                    view.ClearLift();
                    Record(10);
                    view.ToggleNight();Pump(80);
                    Scene(DiskBreakdown.Apps);
                    Scene("");
                    Record(18);
                    Console.WriteLine("frames="+frame+" size=1360x720 fps=30");
                });
            }
            finally{win.ForceExit();Pump();app.Shutdown();}
        }

        private static void GelMotionChecks(MainWindow win, VolumeScreen view, Store db)
        {
            var board = view.Map;
            string initial = view.Selected;
            var skin = Appearance.Skin;
            bool off = db.Flag("disableMotion");
            var press = new Point(460, 310);

            void Clean()
            {
                Require(view.Carry == null && view.MovingSelection == null &&
                    !view.DragLayer.Children.OfType<GelCarry>().Any(), "拖动层没有清空");
                Require(board.Tiles.All(t => !t.Lifted && t.Deformation.IsIdentity), "地图残留变形");
                Require(!win.Busy && db.Jobs().Count == 0, "局部操作产生了任务");
            }
            void Apps()
            {
                win.Navigate(PageId.Home);
                view.SelectDrive(VolumeScreen.EveryDisk);
                view.Level = Kind.App;
                view.Render(false);
                win.UpdateLayout();
                Pump(160);
            }
            GelCarry Take(SpaceTile tile)
            {
                Require(view.CanHold(tile) && view.IsCombined && view.Level == Kind.App);
                view.StartHold(tile, press);
                var item = view.Carry;
                Require(item != null && item.Source == tile && item.Local && tile.Lifted &&
                    !item.IsHitTestVisible && !item.Focusable && view.MovingSelection == null &&
                    board.DropTarget.Visibility != Visibility.Visible);
                return item;
            }
            try
            {
                win.SetSkin(SkinKind.Gel);
                db.Toggle("disableMotion", false);
                win.TestTimeline = true;
                Apps();
                Case("M23 • 汇总页局部拿起不提供拖放数据，回落分两圈且不改变布局", () =>
                {
                    var tile = board.Tiles.First(view.CanHold);
                    var slots = board.Tiles.Select(t => t.Spot.Slot).ToArray();
                    var bounds = board.Tiles.Select(t => GelContact.Position(t, board)).ToArray();
                    var item = Take(tile);
                    bool denied = false;
                    try { view.CreateDragData(); }
                    catch (InvalidOperationException) { denied = true; }
                    Require(denied, "汇总页不应构造系统拖放包");
                    view.MoveGhost(new Point(-100, view.ActualHeight + 250));
                    Require(item.Center.X >= item.Width / 2 && item.Center.Y + item.Height / 2 <= view.ActualHeight);
                    view.ReturnCarry();
                    Require(item.Returning && item.Contact.Count(0) == 1);
                    int first = item.Contact.Count(1), second = item.Contact.Count(2);
                    Require(first > 0 && second > 0, "模拟布局中须存在两圈邻居");
                    var timer = item.ReturnClock.Controller;
                    timer.Pause();
                    Pump(18);
                    void At(int ms, int expected)
                    {
                        timer.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ms), TimeSeekOrigin.BeginTime);
                        win.UpdateLayout();
                        int count = board.Tiles.Count(t => !t.Deformation.IsIdentity);
                        Require(count == expected, $"回弹 {ms} ms 时应有 {expected} 块，实际 {count} 块");
                        Require(slots.SequenceEqual(board.Tiles.Select(t => t.Spot.Slot)) &&
                            bounds.SequenceEqual(board.Tiles.Select(t => GelContact.Position(t, board))), "回弹改变了命中区域");
                    }
                    At(155, 0);
                    Require(tile.Lifted && item.Opacity == 1);
                    At(198, 1);
                    Require(!tile.Lifted && item.Opacity == 0);
                    At(227, 1 + first);
                    At(269, 1 + first + second);
                    timer.Resume();
                    SpinUntil(() => view.Carry == null, 2400);
                    Require(!item.Returning);
                    Clean();
                });
                Case("M24 • 果冻取消、关动效、变更尺寸和切页后无残影", () =>
                {
                    view.EndCarry(view.Carry);
                    Apps();
                    SpaceTile FirstTile() => board.Tiles.First(view.CanHold);
                    var tile = FirstTile();
                    var prior = Take(tile);
                    void KeyPress(Key key, bool consumed)
                    {
                        var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(tile), 0, key)
                            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                        tile.RaiseEvent(args);
                        Require(args.Handled == consumed && view.Level == Kind.App, "按键处理错误 " + key);
                        Clean();
                    }
                    KeyPress(Key.Escape, true);
                    Take(tile);
                    KeyPress(Key.LeftCtrl, false);
                    var next = Take(tile);
                    view.EndCarry(prior);
                    Require(view.Carry == next, "旧时间线错误取消新手势");
                    view.ReturnCarry();
                    next.ReturnClock.Controller.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(272), TimeSeekOrigin.BeginTime);
                    db.Toggle("disableMotion", true);
                    win.MotionPreferenceChanged();
                    Clean();
                    Take(tile);
                    view.ReturnCarry();
                    Clean();
                    db.Toggle("disableMotion", false);
                    Take(tile);
                    win.Width = 995;
                    Pump(200);
                    Clean();
                    Require(!tile.Lifted);
                    Take(FirstTile());
                    view.ReturnCarry();
                    win.Navigate(PageId.Settings);
                    Pump(110);
                    Clean();
                    Apps();
                    Clean();
                    win.SetSkin(SkinKind.Glass);
                    Pump(110);
                    Require(board.Tiles.Any(view.CanHold), "玻璃主题的应用应能局部拿起");
                    var lifted = FirstTile();
                    var center = lifted.TranslatePoint(new Point(lifted.ActualWidth/2, lifted.ActualHeight/2), view);
                    view.StartHold(lifted, center);
                    var glass = view.Carry;
                    Require(glass.Local && glass.Source==lifted && glass.Width==lifted.ActualWidth);
                    glass.Move(center + new Vector(32, 0), 25);
                    Require(glass.Return(25));
                    var controller = glass.ReturnClock.Controller;
                    controller.Pause();
                    controller.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(16), TimeSeekOrigin.BeginTime);
                    Require(glass.Center.X > center.X + 32, "快速松开未保留向右惯性");
                    view.EndCarry(glass);
                    Clean();
                    win.SetSkin(SkinKind.Gilt);
                    Pump(120);
                    Require(!board.Tiles.Any(view.CanHold));
                });
            }
            finally
            {
                view.EndCarry(view.Carry);
                win.TestTimeline = false;
                db.Toggle("disableMotion", off);
                win.Width = 1360;
                win.Navigate(PageId.Home);
                win.SetSkin(skin);
                view.SelectDrive(initial);
                Pump(110);
            }
        }
    }
}

