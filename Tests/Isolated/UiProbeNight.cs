using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SpaceManager;

internal static partial class Screens
{
    // 取同一帧显示和隐藏文字的图像。由差值找到字形实际覆盖处，按原始前景色
    // 计算与合成背景的对比，不用抗锯齿边缘当字色，也不向真实桌面索取像素。
    private static IEnumerable<T> NightElements<T>(DependencyObject root) where T:DependencyObject
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var child=VisualTreeHelper.GetChild(root,i);
            if(child is UIElement ui && !ui.IsVisible)continue;
            if(child is T match)yield return match;
            foreach(var next in NightElements<T>(child))yield return next;
        }
    }
    private static double Relative(Color c)
    {
        static double Channel(double v)=>v<=.04045?v/12.92:Math.Pow((v+.055)/1.055,2.4);
        return .2126*Channel(c.R/255d)+.7152*Channel(c.G/255d)+.0722*Channel(c.B/255d);
    }
    private static double Contrast(Color a,Color b)
    {
        double x=Relative(a),y=Relative(b);
        return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);
    }
    private static void MeasureNight(string name,FrameworkElement root,int minimumCount=4)
    {
        Check();
        Capture(win,name);
        int width=(int)win.ActualWidth,height=(int)win.ActualHeight;
        byte[] Frame()
        {
            var target=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            var visual=new DrawingVisual();
            using(var dc=visual.RenderOpen())
                dc.DrawRectangle(new VisualBrush(win){AutoLayoutContent=false,ViewboxUnits=BrushMappingMode.Absolute,
                    Viewbox=new Rect(win.RenderSize)},null,new Rect(win.RenderSize));
            target.Render(visual);
            byte[] bytes=new byte[width*height*4];
            target.CopyPixels(bytes,width*4,0);
            return bytes;
        }
        var labels=NightElements<TextBlock>(root).Where(x=>x.IsEnabled && !string.IsNullOrWhiteSpace(x.Text)
            && x.Foreground is SolidColorBrush && x.ActualWidth>=2 && x.ActualHeight>=2 && x.Opacity>0).ToArray();
        var prior=labels.Select(t=>t.Opacity).ToArray();
        byte[] before=Frame(),back;
        try
        {
            foreach(var t in labels)t.SetCurrentValue(UIElement.OpacityProperty,0d);
            back=Frame();
        }
        finally{for(int i=0;i<labels.Length;i++)labels[i].SetCurrentValue(UIElement.OpacityProperty,prior[i]);}
        int seen=0;
        double worst=100;
        var rows=new List<string>();
        foreach(var label in labels)
        {
            var brush=(SolidColorBrush)label.Foreground;
            double alpha=brush.Color.A/255d*brush.Opacity;
            for(DependencyObject node=label;node!=null && node!=win;node=VisualTreeHelper.GetParent(node))
                if(node is UIElement el)alpha*=el.Opacity;
            if(alpha<=0)continue;
            var box=label.TransformToAncestor(win).TransformBounds(new Rect(label.RenderSize));
            int n=0;
            double minimum=100;
            var background=Colors.Transparent;
            for(int y=Math.Max(0,(int)box.Top);y<Math.Min(height,(int)Math.Ceiling(box.Bottom));y++)
            for(int x=Math.Max(0,(int)box.Left);x<Math.Min(width,(int)Math.Ceiling(box.Right));x++)
            {
                int at=(y*width+x)*4;
                if(Math.Abs(before[at]-back[at])+Math.Abs(before[at+1]-back[at+1])+Math.Abs(before[at+2]-back[at+2])<18)continue;
                Color bg=Color.FromRgb(back[at+2],back[at+1],back[at]);
                Color ink=Glass.Blend(bg,brush.Color,alpha,255);
                var ratio=Contrast(bg,ink);
                if(ratio<minimum){minimum=ratio;background=bg;}
                n++;
            }
            if(n<4)continue;
            seen++;
            worst=Math.Min(worst,minimum);
            // 仅记录自建样本的短标签与数值，不写入路径、账号或个人设置。
            var text=label.Text.Replace('\r',' ').Replace('\n',' ').Replace('\t',' ');
            if(text.Length>34 || text.Contains('\\') || text.Contains('/'))text="（长文本）";
            rows.Add($"{minimum:F6}\t{brush.Color}\t{background}\t{alpha:F3}\t{box.X:F1}\t{box.Y:F1}\t{n}\t{text}");
        }
        Assert(seen>=minimumCount,"no measurable foreground "+name);
        File.WriteAllLines(name+".tsv",rows);
        Console.WriteLine($"NIGHTTEXT {name} count={seen} worst={worst:F3}");
        Assert(worst>=4.5,"text contrast "+name);
    }


    // 地图文字由 DrawingContext 绘制。保留同一方块的材质、裁剪和变换，
    // 第二次绘制只去掉字形。使用该块最暗的文字色作保守估计。
    private static void NightTileAudit(string name)
    {
        var map=View.Map;
        var rows=new List<string>();
        foreach(var face in map.Tiles.Cast<MapButton>().Append(map.OtherUsed))
        {
            var origin=face.TranslatePoint(new Point(),win.Wallpaper);
            int w=(int)face.ActualWidth,h=(int)face.ActualHeight;
            var original=VisualTreeHelper.GetDrawing(face);
            Assert(original!=null && w>5 && h>5,"map geometry");
            byte[] Frame(Drawing drawing)
            {
                var target=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
                var visual=new DrawingVisual();
                using(var dc=visual.RenderOpen())
                {
                    dc.DrawRectangle(new VisualBrush(win.Wallpaper){ViewboxUnits=BrushMappingMode.Absolute,
                        Viewbox=new Rect(origin,face.RenderSize),AutoLayoutContent=false},null,new Rect(face.RenderSize));
                    dc.DrawDrawing(drawing);
                }
                target.Render(visual);
                var output=new byte[w*h*4];
                target.CopyPixels(output,w*4,0);
                return output;
            }
            var colors=new HashSet<Color>();
            void Strip(DrawingGroup group)
            {
                for(int i=group.Children.Count-1;i>=0;i--)
                {
                    var drawing=group.Children[i];
                    if(drawing is GlyphRunDrawing run && run.ForegroundBrush is SolidColorBrush b)
                    {colors.Add(b.Color);group.Children.RemoveAt(i);}
                    else if(drawing is DrawingGroup nested)Strip(nested);
                }
            }
            var clear=original.CloneCurrentValue();
            Strip(clear);
            Assert(colors.Count>0,"map text missing");
            var before=Frame(original);var after=Frame(clear);
            var ink=colors.MinBy(Relative);
            double worst=100;int seen=0;
            Color bg=Colors.Transparent;
            for(int at=0;at<before.Length;at+=4)
            {
                if(Math.Abs(before[at]-after[at])+Math.Abs(before[at+1]-after[at+1])+Math.Abs(before[at+2]-after[at+2])<18)continue;
                var local=Color.FromRgb(after[at+2],after[at+1],after[at]);
                double ratio=Contrast(local,ink);
                if(ratio<worst){worst=ratio;bg=local;}
                seen++;
            }
            var title=face is SpaceTile t?t.Node.Name:"其他已用";
            Assert(seen>10,"empty glyphs "+title);
            Assert(worst>=4.5,"map contrast "+name+" "+title+" "+worst);
            rows.Add($"{worst:F6}\t{ink}\t{bg}\t1\t{origin.X:F1}\t{origin.Y:F1}\t{seen}\t{title}");
        }
        File.WriteAllLines(name+".tsv",rows);
        Console.WriteLine($"NIGHTTILE {name} count={rows.Count} worst={rows.OrderBy(x=>double.Parse(x.Split('\t')[0])).First()}");
    }

    private static BitmapSource NightPhoto()
    {
        var source=new DrawingVisual();
        using(var draw=source.RenderOpen())
        {
            var scene=new LinearGradientBrush(Color.FromRgb(53,34,102),Color.FromRgb(35,130,156),27);
            scene.GradientStops.Add(new GradientStop(Color.FromRgb(223,79,48),.53));
            draw.DrawRectangle(scene,null,new Rect(0,0,1200,720));
            draw.DrawEllipse(Brushes.Cornsilk,null,new Point(856,215),210,210);
            draw.DrawEllipse(new LinearGradientBrush(Colors.MediumPurple,Colors.MidnightBlue,40),null,new Point(140,860),810,440);
            draw.DrawEllipse(new LinearGradientBrush(Colors.DarkSlateBlue,Colors.Black,30),null,new Point(1000,960),760,500);
        }
        var photo=new RenderTargetBitmap(1200,720,96,96,PixelFormats.Pbgra32);
        photo.Render(source);photo.Freeze();return photo;
    }

    private static void NightControlAudit(string name,FrameworkElement root)
    {
        using var file=File.OpenRead(name+".png");
        var image=new FormatConvertedBitmap(BitmapFrame.Create(file),PixelFormats.Bgra32,null,0);
        var pixel=new byte[4];
        int tested=0;
        double minimum=100;
        Color At(FrameworkElement item,double x,double y)
        {
            var p=item.TranslatePoint(new Point(x,y),win);
            int left=(int)p.X,top=(int)p.Y;
            image.CopyPixels(new Int32Rect(left,top,1,1),pixel,4,0);
            return Color.FromRgb(pixel[2],pixel[1],pixel[0]);
        }
        void CheckPair(string part,Color a,Color b)
        {
            var ratio=Contrast(a,b);
            Console.WriteLine($"CONTROL {name} part={part} ratio={ratio:F3} {a} {b}");
            tested++;minimum=Math.Min(minimum,ratio);
        }
        foreach(var toggle in NightElements<SwitchTrack>(root))
        {
            double mid=toggle.ActualHeight*.5;
            bool enabled=toggle.On==true;
            var left=At(toggle,10,mid);var right=At(toggle,toggle.ActualWidth-10,mid);
            CheckPair(enabled?"on":"off",enabled?right:left,enabled?left:right);
        }
        var option=NightElements<RadioButton>(root).First(x=>x.IsChecked==true && x.GroupName is "ModeChoice" or "SettingsCategories");
        var marker=(Border)option.Template.FindName("Mark",option);
        Assert(marker.IsVisible,"option marker missing");
        bool side=option.GroupName=="SettingsCategories" && option.HorizontalContentAlignment==HorizontalAlignment.Left;
        Assert(side==(marker.ActualHeight>marker.ActualWidth),"option marker direction "+name);
        var center=At(marker,marker.ActualWidth/2,marker.ActualHeight/2);
        var plate=side?At(marker,7,marker.ActualHeight/2):At(marker,-6,marker.ActualHeight/2);
        CheckPair("selection",center,plate);
        foreach(var knob in NightElements<GlassKnob>(root))
        {
            if(knob.ActualWidth<16 || knob.ActualHeight<16)continue;
            double x=knob.ActualWidth*.5,y=knob.ActualHeight*.5;
            CheckPair("slider",At(knob,x,y),At(knob,x,y-13));
        }
        Assert(tested>1,"missing control samples");
        Console.WriteLine($"CONTROL-MIN {name} {minimum:F4}");
        Assert(minimum>=3,"control contrast "+name);
    }

    private static void NightMatrix(bool sweep=false)
    {
        Check();
        win.Width=1200;win.Height=720;win.SetAppearance(true);Pump(200);
        var disk=win.Data.Volumes.Single();
        const long gib=1L<<30;
        disk.Total=gib*512;disk.Free=disk.Available=gib*106;disk.Capacity=null;
        disk.IndexError=null;disk.NeedsCheck=false;disk.Breakdown.Clear();
        foreach(var (kind,amount) in new[]{(Kind.App,109),(Kind.Game,82),(Kind.Media,64),(Kind.Project,51),
            (Kind.Archive,34),(Kind.Docs,21),(Kind.Downloads,18),(Kind.System,14)})
            disk.Breakdown.Add(new StoragePart{Kind=kind,Title="样本 "+kind,Owner="night-"+kind,Bytes=gib*amount,Files=100});
        disk.Measured=disk.Breakdown.Sum(p=>p.Bytes);
        void Overview(string name)
        {
            win.Navigate(PageId.Home);Pump(120);
            var map=View.Map;
            map.Bind(new DriveData(disk,win.Data,win.Prefs),"",false,null,"",false);Pump(210);
            Assert(map.Tiles.Count==8 && map.OtherUsed.IsVisible,"eight categories "+map.Tiles.Count);
            Capture(win,name);
            NightTileAudit(name);
            if(name is "map" or "sunset" or "white-map" or "cloud")
                MeasureNight("nav-"+name,win.HomeNav,1);
        }
        void Page(PageId id,string name)
        {
            win.Navigate(id);Pump(200);
            Assert(win.Current==id && !win.Shade.IsVisible,"wrong page");
            var rail=NightElements<SelectionRail>(win.ContentArea.Content).First(x=>x.Options);
            MeasureNight(name,win.ContentArea.Content);
            if(name is "settings" or "personal" or "white-settings" or "white-personal" or "narrow" or "narrow-personal")
                NightControlAudit(name,win.ContentArea.Content);
            if(name=="settings-black")
            {
                rail.InvalidateVisual();Pump(100);
                Capture(win,"repaint");
                Assert(File.ReadAllBytes("repaint.png").SequenceEqual(File.ReadAllBytes(name+".png")),"stale selection plate");
            }
        }
        void Sheet(string name)
        {
            var stack=new StackPanel();
            Ui.Text("项目素材","SectionTitle","Ink",18).AddTo(stack);
            Ui.Text("仅统计已建立索引的目录","Hint","Sub",14).Gap(6).AddTo(stack);
            Ui.Text("部分位置尚待核对","Hint","Ochre",13).Gap(16).AddTo(stack);
            Ui.Text("上次计量   18.2 G","Hint","Dim",13).Gap(6).AddTo(stack);
            Ui.Btn("查看关联",null,"Quiet").Gap(8).AddTo(stack);
            win.ShowPanel("空间详情",stack,Ui.Pair(Ui.Btn("取消",null),Ui.Btn("应用",null,"Primary")),480,"sheet:object");
            Pump(320);
            MeasureNight(name,win.Drawer);
            win.HideDrawer();Pump(130);
        }
        if(sweep)
        {
            // 覆盖最亮的实色和高浓度染色组合，不改变用户数据。
            var photo=NightPhoto();
            foreach(var (label,style) in new (string,MapFinish)[]{
                ("standard",new MapFinish()),("black",new MapFinish{Mode="color",Color="#000000"}),
                ("white",new MapFinish{Mode="color",Color="#FFFFFF"}),("gray",new MapFinish{Mode="color",Color="#999999"}),
                ("sunset",new MapFinish{Mode="picture",Picture=photo,Path=Path.Combine(tree,"晚霞.png"),Blur=0}),
                ("dawn",new MapFinish{Mode="dawn"}),("forest",new MapFinish{Mode="forest"})})
            {
                foreach(var (opacity,tint,frost) in new[]{(0,0,0),(15,90,18),(50,100,0),(50,50,58),(72,100,85),(100,100,100)})
                {
                    style.FrostLevel=frost;style.TintPercent=tint;style.OpacityPercent=opacity;
                    win.SaveMapStyle(style);Pump(100);
                    Overview($"sweep-{label}-{opacity}-{tint}");
                }
            }
            win.SaveMapStyle(new MapFinish());Pump(140);
            for(int j=0;j<3;j++)
            {
                win.Width=new[]{480,768,1440}[j];win.Height=new[]{455,580,900}[j];
                Pump(120);Overview("size-"+j);
            }
            return;
        }
        Overview("map");
        Page(PageId.Settings,"settings");
        Page(PageId.Personalization,"personal");
        Sheet("sheet");
        win.SaveMapStyle(new MapFinish{Mode="color",Color="#000000"});Pump(145);
        Overview("black");
        Page(PageId.Settings,"settings-black");
        win.SaveMapStyle(new MapFinish{OpacityPercent=0,Shine=0});Pump(170);
        Overview("clear");
        win.SaveMapStyle(new MapFinish{Mode="sky"});Pump(170);
        Overview("sky");
        win.SaveMapStyle(new MapFinish{Mode="picture",Picture=NightPhoto(),Path=Path.Combine(tree,"晚霞.png"),Blur=12});Pump(160);
        Overview("sunset");
        Page(PageId.Personalization,"sunset-personal");
        var shade=Field<ImageBrush>(win.Wallpaper,"photoShade");
        Assert(shade!=null && shade.IsFrozen && shade.ImageSource.Width/shade.ImageSource.Height>1.6,"photo shade aspect");
        Page(PageId.Settings,"sunset-settings");
        Assert(ReferenceEquals(shade,Field<ImageBrush>(win.Wallpaper,"photoShade")),"mask not reused");
        Sheet("sunset-sheet");
        win.SaveMapStyle(new MapFinish{Mode="color",Color="#FFFFFF",FrostLevel=0});Pump(140);
        Assert(Field<ImageBrush>(win.Wallpaper,"photoShade")==null,"stale wallpaper mask");
        Overview("white-map");
        win.SaveMapStyle(new MapFinish{Mode="color",Color="#FFFFFF",FrostLevel=100,OpacityPercent=0});Pump(140);
        Overview("white-clear");
        win.SaveMapStyle(new MapFinish{Mode="color",Color="#FFFFFF",FrostLevel=0});Pump(140);
        Page(PageId.Settings,"white-settings");
        Page(PageId.Personalization,"white-personal");
        Sheet("white-sheet");
        // 白色纵向图片与纯色走不同的采样及裁切路径。
        var cloud=new DrawingVisual();
        using(var dc=cloud.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White,null,new Rect(0,0,490,900));
            dc.DrawEllipse(Brushes.SlateBlue,null,new Point(430,515),185,105);
        }
        var portrait=new RenderTargetBitmap(490,900,96,96,PixelFormats.Pbgra32);
        portrait.Render(cloud);portrait.Freeze();
        win.SaveMapStyle(new MapFinish{Mode="picture",Picture=portrait,Path=Path.Combine(tree,"晨云.png"),Blur=0,FrostLevel=0});
        Pump(170);Overview("cloud");
        Page(PageId.Settings,"cloud-settings");
        var tall=Field<ImageBrush>(win.Wallpaper,"photoShade");
        Assert(tall!=null && !ReferenceEquals(shade,tall) && tall.ImageSource.Width/tall.ImageSource.Height<.55,"portrait mask");
        win.Width=480;win.Height=455;Pump(240);
        Page(PageId.Settings,"cloud-compact");
        Assert(ReferenceEquals(tall,Field<ImageBrush>(win.Wallpaper,"photoShade")),"resize rebuilt mask");
        win.Width=1200;win.Height=720;Pump(200);
        foreach(var (tag,color) in new[]{("green","#00FF00"),("pink","#FF0088"),("gold","#FFFF00"),("gray","#888888")})
        {
            win.SaveMapStyle(new MapFinish{Mode="color",Color=color,FrostLevel=0,OpacityPercent=0});
            Pump(100);Overview(tag);
        }
        win.SaveMapStyle(new MapFinish{Mode="color",Color="#FFFFFF",FrostLevel=0});Pump(140);
        win.Width=480;win.Height=455;Pump(195);
        Page(PageId.Settings,"narrow");
        win.SaveMapStyle(new MapFinish());Pump(160);
        Page(PageId.Personalization,"narrow-personal");
        win.Width=1200;win.Height=720;win.SetAppearance(false);Pump(210);
        Page(PageId.Settings,"light-settings");
        Page(PageId.Personalization,"light-personal");
        win.SetAppearance(true);Pump(210);
        Page(PageId.Settings,"restored");
    }

    private static void NightReading()
    {
        Check();
        win.Width=1180;win.Height=758;
        win.SetAppearance(true);Pump(210);
        var disk=win.Data.Volumes.Single();
        win.IsolateIndex(new Dictionary<string,string>{{disk.Id,tree}});
        var app=win.Data.Apps.Single(x=>x.Id=="fixture-0");
        var bytes=win.Index.Connections(app.Id).Sum(x=>x.Bytes);
        var leaf=new SpaceLeaf{Id=app.Id,Category=Kind.App,Name=app.Name,Bytes=bytes};
        leaf.SetProduct(app,win.Data,null,disk.Id);
        for(int i=0;i<12;i++)win.Db.SaveJob(new WorkPlan
        {
            Id="night-job-"+i,Type=WorkType.Copy,Finished=true,State="已完成",Started=638700000000000000L+TimeSpan.TicksPerMinute*i,
            Items={new PlanItem{Source=Path.Combine(big,"sample-"+(i*3+1)+".txt"),Length=1450,Count=1}}
        });
        win.History.SetReaderForTest(()=>System.Threading.Tasks.Task.FromResult(new HistoryRead()));
        foreach(bool bright in new[]{false,true})
        {
            var tag=bright?"bright-":"plain-";
            if(bright)win.SaveMapStyle(new MapFinish{Mode="color",Color="#FFFFFF",FrostLevel=0});
            win.Navigate(PageId.Settings);Pump(250);
            var menu=NightElements<RadioButton>(win.ContentArea.Content).Where(x=>x.GroupName=="SettingsCategories").ToArray();
            Assert(menu.Length==6,"settings categories");
            for(int i=0;i<menu.Length;i++)
            {
                win.TestTimeline=i%2==1;
                menu[i].IsChecked=true;Pump(win.TestTimeline?380:150);
                var rail=Ui.Parent<SelectionRail>(menu[i]);
                var location=menu[i].TranslatePoint(new Point(12,12),rail);
                Console.WriteLine($"CHOICE {tag}{i} motion={win.TestTimeline} at={location} rail={rail.Current} drawing={VisualTreeHelper.GetDrawing(rail)?.Bounds}");
                Assert(!rail.Moving && rail.Current.Contains(location),"selection geometry "+i);
                MeasureNight(tag+"category"+i,win.ContentArea.Content);
                rail.InvalidateVisual();Pump(90);Capture(win,tag+"repaint"+i);
                bool same=File.ReadAllBytes(tag+"repaint"+i+".png").SequenceEqual(File.ReadAllBytes(tag+"category"+i+".png"));
                Console.WriteLine($"PAINT {tag}{i} equal={same}");
                Assert(same,"setting selection stale "+tag+i);
                win.TestTimeline=false;
            }
            menu[0].IsChecked=true;Pump(140);
            var toggle=NightElements<CheckBox>(win.ContentArea.Content).Single(x=>Equals(x.Content,"专业模式"));
            var track=Ui.FindChild<SwitchTrack>(toggle);
            bool old=toggle.IsChecked==true;
            var peer=new System.Windows.Automation.Peers.CheckBoxAutomationPeer(toggle);
            var provider=(System.Windows.Automation.Provider.IToggleProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Toggle);
            win.TestTimeline=true;
            provider.Toggle();Pump(280);
            Assert(toggle.IsChecked==!old && track.On==!old && track.Position==(old?0:1),"toggle on");
            provider.Toggle();Pump(280);
            Assert(toggle.IsChecked==old && track.On==old && track.Position==(old?1:0),"toggle restored");
            win.TestTimeline=false;
            win.Navigate(PageId.Apps);Pump(240);
            Until(()=>win.Home.Rows.IsVisible && win.Home.Rows.Items.Count>0,"app rows");
            MeasureNight(tag+"apps",win.ContentArea.Content);
            win.Navigate(PageId.Jobs);
            var jobs=(JobsView)win.ContentArea.Content;
            Until(()=>jobs.UpToDate && jobs.Rows.Items.Count==12,"job rows");
            jobs.Rows.SelectedIndex=1;Pump(200);
            MeasureNight(tag+"jobs",jobs);
            win.Navigate(PageId.Collections);Pump(280);
            MeasureNight(tag+"library",win.ContentArea.Content,1);
            MeasureNight(tag+"tabs",win.PageSelection,2);
            win.Navigate(PageId.Stats);Pump(380);
            MeasureNight(tag+"stats",win.ContentArea.Content,1);
            win.OpenFiles(big,true,disk.Id);
            Until(()=>win.Current==PageId.Files && !Field<bool>(win.Files,"reading") && win.Files.Listing.Items.Count>0,"sample folder");
            win.Files.ListMode.IsChecked=true;win.Files.Listing.SelectedIndex=0;Pump(220);
            MeasureNight(tag+"files",win.Files);
            win.Files.TileMode.IsChecked=true;Pump(250);
            MeasureNight(tag+"cards",win.Files);
            var switcher=Ui.Parent<SelectionRail>(win.Files.TileMode);
            Assert(switcher.Current.Contains(win.Files.TileMode.TranslatePoint(new Point(8,8),switcher)),"file mode position");
            Capture(switcher,tag+"strip");
            switcher.InvalidateVisual();Pump(110);Capture(switcher,tag+"strip-restored");
            Assert(File.ReadAllBytes(tag+"strip.png").SequenceEqual(File.ReadAllBytes(tag+"strip-restored.png")),"stale file mode");
            win.Navigate(PageId.Home);Pump(240);
            win.ShowObject(leaf,disk.Id);Pump(420);
            Assert(win.Shade.IsVisible,"details");
            MeasureNight(tag+"detail",win.Drawer);
            var first=win.Drawer;
            var action=NightElements<Button>(first).Single(x=>System.Windows.Automation.AutomationProperties.GetName(x)=="应用与归属");
            Click(action);Pump(300);
            Assert(win.Drawer!=first && !first.IsEnabled && first.IsVisible,"secondary");
            MeasureNight(tag+"more",win.Drawer);
            Assert(win.TryBack() && win.Drawer==first,"parent resumed");
            win.HideDrawer();Pump(220);
        }
        Console.WriteLine("NIGHTREAD settings, toggles, apps, jobs, library, statistics, folder, cards, object and owner passed");
    }
}
