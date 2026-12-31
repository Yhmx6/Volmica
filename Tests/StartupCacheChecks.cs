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
            Case("启动复用 • 内置底片预检不记为恢复，外观或尺寸变化必须重新生成",()=>
            {
                string directory=Dir("light-start");
                var key=LightingCache.Key("sky",false,58,0,64,48,.58);
                Require(key!=null && LightingCache.Key("picture",false,58,0,64,48,.58)==null &&
                    LightingCache.Key("color",false,58,0,64,48,.58)==null);
                var original=new LightingCache(directory);
                original.Loaded.GetAwaiter().GetResult();
                byte[] pattern=Enumerable.Range(0,64*48*4).Select(i=>(byte)(i%251)).ToArray();
                Require(!original.Contains(key,pattern.Length));
                original.Remember(key,pattern);
                original.Saved.GetAwaiter().GetResult();
                var reopened=new LightingCache(directory);
                reopened.Loaded.GetAwaiter().GetResult();
                Require(!reopened.Contains(null,pattern.Length) && !reopened.Contains(key,pattern.Length-1));
                foreach(var other in new[]{
                    LightingCache.Key("sky",true,58,0,64,48,.58),LightingCache.Key("forest",false,58,0,64,48,.58),
                    LightingCache.Key("sky",false,58,0,48,64,.58),LightingCache.Key("sky",false,58,0,64,48,.52),
                    LightingCache.Key("sky",false,60,0,64,48,.58),LightingCache.Key("sky",false,58,2,64,48,.58)})
                    Require(!reopened.Contains(other,pattern.Length));
                Require(reopened.Contains(key,pattern.Length) && !reopened.Restored);
                Require(reopened.TryGet(key,pattern.Length,out var pixels) && pixels.SequenceEqual(pattern) && reopened.Restored);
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
