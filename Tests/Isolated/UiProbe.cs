using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Reflection;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using SpaceManager;
internal static partial class Screens
{
    static readonly Process proc=Process.GetCurrentProcess();
    static readonly string home=Path.TrimEndingDirectorySeparator(Path.GetFullPath("."));
    static readonly string store=Path.Combine(home,"fixture");
    static readonly string tree=Path.Combine(home,"samples");
    static readonly string big=Path.Combine(tree,"batch");
    static readonly BindingFlags priv=BindingFlags.NonPublic|BindingFlags.Instance;
    static MainWindow win;
    static VolumeScreen View=>win.Home.Surface;
    static T Field<T>(object o,string name)=>(T)o.GetType().GetField(name,priv).GetValue(o);
    static void Assert(bool ok,string message){if(!ok)throw new Exception(message);}
    static double SinceStart=>(DateTime.UtcNow-proc.StartTime.ToUniversalTime()).TotalMilliseconds;
    static void Check()
    {
        Guard.Verify();
        Assert(win.IsTest && !win.IsActive && win.Db.DirectoryPath==store && !win.ShowActivated && !win.ShowInTaskbar,"isolated test window required");
    }
    static void Until(Func<bool> check,string reason,int limit=12000)
    {
        if(check())return;
        var frame=new DispatcherFrame();
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(4)};
        var elapsed=Stopwatch.StartNew();
        timer.Tick+=(s,e)=>{if(check() || elapsed.ElapsedMilliseconds>=limit){timer.Stop();frame.Continue=false;}};
        timer.Start();Dispatcher.PushFrame(frame);
        Assert(check(),reason);
    }
    static void Pump(int delay)
    {
        var sw=Stopwatch.StartNew();
        Until(()=>sw.ElapsedMilliseconds>=delay,"idle");
    }
    static long Bytes(string file)=>File.Exists(file)?new FileInfo(file).Length:0;
    static void Memory(string marker,bool collect=false)
    {
        Check();
        if(collect){GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();}
        proc.Refresh();
        var main=Path.Combine(store,"space.db");
        var index=win.Index.FileName;
        var views=Field<Dictionary<PageId,ISpaceView>>(win,"views");
        int Count(Type type,string key)
        {
            var obj=type.GetField(key,BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);
            return (int)obj.GetType().GetProperty("Count").GetValue(obj);
        }
        int icons=Count(typeof(Icons),"icons"),reports=Count(typeof(Icons),"reports"),paint=Count(typeof(MapPaint),"cache");
        Console.WriteLine($"MEM {marker} ms={SinceStart:F3} work={proc.WorkingSet64} peak={proc.PeakWorkingSet64} private={proc.PrivateMemorySize64} heap={GC.GetTotalMemory(false)} handles={proc.HandleCount} cpu={proc.TotalProcessorTime.TotalMilliseconds:F2} main={Bytes(main)} index={Bytes(index)} mainWal={Bytes(main+"-wal")} indexWal={Bytes(index+"-wal")} views={views.Count} trees={win.ContentArea.Children.Count} icons={icons} reports={reports} brushes={paint} preview={ContentPreview.Used} queued={ContentPreview.Pending}");
    }
    static void Seed(string mode)
    {
        Assert(!Directory.Exists(store) && !Directory.Exists(tree),"fresh profile required");
        Directory.CreateDirectory(big);
        using var db=new Store(store);
        if(mode is "backup" or "exit")
        {
            for(int j=0;j<12;j++)db.Set("fake-blob-"+j,new string('V',2*1024*1024));
            db.Set("backup-orig","sample-25");
            db.Set("credentialIdentity","not-a-credential");
        }
        if(mode is "glass" or "skip")db.Toggle("night",false);
        db.Toggle("scanStartup",false);db.Toggle("watchIndex",mode=="refresh");
        db.Toggle("disableMotion",false);
        if(mode!="empty")
        {
            int count=mode is "cancel" or "refresh" or "browse" or "onboard"?4864:384;
            var content=new byte[1450];
            for(int i=0;i<count;i++)
                using(var file=new FileStream(Path.Combine(big,"sample-"+i+(i%3==0?".jpg":".txt")),FileMode.CreateNew,FileAccess.Write))file.Write(content,0,content.Length);
            File.WriteAllText(Path.Combine(tree,"E\u0301cran_中文%.txt"),"self contained");
            if(mode is "boarddetail" or "nightreading")Directory.CreateDirectory(Path.Combine(tree,"Studio"));
            var disk=Ntfs.VolumeAt(tree);
            disk.Label="隔离样本";
            var snap=new Snapshot{Volumes={disk}};
            int apps=mode=="extra"?1660:60;
            for(int i=0;i<apps;i++)
                snap.Apps.Add(new Installed{Id="fixture-"+i,Name="本地应用 "+i,Publisher="测试",Version="1.0",Kind="桌面应用",Source="模拟登记"});
            db.Set("activeVolume",disk.Id);
            if(mode is "boarddetail" or "nightreading")
            {
                snap.Apps[0].Name="星云工作室";
                snap.Apps[0].Roots.Add(new RootInfo{VolId=disk.Id,Path=big,Role="应用本体",Source="自建目录"});
            }
            if(mode is "onboard" or "skip")
            {
                db.SaveSnapshot(snap);
            }
            else
            {
                var idx=new FileIndex(db);
                var current=idx.Update(snap,disk.Id,db.Preferences(),default,full:true,testRoot:tree,areas:
                    new ClassificationAreas(Path.Combine(tree,"demo"),Path.Combine(tree,"common"),Path.Combine(tree,"programs")));
                Assert(current.Volumes.Single().Files==count+1 && current.Volumes.Single().Generation>0,"fixture generation");
                if(mode=="accelerate")
                {
                    Assert(idx.FileName==Path.Combine(store,"index.db"),"synthetic paths only");
                    using var legacy=idx.Write();
                    legacy.Exec("DROP INDEX by_search_size; ALTER TABLE entry DROP COLUMN search_alias");
                }
            }
        }
        if(mode is "preference" or "prefowner")
        {
            Assert(db.DirectoryPath==store && Ntfs.SafeParents(store,out _),"synthetic preferences");
            db.SavePreference(new Preference{Id="fixture-1",Tags="保留"});
            using var con=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{
                DataSource=Path.Combine(store,"space.db"),Pooling=false,Mode=Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite}.ToString());
            con.Open();
            using var cmd=con.CreateCommand();
            cmd.CommandText=mode=="preference"?"INSERT INTO preferences(app,doc) VALUES('fixture-0','{')":
                "INSERT INTO preferences(app,doc) VALUES(NULL,json_object('Id','fixture-1','Tags','无效'))";
            cmd.ExecuteNonQuery();
        }
        win=new MainWindow(db,true){ShowActivated=false,ShowInTaskbar=false};
        Check();
        Console.WriteLine("Prepared synthetic sample. IsTest="+win.IsTest);
    }
    internal static void Run(string mode)
    {
        Guard.Verify();
        Assert(Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory).TrimEnd('\\')==home && System.Text.RegularExpressions.Regex.IsMatch(home,@"\\Isolated\\dist\\[a-f0-9]{32}\\[a-z]+-[0-9]+$") && Ntfs.SafeParents(home,out _),"new private fixture");
        Assert(Environment.Is64BitProcess && Environment.Version.Major==10,".NET 10 x64 required");
        bool localRuntime=Ntfs.Same(Path.GetDirectoryName(typeof(object).Assembly.Location),home);
        bool localDesktop=Ntfs.Same(Path.GetDirectoryName(typeof(Window).Assembly.Location),home);
        Assert(localRuntime==localDesktop && localRuntime==File.Exists(Path.Combine(home,"coreclr.dll")),"unexpected desktop runtime location");
        Console.WriteLine($"RUNTIME version={Environment.Version} local={localRuntime} portable={Info.Portable}");
        string product=typeof(MainWindow).Assembly.Location;
        Assert(string.Equals(product,Path.Combine(home,"Volmica.dll"),StringComparison.OrdinalIgnoreCase),"unexpected product location");
        using(var stream=File.OpenRead(product))
        {
            var hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
            Assert(hash==Environment.GetEnvironmentVariable("VOLMICA_PROBE_SHA256"),"different product assembly");
            Console.WriteLine("NET10 x64 Volmica.dll SHA256="+hash);
        }
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        Console.WriteLine($"VERSION {FileVersionInfo.GetVersionInfo(typeof(MainWindow).Assembly.Location).ProductVersion} mode={mode} startMs={SinceStart:F3}");
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Volmica;component/Theme.xaml",UriKind.Relative)});
        try
        {
            if(mode.StartsWith("prepare-",StringComparison.Ordinal)){Seed(mode.Substring(8));return;}
            Assert(Directory.Exists(store) && Directory.Exists(big) && Ntfs.SafeParents(store,out _) && Ntfs.SafeParents(tree,out _),"no external paths");
            double theme=SinceStart;
            using var db=new Store(store);
            double opened=SinceStart;
            win=new MainWindow(db,true){ShowInTaskbar=false,ShowActivated=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=0,Top=0,Width=1200,Height=720};
            double constructed=SinceStart;
            if(mode is "stress" or "extra")win.TestTimeline=true;
            Check();
            win.TestConfirmExit=()=>{throw new Exception("unexpected confirmation");};
            Console.WriteLine("IsTest="+win.IsTest+" simulated="+win.IsTest+" apps="+win.Data.Apps.Count+" motion="+win.MotionEnabled);
            if(mode=="empty")Assert(win.Data.Apps.Count==0 && win.Data.Volumes.Count==0,"empty");
            else Assert(win.Data.Apps.Count==(mode=="extra"?1660:60) && (mode is "onboard" or "skip" || win.Data.Volumes.Single().Generation>0),"valid sample");
            double frame=-1,interactive=-1;
            EventHandler paint=(s,e)=>
            {
                if(frame>=0 || !win.IsLoaded || !win.IsVisible || !win.IsEnabled || !win.ContentArea.IsArrangeValid || win.ContentArea.Content==null ||
                   win.ContentArea.Content.ActualWidth<=0 || win.Current!=PageId.Home || mode is not ("empty" or "onboard" or "skip") && (View.Map.Data==null || View.Map.Tiles.Count==0))return;
                frame=SinceStart;
                win.Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{if(!win.Busy && win.Home.IsEnabled)interactive=SinceStart;}));
            };
            CompositionTarget.Rendering+=paint;
            Guard.Verify();win.Show();
            double shown=SinceStart;
            Until(()=>interactive>=0,"initial render");
            CompositionTarget.Rendering-=paint;
            Console.WriteLine($"START theme={theme:F3} opened={opened:F3} constructed={constructed:F3} shown={shown:F3} frame={frame:F3} ready={interactive:F3} tiles={View.Map.Tiles.Count}");
            Console.WriteLine("LIGHTING restored="+Field<LightingCache>(win,"lightingCache").Restored);
            Check();Memory("startup");Pump(210);
            switch(mode)
            {
                case "glass":GlassCheck();break;
                case "browse":BrowseCheck();break;
                case "onboard":case "skip":FirstScan(mode);break;
                case "legacy":Legacy();break;
                case "personal":Personal();break;
                case "selection":SelectionFeedback();break;
                case "night":NightMatrix();break;
                case "nightreading":NightReading();break;
                case "sweep":NightMatrix(true);break;
                case "multidisk":MultiDisk();break;
                case "boarddetail":BoardDetail();break;
                case "modalwash":ModalWash();break;
                case "startup":break;
                case "exitdrive":ExitDriveProbe();return;
                case "privatepage":PrivatePageProbe();break;
                case "applist":AppList();break;
                case "burst":JobBurst();break;
                case "preference":PreferenceRecovery();break;
                case "prefowner":UnknownPreferenceOwner();break;
                case "busyexit":case "busycancel":
                    ContendedWriter(mode);
                    if(mode=="busyexit")return;
                    break;
                case "diagnostics":Diagnostics();break;
                case "rapid":Rapid();break;
                case "accelerate":Acceleration();break;
                case "paper":Paper();break;
                case "cache":Caches();break;
                case "backup":case "exit":
                    BackupProbe(mode);
                    if(mode=="exit")return;
                    break;
                case "direct":case "nav":case "stress":case "empty":case "extra": Pages(mode);break;
                case "refresh":case "cancel":case "search": IndexActions(mode);break;
                default:throw new Exception("unknown test");
            }
            Pump(195);Memory("settled",true);
            Assert(!win.Busy && !win.Synchronizing && !win.IsActive,"idle exit");
            int closed=0;
            win.Closed+=(s,e)=>closed++;
            Guard.Verify();win.Close();Until(()=>closed==1,"close after pending session writes");
        }
        finally{Guard.Verify();app.Shutdown();}
    }
    static void PrivatePageProbe()
    {
        Check();
        View.Level=Kind.Docs;
        View.Render(false);
        Until(()=>!View.LoadingObjects && View.Map.Tiles.Any(t=>PrivateItem.From(t.Node.Leaf,View.Selected)?.Valid==true),"visible document",4500);
        var item=View.Map.Tiles.Select(t=>PrivateItem.From(t.Node.Leaf,View.Selected)).First(p=>p?.Valid==true);
        Assert(item.Key.Length>0,"file identity");
        bool Hidden()=>View.Map.Tiles.All(t=>PrivateItem.From(t.Node.Leaf,View.Selected)?.Identity!=item.Identity);
        win.ChangePrivacy(item,false);
        Assert(win.Privacy.Entity(item.Volume,item.Key) && Hidden(),"private rows still present");
        Until(()=>!View.LoadingObjects,"private list");
        Assert(Hidden(),"private item returned");
        Console.WriteLine("PRIVATEPAGE hidden during and after reload");
    }
    static void UnknownPreferenceOwner()
    {
        Check();
        Assert(win.Db.HasUnknownPreferenceOwner && win.History.Paused && win.GetPref("fixture-1").Tags=="保留" &&
            View.Map.Tiles.Count>0,"unknown owner, valid map and preferences");
        int reads=0;
        win.History.SetReaderForTest(()=>{reads++;return Task.FromResult(new HistoryRead());});
        win.Width=480;win.Height=520;
        win.Navigate(PageId.Stats);
        var stats=(StatsView)win.ContentArea.Content;
        Until(()=>stats.Empty.IsVisible && stats.Empty.IsArrangeValid,"visible pause");
        Assert(stats.Empty.Text.Contains("暂停") && stats.Total.Text=="—" && !stats.Export.IsEnabled &&
            !stats.Refresh.IsEnabled && !stats.Retry.IsVisible,"unknown counts, no export or retry");
        win.Navigate(PageId.Apps);
        Until(()=>win.Home.Rows.IsVisible && win.Home.Rows.Items.Count==60,"healthy applications available");
        Assert(!win.Home.ReadUsage.IsEnabled && win.Home.UsageStatus.Text.Contains("暂停"),"paused on applications");
        var pref=win.GetPref("fixture-1");
        pref.Tags="能编辑";
        win.WritePref(pref);
        win.LoadHistory(true).GetAwaiter().GetResult();
        Assert(reads==0 && win.History.Items.Count==0 && win.Db.Preferences()["fixture-1"].Tags=="能编辑",
            "history stays paused without blocking healthy tags");
        Console.WriteLine("PREFOWNER usable map, 60 apps, tags editable, no history read or export");
    }
    static void PreferenceRecovery()
    {
        Check();
        Assert(win.Db.HasDamagedPreferences && !win.History.Paused && win.GetPref("fixture-0").Excluded &&
            win.GetPref("fixture-1").Tags=="保留" && View.Map.Tiles.Count>0,"isolated preference fallback");
        win.Width=480;win.Height=520;
        win.InspectApp(win.Data.Get("fixture-0"));
        Until(()=>win.Shade.IsVisible && win.Drawer.IsArrangeValid,"details");
        Pump(150);
        var sheet=(StackPanel)win.PaneContent.Content;
        Assert(sheet.Children.OfType<TextBlock>().Any(x=>x.Text.Contains("暂停") || x.Text.Contains("偏好无法核实")),"details warning");
        IEnumerable<T> Descendants<T>(DependencyObject element)
        {
            if(element is T value)yield return value;
            foreach(var child in LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>())
                foreach(var descendant in Descendants<T>(child))yield return descendant;
        }
        var toggle=Descendants<CheckBox>(sheet).Single(x=>(string)x.Content=="显示使用记录");
        Assert(!toggle.IsEnabled && toggle.IsChecked==false,"usage hidden");
        Assert(!Descendants<Button>(sheet).Single(x=>x.Content as string=="保存").IsEnabled,"no preference edit");
        win.Dismiss.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Until(()=>!win.Shade.IsVisible,"dismiss details");
        win.Navigate(PageId.Settings);Pump(180);
        Assert(Descendants<TextBlock>(win.ContentArea.Content).Any(x=>x.Text.Contains("部分应用偏好无法核实")),"settings fallback message");
        var pref=win.GetPref("fixture-1");
        pref.Tags="另一项可编辑";
        win.WritePref(pref);
        Assert(win.Db.Preferences()["fixture-1"].Tags==pref.Tags && win.Db.PreferenceDamaged("fixture-0"),"healthy preference");
        Console.WriteLine("PREFERENCE damaged row isolated, usage off, writes disabled, other app remains editable");
    }
    static void Capture(FrameworkElement subject,string name)
    {
        Check();
        var b=new System.Windows.Media.Imaging.RenderTargetBitmap((int)subject.ActualWidth,(int)subject.ActualHeight,96,96,PixelFormats.Pbgra32);
        var visual=new DrawingVisual();
        var source=new VisualBrush(subject){AutoLayoutContent=false};
        if(subject is Window)
        {
            // 缩窗后被裁掉的画布可能比客户区大，只取实际可见视口。
            source.ViewboxUnits=BrushMappingMode.Absolute;
            source.Viewbox=new Rect(subject.RenderSize);
        }
        using(var ctx=visual.RenderOpen())ctx.DrawRectangle(source,null,new Rect(subject.RenderSize));
        b.Render(visual);
        var png=new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(b));
        using(var file=File.Create(name+".png"))png.Save(file);
    }
    static void Click(ButtonBase button)=>button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    static void FirstScan(string mode)
    {
        var v=win.Data.Volumes.Single();
        win.IsolateIndex(new Dictionary<string,string>{{v.Id,tree}});
        Assert(v.Generation==0 && win.OfferWelcome(),"first offer");
        win.Width=560;win.Height=510;Pump(200);
        Capture(win,"welcome");
        CheckCaption();
        Assert(win.WelcomeLayer.TranslatePoint(new Point(),win.Frame).Y<2 &&
            win.WelcomeCard.TranslatePoint(new Point(),win.Frame).Y>=52,"welcome caption");
        if(mode=="skip")
        {
            Click(win.WelcomeSkip);Pump(300);
            Assert(!win.Busy && !win.OfferWelcome() && win.Data.Drive(v.Id).Generation==0 && !win.Db.Flag("index.pending."+v.Id),"skip");
            return;
        }
        Click(win.WelcomeSave);
        Until(()=>win.Busy && win.CancelWork.IsVisible,"start before cancel");
        Click(win.CancelWork);
        Until(()=>!win.Busy && win.RetryScan.IsVisible,"cancel receipt");
        Assert(win.Db.Flag("index.pending."+v.Id) && win.Data.Drive(v.Id).Generation==0 &&
            !win.ProgressStage.Text.Contains("100%") && win.ScanRows.Text.Contains("已取消"),"unfinished disk");
        Click(win.RetryScan);
        Until(()=>win.Busy && win.ProgressArea.IsVisible && win.ScanDetailButton.IsVisible,"index visible");
        Click(win.ScanDetailButton);
        Pump(48);
        Assert(win.ScanDetails.IsVisible && !win.ProgressStage.Text.Contains("100%") && win.Rail.IsEnabled && win.ContentArea.IsEnabled,"active details");
        Capture(win,"progress");
        Click(win.ScanDetailButton);
        win.Navigate(PageId.Collections);
        Until(()=>!win.Busy && win.Current==PageId.Collections,"background completion",60000);
        Assert(win.Data.Drive(v.Id).Generation>0 && win.ProgressStage.Text.Contains("100%") && !win.OfferWelcome(),"published");
        Click(win.ScanDetailButton);Pump(180);
        Assert(!win.Db.Flag("index.pending."+v.Id),"cleared incomplete marker");
        Console.WriteLine("RECEIPT "+win.ScanRows.Text.Replace('\n',' '));
        Assert(win.ScanRows.Text.Contains("保存结果") && win.ScanRows.Text.Contains("已核实"),"stages");
        Capture(win,"done");
        Click(win.CancelWork);
        win.Navigate(PageId.Home);Pump(120);
        Assert(!win.ProgressArea.IsVisible,"receipt closed");
        using(var db=win.Index.Read())
        {
            var key=Ntfs.Fact(big).Key.Low;
            var wanted=new HashSet<ulong>{key};var parents=new HashSet<ulong>();var output=new HashSet<string>();
            ChangeJournal.ResolveParents(db,win.Data.Drive(v.Id).Generation,wanted,parents,output,default);
            Assert(wanted.Count==0 && parents.Contains(key) && output.SetEquals(new[]{big}),"resolve by file number");
            wanted.Add(ulong.MaxValue);
            ChangeJournal.ResolveParents(db,win.Data.Drive(v.Id).Generation,wanted,parents,output,default);
            Assert(wanted.SetEquals(new[]{ulong.MaxValue}),"unresolved parent");
        }
        foreach(var id in new[]{VolumeScreen.EveryDisk,v.Id,VolumeScreen.EveryDisk,v.Id})
        {
            var timer=Stopwatch.StartNew();double elapsed=-1;
            EventHandler render=(_,_)=>{
                if(View.Selected==id && View.Map.Data?.Disk.Id==id && View.Map.IsArrangeValid &&
                    View.Map.IsEnabled && View.Map.Tiles.Any(x=>x.IsEnabled && x.IsVisible))elapsed=timer.Elapsed.TotalMilliseconds;
            };
            CompositionTarget.Rendering+=render;
            try{View.SelectDrive(id);Until(()=>elapsed>=0,"disk switch");}
            finally{CompositionTarget.Rendering-=render;}
            Console.WriteLine($"DISK usable={elapsed:F2}");
            Pump(60);
        }
    }
    static void CheckCaption()
    {
        Check();
        foreach(var b in new[]{win.Mini,win.Maxi,win.Quit})
        {
            var center=new Point(b.ActualWidth/2,b.ActualHeight/2);
            var hit=win.InputHitTest(b.TranslatePoint(center,win)) as DependencyObject;
            Assert(Ui.Parent<Button>(hit)==b && b.IsEnabled,"caption "+b.Name);
            if(b==win.Maxi)Assert(win.OverMaximize(b.PointToScreen(center)),"maximize");
        }
        var gap=new Point(win.ActualWidth*.30,25);
        var target=win.InputHitTest(gap);
        Assert(target!=null && !WindowChrome.GetIsHitTestVisibleInChrome(target),"caption drag");
    }
    static void ModalWash()
    {
        win.Width=1090;win.Height=704;
        foreach(bool dark in new[]{false,true})
        {
            win.SetAppearance(dark);Pump(180);
            string mode=dark?"dark":"light";
            Capture(win,"rest-"+mode);
            foreach(bool side in new[]{false,true})
            {
                win.ShowPanel(side?"归属详情":"空间详情",Ui.Text("已核对本机索引。"),null,450,side?"owner:sample":"sheet:object");
                Pump(200);
                Capture(win,(side?"side-":"sheet-")+mode);
                CheckCaption();
                var wash=(Border)((Grid)win.Shade.Children[0]).FindName("PanelWash");
                double top=wash.TranslatePoint(new Point(),win.Frame).Y;
                double bottom=wash.TranslatePoint(new Point(0,wash.ActualHeight),win.Frame).Y;
                Console.WriteLine($"WASH {mode} side={side} top={top} bottom={bottom} frame={win.Frame.ActualHeight}");
                Assert(top<2 && bottom>=win.Frame.ActualHeight-2 && !win.Rail.IsHitTestVisible,"incomplete wash");
                Assert(win.Drawer.TranslatePoint(new Point(),win.Frame).Y>=52,"over caption");
                Assert(win.TryBack() && !win.Shade.IsVisible,"close panel");Pump(80);
                Assert(win.Rail.IsHitTestVisible,"restore toolbar");
            }
            var dialog=Ui.BuildConfirmation(win,"确认测试","仅显示自建样本","确定",false);
            Guard.Verify();
            Assert(!dialog.ShowActivated && !dialog.ShowInTaskbar && dialog.Owner==win,"isolated confirmation");
            dialog.Show();Pump(120);
            Assert(win.OwnedDialogWash.IsVisible,"owned dialog wash");
            Capture(win,"owner-"+mode);
            dialog.Close();Pump(100);
            Assert(!win.OwnedDialogWash.IsVisible,"owned dialog cleanup");
            if(dark)
            {
                win.Width=620;win.Height=510;Pump(340);
                win.ShowPanel("小窗",Ui.Text("紧凑窗口"),null,430,"sheet:test");Pump(100);
                CheckCaption();Capture(win,"compact");
                win.HideDrawer();
            }
        }
    }
    static void BoardDetail()
    {
        Check();
        var disk=win.Data.Volumes.Single();
        var app=win.Data.Apps.Single(x=>x.Id=="fixture-0");
        var sample=Path.Combine(tree,"Studio");
        Directory.CreateDirectory(sample);
        CatalogEntry Node(string name,int n)=>new CatalogEntry{Key="sample"+n,Path=Path.Combine(tree,name),
            Volume=disk.Id,Folder=true,Kind=Kind.App,Bytes=(n+1L)*1234567890};
        var data=new RelationRead{Center=Node("星云工作室",0)};
        for(int i=0;i<4;i++)data.Items.Add(new RelationHit{Other=Node(new[]{"素材库","剪辑项目与历史版本","缓存文件","本地工作区"}[i],i+1),
            Type=i==3?"程序归属":"归属线索",Incoming=i<3,Uncertain=i<3});
        win.Width=1320;win.Height=854;win.SetAppearance(false);Pump(160);
        var board=new RelationBoard(win);
        win.RelationHost.Content=board;win.RelationHost.Visibility=Visibility.Visible;
        Pump(100);board.Present(data);Pump(180);Capture(win,"board");
        Assert(board.Scene.Children.OfType<Border>().Count(x=>x.Tag is CatalogEntry)==5,"card count");
        var wallpaper=new System.Windows.Media.Imaging.RenderTargetBitmap(960,560,96,96,PixelFormats.Pbgra32);
        var sampleArt=new DrawingVisual();
        using(var draw=sampleArt.RenderOpen())
        {
            draw.DrawRectangle(new LinearGradientBrush(Colors.LightCyan,Colors.CornflowerBlue,32),null,new Rect(0,0,960,560));
            draw.DrawEllipse(new RadialGradientBrush(Colors.MidnightBlue,Colors.SlateBlue),null,new Point(724,313),196,272);
            draw.DrawEllipse(new LinearGradientBrush(Colors.Thistle,Colors.AliceBlue,0),null,new Point(408,48),257,248);
        }
        wallpaper.Render(sampleArt);wallpaper.Freeze();
        win.SaveMapStyle(new MapFinish{Mode="picture",Picture=wallpaper,Blur=24});Pump(120);
        board.Present(data);Pump(160);Capture(win,"board-picture");
        win.SaveMapStyle(new MapFinish());Pump(120);
        var nodeButton=Find<Button>(board.Scene).First(b=>b.Tag==data.Items[0].Other);
        var point=nodeButton.TranslatePoint(new Point(nodeButton.ActualWidth*.5,nodeButton.ActualHeight*.5),win);
        Assert(Ui.Parent<Button>(win.InputHitTest(point) as DependencyObject)==nodeButton,"glass hit");
        var captions=board.Scene.Children.OfType<FrostPanel>().ToArray();
        Assert(captions.Length==4 && captions.All(x=>x.Child is StackPanel tag &&
            tag.ActualWidth<=x.ActualWidth-2 && tag.ActualHeight<x.ActualHeight &&
            tag.Children.OfType<TextBlock>().Single().Text.Length==4),"connector text");
        Click(nodeButton);Pump(170);
        Assert(board.Dismiss(),"inspect and return");Pump(110);
        var check=Ui.FindChild<CheckBox>(board.Scene);
        check.IsChecked=true;
        check.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,check));
        Pump(50);
        Assert(board.SelectedCount==1,"selection");
        win.Width=740;win.Height=540;win.SetAppearance(true);Pump(150);
        board.Present(data);Pump(120);Capture(win,"board-dark");
        board.ZoomAt(1.3,new Point(230,100));board.Pan(15,30);board.Fit();
        Assert(board.SelectedCount==1,"zoom selection");
        var grouped=new RelationRead{Center=data.Center};
        for(int i=0;i<24;i++)grouped.Items.Add(new RelationHit{Other=Node("分镜"+i,10+i),Type="工程引用"});
        board.Present(grouped);Pump(120);
        Click(Find<Button>(board.Scene).Single(x=>Name(x).StartsWith("展开 ")));Pump(150);
        Assert(board.GroupPath!="" && board.ScrollLimit>0,"group and scroll");
        board.ScrollBoard(board.ScrollLimit);Pump(100);
        Assert(Find<Button>(board.Scene).Any(x=>x.Tag==grouped.Items.Last().Other),"last row");
        win.CloseBoard(false);win.Width=1320;win.Height=854;win.SetAppearance(false);Pump(120);
        var owned=win.Index.Connections(app.Id);
        Console.WriteLine("OWNED "+string.Join("|",owned.Select(x=>x.Role+" "+x.Files+" "+x.Category)));
        Assert(owned.Any(x=>Ntfs.Same(x.Path,big) && x.Files==384),"indexed application");
        var amount=owned.Sum(x=>x.Bytes);
        var leaf=new SpaceLeaf{Id=app.Id,Category=Kind.App,Name=app.Name,Bytes=amount};
        leaf.SetProduct(app,win.Data,null,disk.Id);
        win.ShowObject(leaf,disk.Id);
        Pump(500);Capture(win,"object");
        var actions=((WrapPanel)win.PaneFoot.Child).Children.OfType<Button>().ToArray();
        string Name(Button b)=>System.Windows.Automation.AutomationProperties.GetName(b);
        Console.WriteLine("ACTIONS "+string.Join("|",actions.Select(Name)));
        Assert(actions.Any(b=>Name(b)=="打开文件夹") && actions.Any(b=>Name(b)=="应用与归属") &&
            actions.Select(b=>b.Style).Distinct().Count()==1,"unified object actions");
        string target=null;
        win.TestObjectFolder=value=>target=value;
        var primary=win.Drawer;
        var page=win.PaneContent.Content;
        var scroll=win.PaneScroll;
        Click(actions.Single(x=>Name(x)=="打开文件夹"));
        Assert(Ntfs.Same(target,big) && primary.IsVisible,"single directory");
        var launch=actions.Single(x=>Name(x)=="应用与归属");
        Click(launch);Pump(300);
        Assert(primary.IsVisible && win.Drawer!=primary && !primary.IsEnabled && win.PaneTitle.Text=="应用管理与归属","parent sheet");
        Capture(win,"secondary");
        CheckCaption();
        Assert(win.Shade.Children.OfType<Grid>().All(g=>g.TranslatePoint(new Point(),win.Frame).Y<2 &&
            g.ActualHeight>=win.Frame.ActualHeight-3),"secondary covers caption");
        IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            {
                var next=VisualTreeHelper.GetChild(root,i);
                if(next is T match)yield return match;
                foreach(var child in Find<T>(next))yield return child;
            }
        }
        var tabs=Find<RadioButton>(win.Drawer).Where(x=>x.Content is string).ToArray();
        var own=tabs.Single(x=>Equals(x.Content,"归属详情"));
        Assert(own.IsChecked==true,"ownership");
        var manage=tabs.Single(x=>Equals(x.Content,"应用管理"));
        manage.IsChecked=true;Pump(320);
        var rail=Ui.Parent<SelectionRail>(manage);
        Console.WriteLine($"TAB active={manage.IsChecked} previous={own.IsChecked} actual={rail.Current} expected={manage.TranslatePoint(new Point(),rail)}");
        Assert(own.IsChecked!=true && Math.Abs(rail.Current.X-manage.TranslatePoint(new Point(),rail).X)<2,"tab feedback");
        Assert(win.PaneFoot.IsVisible,"management");
        Capture(win,"management");
        Assert(win.TryBack() && win.Drawer==primary && primary.IsEnabled && win.PaneContent.Content==page && scroll==win.PaneScroll,"back to object");
        win.Width=550;win.Height=520;Pump(160);scroll.ScrollToEnd();Pump(100);
        double y=scroll.VerticalOffset;
        Click(launch);Pump(180);Capture(win,"narrow");
        Click(win.Dismiss);Pump(120);
        Assert(win.Drawer==primary && primary.IsVisible && Math.Abs(scroll.VerticalOffset-y)<1 && y>0,"scroll restored");
        Click(launch);win.HideDrawer();Pump(120);
        Assert(!win.Shade.IsVisible && win.Shade.Children.Count==1,"exit both panels");
        win.Width=1090;win.Height=720;Pump(120);
        disk.Breakdown.Add(new StoragePart{Owner=app.Id,Kind=Kind.App,Path=sample,Role="共享支持组件",Title=app.Name,Bytes=amount+99});
        void Show()
        {
            win.ShowObject(leaf,disk.Id);
            Pump(260);
            actions=((WrapPanel)win.PaneFoot.Child).Children.OfType<Button>().ToArray();
        }
        Show();
        var choose=actions.Single(x=>Name(x)=="打开文件夹");
        target=null;Click(choose);Pump(100);
        var menu=choose.ContextMenu;
        Assert(target==null && menu?.IsOpen==true && menu.Items.Count==2,"choose two");
        Capture(menu,"choices");
        var pos=menu.Items.OfType<MenuItem>().Single(x=>System.Windows.Automation.AutomationProperties.GetName(x).EndsWith("Studio"));
        pos.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.IsOpen=false;
        Assert(Ntfs.Same(target,sample) && win.Shade.IsVisible,"selected folder");
        target=null;
        Directory.Move(sample,Path.Combine(tree,"Studio-old"));
        Directory.CreateDirectory(sample);
        bool blocked=false;
        try{pos.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));}
        catch(InvalidOperationException ex)when(ex.InnerException is IOException){blocked=true;}
        Assert(blocked && target==null,"same-name replacement");
        win.HideDrawer();
        disk.Online=false;Show();
        Assert(!actions.Single(x=>Name(x)=="打开文件夹").IsEnabled,"offline");
        disk.Online=true;win.HideDrawer();
        Console.WriteLine("BOARDDETAIL glass, selection, two layouts, folder dispatch intercepted, replacement/offline blocked, stacked pages and scroll");
    }
    static void MultiDisk()
    {
        // 只向展示层注入两卷的状态。没有请求扫描、变更日志或访问这些模拟盘符。
        Check();
        var x=new Volume{Id="sim-a",Root=@"X:\",Format="NTFS",Online=true,Files=2000000,Measured=1234567};
        var y=new Volume{Id="sim-b",Root=@"Y:\",Format="NTFS",Online=true,Files=1000000};
        var request=new RefreshRequest{ConfirmedRoots=new Dictionary<string,string>{{x.Id,x.Root},{y.Id,y.Root}},
            Origin=RefreshOrigin.FullScan,Outcome=RefreshOutcome.Failed};
        void Call(string method,params object[] args)=>typeof(MainWindow).GetMethod(method,priv).Invoke(win,args);
        win.Width=760;
        Call("StartScanDisplay",request);
        win.ProgressArea.Visibility=Visibility.Visible;
        Click(win.ScanDetailButton);
        void Send(Volume v,long count)
        {
            Call("AdvanceScan",new ProgressInfo{VolumeId=v.Id,CompleteScan=true,Step=IndexStep.Attributes,
                Count=count,Bytes=long.MaxValue/2,Skipped=12});
            Call("DrawScan");Pump(50);
        }
        Send(x,1006036);
        Assert(win.ScanRows.Text.Contains("等待中") && win.ScanRows.Text.Contains("尚未去重") &&
            !win.ScanSummary.Text.Contains("暂计") && !win.ProgressStage.Text.Contains("%"),"unknown");
        Call("FinishDisk",x.Id,x,null);
        Send(y,10000);
        Assert(win.ProgressCount.Text.StartsWith("1 / 2") && !win.ProgressStage.Text.Contains("%"),"no reset");
        var beams=win.ScanTrack.Children.OfType<ProgressBeam>().ToArray();
        Assert(beams.Length==2 && !beams[0].IsIndeterminate && beams[1].IsIndeterminate && !beams[1].Moving,"motion off");
        Capture(win,"two");
        Call("FinishDisk",y.Id,null,"已断开，需重试");
        Call("EndScanDisplay",request,true);
        Pump(100);
        Assert(win.RetryScan.IsVisible && !win.ProgressStage.Text.Contains("100%") && win.ScanRows.Text.Contains("已断开"),"partial commit");
        Capture(win,"partial");
        Click(win.CancelWork);
        var row=new ScanRow(y);
        row.Report(new ProgressInfo{CompleteScan=true,Step=IndexStep.Attributes});
        for(int i=1;i<=5;i++)
        {
            Pump(1020);
            row.Report(new ProgressInfo{CompleteScan=true,Step=IndexStep.Attributes,Count=i*10000});
        }
        Assert(row.Estimate().Contains("预计"),"stable estimate");
        row.Report(new ProgressInfo{CompleteScan=true,Step=IndexStep.Attributes,Count=1100000});
        Assert(row.Estimate()=="","withdraw estimate");
        Console.WriteLine("MODEL two drives, pending/partial/overcount, motion off, estimate withdrawn");
    }
    static void Personal()
    {
        Check();
        win.SetAppearance(false);
        win.Navigate(PageId.Personalization);Pump(350);
        IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            {
                var next=VisualTreeHelper.GetChild(root,i);
                if(next is T child)yield return child;
                foreach(var nested in Find<T>(next))yield return nested;
            }
        }
        var page=win.ContentArea.Content;
        var editor=Find<FinishLayout>(page).Single();
        var sample=Find<MapFinishSample>(page).Single();
        var scroll=Find<ScrollViewer>(page).First();
        string Name(DependencyObject x)=>System.Windows.Automation.AutomationProperties.GetName(x);
        var buttons=Find<Button>(editor).ToDictionary(x=>Name(x));
        var sliders=Find<FinishSlider>(editor).ToDictionary(x=>Name(x));
        var modes=Find<RadioButton>(editor).Where(x=>x.GroupName=="ModeChoice").ToArray();
        Assert(!win.Shade.IsVisible && modes.Length==2 && buttons.Count==9 && sliders.Count==5,"inline editor");
        void Tap(string name)
        {
            Assert(buttons[name].IsEnabled && buttons[name].IsVisible,"action "+name);
            Click(buttons[name]);Pump(100);
        }
        var original=win.MapStyle;
        Capture(win,"initial");
        foreach(string name in new[]{"默认","晴空","晨曦","青屿"})
        {
            Tap(name);
            Assert(sample.Draft.Mode==MapFinish.Backgrounds.Single(x=>x.Name==name).Key && win.MapStyle==original,"preset");
        }
        sliders["磨砂强度"].Value=32;
        sliders["方块不透明度"].Value=67;
        sliders["色彩浓度"].Value=59;
        sliders["边缘高光"].Value=27;
        modes.Single(x=>Equals(x.Content,"深色")).IsChecked=true;Pump(260);
        Assert(Desk.Dark && sample.Draft.Mode=="forest" && sample.Draft.FrostLevel==32 && win.MapStyle==original,"mode preserves draft");
        Capture(win,"dark");
        Tap("取消");Assert(win.MapStyle==original && sample.Draft.Mode==original.Mode && Desk.Dark,"cancel");
        editor.SelectColor(System.Drawing.Color.FromArgb(53,91,133));
        Assert(sample.Draft.Mode=="color" && sample.Draft.Color=="#355B85" && !sliders["背景模糊"].IsVisible,"solid color");
        Tap("应用");
        Assert(MapFinish.Read(win.Db.Get(MapFinish.Key)).Color=="#355B85","save color");
        var path=Path.Combine(tree,"天空与海 · 样本.png");
        var picture=new System.Windows.Media.Imaging.RenderTargetBitmap(800,480,96,96,PixelFormats.Pbgra32);
        var scene=new DrawingVisual();
        using(var draw=scene.RenderOpen())
        {
            draw.DrawRectangle(new LinearGradientBrush(Colors.Lavender,Colors.CornflowerBlue,25),null,new Rect(0,0,800,480));
            draw.DrawEllipse(Brushes.PeachPuff,null,new Point(560,180),94,94);
            draw.DrawEllipse(Brushes.SteelBlue,null,new Point(40,560),690,310);
            draw.DrawEllipse(Brushes.MidnightBlue,null,new Point(800,620),550,340);
        }
        picture.Render(scene);
        var png=new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(picture));
        using(var file=File.Create(path))png.Save(file);
        void Load(string file)
        {
            var task=editor.LoadPicture(file);
            Until(()=>task.IsCompleted,"local image");task.GetAwaiter().GetResult();Pump(120);
        }
        Load(path);
        Assert(sample.Draft.HasPicture && sliders["背景模糊"].IsVisible,"picture preview");
        sliders["背景模糊"].Value=19;
        sliders["磨砂强度"].Value=25;
        modes.Single(x=>Equals(x.Content,"浅色")).IsChecked=true;Pump(250);
        Assert(!Desk.Dark && sample.Draft.HasPicture && sample.Draft.Blur==19,"mode preserves image");
        Tap("应用");Pump(320);
        Assert(win.MapStyle.HasPicture && MapFinish.Read(win.Db.Get(MapFinish.Key)).Blur==19 && !buttons["应用"].IsEnabled,"save");
        sliders["色彩浓度"].Value=61;
        foreach(int w in new[]{1200,1024,840,839,560,480})
        foreach(int h in w>=840 ? new[]{720,650,600,580,510,455} : new[]{780,710,700,640,570,455})
        {
            win.Width=w;win.Height=h;Pump(125);
            if((w,h) is (1200,720) or (1024,600) or (840,455) or (839,710) or (560,640) or (480,455))
                Capture(win,"picture"+w);
            Console.WriteLine($"LAYOUT {w}x{h} page={page.ActualWidth:F1}x{page.ActualHeight:F1} editor={editor.ActualHeight:F1} scroll={scroll.ScrollableHeight:F1} preview={sample.ActualHeight:F1}");
            Assert(scroll.ScrollableHeight<=1,"footer outside "+w+"x"+h);
            Assert(sample.Draft.TintPercent==61 && sample.Draft.HasPicture && sample.ActualHeight>=36,"resize keeps draft");
            foreach(var control in buttons.Values.Cast<FrameworkElement>().Concat(sliders.Values).Concat(modes))
            {
                var pt=control.TranslatePoint(new Point(control.ActualWidth*.5,control.ActualHeight*.5),win);
                var hit=win.InputHitTest(pt) as DependencyObject;
                if(control is FinishSlider track)
                {
                    var row=(Grid)track.Parent;
                    Assert(track.TranslatePoint(new Point(),row).X>=100 && track.ActualWidth>145,"track overlaps "+Name(track));
                }
                Assert(hit==control || hit!=null && control.IsAncestorOf(hit),"hit "+Name(control)+" "+w);
            }
        }
        Tap("恢复默认");Assert(sample.Draft.Mode=="default" && win.MapStyle.HasPicture,"reset draft");
        Tap("取消");Assert(sample.Draft.HasPicture && sample.Draft.TintPercent==50,"revert");
        Load(path+".missing");
        Assert(sample.Draft.HasPicture && Find<TextBlock>(editor).Any(x=>x.IsVisible && x.Text.Contains("图片无法打开")),"unreadable");
        Capture(win,"failed");
        var pending=editor.LoadPicture(path);
        Click(buttons["取消"]);Until(()=>pending.IsCompleted,"cancel read");
        Assert(sample.Draft.Picture==win.MapStyle.Picture,"cancel read result");
        Tap("晨曦");var late=editor.LoadPicture(path);
        win.Navigate(PageId.Home);Until(()=>late.IsCompleted,"leave");Pump(220);
        win.Navigate(PageId.Personalization);Pump(240);
        Assert(sample.Draft.Picture==win.MapStyle.Picture && sample.Draft.HasPicture && !buttons["应用"].IsEnabled,"leave and reopen");
        Tap("恢复默认");Tap("应用");
        Assert(win.MapStyle.Mode=="default" && MapFinish.Read(win.Db.Get(MapFinish.Key)).Path=="","save default");
        win.SaveMapStyle(new MapFinish{Mode="picture",Path=path+".missing"});
        sliders["磨砂强度"].Value=22;
        Assert(!buttons["应用"].IsEnabled && !sliders["背景模糊"].IsVisible,"missing saved picture");
        Tap("默认");Tap("应用");
        Console.WriteLine("PERSONAL presets, color, sliders, theme, image, error, cancel, leave and apply passed");
    }
    static void Legacy()
    {
        foreach(string id in new[]{"Gel","Gilt"})
        foreach(bool dark in new[]{false,true})
        {
            string path=Path.Combine(home,id+dark);
            string finish=Info.Json(new MapFinish{Mode="picture",Path=Path.Combine(tree,"synthetic.png"),Blur=22});
            using(var old=new Store(path))
            {
                old.Set("skin",id);old.Toggle("night."+id,dark);
                old.Set(MapFinish.Key,finish);
                var result=Appearance.ReadTheme(old);
                Assert(result.Skin==SkinKind.Glass && result.Dark==dark,"old preference");
                old.Toggle("night",!dark);
                Assert(Appearance.ReadTheme(old).Dark!=dark,"global preference");
                old.SaveAppearance(SkinKind.Glass,dark);
            }
            using var again=new Store(path);
            Assert(Appearance.ReadTheme(again)==(SkinKind.Glass,dark) && again.Get(MapFinish.Key)==finish,"reopen");
        }
        foreach(bool dark in new[]{false,true})
        {
            win.SetAppearance(dark);
            win.Width=dark?560:1150;
            win.Navigate(PageId.Home);Pump(160);
            double Left(FrameworkElement el)=>el.TranslatePoint(new Point(),win.NavigationIsland).X;
            double Right(FrameworkElement el)=>Left(el)+el.ActualWidth;
            foreach(var (page,tab) in new[]{(PageId.Collections,win.CollectionsNav),(PageId.Stats,win.StatsNav),(PageId.Jobs,win.JobsNav)})
            {
                Click(win.MoreNav);Pump(130);
                var menu=win.MoreNav.ContextMenu;
                var item=menu.Items.OfType<MenuItem>().Single(b=>Equals(b.Header,tab.Content));
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.IsOpen=false;
                Until(()=>win.Current==page && tab.IsChecked==true,"page menu "+page);
                Pump(360);
                Assert(win.PageLocation.Text=="" && tab.FontWeight==FontWeights.Normal && tab.Focusable &&
                    win.MoreNav.FocusVisualStyle!=null && win.MoreNav.Focusable,"location and focus");
                foreach(bool open in new[]{false,true,false})
                {
                    win.ShowNavigation(open);Pump(280);
                    Assert(tab.IsVisible && Math.Abs(Left(tab)-Right(win.HomeNav))<1 &&
                        Math.Abs(Left(win.MoreNav)-Right(open?win.AppsShortcut:tab))<1,"page order "+page);
                    var center=tab.TranslatePoint(new Point(tab.ActualWidth/2,tab.ActualHeight/2),win);
                    var hit=win.InputHitTest(center) as DependencyObject;
                    Assert(hit==tab || hit!=null && tab.IsAncestorOf(hit),"current tab hit "+page);
                    Console.WriteLine($"TAB {page} dark={dark} open={open} homeEnd={Right(win.HomeNav)} start={Left(tab)} end={Right(tab)} more={Left(win.MoreNav)}");
                }
                Capture(win.NavigationIsland,"tab"+page+dark);
                if(page==PageId.Collections)Capture(win,"nav"+dark);
                Click(win.PageBack);Pump(290);
                Assert(win.Current==PageId.Home && !tab.IsVisible && Math.Abs(Right(win.HomeNav)-Left(win.MoreNav))<1,"return");
            }
            win.Navigate(PageId.Personalization);Pump(280);
            Capture(win,"settings"+dark);
        }
        Console.WriteLine("LEGACY 4 restored, reopened; menu and return in light/dark");
    }
    static void BrowseCheck()
    {
        Check();
        var v=win.Data.Volumes.Single();
        win.IsolateIndex(new Dictionary<string,string>{{v.Id,tree}});
        var secret=Path.Combine(big,"sample-0.jpg");
        win.ChangePrivacy(new PrivateItem{Volume=v.Id,Key=Ntfs.Fact(secret).TagKey,Name="sample-0.jpg",Location=PrivateItem.Relative(secret),Category=Kind.Docs},false);
        win.OpenFiles(tree,true,v.Id);
        Until(()=>win.Current==PageId.Files && !Field<bool>(win.Files,"reading") && Ntfs.Same(win.Files.Address.Text,tree),"open parent");
        Pump(160);
        var files=win.Files;
        for(int i=0;i<3;i++)
        {
            var timer=Stopwatch.StartNew();
            Task scan=i==2?win.RefreshAll():null;
            if(scan!=null)Until(()=>win.Busy,"scan");
            var start=timer.Elapsed.TotalMilliseconds;
            var go=files.GoAsync(big,expectedVolume:v.Id);
            double first=-1;int count=0;bool exposed=false;
            EventHandler paint=(s,e)=>{
                if(first<0 && files.Listing.IsVisible && files.Listing.IsEnabled && files.Listing.Items.Count>0 &&
                    files.Listing.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem { IsArrangeValid:true })
                {
                    first=timer.Elapsed.TotalMilliseconds-start;
                    count=files.Listing.Items.Count;
                    exposed=files.Listing.Items.Cast<FileRow>().Any(x=>x.Path==secret);
                    files.Listing.SelectedIndex=0;
                }
            };
            CompositionTarget.Rendering+=paint;
            try{Until(()=>go.IsCompleted && first>=0,"selectable");}
            finally{CompositionTarget.Rendering-=paint;}
            go.GetAwaiter().GetResult();
            Console.WriteLine($"BROWSE i={i} first={first:F2} rows={count} all={timer.Elapsed.TotalMilliseconds-start:F2} final={files.Listing.Items.Count}");
            Assert(count<4863 && !exposed && !files.Listing.Items.Cast<FileRow>().Any(x=>x.Path==secret),"first batch privacy");
            Assert(files.Listing.Items.Count==4863 && files.Listing.SelectedItem!=null,"rows/selection");
            if(scan!=null)
            {
                Until(()=>scan.IsCompleted,"full scan",60000);
                scan.GetAwaiter().GetResult();
                Console.WriteLine($"SCAN total={timer.Elapsed.TotalMilliseconds:F2} files={win.Data.Drive(v.Id).Files}");
            }
            if(i==1)
            {
                files.Order.SelectedIndex=1;
                var previous=files.Listing.ItemsSource;
                var refresh=files.GoAsync(big);
                Assert(files.Listing.IsVisible && files.Listing.ItemsSource==previous && !files.Listing.IsEnabled,"retain size order");
                Until(()=>refresh.IsCompleted,"size order");
                files.Order.SelectedIndex=0;
            }
            var back=files.GoAsync(tree);
            Until(()=>back.IsCompleted,"back");
            Pump(60);
        }
        var stale=files.GoAsync(big);
        Until(()=>files.Listing.IsEnabled && files.Listing.Items.Count>=24,"partial before cancel");
        var last=files.GoAsync(tree);
        Until(()=>last.IsCompleted && stale.IsCompleted,"last folder");
        Assert(Ntfs.Same(files.Address.Text,tree) && files.Listing.Items.Count<5,"obsolete rows");
    }
    static void GlassCheck()
    {
        Check();
        var picture=new System.Windows.Media.Imaging.RenderTargetBitmap(640,360,96,96,PixelFormats.Pbgra32);
        var sample=new DrawingVisual();
        using(var draw=sample.RenderOpen())
            draw.DrawRectangle(new LinearGradientBrush(Colors.RoyalBlue,Colors.CadetBlue,25),null,new Rect(0,0,640,360));
        picture.Render(sample);picture.Freeze();
        win.SaveMapStyle(new MapFinish{Mode="picture",Picture=picture});
        Pump(350);
        var map=View.Map;
        var data=map.Data;
        var rows=Enumerable.Range(0,60).Select(i=>new SpaceLeaf{Id="unit-"+i,Name="应用 "+i,Category=Kind.App,
            Bytes=10000000-i*100000,Source=new StoragePart{Kind=Kind.App,Title="应用 "+i,Owner="unit-"+i}}).ToArray();
        data.Groups.RemoveAll(g=>g.Name==Kind.App);
        data.Groups.Add(SpaceNode.Group("section:"+Kind.App,Kind.App,rows));
        win.Wallpaper.Visibility=Visibility.Hidden;
        map.Expand(data,Kind.App,rows.Length,0,null,rows);
        Pump(600);
        var view=map.Expanded;
        var tile=map.Tiles.First(x=>x.IsVisible && x.ActualWidth>80);
        tile.PublishIcon(Field<int>(tile,"iconTicket"),picture);
        Pump(180);
        Assert(!Desk.Dark && !view.Projected && tile.HasArtwork,"unprojected fixture");
        win.Wallpaper.Visibility=Visibility.Visible;
        view.InvalidateVisual();
        Pump(450);
        Assert(view.Projected,"projection ready");
        var origin=tile.TranslatePoint(new Point(),view);
        var delta=origin-tile.Spot.Slot.TopLeft;
        Console.WriteLine($"OFFSET {delta} slot={tile.Spot.Slot} size={tile.RenderSize} scroll={view.VerticalOffset}");
        byte[] Shot(string name)
        {
            var b=new System.Windows.Media.Imaging.RenderTargetBitmap((int)tile.ActualWidth,(int)tile.ActualHeight,96,96,PixelFormats.Pbgra32);
            var frame=new DrawingVisual();
            var rect=new Rect(tile.TranslatePoint(new Point(),win),tile.RenderSize);
            using(var draw=frame.RenderOpen())
                draw.DrawRectangle(new VisualBrush(win){ViewboxUnits=BrushMappingMode.Absolute,Viewbox=rect},null,new Rect(tile.RenderSize));
            b.Render(frame);
            var png=new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(b));
            using(var stream=File.Create(name+".png"))png.Save(stream);
            var bytes=new byte[b.PixelWidth*b.PixelHeight*4];
            b.CopyPixels(bytes,b.PixelWidth*4,0);
            Console.WriteLine($"SHOT {name} mean={bytes.Average(x=>(double)x):F2}");
            return bytes;
        }
        var before=Shot("before");
        // 与悬停共用 active 绘制分支，不向桌面发送输入。
        tile.Linked=true;tile.InvalidateVisual();Pump(220);Shot("active");
        tile.Linked=false;tile.InvalidateVisual();Pump(220);var after=Shot("after");
        double diff=before.Zip(after,(x,y)=>Math.Abs(x-y)).Average();
        Console.WriteLine($"DELTA {diff:F3}");
        Assert(diff<1,"stale light protection");
        Assert(Math.Abs(delta.X)<.75,"offset projection");
    }
    static void AppList()
    {
        Check();
        var home=win.Home;
        Assert(win.Current==PageId.Home && View.Map.Tiles.Count>0 && !home.Rows.IsVisible,"full overview");
        home.ChooseCategory(Kind.Game);
        Until(()=>win.Current==PageId.Apps && home.Rows.IsVisible && home.SortBox.Items.Count==5,"direct category");
        Assert((string)home.FilterBox.SelectedItem==Kind.Display(Kind.Game) && home.Rows.Items.Count==0,"game filter");
        home.ChooseCategory(Kind.App);
        Until(()=>home.Rows.Items.Count==60,"all applications");
        home.SortBox.SelectedIndex=2;
        home.FindBox.Text="本地应用 17";
        Until(()=>home.Rows.Items.Count==1,"text filter");
        Assert(((AppRow)home.Rows.Items[0]).Name=="本地应用 17","correct application");
        win.Navigate(PageId.Home);Pump(150);
        Assert(View.Map.Tiles.Count>0 && !home.Rows.IsVisible && !home.DriveScroll.IsVisible,"overview restored");
        win.Navigate(PageId.Apps);Pump(180);
        Assert(home.SortBox.SelectedIndex==2 && home.Rows.Items.Count==1 && home.FindBox.Text=="本地应用 17","list state retained");
        home.FindBox.Clear();
        Until(()=>home.Rows.Items.Count==60,"reset filter");
        Console.WriteLine("APPLIST direct game=0 app=60 filtered=1 sort retained reset=60");
    }
    static void JobBurst()
    {
        Check();
        Assert(win.Db.DirectoryPath==store && Ntfs.SafeParents(store,out _),"isolated jobs");
        long stamp=638000000000000000L;
        using(var con=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{
            DataSource=Path.Combine(store,"space.db"),Pooling=false,Mode=Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite}.ToString()))
        {
            con.Open();
            using var cmd=con.CreateCommand();
            cmd.CommandText=@"WITH RECURSIVE s(n) AS (VALUES(1) UNION ALL SELECT n+1 FROM s WHERE n<12000)
INSERT INTO jobs(id,stamp,state,doc) SELECT printf('demo-%05d',n),$0+n,
 json_object('Id',printf('demo-%05d',n),'Stamp',$0+n,'Label',printf('sample-%05d.bin',n),'Summary','本机合成清单','Action','复制','Note','完成','Status','已完成','Finished',json('true'),'HasStage',json('false')),
 json_object('Id',printf('demo-%05d',n),'Started',$0+n,'Items',json('[]'),'Finished',json('true'),'State','已完成') FROM s";
            cmd.Parameters.AddWithValue("$0",stamp);
            Assert(cmd.ExecuteNonQuery()==12000,"seed jobs");
        }
        var time=Stopwatch.StartNew();
        Assert(!win.Db.HasUnresolvedJobs(),"completed jobs");
        Console.WriteLine($"HISTORY all=12000 startupCheck={time.Elapsed.TotalMilliseconds:F2}");
        win.Navigate(PageId.Jobs);
        var jobs=(JobsView)win.ContentArea.Content;
        Until(()=>jobs.UpToDate && jobs.Rows.Items.Count>=500,"job list");
        Pump(250);
        for(int i=0;i<3;i++)
        {
            Check();
            proc.Refresh();
            var before=proc.TotalProcessorTime;
            string term="sample-"+(12000-i).ToString("D5");
            time.Restart();
            for(int j=1;j<=term.Length;j++)jobs.Find.Text=term.Substring(0,j);
            var input=time.Elapsed.TotalMilliseconds;
            Pump(40);
            var last=time.Elapsed.TotalMilliseconds;
            Assert(win.Db.Get("activeVolume")==win.Data.Volumes[0].Id,"store responsive");
            double gap=time.Elapsed.TotalMilliseconds-last;
            Until(()=>jobs.UpToDate && jobs.Rows.Items.Count==1,"latest search",30000);
            Assert(((JobsView.JobLine)jobs.Rows.Items[0]).Title==term+".bin","last query");
            var ready=time.Elapsed.TotalMilliseconds;
            Pump(300);
            var cpu=(proc.TotalProcessorTime-before).TotalMilliseconds;
            Console.WriteLine($"BURST i={i} input={input:F2} store={gap:F2} visible={ready:F2} cpu={cpu:F2} result=1");
            jobs.Find.Clear();
            Until(()=>jobs.UpToDate && jobs.Rows.Items.Count>=500,"reset query",30000);
            Pump(250);
        }
        jobs.Find.Text="not-found";
        jobs.Status.SelectedIndex=1;
        win.Navigate(PageId.Home);
        win.Db.SaveJob(new WorkPlan{Id="pending",Finished=false,Note="synthetic",Items={new PlanItem{Source=@"X:\pending"}}});
        win.Navigate(PageId.Jobs);jobs.Find.Clear();
        Until(()=>jobs.UpToDate && jobs.Rows.Items.Count==1,"latest state",30000);
        Assert(((JobsView.JobLine)jobs.Rows.Items[0]).Id=="pending","pending preserved");
        Check();
        Assert(win.Db.DirectoryPath==store && Ntfs.SafeParents(store,out _),"isolated history");
        using(var con=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{
            DataSource=Path.Combine(store,"space.db"),Pooling=false,Mode=Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite}.ToString()))
        {
            con.Open();
            using var cmd=con.CreateCommand();
            cmd.CommandText="UPDATE jobs SET id=NULL,stamp='bad' WHERE id='demo-00001'";
            Assert(cmd.ExecuteNonQuery()==1,"one synthetic row");
        }
        jobs.Reload();
        Until(()=>jobs.UpToDate && jobs.Rows.Items.Count==2,"damaged row and healthy task",30000);
        var damaged=jobs.Rows.Items.Cast<JobsView.JobLine>().Single(j=>j.Id==null);
        Assert(damaged.Attention && damaged.Day=="日期未知" && damaged.Warning.Contains("编号异常") &&
            damaged.Title=="任务摘要异常","preserve unknown identity");
        Check();
        Console.WriteLine("HISTORY damaged identity isolated, date unknown, pending task still available");
        Console.WriteLine("JOBS active filter, suspend, resume and appended review verified");
    }
    static void ContendedWriter(string mode)
    {
        Check();
        var disk=win.Data.Volumes.Single();
        Assert(Ntfs.Same(disk.IndexRoot,tree) && tree.Length>3 && Ntfs.VolumeAt(tree).Id==disk.Id,"isolated tree");
        win.IsolateIndex(new Dictionary<string,string>{{disk.Id,tree}});
        var feed=win.TestFeed(disk.Id);
        Assert(feed.Listening && Ntfs.Same(feed.Root,tree),"bounded watcher");
        feed.Acknowledge(feed.Epoch);
        bool exit=mode=="busyexit";
        if(exit)feed.Queue(Path.Combine(big,"queued.txt"));
        using var held=new ManualResetEventSlim();
        var index=win.Index;
        var blocker=Task.Run(()=>
        {
            using var writer=index.Write();
            writer.Begin();
            held.Set();
            Thread.Sleep(1400);
        });
        Assert(held.Wait(5000),"synthetic writer");
        if(exit)
        {
            int closed=0;
            win.Closed+=(s,e)=>closed++;
            var timer=Stopwatch.StartNew();
            win.ForceExit();
            double returned=timer.Elapsed.TotalMilliseconds;
            if(closed==0)win.ForceExit();
            Until(()=>closed!=0,"deferred close");
            Guard.Verify();
            blocker.GetAwaiter().GetResult();
            using var reopened=new Store(store);
            var pending=new FileIndex(reopened).Pending(disk.Id);
            Console.WriteLine($"BUSYEXIT returned={returned:F2} total={timer.Elapsed.TotalMilliseconds:F2} closed={closed} pending={pending.Length}");
            Assert(closed==1 && pending.Any(path=>Ntfs.Same(path,big)) && reopened.Integrity()=="ok","persist before close");
            Assert(returned<250,"UI blocked on exit");
            return;
        }
        var task=win.RefreshAll();
        Until(()=>win.Busy && win.CancelWork.IsVisible && win.CancelWork.IsEnabled,"active foreground");
        Pump(160);
        Check();
        Assert(!task.IsCompleted && !blocker.IsCompleted,"busy sample");
        var stop=Stopwatch.StartNew();
        win.CancelWork.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Until(()=>task.IsCompleted && !win.Busy,"cancel pending writer");
        double stopped=stop.Elapsed.TotalMilliseconds;
        task.GetAwaiter().GetResult();
        blocker.GetAwaiter().GetResult();
        using var db=index.Read();
        Console.WriteLine($"BUSYCANCEL stopped={stopped:F2} revision={win.Data.Drive(disk.Id).Revision}");
        Assert(FileIndex.Head(db,disk.Id)==disk.Generation && db.Long("SELECT count(*) FROM scan")==1 &&
            win.Db.ReadSnapshot().Drive(disk.Id).Revision==disk.Revision,"cancel left a late scan");
        Assert(stopped<500,"cancel waited for unrelated writer");
    }
    static void Diagnostics()
    {
        Check();
        win.Width=480;win.Height=520;
        win.Navigate(PageId.Settings);Pump(280);
        var view=(SettingsView)win.ContentArea.Content;
        SupportSummary.Clear();
        var work=win.Run("private-title-canary",(token,progress)=>"not-exported");
        Until(()=>work.IsCompleted,"synthetic task completed");
        Assert(work.GetAwaiter().GetResult()=="not-exported","sample task");
        SupportSummary.Record(new IOException(@"X:\fixture\private-question-canary.db"));
        typeof(SettingsView).GetMethod("Diagnostics",priv).Invoke(view,null);
        Until(()=>win.Shade.IsVisible && win.Drawer.IsArrangeValid,"support sheet");
        Pump(180);
        var body=(StackPanel)win.PaneContent.Content;
        var summary=body.Children.OfType<TextBlock>().First();
        Assert(summary.Text.Contains("V05") && summary.Text.Contains("未签名") && !summary.Text.Contains("canary"),"fixed fields only");
        Assert(win.Drawer.ActualWidth<=win.ActualWidth && summary.ActualWidth>100 && summary.TextWrapping==TextWrapping.Wrap,"readable on small window");
        var footer=(StackPanel)win.PaneFoot.Child;
        var status=footer.Children.OfType<TextBlock>().Single();
        var detail=body.Children.OfType<TextBlock>().Last();
        var actions=footer.Children.OfType<Grid>().Single();
        var export=actions.Children.OfType<Button>().Single();
        var buttons=actions.Children.OfType<StackPanel>().Single().Children.OfType<Button>().ToArray();
        void Click(Button button)
        {
            Check();
            Assert(button.IsVisible && button.IsEnabled && button.ActualWidth>10,"button usable");
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(45);
            Check();
        }
        Assert((string)export.Content=="导出日志…" && export.ActualWidth+buttons.Sum(x=>x.ActualWidth)<=footer.ActualWidth+1,"footer fits");
        Assert(detail.Text.Contains("其他任务") && !detail.Text.Contains("canary") && detail.TextWrapping==TextWrapping.Wrap,"private title excluded");
        string folder=home+"-diagnostics";
        Assert(!Directory.Exists(folder) && Ntfs.SafeParents(home,out _),"new log folder");
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"样本.txt");
        string before=summary.Text.Replace("\n","\r\n")+"\r\n\r\n"+detail.Text+"\r\n";
        Click(export);
        Assert(status.Text.Contains("取消") && !File.Exists(path),"cancel leaves no log");
        view.DiagnosticDestinationForTest=()=>path;
        SupportSummary.Record(new TimeoutException("never-export-canary"));
        Click(export);
        Until(()=>export.IsEnabled,"export finished");
        Assert(status.Text.Contains("已保存") && File.ReadAllText(path)==before && !before.Contains("V07"),"export matches preview exactly");
        Click(buttons[0]);
        Assert(summary.Text.Contains("V07") && detail.Text.Contains("V07"),"preview refresh");
        Click(export);
        Until(()=>export.IsEnabled,"duplicate blocked");
        Assert(status.Text.Contains("同名") && File.ReadAllText(path)==before && !status.Text.Contains(path),"duplicate preserved");
        Click(buttons[1]);
        Assert((string)buttons[1].Content=="确认清空" && buttons.Sum(x=>x.ActualWidth)+export.ActualWidth<=footer.ActualWidth+1,"confirm clear fits");
        Click(buttons[1]);
        Assert(summary.Text.Contains("V00") && detail.Text.Contains("尚无事件") && !buttons[1].IsEnabled && File.ReadAllText(path)==before,"memory cleared only");
        win.Height=455;
        for(int n=0;n<120;n++)SupportSummary.Begin(LogArea.Measure).End();
        Click(buttons[0]);
        Assert(detail.Text.Contains("已略去较早的 40 条") && win.PaneScroll.ScrollableHeight>0,"full trace is scrollable");
        Assert(footer.IsVisible && footer.ActualHeight>35 && footer.ActualHeight<win.Drawer.ActualHeight &&
            export.IsVisible && export.IsEnabled && export.ActualHeight>20,"actions remain accessible");
        string full=Path.Combine(folder,"full.log");
        view.DiagnosticDestinationForTest=()=>full;
        Click(export);Until(()=>export.IsEnabled,"bounded log saved");
        Assert(File.ReadAllText(full).Contains("200 条") && !File.ReadAllText(full).Contains("canary"),"bounded export");
        Console.WriteLine("SUPPORT diagnostics at width="+win.ActualWidth+" sheet="+win.Drawer.ActualWidth+" sanitized, unsigned, V05, cancel, UTF8, refresh, conflict, clear, full=200");
        win.Dismiss.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));Pump(100);
        Assert(!win.Shade.IsVisible,"sheet dismissed");
        Check();
    }
    static void Rapid()
    {
        Check();
        var disk=win.Data.Volumes.Single();
        var views=Field<Dictionary<PageId,ISpaceView>>(win,"views");
        win.OpenFiles(big,true,disk.Id);
        win.RequestPage(PageId.Stats);
        win.RequestPage(PageId.Collections);
        win.RequestPage(PageId.Jobs);
        Until(()=>win.Current==PageId.Jobs && !win.PagePending.IsVisible,"redirect");
        Assert(win.PendingFolder==null && views.Count==2 && !views.ContainsKey(PageId.Files),"drop old direct request");
        win.Navigate(PageId.Home);Pump(210);
        var node=View.Map.Tiles.Select(t=>t.Node).First(n=>n.IsGroup && n.Name!=Kind.Residual);
        View.Open(node);
        Assert(win.TryBack(),"cancel category");Pump(180);
        Assert(View.Level=="" && View.Map.Overview && !win.PagePending.IsVisible && win.PageLocation.Text=="","stale category");
        node=View.Map.Tiles.Select(t=>t.Node).First(n=>n.IsGroup && n.Name!=Kind.Residual);
        View.Open(node);Until(()=>View.Map.Group?.Name==node.Name,"select again");
        Assert(View.Back(),"return to overview");Pump(120);
        win.OpenFiles(big,true,disk.Id);
        win.OpenFiles(tree,true,disk.Id);
        Until(()=>win.Current==PageId.Files && !Field<bool>(win.Files,"reading") && Ntfs.Same(win.Files.Address.Text,tree),"last folder");
        win.Files.Search.Text="écran_中";Pump(330);
        Assert(win.Files.Listing.Items.Count==1 && ((FileRow)win.Files.Listing.Items[0]).Name=="E\u0301cran_中文%.txt","live folder unicode");
        win.RequestPage(PageId.Settings);win.RequestPage(PageId.Home);Pump(220);
        Assert(win.Current==PageId.Home && !win.PagePending.IsVisible && win.PendingFolder==null,"uncancelled view request");
        Console.WriteLine("RAPID first request discarded, pending category backed out, second folder selected, live Unicode search verified");
    }
    static void Acceleration()
    {
        Check();
        Button FindAction(DependencyObject root)
        {
            if(root is Button b && b.Content as string=="加速搜索")return b;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            {
                var match=FindAction(VisualTreeHelper.GetChild(root,i));
                if(match!=null)return match;
            }
            return null;
        }
        Button ActionButton()=>FindAction(View.ReadingArea);
        var v=win.Data.Volumes.Single();
        var prior=(v.Generation,v.Revision,v.Measured,v.Files);
        View.Browse(new NavFrame{Mode="search",Label="搜索结果",Volume=v.Id});
        View.Find.Text="missing-dead-end";View.Render(false);
        Until(()=>View.VisiblePage?.Total==0 && ActionButton()?.IsVisible==true,"action on no match");
        View.Find.Text="sample-";View.Render(false);
        Until(()=>View.VisiblePage?.Total==384 && ActionButton()?.IsVisible==true,"action in header");
        var row=View.VisiblePage.Items.First();
        win.ChangePrivacy(new PrivateItem{Volume=v.Id,Key=row.Key,Name=row.Name,Category=Kind.Docs},false);
        Until(()=>View.VisiblePage?.Total==383 && ActionButton()?.IsVisible==true,"hidden before update");
        var entries=View.VisiblePage.Items.Select(x=>x.Token).ToList();
        var action=ActionButton();
        Assert(action.IsEnabled && action.ActualWidth>=48 && action.ActualHeight>=24 && !win.Busy,"usable action");
        using(var db=win.Index.Read())Assert(db.Long("SELECT 1 FROM pragma_table_info('entry') WHERE name='search_alias'")==0,"unchanged before click");
        Check();
        action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(win.Busy && win.ProgressArea.IsVisible,"background task");
        Until(()=>!win.Busy && View.VisiblePage?.Total==383 && ActionButton()==null,"updated with same results");
        using(var db=win.Index.Read())
        {
            Assert(db.Long("SELECT count(*) FROM entry WHERE n>1 AND search_alias IS NULL")==0 && db.Text("PRAGMA integrity_check")=="ok","indexes");
            Assert(db.Long("SELECT count(*) FROM sqlite_schema WHERE name='by_search_size'")==1,"now fast");
        }
        Assert(entries.SequenceEqual(View.VisiblePage.Items.Select(x=>x.Token)) && !View.VisiblePage.Items.Any(x=>x.Key==row.Key),"same visible page");
        View.Find.Text="écran_中";View.Render(false);
        Until(()=>View.VisiblePage?.Total==1 && ActionButton()==null,"accent after");
        var active=win.Data.Volumes.Single();
        Assert(prior==(active.Generation,active.Revision,active.Measured,active.Files),"unchanged identity");
        Console.WriteLine("UPGRADE explicit action only, no hits and first 64, 384 to 383 after privacy, same page after update, Unicode=1, integrity=ok");
    }
    static void BackupProbe(string mode)
    {
        Check();
        string folder=home+"-copies";
        Assert(!Directory.Exists(folder) && Ntfs.SafeParents(home,out _),"fresh sample output");
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"space.db");
        var service=typeof(MainWindow).GetMethod("BackupProfile",priv);
        double max=0,previous=0;
        int beats=0;
        bool observed=false,closed=false;
        var timer=new DispatcherTimer(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(8)};
        var sw=new Stopwatch();
        win.Closed+=(s,e)=>closed=true;
        void Tick()
        {
            var ms=sw.Elapsed.TotalMilliseconds;
            max=Math.Max(max,ms-previous);previous=ms;beats++;
            if(!closed && win.Busy && win.ProgressArea.IsVisible)observed=true;
        }
        timer.Tick+=(s,e)=>Tick();
        sw.Start();timer.Start();
        if(service==null)
        {
            Assert(mode=="backup","cancel requires updated UI");
            win.Db.BackupTo(path);
        }
        else
        {
            var job=(Task<bool>)service.Invoke(win,new object[]{path});
            if(mode=="exit")
            {
                Until(()=>win.Busy && win.ProgressArea.IsVisible,"backup active");
                Pump(20);
                Assert(!job.IsCompleted,"large sample must still be copying");
                win.TestConfirmExit=()=>true;
                win.ForceExit();
                Until(()=>closed && job.IsCompleted,"exit safe");
                Assert(!job.GetAwaiter().GetResult() && !File.Exists(path) && !Directory.EnumerateFiles(folder).Any(),"cancelled on exit");
                Guard.Verify();Console.WriteLine($"EXIT active backup cancelled, closed={closed}, ms={sw.Elapsed.TotalMilliseconds:F3}");
                timer.Stop();return;
            }
            Until(()=>job.IsCompleted,"backup",30000);
            Assert(job.GetAwaiter().GetResult() && !win.Busy,"completed copy");
        }
        Tick();timer.Stop();
        Console.WriteLine($"BACKUP bytes={Bytes(path)} ms={sw.Elapsed.TotalMilliseconds:F3} maxGap={max:F3} beats={beats} progress={observed}");
        if(service!=null)Assert(observed && beats>2,"must not block dispatcher");
        using var check=new Store(folder);
        Assert(check.Integrity()=="ok" && check.Get("backup-orig")=="sample-25" && check.Get("credentialIdentity")=="" &&
            !new FileIndex(check).Exists,"standalone verified copy");
        Check();
    }
    static void Caches()
    {
        Check();
        var box=Directory.CreateDirectory(Path.Combine(home,"cache-samples")).FullName;
        string file=Path.Combine(box,"tile.png");
        var source=new System.Windows.Media.Imaging.PngBitmapEncoder();
        var pixels=new byte[640*400*4];
        for(int i=0;i<pixels.Length;i+=4)
        {
            pixels[i]=234;pixels[i+1]=(byte)((i/4)%204);pixels[i+2]=54;pixels[i+3]=255;
        }
        source.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(640,400,96,96,PixelFormats.Bgra32,null,pixels,640*4)));
        using(var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write))source.Save(stream);
        var pin=Icons.LocalChoice(file);
        Assert(pin.Path==file && pin.Source=="手动指定","local symbol");
        var photos=new List<CatalogEntry>();
        string vol=Ntfs.VolumeAt(box).Id;
        for(int i=0;i<122;i++)
        {
            string path=Path.Combine(box,"photo-"+i+".png");
            File.Copy(file,path);
            var f=Ntfs.Fact(path);
            photos.Add(new CatalogEntry{Volume=vol,Key=f.TagKey,Path=path,Logical=f.Size,Changed=f.Changed,Flags=f.Flags});
        }
        for(int i=0;i<photos.Count;i++)
        {
            var img=ContentPreview.Get(photos[i],640).GetAwaiter().GetResult();
            Assert(img!=null && img.IsFrozen && ContentPreview.Used<=ContentPreview.Limit,"preview limit");
            if(i%20==19)Memory("photos-"+(i+1));
        }
        var pending=photos.Select(p=>ContentPreview.Get(p,352)).ToArray();
        ContentPreview.Expire(new[]{box},false);
        Assert(Task.WaitAll(pending,6000),"expired work completed");Pump(260);
        Assert(ContentPreview.Used==0 && ContentPreview.Pending==0,"expired preview late write");
        Memory("expired",true);
        var icons=Enumerable.Range(0,900).Select(n=>Icons.Resolve("cache-test-"+n,new[]{pin})).ToArray();
        Assert(Task.WaitAll(icons,30000) && icons.All(t=>t.Result!=null),"symbol decode");
        Memory("icons-drained");
        Array.Clear(icons,0,icons.Length);Pump(380);Memory("icons-idle",true);
        var field=typeof(Icons).GetField("icons",BindingFlags.NonPublic|BindingFlags.Static).GetValue(null);
        var count=(int)field.GetType().GetProperty("Count").GetValue(field);
        Assert(count<=512,"symbol cache after drain "+count);
        // 同一会话浏览大量没有可信图标的对象，不能永久保存每一次空查找。
        int CountOf(Type type,string name)
        {
            var cache=type.GetField(name,BindingFlags.NonPublic|BindingFlags.Static).GetValue(null);
            return (int)cache.GetType().GetProperty("Count").GetValue(cache);
        }
        int before=CountOf(typeof(MapPaint),"cache");
        var custom=new MapFinish{Mode="color"};
        for(int n=1;n<=4096;n++)
        {
            custom.Color="#"+(n*47).ToString("X6");
            var brush=(SolidColorBrush)custom.Paper();
            Assert(brush.IsFrozen && brush.Color==Color.FromRgb((byte)(n*47>>16),(byte)(n*47>>8),(byte)(n*47)),"changed color");
        }
        int added=CountOf(typeof(MapPaint),"cache")-before;
        string focus="cache-test-899";
        var kept=Icons.Ticket(focus);
        for(int n=0;n<8192;n++)
        {
            if(n%256==0)Assert(Icons.Ticket(focus)==kept && Icons.InfoFor(focus)?.Decoded==true,"active report evicted");
            string id="empty-source-"+n;
            var ticket=Icons.Ticket(id);
            Assert(Icons.Resolve(id,null).GetAwaiter().GetResult()==null && Icons.InfoFor(id)!=null,"empty artwork");
            if(n%8==0)
            {
                Icons.InvalidateOne(id,false);
                Assert(Icons.Ticket(id)!=ticket && Icons.InfoFor(id)==null,"invalidated report");
            }
        }
        int reports=CountOf(typeof(Icons),"reports"),versions=CountOf(typeof(Icons),"versions");
        Memory("bounded",true);
        Console.WriteLine($"BOUNDS addedColors={added} reports={reports} versions={versions}");
        Assert(added==0 && reports<=2048 && versions<=2048,"unbounded lookup state");
        Assert(Icons.InfoFor("empty-source-1")==null && Icons.InfoFor("empty-source-8191")!=null,"old report retained");
        Assert(Icons.Ticket(focus)==kept && Icons.InfoFor(focus)?.Decoded==true,"lost active request");
        Icons.InvalidateOne(focus,false);
        Assert(Icons.Ticket(focus)!=kept && Icons.InfoFor(focus)==null,"old ticket survived retry");
        Assert(Icons.Resolve(focus,new[]{pin}).GetAwaiter().GetResult()!=null && Icons.InfoFor(focus)?.Decoded==true,"retry");
        Icons.Invalidate();ContentPreview.Reset();Memory("cache-reset",true);
    }
    static void SelectionFeedback()
    {
        Check();
        var map=View.Map;
        static bool Neutral(SolidColorBrush b)=>b.Color.R==b.Color.G && b.Color.G==b.Color.B;
        static IEnumerable<Pen> Pens(DrawingGroup group)
        {
            foreach(var drawing in group.Children)
            {
                if(drawing is GeometryDrawing g && g.Pen!=null)yield return g.Pen;
                if(drawing is DrawingGroup nested)
                    foreach(var pen in Pens(nested))yield return pen;
            }
        }
        foreach(bool dark in new[]{true,false})
        {
            win.SetAppearance(dark);Pump(320);
            var other=map.OtherUsed;
            var tile=map.Tiles.First(t=>t.IsVisible && t.ActualWidth>90);
            Assert(other.IsVisible && other.TileFeedback!=null && map.freeInfo.TileFeedback!=null,"summary feedback");
            Assert(Neutral(Desk.FocusEdge) && Neutral(Desk.SelectionEdge) && !Neutral(Desk.Focus),"separate outlines");
            var name=dark?"night":"day";
            Capture(win,name+"-idle");
            if(dark)
            {
                var saved=win.MapStyle;
                foreach(int opacity in new[]{0,50,60})
                {
                    win.SaveMapStyle(new MapFinish{OpacityPercent=opacity});Pump(180);
                    // 单独渲染按钮得到的是预乘透明像素。直接测量与窗口合成后的截图。
                    var at=other.TranslatePoint(new Point(other.ActualWidth*.2,other.ActualHeight*.62),win);
                    Capture(win,"opacity"+opacity);
                    using var file=File.OpenRead("opacity"+opacity+".png");
                    var source=System.Windows.Media.Imaging.BitmapFrame.Create(file);
                    var image=new System.Windows.Media.Imaging.FormatConvertedBitmap(source,PixelFormats.Bgra32,null,0);
                    var rgb=new byte[4];
                    image.CopyPixels(new Int32Rect((int)at.X,(int)at.Y,1,1),rgb,4,0);
                    Console.WriteLine($"DARK opacity={opacity} at={at} other sample #{rgb[2]:X2}{rgb[1]:X2}{rgb[0]:X2}");
                    Assert(rgb[3]==255 && rgb[0]>=28 && rgb[0]==rgb[1] && rgb[1]==rgb[2],"dark card separation");
                }
                win.SaveMapStyle(saved);Pump(160);
            }
            var bounds=other.RenderSize;
            other.TileFeedback.Aim(true,false);Pump(100);
            Assert(other.TileFeedback.Scale.ScaleX==1,"reduced motion");
            win.TestTimeline=true;
            foreach(var item in new[]{other,map.freeInfo})
            {
                item.TileFeedback.Aim(true,false);Pump(290);
                Assert(Math.Abs(item.TileFeedback.Scale.ScaleX-1.005)<.0001,"tile zoom");
                if(item==other)
                {
                    Assert(other.RenderSize==bounds,"hover layout");
                    Capture(win,name+"-hover");
                    var p=other.TranslatePoint(new Point(other.ActualWidth-6,other.ActualHeight*.35),map);
                    map.Light.SetPointer(p);Pump(70);Capture(win,name+"-light");
                    map.Light.SetPointer(null);
                }
                Assert(!Pens(VisualTreeHelper.GetDrawing(item)).Any(p=>p.Brush is SolidColorBrush b &&
                    b.Color==Desk.Focus.Color && p.Thickness>=1.9),"blue stroke");
                item.TileFeedback.Aim(true,true);Pump(180);
                Assert(Math.Abs(item.TileFeedback.Scale.ScaleX-.985)<.0001,"press");
                item.TileFeedback.Aim(false,false);Pump(290);
                Assert(item.TileFeedback.Scale.ScaleX==1,"leave");
            }
            Capture(win,name+"-restored");
            Assert(File.ReadAllBytes(name+"-idle.png").SequenceEqual(File.ReadAllBytes(name+"-restored.png")),"hover residue");
            tile.Selected=true;tile.InvalidateVisual();Pump(160);
            var strokes=Pens(VisualTreeHelper.GetDrawing(tile)).ToList();
            Assert(strokes.Any(p=>p.Brush is SolidColorBrush b && b.Color==Desk.SelectionEdge.Color),"missing selection");
            Assert(!strokes.Any(p=>p.Brush is SolidColorBrush b && b.Color==Desk.Focus.Color && p.Thickness>=1.9),"blue selection");
            Capture(win,name+"-selected");
            tile.Selected=false;tile.InvalidateVisual();
            win.TestTimeline=false;
            Console.WriteLine($"SELECTION dark={dark} hover=1.005 press=.985 leave=1 selected={Desk.SelectionEdge.Color} focus={Desk.FocusEdge.Color}");
        }
    }
    static void Paper()
    {
        Check();
        const BindingFlags hidden=BindingFlags.NonPublic|BindingFlags.Static;
        var type=typeof(FrostedPaper);
        Assert(!type.Assembly.GetManifestResourceNames().Any(n=>n.Contains("PaperNight")),"obsolete night background");
        win.SetAppearance(false);Pump(150);
        win.SetAppearance(true);Pump(240);
        Assert(win.MapStyle.Mode=="default" && win.Frame.Background==FrostedPaper.Night,"charcoal window");
        for(int level=0;level<=100;level++)Assert(FrostedPaper.At(true,level)==FrostedPaper.Night,"neutral frost");
        foreach(var key in new[]{"PanelSurface","GroupSurface","MenuSurface","DialogSurface","Field","ControlSurface",
            "BarSurface","SegmentRail","TaskSurface","Sheet","ModalWash","NavSelected","ToastSurface"})
        {
            var surface=(Brush)win.FindResource(key);
            var colors=surface is GradientBrush g?g.GradientStops.Select(x=>x.Color):new[]{((SolidColorBrush)surface).Color};
            Assert(colors.All(c=>c.R==c.G && c.G==c.B),"blue cast: "+key);
        }
        win.Navigate(PageId.Personalization);Pump(300);
        Capture(win,"personal-black");
        var light=win.BorderLight;
        var card=Field<Border>(Field<FinishLayout>(win.ContentArea.Content,"finish"),"editorCard");
        Point On(FrameworkElement target,double x,double y)=>target.TranslatePoint(new Point(x,y),win);
        Point Near(double y)=>On(card,-8,card.ActualHeight*y);
        void Aim(Point at,string name,int minimum=1)
        {
            light.SetPointer(at);Pump(95);
            Console.WriteLine($"RIM {name} lit={light.LitCount}");
            Assert(light.LitCount>=minimum,"missing "+name);
            Capture(win,name);
        }
        light.SetPointer(Near(.4));
        Assert(light.LitCount==0,"disabled motion light");
        win.TestTimeline=true;
        var elapsed=Stopwatch.StartNew();
        for(int step=0;step<120;step++)light.SetPointer(Near(.12+step*.006));
        Console.WriteLine($"RIM 120 positions dispatcher ms={elapsed.Elapsed.TotalMilliseconds:F2}");
        Aim(Near(.35),"panels",2);
        Aim(Near(.74),"along",2);
        Aim(On(card,-3,1),"corner");
        Aim(On(win.NavigationIsland,win.NavigationIsland.ActualWidth*.6,win.NavigationIsland.ActualHeight+2),"tray");
        var choose=Field<UniformGrid>(Field<FinishLayout>(win.ContentArea.Content,"finish"),"customs");
        Aim(On(choose,choose.ActualWidth*.75,choose.ActualHeight+2),"button");
        light.SetPointer(null);Pump(100);
        Capture(win,"clear");
        Assert(light.LitCount==0 && File.ReadAllBytes("clear.png").SequenceEqual(File.ReadAllBytes("personal-black.png")),"stale glow");
        win.ShowPanel("跟光测试",Ui.Text("仅在面板的玻璃边缘显示反光。"),null,450,"sheet:sample");
        Pump(440);Aim(On(win.Drawer,-3,win.Drawer.ActualHeight*.45),"dialog");
        light.SetPointer(On(win.NavigationIsland,22,24));
        Assert(light.LitCount==0,"glow behind modal");
        win.HideDrawer();Pump(300);
        win.SaveMapStyle(new MapFinish{Shine=0});Pump(320);
        light.SetPointer(Near(.4));Assert(light.LitCount==0,"shine off");
        win.SaveMapStyle(new MapFinish());Pump(320);
        win.TestTimeline=false;
        var flat=new System.Windows.Media.Imaging.RenderTargetBitmap(160,90,96,96,PixelFormats.Pbgra32);
        var visual=new DrawingVisual();
        void CheckGround(int expected)
        {
            using(var dc=visual.RenderOpen())dc.DrawRectangle(new VisualBrush(win.Wallpaper),null,new Rect(0,0,160,90));
            flat.Clear();flat.Render(visual);
            var pixels=new int[160*90];flat.CopyPixels(pixels,160*4,0);
            Assert(pixels.All(x=>x==expected),"ground "+expected.ToString("X8")+" got "+pixels[0].ToString("X8"));
        }
        CheckGround(unchecked((int)0xff101010));
        win.SaveMapStyle(new MapFinish{Mode="color",Color="#000000"});Pump(180);
        CheckGround(unchecked((int)0xff000000));
        win.SaveMapStyle(new MapFinish());Pump(180);
        CheckGround(unchecked((int)0xff101010));
        Console.WriteLine("NIGHT #101010 custom #000000 restored #101010, 14400 pixels each, 101 frost levels");
        win.Navigate(PageId.Settings);Pump(240);Capture(win,"settings-black");
        win.Navigate(PageId.Home);Pump(240);Capture(win,"home-black");
        // 仅移动已有光源，检查靠近缝隙时的反馈和离开后清除，系统指针保持原位。
        var map=View.Map;
        var tile=map.Tiles.Where(x=>x.IsVisible).MaxBy(x=>x.Spot.Square.Width*x.Spot.Square.Height);
        var face=tile.Spot.Square;
        var edge=map.Layer.TranslatePoint(new Point(face.Right-6,face.Top+face.Height*.32),map);
        map.Light.SetPointer(edge);Pump(110);
        Assert(!VisualTreeHelper.GetDescendantBounds(map.Light).IsEmpty,"edge light absent");
        Capture(win,"existing-light");
        map.Light.SetPointer(new Point(edge.X,edge.Y+face.Height*.27));Pump(80);Capture(win,"along-map");
        map.Light.SetPointer(new Point(edge.X-45,edge.Y));Pump(80);Capture(win,"approach-map");
        map.Light.SetPointer(null);Pump(100);
        Assert(VisualTreeHelper.GetDescendantBounds(map.Light).IsEmpty,"edge light remained");
        Console.WriteLine($"EDGE existing reflection at {edge}, clear passed");
        // 同一组明暗色块穿过壁纸、面板和方块，避免用个人图片或模拟系统选图。
        var scene=new DrawingVisual();
        using(var dc=scene.RenderOpen())
        {
            var ground=new LinearGradientBrush(Colors.DarkSlateBlue,Colors.DarkTurquoise,32);
            ground.GradientStops.Add(new GradientStop(Colors.OrangeRed,.48));
            dc.DrawRectangle(ground,null,new Rect(0,0,960,560));
            dc.DrawEllipse(Brushes.Moccasin,null,new Point(650,210),124,124);
            dc.DrawEllipse(Brushes.DarkMagenta,null,new Point(40,680),690,370);
        }
        var photo=new System.Windows.Media.Imaging.RenderTargetBitmap(960,560,96,96,PixelFormats.Pbgra32);
        photo.Render(scene);photo.Freeze();
        var style=new MapFinish{Mode="picture",Picture=photo,Path=Path.Combine(tree,"色彩测试.png"),Blur=12};
        win.SaveMapStyle(style);Pump(280);Capture(win,"home-photo");
        win.Navigate(PageId.Personalization);Pump(260);Capture(win,"personal-photo");
        win.Navigate(PageId.Home);Pump(240);
        foreach(bool opaque in new[]{false,true})
        {
            style.OpacityPercent=opaque?100:50;
            int Through(int value)
            {
                var bitmap=System.Windows.Media.Imaging.BitmapSource.Create(2,2,96,96,PixelFormats.Bgra32,null,
                    Enumerable.Repeat(unchecked((int)0xff000000)|value*0x010101,4).ToArray(),8);
                bitmap.Freeze();
                var area=new Rect(0,0,120,80);
                var layer=new DrawingVisual();
                using(var dc=layer.RenderOpen())
                {
                    dc.DrawRectangle(Brushes.Black,null,area);
                    var material=CategoryGlass.For(Kind.App,true);
                    new GlassLens().Draw(dc,area,12,1,material.Accent,area,new GlassField(bitmap,area.Size,1),true,
                        crystal:material,finish:style);
                }
                var plate=new System.Windows.Media.Imaging.RenderTargetBitmap(120,80,96,96,PixelFormats.Pbgra32);
                plate.Render(layer);
                var rgb=new byte[4];plate.CopyPixels(new Int32Rect(60,40,1,1),rgb,4,0);
                return (rgb[0]+rgb[1]+rgb[2])/3;
            }
            int low=Through(0),high=Through(100);
            Console.WriteLine($"TRANSMISSION opaque={opaque} low={low} high={high} delta={high-low}");
            Assert(opaque?high==low:high-low>=45 && high<110,"wallpaper exposure");
        }
        win.SaveMapStyle(new MapFinish());
        win.SetAppearance(false);Pump(200);
        var sw=Stopwatch.StartNew();
        var clear=(System.Windows.Media.Imaging.BitmapSource)type.GetMethod("Artwork",hidden).Invoke(null,null);
        double generated=sw.Elapsed.TotalMilliseconds;
        var blur=(System.Windows.Media.Imaging.BitmapSource)type.GetMethod("Defocus",hidden).Invoke(null,new object[]{clear,44d});
        Console.WriteLine($"PAPER dark=False draw={generated:F3} diffuse={sw.Elapsed.TotalMilliseconds-generated:F3}");
        const string stem="PaperDay";
        foreach(var row in new[]{("clear",clear),("diffuse",blur)})
        {
            string file=stem+"-"+row.Item1+".png";
            var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(row.Item2));
            using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write))encoder.Save(output);
            var source=type.Assembly.GetManifestResourceStream("SpaceManager."+file);
            bool embedded=source!=null;
            using(var stream=source??File.OpenRead(file))
            {
                var decoded=System.Windows.Media.Imaging.BitmapFrame.Create(stream,System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                var read=new System.Windows.Media.Imaging.FormatConvertedBitmap(decoded,PixelFormats.Pbgra32,null,0);
                int width=clear.PixelWidth,height=clear.PixelHeight;
                var a=new byte[width*height*4];var b=new byte[a.Length];
                row.Item2.CopyPixels(a,width*4,0);read.CopyPixels(b,width*4,0);
                Assert(read.PixelWidth==width && read.PixelHeight==height && a.SequenceEqual(b),"texture changed "+file);
                var origins=type.GetField("Day",hidden).GetValue(null);
                var surfaces=origins.GetType().GetProperty("Value").GetValue(origins);
                var loaded=(System.Windows.Media.Imaging.BitmapSource)surfaces.GetType().GetField(row.Item1,priv).GetValue(surfaces);
                loaded.CopyPixels(b,width*4,0);
                Assert(a.SequenceEqual(b) && loaded.IsFrozen,"runtime mismatch");
                Console.WriteLine($"MATCH file={file} exactBytes={a.Length} embedded={embedded} saved={Bytes(file)}");
            }
        }
    }
    static void Pages(string mode)
    {
        var nav=Field<RadioButton[]>(win,"nav");
        var views=Field<Dictionary<PageId,ISpaceView>>(win,"views");
        bool stress=mode=="stress";
        PageId[] ids={PageId.Files,PageId.Stats,PageId.Home,PageId.Apps,PageId.Jobs,PageId.Settings,PageId.Collections,PageId.Personalization,PageId.Home};
        if(mode=="direct")ids=new[]{PageId.Files,PageId.Home};
        if(mode=="empty")ids=new[]{PageId.Jobs,PageId.Collections,PageId.Stats,PageId.Files,PageId.Home};
        int rounds=stress?500:ids.Length*2;
        for(int i=0;i<rounds;i++)
        {
            if(i%25==0)Memory("before-"+i);
            var id=ids[i%ids.Length];
            double rail=-1,frame=-1,ready=-1;
            var sw=new Stopwatch();
            EventHandler observe=(s,e)=>
            {
                if(nav[(int)id].IsChecked!=true)return;
                double time=sw.Elapsed.TotalMilliseconds;
                if(rail<0 && (win.Current==id || win.PagePending.IsVisible))rail=time;
                if(win.Current!=id || !views.TryGetValue(id,out var view) || win.ContentArea.Content!=view ||
                   !(view is FrameworkElement element) || !element.IsVisible || element.ActualWidth<=0 || !element.IsArrangeValid)return;
                if(id==PageId.Home && !View.IsVisible || id==PageId.Apps && !win.Home.Rows.IsVisible)return;
                if(frame<0)frame=time;
                if(id==PageId.Files && (Field<bool>(win.Files,"reading") || mode=="direct" && !Ntfs.Same(win.Files.Address.Text,big)))return;
                if(id==PageId.Stats && !((StatsView)view).Leaders.IsEnabled)return;
                if(id==PageId.Jobs && !((JobsView)view).UpToDate)return;
                if(id==PageId.Collections && ((CollectionsView)view).Loading)return;
                if(ready<0)ready=time;
            };
            CompositionTarget.Rendering+=observe;
            try
            {
                sw.Start();
                if(mode=="direct" && id==PageId.Files)win.OpenFiles(big,true,win.Data.Volumes.Single().Id);
                else win.RequestPage(id);
                var submit=sw.Elapsed.TotalMilliseconds;
                var selected=nav[(int)id].IsChecked==true?submit:-1;
                Until(()=>stress?frame>=0:ready>=0,"page "+id,8500);
                Console.WriteLine($"NAV i={i} page={id} submit={submit:F3} selected={selected:F3} rail={rail:F3} frame={frame:F3} ready={ready:F3}");
                Assert(win.Current==id && nav[(int)id].IsChecked==true,"mismatched page");
            }
            finally{CompositionTarget.Rendering-=observe;}
            if(!stress)Pump(256);
            if(stress && (i+1)%50==0){Pump(350);Memory("idle-"+(i+1),true);}
            if(mode is "nav" or "extra" && i==2)
            {
                var node=View.Map.Tiles.Select(t=>t.Node).First(n=>n.IsGroup && n.Name!=Kind.Residual);
                var elapsed=Stopwatch.StartNew();
                double seen=-1,full=-1;
                EventHandler hit=(s,e)=>
                {
                    bool heading=win.PagePending.IsVisible && win.PageLocation.IsVisible && win.PageLocation.Opacity>.8 &&
                        win.PageLocation.Text==Kind.Display(node.Name) && win.PageLocation.IsArrangeValid;
                    if(seen<0 && (heading || View.Level==node.Name))seen=elapsed.Elapsed.TotalMilliseconds;
                    if(View.Level!=node.Name)return;
                    if(!View.LoadingObjects && View.Map.Group?.Name==node.Name && View.Map.IsArrangeValid && full<0)
                        full=elapsed.Elapsed.TotalMilliseconds;
                };
                CompositionTarget.Rendering+=hit;
                try
                {
                    View.Open(node);var submit=elapsed.Elapsed.TotalMilliseconds;
                    Until(()=>full>=0,"category");
                    Console.WriteLine($"CATEGORY submit={submit:F3} first={seen:F3} ready={full:F3} group={node.Name}");
                }
                finally{CompositionTarget.Rendering-=hit;}
                View.SelectDrive(View.Selected);Pump(240);
            }
        }
        if(stress){Pump(1600);Memory("quiet",true);}
        Assert(views.Count<=8 && win.ContentArea.Children.Count<=7,"unbounded views");
    }
    static void IndexActions(string mode)
    {
        var v=win.Data.Volumes.Single();
        if(mode=="search")
        {
            View.Browse(new NavFrame{Mode="search",Label="搜索结果",Volume=v.Id});
            foreach(var q in new[]{"ample","sample-18","sample-8","écran","E\u0301CRAN_中","%"}){View.Find.Text=q;View.Render(false);}
            Until(()=>View.Analysis.Query=="%" && View.VisiblePage?.Total==1 && View.ReadingArea.IsEnabled,"last query");
            Assert(View.VisiblePage.Items[0].Name=="E\u0301cran_中文%.txt","preserve name");
            View.Find.Text="sample-";View.Render(false);
            Pump(310);Console.WriteLine("Wide search total="+View.VisiblePage?.Total);
            Until(()=>View.VisiblePage?.Total==384,"wide search");
            var row=View.VisiblePage.Items.First();
            win.ChangePrivacy(new PrivateItem{Volume=v.Id,Key=row.Key,Name=row.Name,Category=Kind.Docs},false);
            Until(()=>View.VisiblePage?.Total==383,"visibility");
            Assert(!View.VisiblePage.Items.Any(x=>x.Key==row.Key),"late private row");
            Console.WriteLine("SEARCH last literal, original spelling, hidden 1 of 384");
            return;
        }
        Assert(Ntfs.Same(v.IndexRoot,tree) && tree.Length>3 && Ntfs.VolumeAt(tree).Id==v.Id,"simulated subtree only");
        win.IsolateIndex(new Dictionary<string,string>{{v.Id,tree}});
        var feed=win.TestFeed(v.Id);
        var phase=typeof(FileIndex).GetProperty("Phase",priv);
        Assert(feed.Listening && Ntfs.Same(feed.Root,tree),"bounded watcher");
        feed.Acknowledge(feed.Epoch);
        if(mode=="refresh")
        {
            View.Browse(new NavFrame{Mode="search",Label="搜索结果",Volume=v.Id});
            View.Find.Text="increment-";View.Render(false);
            Until(()=>View.VisiblePage?.Total==0,"new query");
            var clock=Field<DispatcherTimer>(win,"changeTimer");
            clock.Tick+=(s,e)=>win.FlushVolumeChanges();
            clock.Start();
            try
            {
                for(int j=1;j<=3;j++)
                {
                    string folder=j==2?big:tree;
                    string path=Path.Combine(folder,"increment-"+j+".txt");
                    long rev=win.Data.Drive(v.Id).Revision;
                    using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write))f.Write(new byte[4096],0,4096);
                    var sw=Stopwatch.StartNew();
                    double watch=-1,begun=-1,committed=-1,visible=-1,writer=-1;
                    phase?.SetValue(win.Index,new Action<string>(name=>{if(name=="writer-closed")writer=sw.Elapsed.TotalMilliseconds;}));
                    void Record()
                    {
                        var ms=sw.Elapsed.TotalMilliseconds;
                        if(feed.HasPending && watch<0)watch=ms;
                        if(win.Synchronizing && begun<0)begun=ms;
                        if(win.Data.Drive(v.Id).Revision>rev && committed<0)committed=ms;
                    }
                    DispatcherHookEventHandler dispatch=(s,e)=>Record();
                    win.Dispatcher.Hooks.OperationCompleted+=dispatch;
                    EventHandler paint=(s,e)=>
                    {
                        if(visible<0 && View.VisiblePage?.Total==j && View.VisiblePage.Items.Any(x=>Ntfs.Same(x.Path,path)) &&
                           View.ReadingArea.IsVisible && View.ReadingArea.IsArrangeValid)visible=sw.Elapsed.TotalMilliseconds;
                    };
                    CompositionTarget.Rendering+=paint;
                    try
                    {
                        Until(()=>
                        {
                            Record();
                            return visible>=0 && !win.Synchronizing;
                        },"publication "+j,18000);
                    }
                    finally{CompositionTarget.Rendering-=paint;win.Dispatcher.Hooks.OperationCompleted-=dispatch;phase?.SetValue(win.Index,null);}
                    Console.WriteLine($"REFRESH i={j} observed={watch:F3} begin={begun:F3} writer={writer:F3} published={committed:F3} visible={visible:F3} pending={feed.Count} revision={win.Data.Drive(v.Id).Revision}");
                    Memory("refresh-"+j);
                    Assert(win.Data.Drive(v.Id).Revision>rev && feed.Count==0 && win.Index.Pending(v.Id).Length==0,"unpublished event");
                }
            }
            finally{clock.Stop();}
            return;
        }
        for(int i=0;i<3;i++)
        {
            var rev=win.Data.Drive(v.Id).Revision;
            var sw=new Stopwatch();double frame=-1,writer=-1;
            phase?.SetValue(win.Index,new Action<string>(name=>{if(name=="writer-closed")writer=sw.Elapsed.TotalMilliseconds;}));
            var task=win.RefreshAll();
            Until(()=>win.Busy && win.CancelWork.IsEnabled && win.CancelWork.IsVisible,"manual scan");
            Pump(45+i*10);
            Check();
            Assert(!task.IsCompleted && win.Busy && !win.Synchronizing,"must be active");
            EventHandler paint=(s,e)=>
            {
                if(frame<0 && win.ProgressStage.IsVisible && win.ProgressStage.Text=="正在安全停止")frame=sw.Elapsed.TotalMilliseconds;
            };
            CompositionTarget.Rendering+=paint;
            try
            {
                sw.Start();win.CancelWork.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                double text=sw.Elapsed.TotalMilliseconds;
                Assert(win.ProgressStage.Text=="正在安全停止" && !win.CancelWork.IsEnabled,"cancel state");
                Until(()=>!win.Busy,"idle after cancel");
                var idle=sw.Elapsed.TotalMilliseconds;
                Until(()=>task.IsCompleted,"stop");task.GetAwaiter().GetResult();
                var finished=sw.Elapsed.TotalMilliseconds;
                Assert(win.Data.Drive(v.Id).Revision==rev && win.Db.ReadSnapshot().Drive(v.Id).Revision==rev,"retained publication");
                using var db=win.Index.Read();
                Assert(FileIndex.Head(db,v.Id)==v.Generation,"index generation");
                Console.WriteLine($"CANCEL i={i} state={text:F3} frame={frame:F3} writer={writer:F3} idle={idle:F3} stopped={finished:F3} committedRevision={rev}");
                Memory("cancel-"+i);
            }
            finally{CompositionTarget.Rendering-=paint;}
            phase?.SetValue(win.Index,null);
            Pump(120);
        }
    }
}
internal static partial class Screens
{
    // prepare-exitdrive + exitdrive. Use in conjunction with the normal isolated Screens.Run guards.
    static void ExitDriveProbe()
    {
        Check();
        var disk=win.Data.Volumes.Single();
        Assert(Ntfs.Same(disk.IndexRoot,tree) && tree.Length>3 && Ntfs.SafeParents(store,out _) &&
            Ntfs.CheckDatabasePath(Path.Combine(store,"space.db")) && win.Db.DirectoryPath==store,"fixture only");
        var cache=Field<LightingCache>(win,"lightingCache");
        Until(()=>cache.Loaded.IsCompleted && cache.Saved.IsCompleted,"startup cache drain");
        // Distinguish the original value, the first in-flight choice, and the final choice.
        win.Db.Set("activeVolume","exitdrive-initial");
        var gate=Field<object>(win.Db,"gate");
        bool Writing()
        {
            if(Field<Task>(win,"volumeWrite").IsCompleted)return false;
            if(!Monitor.TryEnter(gate))return true;
            Monitor.Exit(gate);
            return false;
        }
        using var held=new ManualResetEventSlim();
        using var release=new ManualResetEventSlim();
        var blocker=Task.Run(()=>
        {
            using var db=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{
                DataSource=Path.Combine(store,"space.db"),Pooling=false,Mode=Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite}.ToString());
            db.Open();
            using var lockTx=db.BeginTransaction(deferred:false);
            held.Set();
            // Always release if a regression blocks the dispatcher.
            bool signalled=release.Wait(3400);
            lockTx.Rollback();
            return signalled;
        });
        var key=LightingCache.Key("sky",false,63,71,96,64,1.0);
        var bytes=Enumerable.Range(0,96*64*4).Select(i=>(byte)(i%241)).ToArray();
        int closed=0;
        win.Closed+=(s,e)=>closed++;
        double firstMs=0,lastMs=0,exitMs=0,inputMs=-1,holdMs=0;
        var exit=new Stopwatch();
        try
        {
            Assert(held.Wait(5000),"fixture lock not acquired");
            var clock=Stopwatch.StartNew();
            View.SwitchTab(VolumeScreen.EveryDisk);
            firstMs=clock.Elapsed.TotalMilliseconds;
            Assert(View.IsCombined && !blocker.IsCompleted,"first selection must not wait for SQLite");
            Until(Writing,"first selection never reached SQLite",2500);
            var prior=Field<Task>(win,"volumeWrite");
            clock.Restart();
            View.SwitchTab(disk.Id);
            lastMs=clock.Elapsed.TotalMilliseconds;
            win.RememberFolder(disk.Id,big);
            Console.WriteLine($"PENDING last={lastMs:F2} selected={!View.IsCombined} queue={Field<string>(win,"volumeToSave")==disk.Id} writing={!prior.IsCompleted} blocked={!blocker.IsCompleted}");
            Assert(!View.IsCombined && Field<string>(win,"volumeToSave")==disk.Id && !prior.IsCompleted &&
                !blocker.IsCompleted,"last selection must be pending behind first write");
            cache.Remember(key,new byte[bytes.Length]);
            cache.Remember(key,bytes);
            Assert(!cache.Saved.IsCompleted,"cache queue expected");
            Guard.Verify();
            exit.Start();
            win.ForceExit();
            exitMs=exit.Elapsed.TotalMilliseconds;
            Assert(closed==0 && !prior.IsCompleted && !blocker.IsCompleted,"exit must defer close");
            win.Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>inputMs=exit.Elapsed.TotalMilliseconds));
            Until(()=>inputMs>=0,"input-priority callback while exiting",1200);
            win.ForceExit();
            Pump(105);
            holdMs=exit.Elapsed.TotalMilliseconds;
            Assert(closed==0 && !prior.IsCompleted && !blocker.IsCompleted,"premature close or watchdog release");
        }
        finally {release.Set();}
        Assert(blocker.GetAwaiter().GetResult(),"writer watchdog expired");
        Until(()=>closed!=0,"close did not finish after writer release");
        double completeMs=exit.Elapsed.TotalMilliseconds;
        Guard.Verify();
        Assert(closed==1 && Field<Task>(win,"volumeWrite").IsCompleted,"exactly one completed exit");
        Until(()=>cache.Saved.IsCompleted,"cache writer drain");
        cache.Saved.GetAwaiter().GetResult();
        using var reopened=new Store(store);
        Assert(reopened.Integrity()=="ok" && reopened.Get("activeVolume")==disk.Id,"last selection did not survive reopen");
        Assert(reopened.Get("lastFolderVolume")==disk.Id && reopened.Get("lastFolder")==big,"last folder did not survive reopen");
        var identity=Ntfs.VolumeIdentity(big);
        Assert(identity.Id==disk.Id && identity.Format==disk.Format && identity.Root==disk.Root,"lightweight volume identity");
        var reread=new LightingCache(store);
        Until(()=>reread.Loaded.IsCompleted,"lighting cache reopen");
        Assert(reread.TryGet(key,bytes.Length,out var saved) && bytes.SequenceEqual(saved),"latest cache pixels did not survive reopen");
        Console.WriteLine($"EXITDRIVE first={firstMs:F2} last={lastMs:F2} exit={exitMs:F2} input={inputMs:F2} heldAfterExit={holdMs:F2} closedAt={completeMs:F2} closed={closed} lastPersisted=true cacheReopened=true");
        Assert(exitMs<250 && inputMs<250,"exit blocked on synthetic SQLite writer");
    }
}
