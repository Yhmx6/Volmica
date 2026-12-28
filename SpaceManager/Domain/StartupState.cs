using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SpaceManager
{
    // 后台只读本机数据，完成校验后一起交回界面。数据异常沿用主库恢复或启动报错。
    internal sealed class StartupState
    {
        internal readonly Snapshot Data;
        internal readonly PrivateSpace Privacy;
        internal readonly Dictionary<string,Preference> Preferences;
        internal readonly bool UnresolvedJobs;

        internal StartupState(Store store,FileIndex index)
        {
            Data=store.ReadSnapshot();
            index.Restore(Data);
            Privacy=PrivateSpace.Read(store.Get(PrivateSpace.Setting),Data);
            Preferences=store.Preferences();
            UnresolvedJobs=store.HasUnresolvedJobs();
        }
    }

    // 卷连接与索引新鲜度是两项独立状态。旧容量可浏览，连接确认之前不派发依赖卷的任务。
    internal sealed class StartupVolumes
    {
        private readonly Task<List<Volume>> reading;
        internal StartupVolumes(Func<List<Volume>> read)=>reading=Task.Run(read);
        internal bool ApplyOrDefer(Snapshot snapshot)
        {
            if(reading.Status==TaskStatus.RanToCompletion)
            {
                snapshot.RefreshOnline(reading.Result);
                return true;
            }
            foreach(var disk in snapshot.Volumes)disk.ConnectionPending=true;
            return false;
        }
        internal Task<List<Volume>> Reading=>reading;
    }
}
