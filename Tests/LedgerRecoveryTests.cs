using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void LedgerRecoveryChecks()
        {
            Case("R13 • 首卷已提交、第二卷取消，重启核对归属、硬链接、偏好、隐藏和记录",()=>
            {
                string path=Dir("ledger-db"),root=Dir("ledger-root");
                var a=Ntfs.VolumeAt(root);
                var b=new Volume{Id="other",Root=@"Q:\",Format="NTFS",Online=true,Whole=true,Generation=7,Revision=3,
                    IndexError="模拟待补齐",Total=100000000,Free=10000000};
                var kinds=Kind.Main.Concat(new[]{Kind.System,Kind.Pending,Kind.Shared}).ToArray();
                foreach(string kind in kinds)
                    b.Breakdown.Add(new StoragePart{Owner="sample:"+kind,Kind=kind,Bytes=9000000,Files=1});
                b.Files=kinds.Length;b.Measured=b.Breakdown.Sum(v=>v.Bytes);
                var sample=Blob(root,"ledger.bin");
                Require(CreateHardLinkW(Path.Combine(root,"alias.bin"),sample,IntPtr.Zero));
                var key=Ntfs.TryTag(sample);
                string id=a.Id;
                var before=new Snapshot{Volumes={a,b},Apps={new Installed{Id="sample:"+Kind.App,Name="example",
                    Roots={new RootInfo{VolId=b.Id,Path=@"Q:\sample",Bytes=9000000,FromIndex=true}}}}};
                long rev=0;
                using(var db=new Store(path))
                {
                    db.SavePreference(new Preference{Id="pref",Keep=true,Tags="测试"});
                    db.SaveJob(new WorkPlan{Id="sample",State="需核对",Finished=true});
                    PrivateSpace.Empty.Update(db,before,new PrivateItem{Volume=id,Key=key,Name="sample",Category=Kind.Docs},false);
                    var index=new FileIndex(db);
                    var discovery=before.Copy();
                    discovery.Apps.Clear();
                    Snapshot live=before;
                    var outcome=RefreshCoordinator.CompleteMissing(before,v=>live.Drive(v),v=>
                    {
                        if(v.Id==b.Id)return Task.FromResult(RefreshOutcome.Cancelled);
                        var candidate=RefreshCoordinator.ForVolume(live,discovery,v.Id);
                        live=index.Update(candidate,v.Id,db.Preferences(),default,full:true,testRoot:root);
                        rev=live.Drive(id).Revision;
                        return Task.FromResult(RefreshOutcome.Completed);
                    }).GetAwaiter().GetResult();
                    Eq(outcome,RefreshOutcome.Cancelled);Require(rev>0);
                    Eq(live.Drive(id).Files,1L);Eq(live.Drive(id).Measured,Ntfs.Fact(sample).Allocated);
                    Eq(live.Get("sample:"+Kind.App).SizeOn(b.Id),9000000L);
                    Eq(index.Search(new NavFrame{Volume=id,Query="ledger.bin",Size=8},live,db.Preferences(),default).Items.Count,1);
                }
                using var opened=new Store(path);
                var restored=opened.ReadSnapshot();
                new FileIndex(opened).Restore(restored);
                Eq(restored.Drive(id).Revision,rev);
                Eq(restored.Drive(b.Id).Revision,3L);
                foreach(var vol in restored.Volumes)VolumeLedger.Verify(vol);
                foreach(string kind in kinds)Eq(restored.Drive(b.Id).Breakdown.Single(p=>p.Kind==kind).Bytes,9000000L);
                Eq(restored.Get("sample:"+Kind.App).SizeOn(b.Id),9000000L);
                Require(PrivateSpace.Read(opened.Get(PrivateSpace.Setting),restored).Entity(id,key));
                Require(opened.Preferences()["pref"].Keep);Eq(opened.Preferences()["pref"].Tags,"测试");
                Eq(opened.JobPage(1,"",0,1).Rows.Single().Id,"sample");Eq(opened.Integrity(),"ok");
                var negative=b.Copy();negative.Free++;var surplus=b.Copy();surplus.Id="surplus";surplus.Free-=1000;
                Require(new UsageSplit(new[]{negative,surplus}).Inconsistent);
                negative.Capacity=new DiskCapacity{CallerOnly=true};
                Require(!negative.Difference.HasValue);
            });
        }
    }
}
