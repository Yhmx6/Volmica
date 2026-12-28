using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Diagnostics;
using System.Collections.Generic;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void ResourceChecks()
        {
            Case("S08 • 模拟写库前余量不足，保留已发布代、偏好和后续补核范围",()=>
            {
                string tree=Dir("space-guard");
                var disk=Ntfs.VolumeAt(tree);
                Blob(tree,"one.txt",8192);
                var seed=new Snapshot{Volumes={disk}};
                var areas=new ClassificationAreas(tree+"-demo",tree+"-common",tree+"-tools");
                using var db=new Store(Dir("space-guard-store"));
                var index=new FileIndex(db);
                var saved=index.Update(seed,disk.Id,db.Preferences(),default,full:true,testRoot:tree,areas:areas);
                db.Set("local-test","ok");
                long rev=saved.Drive(disk.Id).Revision;
                Blob(tree,"two.txt",8192);index.MarkDirty(disk.Id,new[]{tree},1);
                index.Phase=stage=>{if(stage=="prepared")FileIndex.RequireSpace(64L*1024*1024-1);};
                try
                {
                    index.Update(saved,disk.Id,db.Preferences(),default,testRoot:tree,areas:areas);
                    throw new Exception("未阻止低余量写入");
                }
                catch(IOException error)when(error.Message.Contains("64 MiB")){}
                var recovered=db.ReadSnapshot();index.Restore(recovered);
                Eq(recovered.Drive(disk.Id).Revision,rev);Eq(recovered.Drive(disk.Id).Files,1L);
                Eq(index.Pending(disk.Id).Length,1);Eq(db.Get("local-test"),"ok");
                index.Phase=null;FileIndex.RequireSpace(64L*1024*1024);
                var retry=index.Update(recovered,disk.Id,db.Preferences(),default,testRoot:tree,areas:areas);
                Eq(retry.Drive(disk.Id).Files,2L);Eq(index.Pending(disk.Id).Length,0);
            });
            Case("S08 • 过期的模拟结果可释放，模型缓存有边界，偏好与历史不受影响",()=>
            {
                using var store=new Store(Dir("cache-limit"));
                var index=new FileIndex(store);
                store.Set("sample","kept");
                using(var db=index.Write())
                {
                    db.Exec(@"WITH RECURSIVE seeds(n) AS (VALUES(1) UNION ALL SELECT n+1 FROM seeds WHERE n<4105)
INSERT INTO ai_cache SELECT 'sample-'||n,'{}',$0+n FROM seeds",DateTime.UtcNow.AddDays(2).Ticks);
                    db.Exec("INSERT INTO ai_cache VALUES('outdated','expired',0)");
                }
                Eq(index.Cached("outdated"),null);
                index.Cache("recent","ok");
                using var read=index.Read();
                long stale=read.Long("SELECT count(*) FROM ai_cache WHERE expires<=0");
                long kept=read.Long("SELECT count(*) FROM ai_cache");
                Console.WriteLine("S08 simulated cache total="+kept+" expired="+stale);
                Eq(stale,0L);Require(kept<=4096);
                Eq(index.Cached("recent"),"ok");Eq(store.Get("sample"),"kept");
                Eq(index.Cached("sample-4105"),"{}");
            });
            Case("S08 • 循环增量、重扫取消、重开库，记录资源与索引代",()=>
            {
                string tree=Dir("resource-tree"),data=Dir("resource-db");
                var v=Ntfs.VolumeAt(tree);
                string main=Path.Combine(data,"space.db"),file=Path.Combine(data,"index.db");
                var flags=new Dictionary<string,Preference>(Info.CI);
                for(int i=0;i<160;i++)Blob(tree,"row-"+i+".txt",1400);
                string changing=Blob(tree,"delta.bin",8192);
                var areas=new ClassificationAreas(Path.Combine(tree,"demo"),Path.Combine(tree,"common"),Path.Combine(tree,"programs"));
                var history=new Snapshot{Volumes={v}};
                using var proc=Process.GetCurrentProcess();
                var elapsed=Stopwatch.StartNew();
                void Resources(string key,bool idle=false)
                {
                    if(idle){GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();}
                    proc.Refresh();
                    Console.WriteLine(FormattableString.Invariant($"RESOURCE {key} ms={elapsed.Elapsed.TotalMilliseconds:F3} cpu={proc.TotalProcessorTime.TotalMilliseconds:F3} work={proc.WorkingSet64} peak={proc.PeakWorkingSet64} handles={proc.HandleCount} heap={GC.GetTotalMemory(false)} main={LengthOrZero(main)} wal={LengthOrZero(main+"-wal")} index={LengthOrZero(file)} indexWal={LengthOrZero(file+"-wal")}"));
                }
                int cancelled=0;
                for(int session=0;session<6;session++)
                {
                    using(var store=new Store(data))
                    {
                        var index=new FileIndex(store);
                        if(session>0)
                        {
                            var loaded=store.ReadSnapshot();index.Restore(loaded);
                            Eq(loaded.Drive(v.Id).Revision,history.Drive(v.Id).Revision);
                            Eq(loaded.Drive(v.Id).Generation,history.Drive(v.Id).Generation);
                            history=loaded;
                        }
                        history=index.Update(history,v.Id,flags,default,full:true,testRoot:tree,areas:areas);
                        Resources("open-"+session);
                        for(int i=0;i<5;i++)
                        {
                            File.WriteAllBytes(changing,new byte[4096*(i+1)]);
                            history=index.Update(history,v.Id,flags,default,changed:new[]{tree},testRoot:tree,areas:areas);
                            Eq(history.Volumes.Single().Files,161L);
                            VolumeLedger.Verify(history.Volumes.Single());
                            Resources("update-"+session+"-"+i);
                        }
                        var current=history.Volumes.Single();
                        var mark=new StopAtAnalysis();
                        using(mark.Stop)
                        {
                            try
                            {
                                index.Update(history,v.Id,flags,mark.Stop.Token,mark,true,testRoot:tree,areas:areas);
                                throw new Exception("应在归属前中止");
                            }
                            catch(OperationCanceledException)when(mark.Stop.IsCancellationRequested){cancelled++;}
                        }
                        using var db=index.Read();
                        Eq(FileIndex.Head(db,v.Id),current.Generation);
                        Eq(db.Long("SELECT rev FROM scan WHERE g=$0",current.Generation),current.Revision);
                        long generations=db.Long("SELECT count(*) FROM scan");
                        long samples=db.Long("SELECT count(*) FROM space_points");
                        Require(generations<=3 && samples<=4,"旧代或历史重复增长");
                        Console.WriteLine($"WINDOW session={session} generations={generations} history={samples} freedPages={db.Long("PRAGMA freelist_count")}");
                        Eq(store.Integrity(),"ok");Eq(db.Text("PRAGMA quick_check"),"ok");
                        Resources("cancel-"+session);
                    }
                    Resources("idle-"+session,true);
                }
                Eq(cancelled,6);
                using(var store=new Store(data))
                {
                    var index=new FileIndex(store);
                    var after=store.ReadSnapshot();index.Restore(after);
                    Eq(after.Volumes.Single().Measured,history.Volumes.Single().Measured);
                    Eq(after.Volumes.Single().Revision,history.Volumes.Single().Revision);
                    Eq(index.Search(new NavFrame{Query="row-",Size=64},after,flags,default).Total,160);
                }
                Resources("closed",true);
            });
        }
    }
}
