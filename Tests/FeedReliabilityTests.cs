using System;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private sealed class FeedProgress : IProgress<ProgressInfo>
        {
            internal Action<string> Step;
            public void Report(ProgressInfo p) => Step(p.Stage);
        }

        private static void RefreshOverlapChecks()
        {
            Case("R11m • 等待核验的末批不能靠同名、时间或字节数误认文件",()=>
            {
                ScanPath Item()=>new ScanPath{Name="item.txt",Key="stable-identity",Links=1,Bytes=4096,
                    Logical=2301,Changed=7788,Flags=32,Parent=23,Depth=3};
                var old=Item();
                Require(TreeReader.EarlyMembers.SameFile(old,Item()));
                foreach(var change in new Action<ScanPath>[]{
                    x=>x.Key="different",x=>x.Key="",x=>x.Skip="没有访问权限",x=>x.Name="ITEM.txt",
                    x=>x.Links=2,x=>x.Bytes=8192,x=>x.Logical=2300,x=>x.Changed++,x=>x.Flags++,
                    x=>x.Marker="stale",x=>x.Parent++,x=>x.Depth++,x=>x.Directory="folder"})
                {
                    var current=Item();
                    change(current);
                    Require(!TreeReader.EarlyMembers.SameFile(old,current));
                    Require(!TreeReader.EarlyMembers.SameFile(current,old));
                }
                var linked=Item();linked.Links=2;
                Require(!TreeReader.EarlyMembers.SameFile(linked,linked));
                var unknown=Item();unknown.Key="";
                Require(!TreeReader.EarlyMembers.SameFile(unknown,unknown));
            });
            Case("R11k • 提前读取的成员只交给原票据和目录，取消、改写与重开仍能恢复",()=>
            {
                var root=Dir("early-members");
                var folder=Directory.CreateDirectory(Path.Combine(root,"batch")).FullName;
                var volume=Ntfs.VolumeAt(root);
                var id=volume.Id;
                using var db=new Store(Dir("early-members-db"));
                var index=new FileIndex(db);
                for(int i=0;i<2048;i++)File.WriteAllBytes(Path.Combine(folder,i+".bin"),Array.Empty<byte>());
                var snap=index.Update(new Snapshot{Volumes={volume}},id,db.Preferences(),default,full:true,testRoot:root);
                foreach(string mode in new[]{"cancel","stale","premature","wrong","publish","replace"})
                {
                    long now=0;
                    using var feed=new ChangeFeed(new Volume{Id=id},db.DirectoryPath,root,()=>now);
                    feed.Acknowledge(feed.Epoch);
                    feed.Queue(Blob(folder,mode+".txt",4096));
                    var first=feed.Capture();
                    var paths=first.Keys.ToHashSet(Info.CI);
                    var ticket=feed.OfferEarlyRead();
                    var before=snap.Drive(id);
                    Require(ticket!=null);
                    using var stop=new CancellationTokenSource();
                    using var pending=index.StartOverlap(before,ticket,stop.Token);
                    Require(pending!=null);
                    index.MarkDirty(id,paths,1);
                    Require(index.StartOverlap(before,ticket,default)==null);
                    string last="";
                    index.Phase=phase=>
                    {
                        if(phase=="refresh-start")
                        {
                            if(mode=="cancel")stop.Cancel();
                            if(mode=="stale")feed.Queue(Blob(folder,"again.txt",8192));
                            if(mode=="replace")
                            {
                                Directory.Move(folder,Path.Combine(root,"retained"));
                                Directory.CreateDirectory(folder);
                                Blob(folder,"replacement.txt",4096);
                            }
                        }
                        if(phase is "early-rollback" or "early-superseded")last=phase;
                    };
                    now=mode=="premature"?119:120;
                    Snapshot next=null;
                    try
                    {
                        next=index.UpdateTracked(paths,snap,id,db.Preferences(),stop.Token,changed:paths,
                            testRoot:root,feed:feed,allowRebuild:false,early:mode=="wrong"?ticket with{}:ticket,prefetch:pending);
                    }
                    catch(OperationCanceledException e)when(mode=="cancel"){Eq(e.CancellationToken,stop.Token);}
                    catch(Exception e)when(mode=="replace" && (e is IOException or System.ComponentModel.Win32Exception)){}
                    finally{index.Phase=null;}
                    if(mode=="publish")
                    {
                        Require(next!=null);
                        feed.Confirm(first);
                        Eq(feed.Count,0);
                    }
                    else
                    {
                        Require(next==null);
                        if(mode=="premature")Eq(last,"early-rollback");
                        if(mode is "wrong" or "stale")Eq(last,"early-superseded");
                        Eq(feed.Count,1);
                        Eq(index.Pending(id).Single(),folder);
                        Eq(db.ReadSnapshot().Drive(id).Revision,before.Revision);
                        if(mode=="replace")index.MarkDirty(id,new[]{root},2);
                        next=new FileIndex(db).Update(snap,id,db.Preferences(),default,testRoot:root);
                    }
                    Eq(next.Drive(id).Revision,before.Revision+1);
                    Eq(next.Drive(id).Files,(long)Directory.GetFiles(root,"*",SearchOption.AllDirectories).Length);
                    Eq(index.Pending(id).Length,0);
                    snap=next;
                }
                var full=index.Update(snap,id,db.Preferences(),default,full:true,testRoot:root);
                Eq(full.Drive(id).Measured,snap.Drive(id).Measured);
                Eq(full.Drive(id).Files,snap.Drive(id).Files);
            });
            Case("R11l • 单目录中途重写提前回滚，持续写入达上限后保留下一版",()=>
            {
                foreach(int count in new[]{12,2048})
                {
                    string root=Dir("overwriting-"+count),folder=Directory.CreateDirectory(Path.Combine(root,"batch")).FullName;
                    var volume=Ntfs.VolumeAt(root);
                    var id=volume.Id;
                    using var db=new Store(Dir("overwriting-data-"+count));
                    var index=new FileIndex(db);
                    for(int i=0;i<count;i++)File.WriteAllBytes(Path.Combine(folder,i+".bin"),Array.Empty<byte>());
                    var snap=index.Update(new Snapshot{Volumes={volume}},id,db.Preferences(),default,full:true,testRoot:root);
                    var rev=snap.Drive(id).Revision;
                    long now=0;
                    using var feed=new ChangeFeed(new Volume{Id=id},db.DirectoryPath,root,()=>now);
                    feed.Acknowledge(feed.Epoch);
                    feed.Queue(Blob(folder,"start.bin",4096));
                    foreach(bool limit in new[]{false,true})
                    {
                        now=limit?ChangeFeed.MaxWaitMs:ChangeFeed.QuietMs;
                        var dispatched=feed.Capture();
                        var paths=dispatched.Keys.ToHashSet(Info.CI);
                        index.MarkDirty(id,paths,1);
                        int prepared=0,stopped=0;
                        index.Phase=phase=>
                        {
                            if(phase=="refresh-start")feed.Queue(Blob(folder,limit?"bounded.bin":"interrupted.bin",8192));
                            if(phase=="prepared")prepared++;
                            if(phase=="watch-superseded")stopped++;
                        };
                        Snapshot next;
                        try{next=index.UpdateTracked(paths,snap,id,db.Preferences(),default,changed:paths,
                            testRoot:root,feed:feed,allowRebuild:false,watched:dispatched);}
                        finally{index.Phase=null;}
                        Eq(stopped,limit?0:1);
                        Eq(prepared,limit?1:0);
                        if(!limit)
                        {
                            Require(next==null);
                            Eq(db.ReadSnapshot().Drive(id).Revision,rev);
                            Eq(index.Pending(id).Single(),folder);
                        }
                        else
                        {
                            Require(next!=null);
                            Eq(next.Drive(id).Revision,rev+1);
                            Eq(next.Drive(id).Files,(long)count+3);
                            feed.Confirm(dispatched);
                        }
                        Eq(feed.Count,1);
                    }
                }
            });
        }
        private static void FeedReliabilityChecks()
        {
            RefreshOverlapChecks();
            Case("R10 • 分类回滚后保留扫描前和期间的深层变更", () =>
            {
                var root = Dir("feed");
                var first = Dir(@"feed\a\b\first");
                var second = Dir(@"feed\a\b\second");
                var volume = Ntfs.VolumeAt(root);
                var id = volume.Id;
                var dbPath = Dir("feed-db");
                using (var db = new Store(dbPath))
                {
                    var index = new FileIndex(db);
                    var data = index.Update(new Snapshot { Volumes = { volume } }, id, db.Preferences(), default,
                        full:true, testRoot:root);
                    using (var sql = index.Write())
                        sql.Exec("CREATE TRIGGER fail_assign BEFORE INSERT ON decision BEGIN SELECT RAISE(ABORT,'R10-assignment'); END");
                    // 只注入确定性的事件，避免系统监听重复投递掩盖丢失。
                    using var feed = new ChangeFeed(new Volume { Id = id }, dbPath, root);
                    feed.Queue(Blob(first, "first.bin"));
                    var before = feed.Take(true);
                    index.MarkDirty(id, before, 1);
                    var progress = new FeedProgress { Step = stage =>
                    {
                        if (stage == "准备归属分析") feed.Queue(Blob(second, "second.bin"));
                    }};
                    try
                    {
                        index.Update(data, id, db.Preferences(), default, progress, true, before, root, feed:feed);
                        throw new Exception("未触发分类失败");
                    }
                    catch (SqliteException ex) when (ex.Message.Contains("R10-assignment")) { feed.Requeue(before); }
                    using (var sql = index.Write())
                    {
                        Eq(FileIndex.Head(sql, id), data.Drive(id).Generation);
                        sql.Exec("DROP TRIGGER fail_assign");
                    }
                    Eq(feed.Count, 2, "回滚后待核对目录");
                    Require(new[] { first, second }.All(feed.Capture().ContainsKey));
                }
                using var reopened = new Store(dbPath);
                var restored = new FileIndex(reopened);
                Eq(restored.Pending(id).Length, 2, "重启后待核对目录");
                var refreshed = restored.Update(reopened.ReadSnapshot(), id, reopened.Preferences(), default, testRoot:root);
                Eq(refreshed.Drive(id).Files, 2L);
                Eq(restored.Pending(id).Length, 0);
                var full = restored.Update(refreshed, id, reopened.Preferences(), default, full:true, testRoot:root);
                Eq(full.Drive(id).Measured, refreshed.Drive(id).Measured);
                Eq(full.Drive(id).Files, refreshed.Drive(id).Files);
            });

            Case("R10 • 归属分析前取消并退出，重启增量补齐", () =>
            {
                var root = Dir("feed-cancel");
                var folder = Dir(@"feed-cancel\a\b\deep");
                var volume = Ntfs.VolumeAt(root);
                var id = volume.Id;
                var dbPath = Dir("cancel-db");
                using (var db = new Store(dbPath))
                {
                    var index = new FileIndex(db);
                    var data = index.Update(new Snapshot { Volumes = { volume } }, id, db.Preferences(), default,
                        full:true, testRoot:root);
                    using var feed = new ChangeFeed(new Volume { Id = id }, dbPath, root);
                    using var cts = new CancellationTokenSource();
                    var progress = new FeedProgress { Step = stage =>
                    {
                        if (stage != "准备归属分析") return;
                        feed.Queue(Blob(folder, "cancel.bin"));
                        cts.Cancel();
                    }};
                    try
                    {
                        index.Update(data, id, db.Preferences(), cts.Token, progress, true, testRoot:root, feed:feed);
                        throw new Exception("未触发取消");
                    }
                    catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
                    Eq(feed.Count, 1);
                }
                using var reopened = new Store(dbPath);
                var restored = new FileIndex(reopened);
                var snap = reopened.ReadSnapshot();
                restored.Restore(snap);
                Require(snap.Drive(id).NeedsCheck);
                Eq(restored.Pending(id).Length, 1, "取消后重启");
                var refreshed = restored.Update(snap, id, reopened.Preferences(), default, testRoot:root);
                Eq(refreshed.Drive(id).Files, 1L);
                Eq(restored.Pending(id).Length, 0);
            });

            Case("R10 • 提交确认只消费借阅版本，同毫秒重复通知与监听缺口仍保留", () =>
            {
                var root = Dir("feed-success");
                var folder = Dir(@"feed-success\a\b\deep");
                var volume = Ntfs.VolumeAt(root);
                var dbPath = Dir("feed-success-db");
                using var db = new Store(dbPath);
                using var feed = new ChangeFeed(new Volume { Id = volume.Id }, dbPath, root, () => 0);
                var index = new FileIndex(db);
                var path = Path.Combine(folder, "success.bin");
                feed.Queue(path);
                var lease = feed.Capture();
                feed.Queue(path);
                feed.Confirm(lease);
                Eq(feed.Count, 1);
                var progress = new FeedProgress { Step = stage =>
                {
                    if (stage == "准备归属分析") feed.Queue(Blob(folder, "success.bin"));
                }};
                var data = index.Update(new Snapshot { Volumes = { volume } }, volume.Id,
                    db.Preferences(), default, progress, true, testRoot:root, feed:feed);
                Eq(data.Drive(volume.Id).Files, 1L);
                Eq(feed.Count, 0);
                Eq(index.Pending(volume.Id).Length, 0);
                using var listener = new ChangeFeed(volume, dbPath, root);
                Require(listener.Listening);
                var epoch = listener.Epoch;
                listener.Acknowledge(epoch);
                Require(listener.Reliable);
                listener.Lost();
                listener.Acknowledge(epoch);
                Require(!listener.Reliable);
            });

            Case("R11a • 枚举后父目录新增必须入账，再次写入仍留待下轮", () =>
            {
                var root=Dir("late-parent");
                var child=Dir(@"late-parent\child");
                var volume=Ntfs.VolumeAt(root);
                var id=volume.Id;
                using var db=new Store(Dir("late-parent-db"));
                var index=new FileIndex(db);
                var snap=index.Update(new Snapshot{Volumes={volume}},id,db.Preferences(),default,full:true,testRoot:root);
                using var feed=new ChangeFeed(new Volume{Id=id},db.DirectoryPath,root,()=>0);
                feed.Queue(Blob(child,"first.bin"));
                feed.Queue(child);
                var initial=feed.Capture();
                int reads=0;
                index.Phase=stage=>{
                    if(stage!="refresh-current")return;
                    if(++reads==1)feed.Queue(Blob(root,"late.bin"));
                    if(reads==3)feed.Queue(Blob(root,"next.bin"));
                };
                var refreshed=new System.Collections.Generic.HashSet<string>(Info.CI);
                var next=index.UpdateTracked(refreshed,snap,id,db.Preferences(),default,changed:initial.Keys,testRoot:root,feed:feed);
                Eq(refreshed.Single(),root);
                feed.Confirm(initial);
                Eq(reads,3);
                Eq(next.Drive(id).Files,2L);
                Eq(feed.Capture().Keys.Single(),root);
                index.Phase=null;
                var rest=feed.Capture();
                next=index.Update(next,id,db.Preferences(),default,changed:rest.Keys,testRoot:root,feed:feed);
                feed.Confirm(rest);
                Eq(next.Drive(id).Files,3L);
                Eq(feed.Count,0);
                Eq(next.Drive(id).Measured,index.Update(next,id,db.Preferences(),default,full:true,testRoot:root).Drive(id).Measured);
            });
            Case("R11b • 目录移动后补读父级遇取消，旧版与新通知均可恢复", () =>
            {
                var root=Dir("late-move");
                var child=Dir(@"late-move\child");
                var old=Dir(@"late-move\old");
                Blob(old,"kept.bin");
                var volume=Ntfs.VolumeAt(root);
                var id=volume.Id;
                using var db=new Store(Dir("late-move-db"));
                var index=new FileIndex(db);
                var snap=index.Update(new Snapshot{Volumes={volume}},id,db.Preferences(),default,full:true,testRoot:root);
                using var feed=new ChangeFeed(new Volume{Id=id},db.DirectoryPath,root,()=>0);
                using var stop=new CancellationTokenSource();
                feed.Queue(Blob(child,"file.bin"));
                int reads=0;
                string moved=Path.Combine(root,"new");
                index.Phase=stage=>{
                    if(stage!="refresh-current")return;
                    if(++reads==1){Directory.Move(old,moved);feed.Queue(old);feed.Queue(moved);}
                    else stop.Cancel();
                };
                try
                {
                    index.Update(snap,id,db.Preferences(),stop.Token,changed:new[]{child},testRoot:root,feed:feed);
                    throw new Exception("漏掉父级复核或取消");
                }
                catch(OperationCanceledException)when(stop.IsCancellationRequested){}
                index.Phase=null;
                Eq(feed.Count,2);
                Eq(index.Pending(id).Length,2);
                Eq(db.ReadSnapshot().Drive(id).Revision,snap.Drive(id).Revision);
                var restored=new FileIndex(db);
                var next=restored.Update(snap,id,db.Preferences(),default,testRoot:root);
                Eq(next.Drive(id).Files,2L);
                Eq(restored.Pending(id).Length,0);
                using var sql=restored.Read();
                Eq(sql.Long("SELECT count(*) FROM entry WHERE dir=$0",moved),1L);
                Eq(sql.Long("SELECT count(*) FROM entry WHERE dir=$0",old),0L);
            });

            Case("R11c • 派发与枚举之间到达的父级，核对已静默的版本，保留仍在写入的版本", () =>
            {
                foreach(int elapsed in new[]{ChangeFeed.QuietMs-1,ChangeFeed.QuietMs,260})
                {
                    var root=Dir("dispatch-"+elapsed);
                    var child=Directory.CreateDirectory(Path.Combine(root,"child")).FullName;
                    var volume=Ntfs.VolumeAt(root);
                    var id=volume.Id;
                    using var db=new Store(Dir("dispatch-db-"+elapsed));
                    var index=new FileIndex(db);
                    var snap=index.Update(new Snapshot{Volumes={volume}},id,db.Preferences(),default,full:true,testRoot:root);
                    long now=0;
                    using var feed=new ChangeFeed(new Volume{Id=id},db.DirectoryPath,root,()=>now);
                    feed.Queue(Blob(child,"member.bin"));
                    now=150;
                    var paths=feed.TakeForPublication(consume:false);
                    Eq(paths.Single(),child);
                    var initial=feed.Capture();
                    now=161;
                    feed.Queue(Blob(root,"sibling.bin"));
                    index.Phase=stage=>{if(stage=="refresh-current")now=161+elapsed;};
                    var refreshed=new System.Collections.Generic.HashSet<string>(paths,Info.CI);
                    var next=index.UpdateTracked(refreshed,snap,id,db.Preferences(),default,changed:refreshed,testRoot:root,feed:feed);
                    feed.Confirm(initial);
                    bool quiet=elapsed>=ChangeFeed.QuietMs;
                    Eq(next.Drive(id).Files,quiet?2L:1L);
                    Eq(refreshed.Contains(root),quiet);
                    Eq(feed.Count,quiet?0:1);
                    if(!quiet)Eq(feed.Capture().Keys.Single(),root);
                    Eq(index.Pending(id).Length,0);
                }
            });

            Case("R11d • 提前核对不提前发布，短写、欠时、监听丢失和抢占任务不消费待办", () =>
            {
                var root=Dir("overlap-queue");
                var folder=Directory.CreateDirectory(Path.Combine(root,"files")).FullName;
                var other=Directory.CreateDirectory(Path.Combine(root,"other")).FullName;
                string path=Path.Combine(folder,"name");
                long now=0;
                using var feed=new ChangeFeed(new Volume{Id="test"},Dir("overlap-queue-db"),root,()=>now);
                feed.Acknowledge(feed.Epoch);
                feed.Queue(path);
                var read=feed.OfferEarlyRead();
                Require(read!=null && feed.OfferEarlyRead()==null);
                var pending=new RefreshCoordinator();
                pending.Offer(read);
                pending.Add("test",RefreshOrigin.Operation,new[]{path});
                var job=pending.Take();
                Require(job.Early==null && job.Paths.Count==0 && job.Objects.Single()==path);
                now=ChangeFeed.QuietMs-1;
                Require(!feed.ClaimEarlyRead(read) && feed.Count==1);
                now++;
                Require(feed.ClaimEarlyRead(read) && feed.Count==1);
                feed.Confirm(feed.Capture());
                feed.Queue(path);
                var second=feed.OfferEarlyRead();
                Require(second!=null);
                now+=ChangeFeed.QuietMs;
                Require(!feed.ClaimEarlyRead(second));
                now+=ChangeFeed.QuickIntervalMs;
                feed.Queue(path);
                Require(!feed.Current(second));
                now+=ChangeFeed.QuietMs;
                Require(!feed.ClaimEarlyRead(second) && feed.TakeForPublication().Single()==folder);
                now+=5000;
                feed.Queue(path);
                var lost=feed.OfferEarlyRead();
                feed.Lost();
                now+=ChangeFeed.QuietMs;
                Require(!feed.ClaimEarlyRead(lost) && feed.Take(true).Single()==folder);
                feed.Acknowledge(feed.Epoch);
                feed.Queue(path);feed.Queue(Path.Combine(other,"else"));
                Require(feed.OfferEarlyRead()==null);
                Eq(feed.StopAndCapture().Length,2);
                Require(!feed.Current(lost));
            });
            Case("R11e • 目录提前核对仍逐项验证，提交前再写、取消与未到期回滚，重开恢复", () =>
            {
                string root=Dir("overlap-index"),folder=Directory.CreateDirectory(Path.Combine(root,"files")).FullName;
                var v=Ntfs.VolumeAt(root);
                using var db=new Store(Dir("overlap-state"));
                var index=new FileIndex(db);
                for(int i=0;i<2048;i++)File.WriteAllBytes(Path.Combine(folder,i+".txt"),Array.Empty<byte>());
                var snap=index.Update(new Snapshot{Volumes={v}},v.Id,db.Preferences(),default,full:true,testRoot:root);
                foreach(string mode in new[]{"quiet","changed","cancel","lost","success"})
                {
                    long now=0;
                    using var feed=new ChangeFeed(new Volume{Id=v.Id},db.DirectoryPath,root,()=>now);
                    feed.Acknowledge(feed.Epoch);
                    feed.Queue(Blob(folder,mode+".txt",4096));
                    var read=feed.OfferEarlyRead();
                    Require(read!=null && index.CanOverlap(snap.Drive(v.Id),read,default));
                    var batch=feed.Capture();
                    var folders=new System.Collections.Generic.HashSet<string>(batch.Keys,Info.CI);
                    long revision=snap.Drive(v.Id).Revision;
                    index.MarkDirty(v.Id,folders,1);
                    using var cancel=new CancellationTokenSource();
                    index.Phase=stage=>{
                        if(stage!="prepared")return;
                        now=mode=="quiet"?ChangeFeed.QuietMs-1:ChangeFeed.QuietMs;
                        if(mode=="changed")feed.Queue(Blob(folder,"second.txt",8192));
                        if(mode=="lost")feed.Lost();
                        if(mode=="cancel")cancel.Cancel();
                    };
                    Snapshot next=null;
                    try
                    {
                        next=index.UpdateTracked(folders,snap,v.Id,db.Preferences(),cancel.Token,changed:folders,
                            testRoot:root,feed:feed,allowRebuild:false,early:read);
                    }
                    catch(OperationCanceledException)when(mode=="cancel" && cancel.IsCancellationRequested){}
                    finally{index.Phase=null;}
                    if(mode=="success")
                    {
                        Require(next!=null);
                        feed.Confirm(batch);
                        Eq(feed.Count,0);
                    }
                    else
                    {
                        Require(next==null);
                        Eq(feed.Count,1);
                        Eq(index.Pending(v.Id).Single(),folder);
                        Eq(db.ReadSnapshot().Drive(v.Id).Revision,revision);
                        next=new FileIndex(db).Update(snap,v.Id,db.Preferences(),default,testRoot:root);
                    }
                    Eq(next.Drive(v.Id).Revision,revision+1);
                    Eq(next.Drive(v.Id).Files,(long)Directory.GetFiles(folder).Length);
                    Eq(index.Pending(v.Id).Length,0);
                    snap=next;
                }
                var full=index.Update(snap,v.Id,db.Preferences(),default,full:true,testRoot:root);
                Eq(snap.Drive(v.Id).Measured,full.Drive(v.Id).Measured);
                Eq(snap.Drive(v.Id).Files,full.Drive(v.Id).Files);
            });

            Case("R11f • 未核父级或新版本不得签收，提前读的卷级间隔只计算一次", () =>
            {
                string root=Dir("overlap-debt"),folder=Path.Combine(root,"branch"),file=Path.Combine(folder,"file");
                long now=0;
                using var feed=new ChangeFeed(new Volume{Id="test"},Dir("overlap-debt-db"),root,()=>now);
                feed.Acknowledge(feed.Epoch);
                feed.Queue(file);feed.Queue(folder);
                var read=feed.OfferEarlyRead();
                var old=feed.Capture();
                now=200;
                Require(!feed.ClaimEarlyRead(read));
                feed.Queue(folder);
                now+=ChangeFeed.QuietMs;
                Require(!feed.ClaimEarlyRead(read,old));
                var latest=feed.Capture();
                now+=60;
                Require(feed.ClaimEarlyRead(read,latest));
                feed.Confirm(latest);
                feed.Queue(file);
                now+=ChangeFeed.QuickIntervalMs-60-1;
                Eq(feed.TakeForPublication().Length,0);
                now++;
                Eq(feed.TakeForPublication().Single(),folder);
            });

            Case("R11h • 根先到不消耗子目录机会，派发后换版回滚，持续写入仍有上限", () =>
            {
                string root=Dir("root-first"),child=Path.Combine(root,"child"),file=Path.Combine(child,"a");
                long now=0;
                using var feed=new ChangeFeed(new Volume{Id="test"},Dir("root-first-db"),root,()=>now);
                int wakes=0;
                feed.FirstPending+=()=>wakes++;
                feed.Acknowledge(feed.Epoch);
                feed.Queue(child);
                Require(feed.OfferEarlyRead()==null);
                feed.Queue(file);
                now=85;
                var read=feed.OfferEarlyRead();
                Require(read!=null && feed.Current(read) && wakes==2 && feed.OfferEarlyRead()==null);
                var first=feed.Capture();
                now=119;
                Require(!feed.CanPublish(first));
                now=120;
                Require(feed.CanPublish(first));
                feed.Queue(file);
                now+=ChangeFeed.QuietMs;
                Require(!feed.CanPublish(first));
                now=ChangeFeed.MaxWaitMs;
                Require(feed.CanPublish(first));
                feed.Confirm(first);
                Eq(feed.Count,1);
            });
            Case("R11i • 核验前重写中止提前读，普通提交重写保留待办，重启仅发布一次", () =>
            {
                string root=Dir("superseded"),child=Directory.CreateDirectory(Path.Combine(root,"files")).FullName;
                var v=Ntfs.VolumeAt(root);
                using var db=new Store(Dir("superseded-data"));
                var index=new FileIndex(db);
                for(int i=0;i<2048;i++)File.WriteAllBytes(Path.Combine(child,i+".txt"),Array.Empty<byte>());
                var snap=index.Update(new Snapshot{Volumes={v}},v.Id,db.Preferences(),default,full:true,testRoot:root);
                long now=0;
                using var feed=new ChangeFeed(new Volume{Id=v.Id},db.DirectoryPath,root,()=>now);
                feed.Acknowledge(feed.Epoch);
                feed.Queue(Blob(child,"initial.txt",4096));
                var revision=snap.Drive(v.Id).Revision;
                foreach(bool early in new[]{true,false})
                {
                    var read=early?feed.OfferEarlyRead():null;
                    if(early)Require(read!=null);
                    else now+=ChangeFeed.QuietMs;
                    var before=feed.Capture();
                    var paths=before.Keys.ToHashSet(Info.CI);
                    index.MarkDirty(v.Id,paths,1);
                    int stops=0,prepared=0;
                    index.Phase=stage=>{
                        if(stage=="prepared")prepared++;
                        if(stage==(early?"refresh-start":"prepared"))
                            feed.Queue(Blob(child,early?"mid.txt":"late.txt",8192));
                        if(stage==(early?"early-superseded":"watch-rollback"))stops++;
                    };
                    var next=index.UpdateTracked(paths,snap,v.Id,db.Preferences(),default,changed:paths,
                        testRoot:root,feed:feed,allowRebuild:false,early:read,watched:early?null:before);
                    Require(next==null && stops==1 && prepared==(early?0:1));
                    Eq(feed.Count,1);
                    Eq(index.Pending(v.Id).Single(),child);
                    Eq(db.ReadSnapshot().Drive(v.Id).Revision,revision);
                }
                var saved=new FileIndex(db).Update(snap,v.Id,db.Preferences(),default,testRoot:root);
                Eq(saved.Drive(v.Id).Files,2051L);
                Eq(saved.Drive(v.Id).Revision,revision+1);
                Eq(index.Pending(v.Id).Length,0);
            });
            Case("R11j • 重新核过的父级可随子级发布，再次写入仍回滚", () =>
            {
                foreach(string mode in new[]{"stable","writing","changed"})
                {
                    var root=Dir("parent-again-"+mode);
                    var child=Directory.CreateDirectory(Path.Combine(root,"branch")).FullName;
                    var volume=Ntfs.VolumeAt(root);
                    var id=volume.Id;
                    using var db=new Store(Dir("parent-again-db-"+mode));
                    var index=new FileIndex(db);
                    var snap=index.Update(new Snapshot{Volumes={volume}},id,db.Preferences(),default,full:true,testRoot:root);
                    long now=0;
                    using var feed=new ChangeFeed(new Volume{Id=id},db.DirectoryPath,root,()=>now);
                    feed.Queue(child);
                    now=300;
                    var dispatched=feed.Capture();
                    feed.Queue(Blob(child,"leaf.bin",4096));
                    feed.Queue(Blob(root,"sibling.bin",8192));
                    index.MarkDirty(id,new[]{child,root},1);
                    var selected=dispatched.Keys.ToHashSet(Info.CI);
                    index.Phase=stage=>{
                        if(stage!="prepared")return;
                        if(mode=="changed")feed.Queue(Blob(root,"late.bin",4096));
                        now+=mode=="writing"?119:120;
                    };
                    var next=index.UpdateTracked(selected,snap,id,db.Preferences(),default,changed:selected,
                        testRoot:root,feed:feed,allowRebuild:false,watched:dispatched);
                    if(mode=="stable")
                    {
                        Require(next!=null);
                        Eq(next.Drive(id).Files,2L);
                        Eq(feed.PendingVersion(root),0L);
                        // 子级读完时仍未到期，不能借父级的确认一并删除。
                        Eq(feed.Count,1);
                    }
                    else
                    {
                        Require(next==null);
                        Eq(feed.Count,2);
                        Eq(index.Pending(id).Length,2);
                        Eq(db.ReadSnapshot().Drive(id).Revision,snap.Drive(id).Revision);
                    }
                }
            });
            Case("R11g • 重试时先派发父级，持久待办只确认实际读过且已静默的子目录版本", () =>
            {
                foreach(string mode in new[]{"settled","waiting","rewritten"})
                {
                    var root=Dir("retry-"+mode);
                    var child=Directory.CreateDirectory(Path.Combine(root,"child")).FullName;
                    var volume=Ntfs.VolumeAt(root);
                    var id=volume.Id;
                    using var db=new Store(Dir("retry-db-"+mode));
                    var index=new FileIndex(db);
                    var snap=index.Update(new Snapshot{Volumes={volume}},id,db.Preferences(),default,full:true,testRoot:root);
                    long now=0;
                    using var feed=new ChangeFeed(new Volume{Id=id},db.DirectoryPath,root,()=>now);
                    feed.Queue(child);
                    now=240;
                    feed.Queue(Blob(child,"first.bin",4096));
                    index.MarkDirty(id,new[]{child},1);
                    var selected=feed.TakeForPublication(consume:false);
                    Eq(selected.Single(),root);
                    var initial=feed.Capture();
                    var refreshed=new System.Collections.Generic.HashSet<string>(selected,Info.CI);
                    int reads=0;
                    index.Phase=stage=>{
                        if(stage!="refresh-current" || ++reads!=2)return;
                        now+=mode=="waiting"?ChangeFeed.QuietMs-1:ChangeFeed.QuietMs;
                        if(mode=="rewritten"){feed.Queue(Blob(child,"newer.bin",8192));now+=ChangeFeed.QuietMs;}
                    };
                    var next=index.UpdateTracked(refreshed,snap,id,db.Preferences(),default,changed:refreshed,testRoot:root,feed:feed);
                    feed.Confirm(initial.Where(k=>refreshed.Contains(k.Key)).ToDictionary(k=>k.Key,k=>k.Value,Info.CI));
                    Eq(reads,2);
                    Eq(next.Drive(id).Files,1L);
                    Eq(feed.Count,mode=="settled"?0:1);
                    Eq(refreshed.Contains(child),mode=="settled");
                    if(mode=="rewritten")
                    {
                        index.Phase=null;
                        var retry=index.Update(next,id,db.Preferences(),default,changed:feed.Take(true),testRoot:root);
                        Eq(retry.Drive(id).Files,2L);
                    }
                }
            });

            Case("R12 • 启动优先目录不占分页游标", () =>
            {
                var root = Dir("spot");
                for (int i = 1; i < 430; i++) Dir(@"spot\" + i);
                var volume = Ntfs.VolumeAt(root);
                string key = "auditCursor." + volume.Id;
                using var db = new Store(Dir("spot-db"));
                var index = new FileIndex(db);
                var disk = index.Update(new Snapshot { Volumes = { volume } }, volume.Id,
                    db.Preferences(), default, full:true, testRoot:root).Drive(volume.Id);
                using (var sql = index.Write())
                    sql.Exec("UPDATE entry SET changed=1 WHERE n IN (SELECT n FROM entry WHERE folder=1 ORDER BY depth,n LIMIT 12 OFFSET 384)");
                db.Set(key, "384");
                Eq(index.SpotChanges(disk, default).Length, 12);
                Eq(db.Number(key), 396L, "384 + 12");
                Eq(index.Pending(volume.Id).Length, 12);
                Eq(index.SpotChanges(disk, default).Length, 0);
                Eq(db.Number(key), 0L, "尾页");
            });

            Case("R12 • 合集交叠、850 ms 截止、取消及重开库连续覆盖整轮", () =>
            {
                var root = Dir("spot-round");
                for (int i = 1; i < 410; i++) Dir(@"spot-round\" + i);
                var volume = Ntfs.VolumeAt(root);
                var key = "auditCursor." + volume.Id;
                var dbPath = Dir("spot-round-db");
                string[] paths;
                using (var db = new Store(dbPath))
                {
                    var index = new FileIndex(db);
                    var disk = index.Update(new Snapshot { Volumes = { volume } }, volume.Id,
                        db.Preferences(), default, full:true, testRoot:root).Drive(volume.Id);
                    var ordered = new System.Collections.Generic.List<string>();
                    using (var sql = index.Write())
                    {
                        sql.Read("SELECT dir FROM entry WHERE folder=1 ORDER BY depth,n", r=>ordered.Add(r.GetString(0)));
                    }
                    paths = ordered.ToArray();
                    Eq(index.SpotChanges(disk, default, () => 0).Length, 0);
                    Eq(db.Number(key), 384L, "首个完整分页");
                    db.Set(key, "26");
                    Eq(index.SpotChanges(disk, default, () => 0).Length, 0);
                    Eq(db.Number(key), 0L, "正好满 384 项的尾页");
                    using (var sql = index.Write())
                        sql.Exec("UPDATE entry SET changed=1 WHERE n IN (SELECT n FROM entry ORDER BY depth,n LIMIT -1 OFFSET 96)");
                    var shelf = db.NameCollection("抽查");
                    db.AddMembers(shelf, new[] { paths[1], paths[96] }.Select(p =>
                        new CatalogEntry { Volume=volume.Id, Path=p, Key=Ntfs.TryTag(p), Folder=true }));
                    int calls = 0;
                    Eq(index.SpotChanges(disk, default, () => ++calls <= 99 ? 849 : 850).Length, 3);
                    Eq(db.Number(key), 99L, "96 个优先目录和 3 个已查分页目录");
                    using var cts = new CancellationTokenSource();
                    calls = 0;
                    try
                    {
                        index.SpotChanges(disk, cts.Token, () => { if (++calls == 100) cts.Cancel(); return 0; });
                        throw new Exception("取消未生效");
                    }
                    catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
                    Eq(db.Number(key), 99L, "取消不能越过尚未交付的目录");
                    Eq(index.SpotChanges(disk, default, () => 850).Length, 0);
                    Eq(db.Number(key), 99L, "截止前未查一项");
                }
                for (int pass = 0; pass < 32; pass++)
                {
                    using var db = new Store(dbPath);
                    var index = new FileIndex(db);
                    var disk = db.ReadSnapshot().Drive(volume.Id);
                    var start = db.Number(key);
                    var result = index.SpotChanges(disk, default, () => 0);
                    Require(result.Contains(paths[96]));
                    var next = Math.Min(start + 11, paths.Length);
                    Require(paths.Skip((int)start).Take((int)(next-start)).All(result.Contains));
                    Eq(db.Number(key), next == paths.Length ? 0L : next);
                    if (next != paths.Length) continue;
                    Require(paths.Skip(96).All(index.Pending(volume.Id).Contains));
                    db.Set(key, "26");
                    using (var sql = index.Write()) sql.Exec("UPDATE entry SET changed=1 WHERE folder=1");
                    Eq(index.SpotChanges(disk, default, () => 0).Length, 12);
                    Eq(db.Number(key), 26L);
                    Require(index.SpotChanges(disk, default, () => 0).Contains(paths[26]));
                    Eq(db.Number(key), 27L, "优先目录占满预算后，下一次先查分页");
                    return;
                }
                throw new Exception("32 次重开未完成一轮");
            });
        }
    }
}
