using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Collections.Generic;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void ScanStageChecks()
        {
            Case("S14 • 只统计元数据时两种枚举都跳过游戏标记，正常索引仍可识别",()=>
            {
                string tree=Dir("attribute-tree"),data=Dir("attribute-data");
                string folder=Directory.CreateDirectory(Path.Combine(tree,"rail_files")).FullName;
                File.WriteAllText(Path.Combine(folder,"rail_game_identify.json"),"{\"game_id\":8888}");
                var disk=Ntfs.VolumeAt(tree);
                foreach(bool batch in new[]{false,true})
                {
                    var counter=new TreeReader(disk,tree,data,default){BatchMetadata=batch};
                    Eq(counter.CountMetadata(),(1L,2L,0L));
                }
                var rows=new List<ScanPath>();
                new TreeReader(disk,tree,data,default).Walk(rows.Add,default);
                Eq(rows.Single(r=>!r.Folder).Marker,"rail:8888");
                Require(!Directory.EnumerateFileSystemEntries(data).Any());
            });
            foreach(bool external in new[]{false,true})
                Case("S07 • 取消等待"+(external?"旧代清理写锁":"同实例写入任务")+"后可继续更新",()=>
                {
                    string tree=Dir("writer-tree-"+external);
                    using var db=new Store(Dir("writer-db-"+external));
                    Blob(tree,"keep.txt");
                    var disk=Ntfs.VolumeAt(tree);
                    var index=new FileIndex(db);
                    var prefs=db.Preferences();
                    Snapshot Full(Snapshot s,CancellationToken token)=>index.Update(s,disk.Id,prefs,token,full:true,testRoot:tree);
                    var one=Full(new Snapshot{Volumes={disk}},default);
                    var two=Full(one,default);
                    using var ready=new ManualResetEventSlim();
                    using var release=new ManualResetEventSlim();
                    using var entered=new ManualResetEventSlim();
                    using var stop=new CancellationTokenSource();
                    void Pause()
                    {
                        ready.Set();
                        if(!release.Wait(5000))throw new TimeoutException("合成写入未释放");
                    }
                    var blocking=Task.Run(()=>
                    {
                        if(external)
                        {
                            using var writer=index.Write();
                            writer.Begin();
                            Pause();
                            return two;
                        }
                        index.Phase=name=>{if(name=="prepared")Pause();};
                        return index.Update(two,disk.Id,prefs,default,changed:new[]{tree},testRoot:tree);
                    });
                    Require(ready.Wait(5000));
                    var waiting=Task.Run(()=>
                    {
                        entered.Set();
                        try
                        {
                            if(external)Full(two,stop.Token);
                            else index.AccelerateSearch(stop.Token);
                            return false;
                        }
                        catch(OperationCanceledException)when(stop.IsCancellationRequested){return true;}
                    });
                    bool timely;
                    try
                    {
                        Require(entered.Wait(2000));
                        Thread.Sleep(100);
                        Require(!waiting.IsCompleted);
                        var sw=Stopwatch.StartNew();
                        stop.Cancel();
                        timely=waiting.Wait(500);
                        Console.WriteLine($"WRITER external={external} timely={timely} waitMs={sw.Elapsed.TotalMilliseconds:F2}");
                    }
                    finally{release.Set();}
                    var committed=blocking.GetAwaiter().GetResult();
                    index.Phase=null;
                    Require(waiting.GetAwaiter().GetResult() && timely,"取消需等无关的写锁释放");
                    Eq(db.ReadSnapshot().Drive(disk.Id).Revision,committed.Drive(disk.Id).Revision);
                    Eq(Full(committed,default).Drive(disk.Id).Files,1L);
                    using var reader=index.Read();
                    Eq(reader.Text("PRAGMA integrity_check"),"ok");
                });
            Case("S07 • 核对期间显示旧结果，盘符替换不继承写入资格",()=>
            {
                using var release=new ManualResetEventSlim();
                var probe=new StartupVolumes(()=>
                {
                    if(!release.Wait(2000))throw new TimeoutException();
                    return new List<Volume>{new Volume{Id="new",Root=@"X:\",Format="NTFS",Online=true}};
                });
                var prior=new Volume{Id="old",Root=@"X:\",IndexRoot=@"X:\",Generation=1,Format="NTFS",Online=true,Measured=7654321};
                var s=new Snapshot{Volumes={prior}};
                Require(!probe.ApplyOrDefer(s) && prior.ConnectionPending && !prior.CanChange && !prior.Supported);
                Eq(prior.Measured,7654321L);
                Require(!SnapshotJson.Write(s).Contains("ConnectionPending"));
                release.Set();s.RefreshOnline(probe.Reading.GetAwaiter().GetResult());
                Require(!prior.ConnectionPending && !prior.Online && !prior.CanChange && s.Drive("new").CanChange);
                Eq(prior.Measured,7654321L);Eq(s.Drive("new").Generation,0L);
            });
            Case("S06 • 两批安静目录应在两秒内可派发，重复事件和借阅版本独立",()=>
            {
                long now=0;
                var tree=Dir("quiet-time");
                using var source=new ChangeFeed(new Volume{Id="fake"},Dir("quiet-store"),tree,()=>now);
                long Delay(int offset)
                {
                    var path=Path.Combine(tree,"quiet","change-"+offset+".txt");
                    now=offset;
                    for(int i=0;i<60;i++)source.Queue(path);
                    var old=source.Capture();
                    while(source.TakeForPublication(consume:false).Length==0)
                    {
                        now+=100;
                        Require(now-offset<=35000);
                    }
                    source.Queue(path);
                    source.Confirm(old);
                    Eq(source.Count,1);
                    source.Confirm(source.Capture());
                    Eq(source.Count,0);
                    return now-offset;
                }
                long first=Delay(0),second=Delay((int)now+2);
                Console.WriteLine($"S06 isolated clock first={first}ms subsequent={second}ms (100ms sample)");
                Require(first<2000 && second<2000,"尚未开始重算，单独等待已超标");
            });
            Case("S06b • 首批唤醒合并，检查时间尊重静默、卷级间隔、最长等待和失败退避",()=>
            {
                long now=0;int wakes=0;
                string tree=Dir("watch-queue"),data=Dir("watch-store");
                using var feed=new ChangeFeed(new Volume{Id="fake"},data,tree,()=>now);
                feed.FirstPending+=()=>wakes++;
                string A=Path.Combine(tree,"a","file.txt"),B=Path.Combine(tree,"b","file.txt");
                feed.Queue(Path.Combine(data,"ignored.db"));
                Eq(feed.DelayUntilCheck(600),600);Eq(wakes,0);
                for(int i=0;i<1000;i++)feed.Queue(A);
                Eq(wakes,1);Eq(feed.DelayUntilCheck(600),120);
                now=60;feed.Queue(B);
                Eq(wakes,1);Eq(feed.DelayUntilCheck(600),60);
                now=119;Eq(feed.TakeForPublication().Length,0);Eq(feed.DelayUntilCheck(600),1);
                now=120;Eq(feed.TakeForPublication().Single(),Path.GetDirectoryName(A));
                Eq(feed.DelayUntilCheck(600),600);
                now=970;Eq(feed.DelayUntilCheck(600),50);
                now=1020;Eq(feed.DelayUntilCheck(600),0);Eq(feed.TakeForPublication().Length,1);
                feed.Queue(A);Eq(wakes,2);
                for(int i=0;i<300;i++)
                {
                    now=1020+i*100;feed.Queue(A);
                    Eq(feed.TakeForPublication().Length,0);
                }
                Eq(feed.DelayUntilCheck(600),100);
                now=31020;Eq(feed.TakeForPublication().Length,1);
                feed.Requeue(new[]{Path.GetDirectoryName(B)});
                now+=14999;Eq(feed.DelayUntilCheck(600),1);Eq(feed.TakeForPublication().Length,0);
                now++;Eq(feed.TakeForPublication().Length,1);
                feed.Queue(A);Eq(wakes,3);Eq(feed.Take(true).Length,1);
                feed.StopAndCapture();feed.Queue(A);Eq(wakes,3);Eq(feed.DelayUntilCheck(600),600);
            });
            Case("S06c • 短序列及时核对，额度耗尽、错峰或积压时仍限流，静置后可恢复",()=>
            {
                long now=0;
                string tree=Dir("quiet-burst");
                using var feed=new ChangeFeed(new Volume{Id="fixture"},Dir("burst-store"),tree,()=>now);
                void Enqueue(int folders)
                {
                    for(int i=0;i<folders;i++)feed.Queue(Path.Combine(tree,"dir"+i,"sample.txt"));
                }
                Enqueue(3);
                now=ChangeFeed.QuietMs;
                for(int i=0;i<6;i++)
                {
                    Eq(feed.TakeForPublication().Length,3);
                    Enqueue(3);
                    int ms=i<4?220:900;
                    Eq(feed.DelayUntilCheck(2000),ms);
                    now+=ms-1;Eq(feed.TakeForPublication().Length,0);
                    now++;
                }
                Eq(feed.TakeForPublication().Length,3);
                now+=4000;Enqueue(1);now+=ChangeFeed.QuietMs;
                Eq(feed.TakeForPublication().Length,1);
                Enqueue(4);Eq(feed.DelayUntilCheck(2000),220);
                now+=220;Eq(feed.TakeForPublication().Length,4);
                Enqueue(1);Eq(feed.DelayUntilCheck(2000),900);
            });
            Case("S06d • 父子通知错峰合并，较晚版本不被确认，持续变动和超时仍能派发",()=>
            {
                long now=0;
                string tree=Dir("quiet-parent"),path=Path.Combine(tree,"big"),file=Path.Combine(path,"file.txt");
                using var feed=new ChangeFeed(new Volume{Id="fixture"},Dir("parent-db"),tree,()=>now);
                feed.Queue(file);
                now=65;feed.Queue(path);
                now=120;Eq(feed.DelayUntilCheck(600),65);Eq(feed.TakeForPublication().Length,0);
                now=185;
                var initial=feed.Capture();
                var dirs=feed.TakeForPublication(consume:false);
                Require(dirs.Length==2 && dirs.Contains(path) && dirs.Contains(tree));
                feed.Queue(path);
                feed.Confirm(initial);
                Eq(feed.Take(true).Single(),tree);
                now=5000;feed.Queue(file);
                now+=200;feed.Queue(path);
                Eq(feed.TakeForPublication().Single(),path);
                Eq(feed.Take(true).Single(),tree);
                now=10000;feed.Queue(file);
                now+=ChangeFeed.MaxWaitMs-30;feed.Queue(file);
                now+=30;feed.Queue(path);
                Eq(feed.DelayUntilCheck(600),0);
                Eq(feed.TakeForPublication().Single(),path);
                Eq(feed.Take(true).Single(),tree);
            });
            Case("S05 • 模拟无权限、离线占位，常规枚举与只核对本地项",()=>
            {
                string tree=Dir("mixed-coverage");
                string blocked=Directory.CreateDirectory(Path.Combine(tree,"blocked")).FullName;
                string local=Blob(tree,"local.txt",8192);
                string missing=Path.Combine(tree,"offline.dat");
                var disk=Ntfs.VolumeAt(tree);
                var reader=new TreeReader(disk,tree,Dir("mixed-store"),default){Sequential=true};
                reader.Enumerate=path=>
                {
                    if(Ntfs.Same(path,blocked))throw new UnauthorizedAccessException();
                    Require(Ntfs.Same(path,tree));
                    return Ntfs.Enumerate(path).Concat(new[]{new DiskItem(missing,0x1000,50000,1)});
                };
                var rows=new List<ScanPath>();
                reader.Walk(rows.Add,default);
                var denial=rows.Single(x=>x.Directory==blocked);
                Require(rows.Any(x=>x.Id==denial.Id && x.Skip=="没有访问权限"));
                var remote=rows.Single(x=>x.Name=="offline.dat");
                Require(remote.Skip=="链接、脱机文件或云占位" && !remote.Bytes.HasValue && !File.Exists(missing));
                Eq(rows.Single(x=>x.Name=="local.txt").Bytes,Ntfs.Fact(local).Allocated);
                Eq(rows.Count(x=>x.Bytes.HasValue),1);
                var offline=disk.Copy();offline.Online=false;
                try{_=new TreeReader(offline,tree,Dir("disconnected"),default);throw new Exception("离线仍开始枚举");}
                catch(IOException){}
            });
            Case("S05 • 批读上限后退回普通权限，真实硬链接、空文件与目录一致",()=>
            {
                string tree=Dir("wide"),data=Dir("wide-data");
                const int empty=NtfsBatch.RefreshLimit-2;
                for(int i=0;i<empty;i++)File.WriteAllBytes(Path.Combine(tree,"node-"+i+".txt"),Array.Empty<byte>());
                string item=Blob(tree,"original.bin",8192);
                Require(CreateHardLinkW(Path.Combine(tree,"alias.bin"),item,IntPtr.Zero));
                var vol=Ntfs.VolumeAt(tree);
                using var store=new Store(data);
                var index=new FileIndex(store);
                using var db=index.ScanWriter(true);
                // 两份硬链接也占目录项。恰好达到上限时不重读，多一项必须整目录回退。
                foreach(long g in new[]{1L,2L,3L})
                {
                    if(g==2)File.WriteAllBytes(Path.Combine(tree,"over.txt"),Array.Empty<byte>());
                    bool mode=g!=3;
                    var reader=new TreeReader(vol,tree,data,default){BatchMetadata=mode,Sequential=!mode};
                    int fallback=0;
                    reader.Enumerate=path=>{fallback++;return Ntfs.Enumerate(path);};
                    reader.Populate(db,g,null);
                    Eq(fallback,g==1?0:1);
                    if(db.PendingLookups)db.EnsureLookups();
                    Eq(db.Long("SELECT count(*) FROM entry WHERE g=$0 AND folder=0",g),empty+(g==1?2L:3L));
                    Eq(db.Long("SELECT count(DISTINCT k) FROM entry WHERE g=$0 AND folder=0",g),empty+(g==1?1L:2L));
                    Eq(db.Long("SELECT sum(bytes) FROM entry WHERE g=$0",g),2*Ntfs.Fact(item).Allocated);
                }
                const string cols="name,k,bytes,logical,changed,links,flags,skip,search_alias";
                Eq(db.Long("SELECT count(*) FROM (SELECT "+cols+" FROM entry WHERE g=2 EXCEPT SELECT "+cols+" FROM entry WHERE g=3)"),0L);
            });
        }
    }
}
