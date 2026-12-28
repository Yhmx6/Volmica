using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void PublicationChecks()
        {
            Case("R08 • 仅确认 A，刚接入的 C 和未扫描的 B 不参与",()=>
            {
                var a=new Volume{Id="A",Root=@"A:\",Format="NTFS",Online=true,Whole=true};
                var b=new Volume{Id="B",Root=@"B:\",Format="NTFS",Online=true,Whole=true,Generation=2,
                    Revision=1,Measured=9000000,Files=1,Breakdown={new StoragePart{Owner="demo",Kind=Kind.App,Bytes=9000000,Files=1}}};
                var before=new Snapshot{Volumes={a,b},Apps={new Installed{Id="demo",Name="demo",
                    Roots={new RootInfo{VolId="B",Path=@"B:\app",FromIndex=true,Bytes=9000000}}}}};
                var found=before.Copy();found.Apps.Single().Roots.Clear();
                found.Volumes.Add(new Volume{Id="C",Root=@"C:\",Online=true,Format="NTFS"});
                var q=new RefreshCoordinator();
                q.AddConfirmed(new Dictionary<string,string>{{"A",a.Root}});
                var request=q.Take();
                Eq(found.Volumes.Single(request.Covers).Id,"A");
                var discovered=found;
                found=RefreshCoordinator.ForVolume(before,discovered,"A");
                VolumeLedger.Verify(found.Drive("B"));
                Eq(found.Get("demo").SizeOn("B"),9000000L);
                found.Get("demo").Roots.Add(new RootInfo{VolId="A",Path=@"A:\demo",Bytes=32768,FromIndex=true});
                found.Drive("A").Generation=1;found.Drive("A").Revision=8;
                var second=RefreshCoordinator.ForVolume(found,discovered,"B");
                Eq(second.Get("demo").SizeOn("A"),32768L);Eq(second.Drive("A").Revision,8L);
                discovered.Drive("B").Online=false;
                var offline=RefreshCoordinator.ForVolume(before,discovered,"A");
                Eq(offline.Get("demo").SizeOn("B",true),9000000L);
                Require(!offline.Drive("B").Online && offline.Get("demo").Roots.Single().Historical);
                Eq(before.Get("demo").SizeOn("B"),9000000L);
            });
            Case("R09 • 索引提交后主库写入失败，当前会话仍可搜索再刷新",()=>
            {
                string path=Dir("publication-db"),root=Dir("publication-files");
                var vol=Ntfs.VolumeAt(root);
                string id=vol.Id;
                using var db=new Store(path);
                var index=new FileIndex(db);
                var source=new Snapshot{Volumes={vol}};
                Blob(root,"base.dat");
                var data=index.Update(source,id,db.Preferences(),default,full:true,testRoot:root);
                Blob(root,"new-published.dat");
                using var conn=new SqliteConnection(new SqliteConnectionStringBuilder{
                    DataSource=Path.Combine(path,"space.db"),Pooling=false}.ToString());
                conn.Open();
                using var cmd=conn.CreateCommand();
                cmd.CommandText="CREATE TRIGGER block_publish BEFORE INSERT ON meta WHEN NEW.k='snapshot' BEGIN SELECT RAISE(ABORT,'R09-stop'); END";
                cmd.ExecuteNonQuery();
                try
                {
                    data=index.Update(data,id,db.Preferences(),default,changed:new[]{root},testRoot:root);
                }
                catch(SqliteException ex) when(ex.Message.Contains("R09-stop")){}
                using(var sql=index.Read())
                {
                    long rev=sql.Long("SELECT rev FROM scan WHERE g=$0",FileIndex.Head(sql,id));
                    Console.WriteLine($"head revision={rev} live={data.Drive(id).Revision} main={db.ReadSnapshot().Drive(id).Revision}");
                    Eq(data.Drive(id).Revision,rev);
                }
                Eq(index.Search(new NavFrame{Volume=id,Query="new-published",Size=8},data,db.Preferences(),default).Items.Count,1);
                Require(data.Warnings.Contains(FileIndex.RecoveryWarning));
                using var reopened=new Store(path);
                var recovered=reopened.ReadSnapshot();
                var restored=new FileIndex(reopened);
                restored.Restore(recovered);
                Eq(restored.Search(new NavFrame{Volume=id,Query="new-published",Size=8},recovered,reopened.Preferences(),default).Items.Count,1);
                Eq(recovered.Drive(id).Revision,data.Drive(id).Revision);
                cmd.CommandText="DROP TRIGGER block_publish";cmd.ExecuteNonQuery();
                var next=index.Update(data,id,db.Preferences(),default,changed:new[]{root},testRoot:root);
                Eq(next.Drive(id).Files,2L);VolumeLedger.Verify(next.Drive(id));
            });
            Case("R09 • 首卷首次提交后退出，空主库从同一代快照恢复",()=>
            {
                string path=Dir("empty-db"),root=Dir("first-volume");
                string file=Blob(root,"first.dat");
                var vol=Ntfs.VolumeAt(root);
                var app=Fixture("synthetic",root,vol);
                using(var db=new Store(path))
                {
                    using var conn=new SqliteConnection(new SqliteConnectionStringBuilder{
                        DataSource=Path.Combine(path,"space.db"),Pooling=false}.ToString());
                    conn.Open();
                    using var cmd=conn.CreateCommand();
                    cmd.CommandText="CREATE TRIGGER stop_first BEFORE INSERT ON meta WHEN NEW.k='snapshot' BEGIN SELECT RAISE(ABORT,'R09-stop'); END";
                    cmd.ExecuteNonQuery();
                    var index=new FileIndex(db);
                    var committed=index.Update(new Snapshot{Volumes={vol},Apps={app}},vol.Id,db.Preferences(),default,full:true,testRoot:root);
                    Require(committed.Warnings.Contains(FileIndex.RecoveryWarning));Eq(db.ReadSnapshot().Volumes.Count,0);
                }
                using var fresh=new Store(path);
                var saved=fresh.ReadSnapshot();
                var opened=new FileIndex(fresh);
                opened.Restore(saved);
                Eq(saved.Drive(vol.Id).Measured,Ntfs.Fact(file).Allocated);
                Require(saved.Get(app.Id)!=null);VolumeLedger.Verify(saved.Drive(vol.Id));
                Eq(opened.Search(new NavFrame{Volume=vol.Id,Query="first.dat",Size=5},saved,fresh.Preferences(),default).Items.Count,1);
            });
            Case("R10 • 未提交的自动刷新仍可重试，新版本不随旧通知删除",()=>
            {
                long tick=0;
                string root=Dir("automatic");
                using var feed=new ChangeFeed(new Volume{Id="fixture"},Dir("auto-db"),root,()=>tick);
                var file=Path.Combine(root,"new.bin");
                feed.Queue(file);tick=7000;
                Eq(feed.TakeForPublication(consume:false).Length,1);Eq(feed.Count,1);
                var borrowed=feed.Capture();
                feed.Queue(file);feed.Confirm(borrowed);Eq(feed.Count,1);
                feed.Confirm(feed.Capture());Eq(feed.Count,0);
            });
            Case("R11 • 按实际完成、失败、取消或离线结果决定下一卷",()=>
            {
                foreach(int generation in new[]{0,4})
                foreach(var outcome in new[]{RefreshOutcome.Completed,RefreshOutcome.Failed,RefreshOutcome.Cancelled,RefreshOutcome.Offline})
                {
                    var data=new Snapshot{Volumes={
                        new Volume{Id="A",Root=@"A:\",Format="NTFS",Online=true,Generation=generation,IndexError="旧索引错误"},
                        new Volume{Id="B",Root=@"B:\",Format="NTFS",Online=true}}};
                    int calls=0;
                    var actual=RefreshCoordinator.CompleteMissing(data,data.Drive,v=>
                    {
                        calls++;
                        return System.Threading.Tasks.Task.FromResult(outcome);
                    }).GetAwaiter().GetResult();
                    Eq(actual,outcome);Eq(calls,outcome==RefreshOutcome.Completed?2:1);
                    calls=0;
                    actual=RefreshCoordinator.CompleteMissing(data,data.Drive,v=>
                    {
                        calls++;
                        data.Drive("B").Root=@"Z:\";
                        return System.Threading.Tasks.Task.FromResult(RefreshOutcome.Completed);
                    }).GetAwaiter().GetResult();
                    Eq(actual,RefreshOutcome.Offline);Eq(calls,1);
                }
            });
        }
    }
}
