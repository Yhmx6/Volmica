using System;
using System.IO;
using System.Linq;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void TransferReliabilityChecks()
        {
            Case("R04 • 复制和移动按目标卷计量，回收保护按来源卷，身份冲突待核对",()=>
            {
                using var store=new Store(Dir("r04-db"));
                var root=Dir("r04");
                var vol=Ntfs.VolumeAt(root);
                var stage=Dir(Path.Combine("r04",".WSM-"+Guid.NewGuid().ToString("N")+".part"));
                var payload=Blob(stage,"payload",32768);
                var original=Blob(Dir("r04-src"),"sample.bin",32768);
                var item=new PlanItem{Stage=stage,StageKey=Ntfs.Fact(stage).TagKey,Source=original,
                    SourceVolume="simulated-source",Target=Path.Combine(root,"sample.bin"),Step=ItemStep.Copying,
                    Files={new ManifestFile{Relative="",Size=32768,NewKey=Ntfs.Fact(payload).TagKey,Key=Ntfs.Fact(original).TagKey}}};
                var plan=new WorkPlan{Type=WorkType.Copy,Destination=root,DestinationVolume=vol.Id,Items={item}};
                store.SaveJob(plan);
                var index=new FileIndex(store);
                var disk=index.Update(new Snapshot{Volumes={vol}},vol.Id,store.Preferences(),default,full:true,testRoot:root).Drive(vol.Id);
                Eq(disk.Measured,0L);
                void Check(long bytes,int pending)
                {
                    store.SaveJob(plan);
                    var report=index.VerifySpace(disk,new PackageCatalog(),default,false);
                    Eq(report.ProtectedBytes,bytes,plan.Type.ToString());
                    Eq(report.ProtectedFiles,bytes>0?1:0);
                    Eq(report.PendingCopies,pending);
                }
                Check(32768,0);
                store.MarkReviewed(plan.Id);
                Require(!store.HasUnresolvedJobs());
                Eq(index.VerifySpace(disk,new PackageCatalog(),default,false).ProtectedBytes,32768L,"已核对，暂存仍存在");
                plan.Type=WorkType.Move;
                Check(32768,0);
                var duplicate=new WorkPlan{Type=WorkType.Copy,Destination=root,DestinationVolume=vol.Id,Items={item}};
                store.SaveJob(duplicate);
                Check(32768,0);
                duplicate.Items.Clear();
                store.SaveJob(duplicate);
                plan.Type=WorkType.Recycle;
                Check(0,0);
                item.SourceVolume=vol.Id;
                plan.DestinationVolume="other";
                Check(32768,0);
                plan.Type=WorkType.Copy;
                item.SourceVolume="simulated-source";
                plan.DestinationVolume=vol.Id;
                var key=item.Files[0].NewKey;
                item.Files[0].NewKey="";
                Check(0,1);
                item.Files[0].NewKey=key;
                void Pending(string reason)
                {
                    var review=Transfers.InspectRecord(store.Job(plan.Id),default).Items.Single();
                    Eq(review.Source,original);
                    Eq(review.Target,item.Target);
                    Require(review.Review.Contains(reason) && review.Review.Contains("待核对"),review.Review);
                }
                plan.DestinationVolume="offline";
                Check(0,0);
                Pending("暂存盘");
                plan.DestinationVolume=vol.Id;
                Directory.Move(stage,stage+"-kept");
                Check(0,1);
                Pending("原临时位置");
                Directory.CreateDirectory(stage);
                Blob(stage,"payload",32768);
                Check(0,1);
                Pending("暂存区");
                item.StageKey=Ntfs.Fact(stage).TagKey;
                Check(0,1);
                Require(File.Exists(original) && File.Exists(Path.Combine(stage+"-kept","payload")));
            });

            foreach(var mode in new[]{"mixed","skipped","stage","mapping","restoring","restored","late-restore","pre-shell","retained"})
            Case("R05 • 模拟混合移动重试 "+mode,()=>
            {
                string dir="r05-"+mode;
                using var store=new Store(Dir(dir+"-db"));
                var sink=new IsolatedRecycle();
                var engine=new Transfers(store,new FilePolicy(new Snapshot(),store.DirectoryPath,new CacheBook(Dir(dir+"-cache"),false)),sink);
                var target=Dir(dir+"-target");
                var local=Blob(Dir(dir),"local.txt");
                var remote=Blob(Dir(dir),"remote.txt");
                var job=engine.Execute(Preview(engine,local,WorkType.Move,target),default);
                var moved=job.Items.Single();
                Require(moved.Relocated && !moved.Recycled,job.Note);
                // 在同一测试卷上构造跨盘目标已提交、原件仍在的清单，系统回收由隔离接收区替代。
                var copy=engine.Execute(Preview(engine,remote,WorkType.Copy,target),default);
                var retained=copy.Items.Single();
                Require(retained.Submitted && File.Exists(remote),copy.Note);
                retained.Step=ItemStep.Retained;
                job.Items.Add(retained);
                job.State="部分完成";
                if(mode=="skipped")job.Items.Add(new PlanItem{Source=Path.Combine(Dir(dir),"skip.txt"),Step=ItemStep.Skipped});
                if(mode=="stage")moved.Stage=Dir(dir+"-pending");
                if(mode=="mapping")moved.MappingPending=true;
                if(mode=="restoring")moved.Returning=true;
                if(mode=="restored")moved.Restored=true;
                if(mode is "stage" or "mapping" or "restoring")job.State="需核对";
                if(mode=="restored")job.State="已恢复";
                store.SaveJob(job);
                var retry=engine.ReviewRetry(store.Job(job.Id),default);
                Eq(retry.Items.Single().Source,remote);
                if(mode=="late-restore")
                {
                    retained.Restored=true;
                    job.State="已恢复";
                    store.SaveJob(job);
                    engine.Execute(retry,default);
                    Eq(sink.Calls,0);
                    Require(File.Exists(remote) && store.Job(job.Id).State=="已恢复");
                    return;
                }
                if(mode=="pre-shell")
                {
                    engine.Checkpoint=(stage,_)=>{
                        if(stage!="pre-shell")return;
                        retained.Restored=true;
                        job.State="已恢复";
                        store.SaveJob(job);
                    };
                    engine.Execute(retry,default);
                    Eq(store.Job(job.Id).State,"已恢复");
                    Eq(sink.Moved,0);
                    Require(File.Exists(remote) && !store.Job(retry.Id).Items.Single().Recycled);
                    return;
                }
                if(mode=="retained")sink.FailureAt=1;
                engine.Execute(retry,default);
                var first=store.Job(job.Id);
                var next=store.Job(retry.Id);
                Eq(sink.Calls,1,next.Note);
                if(mode=="retained")
                {
                    Eq(first.State,"部分完成");
                    Eq(next.State,"已停止");
                    Eq(next.Items.Single().Step,ItemStep.Retained);
                    Require(File.Exists(remote) && !next.Items.Single().Recycled);
                    return;
                }
                Eq(next.State,"已完成",next.Note);
                Eq(first.State,mode=="mixed"?"已完成":mode=="skipped"?"部分跳过":job.State,first.Note);
                Require(first.Items.Single(i=>i.Source==remote).Recycled && next.Items.Single().Recycled);
                var same=first.Items.Single(i=>i.Source==local);
                Require(same.Relocated && !File.Exists(local));
                Eq(same.MappingPending,moved.MappingPending);
                Eq(same.Stage,moved.Stage);
                Eq(same.Returning,moved.Returning);
                Eq(same.Restored,moved.Restored);
                Eq(first.Skips,job.Skips);
                Require(File.Exists(moved.Target) && File.Exists(retained.Target) && File.Exists(sink.Kept[remote]));
                try { engine.ReviewRetry(next,default); throw new Exception("允许重复回收"); }
                catch(IOException){}
                Eq(sink.Calls,1);
            });
        }
    }
}
