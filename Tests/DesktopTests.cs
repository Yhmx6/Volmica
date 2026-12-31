using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {

        [DllImport("user32.dll")] private static extern IntPtr GetProcessWindowStation();
        [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint id);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll",ExactSpelling=true)]
        private static extern bool GetUserObjectInformationW(IntPtr h,int index,byte[] buffer,int len,out int used);
        [DllImport("user32.dll")] private static extern IntPtr SetCapture(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr GetCapture();
        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
        private static bool OnPrivateTestDesktop()
        {
            var station=GetProcessWindowStation();
            var data=new byte[512];
            if(!GetUserObjectInformationW(station,1,data,data.Length,out int n) || n<12 || (BitConverter.ToUInt32(data,8)&1)!=0)return false;
            if(!GetUserObjectInformationW(station,2,data,data.Length,out n) || n<=2 || n>data.Length)return false;
            string name=System.Text.Encoding.Unicode.GetString(data,0,n).TrimEnd('\0');
            if(string.IsNullOrWhiteSpace(name) || name.Equals("WinSta0",StringComparison.OrdinalIgnoreCase))return false;
            if(!GetUserObjectInformationW(GetThreadDesktop(GetCurrentThreadId()),2,data,data.Length,out n) || n<=2 || n>data.Length)return false;
            string desktop=System.Text.Encoding.Unicode.GetString(data,0,n).TrimEnd('\0');
            return System.Text.RegularExpressions.Regex.IsMatch(desktop,@"^WSM_Visual_[a-f0-9]{32}$");
        }
        // 非交互站没有系统光标。仅对本站、当前线程的菜单提供一条模拟移动，
        // 让 WPF 在打开菜单时自行进入菜单模式。不点击、不关闭，也不移动系统指针。
        private static void PrimeMenu(object sender,SourceChangedEventArgs args)
        {
            if(!OnPrivateTestDesktop() || args.NewSource is not System.Windows.Interop.HwndSource source)return;
            IntPtr h=source.Handle;
            Require(h!=IntPtr.Zero && GetWindowThreadProcessId(h,out uint pid)==GetCurrentThreadId() && pid==Environment.ProcessId);
            if(GetCapture()!=IntPtr.Zero)return;
            SetCapture(h);
            try
            {
                Require(GetCapture()==h);
                WindowMessage(h,0x0200,IntPtr.Zero,new IntPtr(0x00080008));
            }
            finally{if(GetCapture()==h)ReleaseCapture();}
            Require(Mouse.PrimaryDevice.ActiveSource==source,"菜单输入源未就绪");
        }
        private static void ChooseAnalysis(VolumeScreen screen,string title,MapButton target=null)
        {
            var tab=target??(screen.IsCombined?screen.AllDisks:screen.DiskTabs.Children.OfType<MapButton>().Single(x=>(x.Tag as Volume)?.Id==screen.Selected));
            var menu=tab.ContextMenu;
            menu.PlacementTarget=tab;
            menu.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;
            bool isolated=OnPrivateTestDesktop();
            if(isolated)PresentationSource.AddSourceChangedHandler(menu,PrimeMenu);
            try { menu.IsOpen=true;Pump(); }
            finally { if(isolated)PresentationSource.RemoveSourceChangedHandler(menu,PrimeMenu); }
            Require(menu.IsOpen && menu.PlacementTarget==tab,"磁盘右键菜单未打开");
            var item=menu.Items.OfType<MenuItem>().Single(m=>(string)m.Header==title);
            var point=new Point(item.ActualWidth/2,item.ActualHeight/2);
            Require(item.IsEnabled && item.IsVisible && item.ActualWidth>0 &&
                Ui.Parent<MenuItem>(menu.InputHitTest(item.TranslatePoint(point,menu)) as DependencyObject)==item,"分析菜单未命中 "+title);
            var peer=new System.Windows.Automation.Peers.MenuItemAutomationPeer(item);
            var invoke=(System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke);
            Require(invoke!=null && (!isolated || menu.IsMouseCaptureWithin),"分析菜单尚未准备好");
            int chosen=0;
            item.Click+=(s,e)=>chosen++;
            invoke.Invoke();
            Pump(65);
            Eq(chosen,1,"分析菜单命令触发次数");
            Require(!menu.IsOpen,"分析菜单在执行后未关闭");
        }
        private static void DesktopTests()
        {
            var app=IsolatedApp();
            try
            {
                var db=new Store(Dir("桌面练习"));var seed=ReferenceData();AttachPreviewIcons(seed);db.SaveSnapshot(seed);
                var w=QAWindow(db);
                try
                {
                    var s=w.Home.Surface;
                    var data=w.Data;
                    var volumes=data.Volumes;
                    var first=volumes[0];var second=volumes[1];
                    const long gb=1L<<30;
                    foreach(var d in volumes)
                    {
                        d.Generation=7;d.IndexError=null;d.NeedsCheck=false;d.Breakdown.Clear();
                        d.SweepTime=DateTime.UtcNow.Ticks;
                        void Add(string kind,string id,string label,long size,string role="")
                        {
                            d.Breakdown.Add(new StoragePart{Kind=kind,Owner=id,Title=label,Bytes=size*gb,Role=role,Files=55,Path=d.Root+label});
                        }
                        int j=volumes.IndexOf(d);
                        Add(Kind.App,data.Apps[0].Id,data.Apps[0].Name,26+j,"应用资料");
                        Add(Kind.Game,"game"+j,new[]{"远洋航线","群岛","北境之光"}[j],117+18*j,"游戏本体");
                        Add(Kind.Project,"project"+j,"海边的一天",46+10*j,"剪辑工程");
                        Add(Kind.Media,"media"+j,"公共素材",22,"音视频");
                        Add(Kind.Docs,"docs"+j,"文档",8,"文档");
                        Add(Kind.Downloads,"down"+j,"安装包",17,"下载");
                        Add(Kind.Shared,"share"+j,"共享素材",7);
                        Add(Kind.System,"sys"+j,"系统文件",25);
                        Add(Kind.Archive,"backup"+j,"备份",18);
                        Add(Kind.Pending,"review"+j,"待核对",4);
                        d.Measured=d.Breakdown.Sum(x=>x.Bytes);
                        d.Available=d.Free=d.Total-d.Measured-(8+j)*gb;
                    }
                    Case("PC01 • 汇总只计在线卷一次，重复身份、离线和旧索引有状态",()=>
                    {
                        var copy=data.Copy();
                        copy.Volumes.Add(first.Copy());
                        var all=new DriveData(copy,w.Prefs);
                        Eq(all.Included,3);Require(!all.Disk.CanChange&&!all.Disk.Supported);
                        Eq(all.Disk.Total,volumes.Sum(v=>v.Total));Eq(all.Disk.Available,volumes.Sum(v=>v.Available));
                        Eq(all.Groups.Sum(g=>g.Bytes??0),volumes.Sum(v=>v.Used));
                        Eq(all.Group(Kind.Game).Bytes,405*gb);Eq(all.Group(Kind.Project).Bytes,168*gb);
                        Eq(all.Group(Kind.App).Items.Length,1);Eq(all.Group(Kind.App).Bytes,81*gb);
                        Eq(all.Group(Kind.Project).Items.Select(x=>x.Name).Distinct().Count(),3);
                        copy.Volumes[1].Online=false;copy.Volumes[2].Generation=0;
                        var partial=new DriveData(copy,w.Prefs);Eq(partial.Included,2);Eq(partial.Missing,1);Eq(partial.Old,1);
                        Eq(partial.Disk.Total,volumes[0].Total+volumes[2].Total);
                    });
                    Case("PC02 • 全部磁盘和单盘同宽、分层不变、按钮可命中、只读比例明细",()=>
                    {
                        foreach(var size in new[]{(1390,806),(840,545),(1120,685)})
                        {
                            w.Width=size.Item1;w.Height=size.Item2;Pump(180);
                            double side=0;
                            foreach(var id in volumes.Select(v=>v.Id).Concat(new[]{VolumeScreen.EveryDisk}))
                            {
                                s.SelectDrive(id);Pump(140);CheckMap(s,3);
                                if(side==0)side=s.Map.Free.Width;Require(Math.Abs(s.Map.Free.Width-side)<1,"余量区宽度变化");
                                Click(s.Map.Tiles.Single(x=>x.Node.Name==Kind.Project));Pump();
                                Eq(s.Level,Kind.Project);Require(Math.Abs(s.Map.Free.Width-side)<1);
                                if(s.IsCombined)
                                {
                                    Eq(s.Map.Tiles.Count,3);Require(s.Map.Tiles.All(x=>MapSelection.FromTile(s.Map.Data.Disk,x.Node)==null));
                                    if(size.Item1==1390)Shot(w.Frame,"combined-projects");
                                }
                                s.Back();Pump();
                            }
                            Require(s.IsCombined&&w.Rail.IsVisible);
                            w.ShowNavigation(true);Pump();
                            foreach(var b in new FrameworkElement[]{s.AllDisks,w.MoreNav,s.FilesButton,s.CompareButton,s.RefreshButton,w.AppsShortcut})
                            {
                                var pt=b.TranslatePoint(new Point(b.ActualWidth/2,b.ActualHeight/2),w);
                                Require(Ui.Parent<System.Windows.Controls.Primitives.ButtonBase>(w.InputHitTest(pt) as DependencyObject)==b,"按钮未命中 "+b.Name);
                            }
                            w.ShowNavigation(false);Pump();
                            if(size.Item1==1390)Shot(w.Frame,"combined-home");
                            if(size.Item1==840){s.ToggleNight();Pump();Shot(w.Frame,"combined-narrow");s.ToggleNight();}
                            ChooseAnalysis(s,"按比例看");Pump();Require(w.Shade.IsVisible && w.PaneTitle.Text.Contains("比例"));w.HideDrawer();
                            ChooseAnalysis(s,"用量与核对状态");Pump();Require(w.Shade.IsVisible && w.PaneTitle.Text.Contains("全部磁盘"));w.HideDrawer();
                        }
                        Eq(db.Jobs().Count,0);
                    });
                    Case("PC03 • 总览页增量发布不切盘，选盘后可回到原类别",()=>
                    {
                        s.SelectDrive(VolumeScreen.EveryDisk);
                        Click(s.Map.Tiles.Single(t=>t.Node.Name==Kind.Project));Pump();
                        long bytes=s.Map.Group.Bytes.Value;
                        second.Breakdown.First(p=>p.Kind==Kind.Project).Bytes+=gb;second.Measured+=gb;
                        s.Publish(new Dictionary<string,HashSet<string>>{{second.Id,new HashSet<string>()}});Pump();
                        Eq(s.Map.Group.Bytes,bytes+gb);s.SwitchTab(first.Id);Pump();
                        Click(s.AllDisks);Pump();Eq(s.Level,Kind.Project);Require(s.IsCombined);
                        Click(s.AllDisks);Pump();Eq(s.Level,"");Require(s.Map.Overview);
                        w.AppsShortcut.IsChecked=true;Pump();Require(w.Current==PageId.Apps && w.Rail.IsVisible);
                        w.HomeNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();Require(s.IsVisible && w.Rail.IsVisible);
                    });
                    Case("PC04 • F5 和扫描键共用范围，单盘直达，多盘列名和确认，取消或盘符变化不启动",()=>
                    {
                        void KeyScan()
                        {
                            var key=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(w),Environment.TickCount,Key.F5)
                                {RoutedEvent=Keyboard.PreviewKeyDownEvent};
                            s.RaiseEvent(key);Require(key.Handled);Pump();
                        }
                        void Confirm()
                        {
                            var names=Descendants<TextBlock>(w.PaneContent).Select(b=>b.Text).ToArray();
                            var expected=volumes.Where(v=>v.Supported).ToArray();
                            Require(expected.Length>=2 && w.Shade.IsVisible && w.PaneTitle.Text.Contains(expected.Length.ToString()));
                            foreach(var d in expected)Require(names.Contains(d.Name+"   "+Desk.Label(d)),d.Id);
                            Require(!w.Busy);
                        }
                        Button Footer(string text)=>Descendants<Button>(w.PaneFoot).Single(b=>Equals(b.Content,text));
                        s.SelectDrive(first.Id);Pump();
                        Click(s.RefreshButton);Pump();Require(!w.Shade.IsVisible && !w.Busy);
                        KeyScan();Require(!w.Shade.IsVisible);
                        s.SelectDrive(VolumeScreen.EveryDisk);Pump();Click(s.RefreshButton);Pump();Confirm();
                        Click(Footer("取消"));Pump();Require(!w.Shade.IsVisible && s.IsCombined && !w.Busy);
                        KeyScan();Confirm();
                        var prior=second.Root;
                        try{second.Root=@"Z:\变更\";Click(Footer("开始扫描"));Pump();Require(!w.Shade.IsVisible && !w.Busy);}
                        finally{second.Root=prior;}
                        s.SelectDrive(first.Id);s.ShowComparison(true);Pump();KeyScan();Confirm();
                        Click(Footer("开始扫描"));Pump();Require(!w.Shade.IsVisible && !w.Busy && s.Comparing);
                        s.Back();Pump();Eq(s.Selected,first.Id);
                    });
                    Case("PC05 • 右击非当前盘不换盘，三项直达和两组三项查询在总览与应用页一致",()=>
                    {
                        s.SelectDrive(first.Id);Pump();
                        void Check(MapButton b)
                        {
                            var list=b.ContextMenu.Items.OfType<MenuItem>().ToArray();
                            Require(list.Take(3).Select(x=>x.Header.ToString()).SequenceEqual(new[]{"空间变化","大文件","可迁移资料"}));
                            Require(list[3].Items.OfType<MenuItem>().Select(x=>x.Header.ToString()).SequenceEqual(new[]{"大文件夹","安装包和归档","项目与依赖"}));
                            Require(list[4].Items.OfType<MenuItem>().Select(x=>x.Header.ToString()).SequenceEqual(new[]{"重复内容核对","归属待核实","旧安装目录核对"}));
                            ChooseAnalysis(s,"大文件",b);
                            var choices=Descendants<ComboBox>(w.PaneContent).ToArray();
                            var selected=choices.Single(c=>System.Windows.Automation.AutomationProperties.GetName(c)=="分析磁盘");
                            Eq((string)selected.SelectedItem,second.Name+"  "+Desk.Label(second));
                            Eq(s.Selected,first.Id);w.HideDrawer();Pump();
                        }
                        Check(s.DiskTabs.Children.OfType<MapButton>().Single(b=>(b.Tag as Volume)?.Id==second.Id));
                        w.Navigate(PageId.Apps);w.Home.ChooseDrive(first.Id);Pump();
                        Check(w.Home.Disks.Children.OfType<MapButton>().Single(b=>(b.Tag as Volume)?.Id==second.Id));
                        Eq(w.Scope,first.Id);
                        w.Navigate(PageId.Home);Pump();
                    });
                    Case("PC06 • 黑白基底与应用盘签的实际字色随明暗来回切换",()=>
                    {
                        w.SetSkin(SkinKind.Glass);
                        w.Navigate(PageId.Apps);
                        Pump();
                        var original=w.Scope;
                        IEnumerable<Color> Ink(DrawingGroup layer)
                        {
                            foreach(var drawing in layer.Children)
                            {
                                if(drawing is GlyphRunDrawing glyph && glyph.ForegroundBrush is SolidColorBrush color)
                                    yield return color.Color;
                                if(drawing is DrawingGroup nested)
                                    foreach(var value in Ink(nested))yield return value;
                            }
                        }
                        var previous=Desk.Dark;
                        try
                        {
                            foreach(var dark in new[]{true,false,true})
                            {
                                w.SetAppearance(dark);
                                Pump(140);
                            Require(w.Frame.Background.IsFrozen && ReferenceEquals(w.Frame.Background,FrostedPaper.Get(dark)));
                                Eq(((SolidColorBrush)w.Background).Color,dark?Colors.Black:Colors.White);
                                var controls=w.Home.Disks.Children.OfType<MapButton>().Where(b=>b.IsVisible).ToArray();
                                Require(controls.Length>=3,"盘签不足");
                                foreach(var b in controls)
                                {
                                    var layer=VisualTreeHelper.GetDrawing(b);
                                    var disk=b.Tag as Volume;
                                bool selected=(disk?.Id??"")==(w.Scope??"");
                                var expected=disk?.Online==false?Desk.Dim.Color:
                                    selected && !SystemParameters.HighContrast ? ((SolidColorBrush)w.FindResource("NavInk")).Color : Desk.Ink.Color;
                                Require(layer!=null && Ink(layer).Contains(expected),
                                        "盘签仍使用上一种明暗的字色 "+b.ToolTip);
                                }
                                Eq(w.Scope,original);
                            }
                        }
                        finally{w.SetAppearance(previous);w.Navigate(PageId.Home);Pump();}
                    });
                    Case("PC07 • 透明、实色和彩色图标都直接引用原图，仅核对页区分背板",()=>
                    {
                        BitmapSource Logo(byte r,byte g,byte b,bool solid=false)
                        {
                            var data=new byte[18*18*4];
                            for(int i=0;i<data.Length;i+=4)
                            {
                                if(!solid && i%12==0)continue;
                                data[i]=b;data[i+1]=g;data[i+2]=r;data[i+3]=255;
                            }
                            var bitmap=BitmapSource.Create(18,18,96,96,PixelFormats.Bgra32,null,data,72);
                            bitmap.Freeze();
                            return bitmap;
                        }
                        var a=Logo(0,0,0);var b=Logo(255,255,255);var color=Logo(244,70,16);var solid=Logo(0,0,0,true);
                        var red=new Frost(color,Colors.Gray);
                        var purple=new Frost(Logo(140,23,245),Colors.Gray);
                        foreach(bool night in new[]{true,false})
                        {
                            Require(new Frost(a,Colors.Red).Pigment(night)==null);
                            Require(new Frost(b,Colors.Red).Pigment(night)==null);
                            Require(new Frost(null,Colors.Red).Pigment(night)==null);
                            var layer=red.Pigment(night) as LinearGradientBrush;
                            Require(layer!=null && layer.IsFrozen && ReferenceEquals(layer,red.Pigment(night)));
                            Require(layer.GradientStops.All(x=>x.Color.R>x.Color.G && x.Color.R>x.Color.B &&
                                x.Color.A>0 && x.Color.A<128),"图标主色未保留或色层过重");
                            var violet=(LinearGradientBrush)purple.Pigment(night);
                            Require(violet.GradientStops.Count==2 &&
                                violet.GradientStops.All(x=>x.Color.B>x.Color.R && x.Color.R>x.Color.G &&
                                    x.Color.B-x.Color.G>(night ? 175 : 218)),"紫色玻璃主色丢失或发灰");
                            // 轻染两端的实际透光率与主色分别核对。
                            Require(violet.GradientStops[0].Color.A==(night ? 50 : 38) &&
                                violet.GradientStops[1].Color.A==(night ? 67 : 49),"增艳时不应加厚色层");
                        }
                        var original=Desk.Dark;
                        try
                        {
                            foreach(var dark in new[]{true,false})
                            {
                                w.SetAppearance(dark);
                                foreach(var source in new[]{a,b,color,solid})
                                {
                                    var image=AppSymbol.Element(source,24);
                                    Require(ReferenceEquals(image.Source,source) && image.Stretch==Stretch.Uniform);
                                }
                                Require(IconContrast.OriginalBacking(a)==Brushes.WhiteSmoke &&
                                    IconContrast.OriginalBacking(b)==Brushes.Black &&
                                    IconContrast.OriginalBacking(color)==Brushes.Transparent);
                            }
                        }
                        finally{w.SetAppearance(original);}
                    });
                    Case("PC07M • 本程序图标从独立图标线程返回，亮暗衬底均可在 UI 线程读取",()=>
                    {
                        var task=Icons.Resolve(LocalClassifier.ManagerId,null,title:"Windows 空间管理器");
                        Require(task.Wait(4000),"内置图标解码超时");
                        var mark=task.Result as BitmapSource;
                        Require(mark!=null && mark.IsFrozen && mark is not BitmapFrame &&
                            !mark.IsDownloading && ToolMarks.HasPixels(mark),"图标不应带回工作线程的解码器");
                        IconContrast.Support(mark,false);
                        IconContrast.Support(mark,true);
                        IconContrast.OriginalBacking(mark);
                        Require(ToolMarks.Fingerprint(mark)==ToolMarks.Fingerprint(ToolMarks.ManagerLogo()));
                    });
                    Case("PC08 • 首页八类玻璃独立着色，切换明暗保持分类和原始读数",()=>
                    {
                        w.SetSkin(SkinKind.Glass);
                        w.Navigate(PageId.Home);s.SelectDrive(VolumeScreen.EveryDisk);Pump(180);
                        var original=Desk.Dark;
                        var readings=s.Map.Tiles.ToDictionary(t=>t.Node.Name,t=>t.Node.Bytes);
                        var kinds=Kind.Main.Concat(new[]{Kind.System}).ToArray();
                        Require(kinds.All(readings.ContainsKey),"总览分类不全");
                        try
                        {
                            foreach(bool night in new[]{true,false,true})
                            {
                                w.SetAppearance(night);Pump(140);
                                var materials=kinds.Select(k=>CategoryGlass.For(k,night)).ToArray();
                                Eq(materials.Select(x=>x.Accent).Distinct().Count(),8);
                                foreach(var t in s.Map.Tiles)
                                {
                                    var material=CategoryGlass.For(t.Node.Name,night);
                                    Eq(t.Node.Bytes,readings[t.Node.Name]);
                                    Require(material.Body.IsFrozen && material.Icon.IsFrozen && material.Amount.IsFrozen);
                                    Require(material.Body.GradientStops.All(x=>x.Color.A>0 && x.Color.A<255));
                                    var drawing=VisualTreeHelper.GetDrawing(t);
                                    bool ContainsBody(DrawingGroup g)=>g.Children.Any(d=>
                                        d is GeometryDrawing shape && (night
                                            ? shape.Brush is SolidColorBrush tint && tint.Color==GlassLens.DarkTint(material.Accent,true,true)
                                            : ReferenceEquals(shape.Brush,material.Body)) ||
                                        d is DrawingGroup group && ContainsBody(group));
                                    Eq(ContainsBody(drawing),GlassArt.Active,"分类色层和当前主题不一致 "+t.Node.Name);
                                }
                                var appTile=s.Map.Tiles.Single(t=>t.Node.Name==Kind.App);
                                var r=appTile.Spot.Square;
                                var p=s.Map.Layer.TranslatePoint(new Point(r.Left+5,r.Top+r.Height*.5),s.Map);
                                s.Map.Light.SetPointer(p);
                                Eq(!VisualTreeHelper.GetDescendantBounds(s.Map.Light).IsEmpty,GlassArt.Active);
                                s.Map.Light.SetPointer(null);
                                Require(VisualTreeHelper.GetDescendantBounds(s.Map.Light).IsEmpty);
                            }
                        }
                        finally{s.Map.Light.SetPointer(null);w.SetAppearance(original);}
                    });
                    Case("PC09 • 未扫描提示收进扫描键，异常保留，进入分类仍有导航",()=>
                    {
                        string Hint()=>System.Windows.Automation.AutomationProperties.GetHelpText(s.RefreshButton);
                        var prior=second.Generation;
                        bool needs=first.NeedsCheck;
                        try
                        {
                            second.Generation=0;s.SelectDrive(VolumeScreen.EveryDisk);Pump();
                            Require(s.Map.Overview && !s.Map.EmptyOverview && !s.MapCaption.IsVisible && !s.SpaceTools.IsVisible,
                                "首页仍有注释或保留高度 "+s.MapCaption.Text);
                            Require(Hint().Contains("尚未扫描") && Hint().Contains("F5") && Hint()==(string)s.RefreshButton.ToolTip,"扫描键 "+Hint());
                            Click(s.Map.Tiles.Single(t=>t.Node.Name==Kind.Project));Pump();
                            Require(s.BackButton.IsVisible && s.Level==Kind.Project,"项目返回入口");
                            s.SelectDrive(VolumeScreen.EveryDisk);Pump();
                            Click(s.Map.Tiles.Single(t=>t.Node.Name==Kind.System));Pump();
                            Require(s.BackButton.IsVisible && s.SpaceTools.IsVisible && s.MapCaption.IsVisible &&
                                s.MapCaption.Text.Contains("只读") && s.Level==Kind.System,"系统分类只读说明 "+s.MapCaption.Text);
                            first.NeedsCheck=true;s.SelectDrive(first.Id);Pump();
                            Require(s.MapCaption.IsVisible && s.MapCaption.Text.Contains("过时"),"待核对的磁盘需要直接提示 "+s.MapCaption.Text);
                            first.NeedsCheck=false;second.Generation=prior;
                            s.SelectDrive(VolumeScreen.EveryDisk);Pump();
                            Require(!Hint().Contains("尚未扫描") && !s.SpaceTools.IsVisible,"完成后仍有待扫描信息 "+Hint());
                        }
                        finally
                        {
                            second.Generation=prior;first.NeedsCheck=needs;
                            s.SelectDrive(VolumeScreen.EveryDisk);
                        }
                    });
                    Case("PC10 • 未知总量、真实比例、换肤、减弱动态与取消均由同一任务驱动",()=>
                    {
                        bool prior=db.Flag("disableMotion"),dark=Desk.Dark;
                        var ready=new System.Threading.Tasks.TaskCompletionSource<IProgress<ProgressInfo>>();
                        w.TestTimeline=true;db.Toggle("disableMotion",false);
                        var work=w.Run("模拟计数",(ct,p)=>
                        {
                            ready.SetResult(p);
                            ct.WaitHandle.WaitOne(18000);
                            ct.ThrowIfCancellationRequested();
                            return "超时";
                        });
                        ProgressBeam Beam()=>w.Bar.Template.FindName("PART_Indicator",w.Bar) as ProgressBeam;
                        try
                        {
                            SpinUntil(()=>ready.Task.IsCompleted && w.ProgressArea.IsVisible);
                            Pump(90);
                            var progress=ready.Task.Result;
                            var beam=Beam();
                            Require(beam!=null && beam.Moving && w.Bar.IsIndeterminate && !w.ProgressPercent.IsVisible);
                            Require(beam.Fill is SolidColorBrush && ReferenceEquals(beam.Fill,w.FindResource("MeterFill")),
                                "任务条没有使用当前玻璃主题的进度色");
                            foreach(var ratio in new[]{0,.29,.999999,1})
                            {
                                progress.Report(new ProgressInfo{Stage="核对示例",Progress=ratio,Count=87});
                                Pump(80);
                                Require(!w.Bar.IsIndeterminate && !beam.Moving && w.ProgressPercent.IsVisible);
                                Eq(w.ProgressPercent.Text,ratio==.999999?"99%":ratio==.29?"29%":ratio==1?"100%":"0%");
                                Require(Math.Abs(beam.ActualWidth-ratio*w.Bar.ActualWidth)<1.5,"进度宽度与数据不符");
                            }
                            progress.Report(new ProgressInfo{Stage="建立文件索引",Detail="正在读取属性",Count=528193});
                            Pump(80);Require(beam.Moving && !w.ProgressPercent.IsVisible);
                            w.SetAppearance(!dark);Pump();Require(Beam().Moving);
                            Require(ReferenceEquals(Beam().Fill,w.FindResource("MeterFill")) &&
                                w.ProgressArea.Background is SolidColorBrush,"切换明暗后任务条仍在使用旧颜色");
                            w.SetSkin(SkinKind.Gel);Pump();Require(!beam.Moving && Beam()==null);
                            w.SetSkin(SkinKind.Glass);Pump();beam=Beam();Require(beam.Moving);
                            db.Toggle("disableMotion",true);w.UpdateProgressMotion();Require(!beam.Moving);
                            db.Toggle("disableMotion",false);w.UpdateProgressMotion();Require(beam.Moving);
                            Click(w.CancelWork);
                            Require(!beam.Moving && !w.CancelWork.IsEnabled && w.ProgressStage.Text=="正在安全停止");
                            SpinUntil(()=>work.IsCompleted);
                            Require(work.Result==null && !w.ProgressArea.IsVisible && !w.Busy && !beam.Moving);
                        }
                        finally
                        {
                            if(!work.IsCompleted){Click(w.CancelWork);SpinUntil(()=>work.IsCompleted);}
                            w.TestTimeline=false;db.Toggle("disableMotion",prior);
                            w.SetSkin(SkinKind.Glass);w.SetAppearance(dark);
                        }
                    });
                    Case("PC11 • 个性化缩略图跟随玻璃明暗偏好并共用总览的八类色层",()=>
                    {
                        bool original=Desk.Dark;
                        void CheckPreview(bool night)
                        {
                            var choice=Descendants<RadioButton>(w.ContentArea).Single(b=>Equals(b.Tag,SkinKind.Glass));
                            var picture=(DrawingImage)Descendants<Image>(choice).Single().Source;
                            Require(picture.IsFrozen,"缩略图需可复用");
                            var brushes=((DrawingGroup)picture.Drawing).Children.OfType<GeometryDrawing>().Select(x=>x.Brush).ToList();
                            foreach(string key in Kind.Main.Concat(new[]{Kind.System}))
                                Require(night ? brushes.OfType<SolidColorBrush>().Any(b=>b.Color==GlassLens.DarkTint(CategoryGlass.For(key,true).Accent,true,true))
                                : brushes.Contains(CategoryGlass.For(key,false).Body),"缺少分类 "+key);
                        }
                        try
                        {
                            w.Navigate(PageId.Personalization);Pump();
                            w.SetAppearance(true);Pump();CheckPreview(true);
                            w.SetAppearance(false);Pump();CheckPreview(false);
                            w.SetSkin(SkinKind.Gel);Pump();CheckPreview(false);
                        }
                        finally{w.SetSkin(SkinKind.Glass);w.SetAppearance(original);w.Navigate(PageId.Home);}
                    });
                    Case("PC12 • 快捷键按页面分组，切换不移动按钮且辅助名称完整",()=>
                    {
                        w.Navigate(PageId.Settings);Pump();
                        try
                        {
                            var open=Descendants<Button>(w.ContentArea).Single(b=>
                                System.Windows.Automation.AutomationProperties.GetName(b)=="快捷键");
                            open.BringIntoView();Pump();Click(open);Pump();
                            Require(w.Shade.IsVisible && w.SheetShadow.IsVisible);
                            var tabs=Descendants<RadioButton>(w.PaneContent).Where(b=>b.IsVisible).ToArray();
                            Eq(tabs.Length,3);
                            var center=tabs[0].TranslatePoint(new Point(),w);
                            foreach(var tab in tabs)
                            {
                                tab.IsChecked=true;Pump();
                                Require(tabs[0].TranslatePoint(new Point(),w)==center);
                                var rows=Descendants<TextBlock>(w.PaneContent).Where(t=>t.IsVisible &&
                                    !string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetAcceleratorKey(t))).ToArray();
                                Require(rows.Length>=10 && rows.All(t=>System.Windows.Automation.AutomationProperties.GetName(t)
                                    .Contains(System.Windows.Automation.AutomationProperties.GetAcceleratorKey(t))));
                            }
                        }
                        finally{w.HideDrawer();w.Navigate(PageId.Home);}
                    });
                    SurfaceTests(w, s);
                }
                finally{w.ForceExit();Pump();}
            }
            finally{app.Shutdown();}
        }
    }
}
