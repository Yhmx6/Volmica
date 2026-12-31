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
            Console.WriteLine("LIGHTING restored="+Field<LightingCache>(win,"lightingCache").Restored);
            Check();Memory("startup");Pump(210);
            switch(mode)
            {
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
