using System.Collections.Generic;
using System.Linq;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void StartupCacheChecks()
        {
            Case("启动复用 • 同版不重分类，规则过期只选可核对卷",()=>
            {
                Volume Sample(string id) => new Volume
                {
                    Id=id,Root=@"X:\",IndexRoot=@"X:\",Online=true,Format="NTFS",
                    Generation=1,RulesVersion=LocalClassifier.Edition+"-fixture"
                };
                var current=Sample("current");
                var empty=Sample("empty");empty.Generation=0;
                var offline=Sample("offline");offline.Online=false;
                var pending=Sample("pending");pending.ConnectionPending=true;
                var damaged=Sample("damaged");damaged.IndexError="fixture";
                var snap=new Snapshot{Volumes={current,empty,offline,pending,damaged}};
                Eq(StartupState.ClassificationTargets(snap,true).Length,0);
                Eq(StartupState.ClassificationTargets(snap,false).Single(),current.Id);
                var old=Sample("old");old.RulesVersion=null;
                snap.Volumes.Add(old);
                Eq(StartupState.ClassificationTargets(snap,true).Single(),old.Id);
                Require(StartupState.ClassificationTargets(snap,false).SequenceEqual(new[]{current.Id,old.Id}));
            });
            Case("启动复用 • 快照回退与卷替换同时发生，旧卷保持离线且不重写原快照",()=>
            {
                using var db=new Store(Dir("startup-reuse"));
                var old=new Volume{Id="old",Root=@"X:\",Online=true,Format="NTFS",Total=100,Free=25};
                db.SaveSnapshot(new Snapshot{Volumes={old},Saved=1});
                db.SaveSnapshot(new Snapshot{Saved=2});
                db.Set("snapshot","{broken");
                db.Set(PrivateSpace.Setting,"{broken");
                var drives=new StartupVolumes(()=>new List<Volume>{
                    new Volume{Id="new",Root=@"X:\",Online=true,Format="NTFS",Total=333,Free=222}
                });
                drives.Reading.GetAwaiter().GetResult();
                var state=new StartupState(db,new FileIndex(db),drives);
                Require(state.DrivesApplied && state.Privacy.Damaged);
                Eq(state.Data.Saved,1L);
                Require(!state.Data.Drive(old.Id).Online && !state.Data.Drive(old.Id).CanChange);
                Require(state.Data.Drive("new").CanChange);
                Eq(state.Data.Drive("new").Generation,0L);
                Eq(db.Get("snapshot"),"{broken");
                Eq(db.Get(PrivateSpace.Setting),"{broken");
            });
        }
    }
}
