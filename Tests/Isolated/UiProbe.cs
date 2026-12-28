using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Reflection;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using SpaceManager;
[assembly:System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
internal static partial class Screens
{
    static readonly Process proc=Process.GetCurrentProcess();
    static readonly string home=Path.GetFullPath(".");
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
        db.Toggle("scanStartup",false);db.Toggle("watchIndex",mode=="refresh");
        db.Toggle("disableMotion",false);
        if(mode!="empty")
        {
            int count=mode is "cancel" or "refresh"?4864:384;
            var content=new byte[1450];
            for(int i=0;i<count;i++)
                using(var file=new FileStream(Path.Combine(big,"sample-"+i+(i%3==0?".jpg":".txt")),FileMode.CreateNew,FileAccess.Write))file.Write(content,0,content.Length);
            File.WriteAllText(Path.Combine(tree,"E\u0301cran_中文%.txt"),"self contained");
            var disk=Ntfs.VolumeAt(tree);
            disk.Label="隔离样本";
            var snap=new Snapshot{Volumes={disk}};
            int apps=mode=="extra"?1660:60;
            for(int i=0;i<apps;i++)
                snap.Apps.Add(new Installed{Id="fixture-"+i,Name="本地应用 "+i,Publisher="测试",Version="1.0",Kind="桌面应用",Source="模拟登记"});
            db.Set("activeVolume",disk.Id);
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
        win=new MainWindow(db,true){ShowActivated=false,ShowInTaskbar=false};
        Check();
        Console.WriteLine("Prepared synthetic sample. IsTest="+win.IsTest);
    }
    internal static void Run(string mode)
    {
        Guard.Verify();
        Assert(Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory).TrimEnd('\\')==home && System.Text.RegularExpressions.Regex.IsMatch(home,@"\\Isolated\\dist\\[a-f0-9]{32}\\[a-z]+-[0-9]+$") && Ntfs.SafeParents(home,out _),"new private fixture");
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
            else Assert(win.Data.Apps.Count==(mode=="extra"?1660:60) && win.Data.Volumes.Single().Generation>0,"valid sample");
            double frame=-1,interactive=-1;
            EventHandler paint=(s,e)=>
            {
                if(frame>=0 || !win.IsLoaded || !win.IsVisible || !win.IsEnabled || !win.ContentArea.IsArrangeValid || win.ContentArea.Content==null ||
                   win.ContentArea.Content.ActualWidth<=0 || win.Current!=PageId.Home || mode!="empty" && (View.Map.Data==null || View.Map.Tiles.Count==0))return;
                frame=SinceStart;
                win.Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{if(!win.Busy && win.Home.IsEnabled)interactive=SinceStart;}));
            };
            CompositionTarget.Rendering+=paint;
            Guard.Verify();win.Show();
            double shown=SinceStart;
            Until(()=>interactive>=0,"initial render");
            CompositionTarget.Rendering-=paint;
            Console.WriteLine($"START theme={theme:F3} opened={opened:F3} constructed={constructed:F3} shown={shown:F3} frame={frame:F3} ready={interactive:F3} tiles={View.Map.Tiles.Count}");
            Check();Memory("startup");Pump(210);
            switch(mode)
            {
                case "startup":break;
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
            Guard.Verify();win.Close();Pump(55);
        }
        finally{Guard.Verify();app.Shutdown();}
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
        Icons.Invalidate();ContentPreview.Reset();Memory("cache-reset",true);
    }
    static void Paper()
    {
        Check();
        const BindingFlags hidden=BindingFlags.NonPublic|BindingFlags.Static;
        var type=typeof(FrostedPaper);
        foreach(bool dark in new[]{true,false})
        {
            var sw=Stopwatch.StartNew();
            var clear=(System.Windows.Media.Imaging.BitmapSource)type.GetMethod("Artwork",hidden).Invoke(null,new object[]{dark});
            double generated=sw.Elapsed.TotalMilliseconds;
            var blur=(System.Windows.Media.Imaging.BitmapSource)type.GetMethod("Defocus",hidden).Invoke(null,new object[]{clear,44d});
            Console.WriteLine($"PAPER dark={dark} draw={generated:F3} diffuse={sw.Elapsed.TotalMilliseconds-generated:F3}");
            string stem="Paper"+(dark?"Night":"Day");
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
                    var origins=type.GetField(dark?"Night":"Day",hidden).GetValue(null);
                    var surfaces=origins.GetType().GetProperty("Value").GetValue(origins);
                    var loaded=(System.Windows.Media.Imaging.BitmapSource)surfaces.GetType().GetField(row.Item1,priv).GetValue(surfaces);
                    loaded.CopyPixels(b,width*4,0);
                    Assert(a.SequenceEqual(b) && loaded.IsFrozen,"runtime mismatch");
                    Console.WriteLine($"MATCH file={file} exactBytes={a.Length} embedded={embedded} saved={Bytes(file)}");
                }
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
