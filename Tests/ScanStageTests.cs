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
                for(int i=0;i<4100;i++)File.WriteAllBytes(Path.Combine(tree,"node-"+i+".txt"),Array.Empty<byte>());
                string item=Blob(tree,"original.bin",8192);
                Require(CreateHardLinkW(Path.Combine(tree,"alias.bin"),item,IntPtr.Zero));
                var vol=Ntfs.VolumeAt(tree);
                using var store=new Store(data);
                var index=new FileIndex(store);
                using var db=index.ScanWriter(true);
                foreach(var mode in new[]{true,false})
                {
                    long g=mode?1:2;
                    var reader=new TreeReader(vol,tree,data,default){BatchMetadata=mode,Sequential=!mode};
                    int fallback=0;
                    reader.Enumerate=path=>{fallback++;return Ntfs.Enumerate(path);};
                    reader.Populate(db,g,null);
                    Eq(fallback,1);
                    if(db.PendingLookups)db.EnsureLookups();
                    Eq(db.Long("SELECT count(*) FROM entry WHERE g=$0 AND folder=0",g),4102L);
                    Eq(db.Long("SELECT count(DISTINCT k) FROM entry WHERE g=$0 AND folder=0",g),4101L);
                    Eq(db.Long("SELECT sum(bytes) FROM entry WHERE g=$0",g),2*Ntfs.Fact(item).Allocated);
                }
                const string cols="name,k,bytes,logical,changed,links,flags,skip,search_alias";
                Eq(db.Long("SELECT count(*) FROM (SELECT "+cols+" FROM entry WHERE g=1 EXCEPT SELECT "+cols+" FROM entry WHERE g=2)"),0L);
            });
        }
    }
}
