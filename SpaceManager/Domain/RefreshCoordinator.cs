using System;
using System.Collections.Generic;
using System.Linq;

namespace SpaceManager
{
    // 请求仅由 UI 调度器合并。进行中的核对取走本批，后来的变更属于下一批。
    [Flags]
    internal enum RefreshOrigin
    {
        Watcher = 1, Directory = 2, Operation = 4, User = 8, FullScan = 16, Resume = 32
    }

    internal enum RefreshOutcome { Cancelled, Failed, Offline, Completed }

    internal sealed class RefreshRequest
    {
        internal string Volume;
        internal RefreshOutcome Outcome;
        // 主动确认的多盘范围和普通刷新分开排队。即使稍后又插入磁盘，也不能扩大本次完整扫描。
        internal IReadOnlyDictionary<string,string> ConfirmedRoots;
        internal bool Covers(Volume disk) => disk.Supported &&
            (ConfirmedRoots==null ? Volume=="*" || Info.CI.Equals(Volume,disk.Id) :
             ConfirmedRoots.TryGetValue(disk.Id,out var root) && Info.CI.Equals(root,disk.Root));
        internal RefreshOrigin Origin;
        internal ChangeFeed.EarlyRead Early;
        internal bool Manual => (Origin & (RefreshOrigin.User | RefreshOrigin.FullScan)) != 0;
        internal bool Full => (Origin & RefreshOrigin.FullScan) != 0;
        internal bool Operation => (Origin & RefreshOrigin.Operation) != 0;
        internal bool Automatic => (Origin & ~(RefreshOrigin.Watcher|RefreshOrigin.Resume))==0;
        internal bool Resume => (Origin & RefreshOrigin.Resume)!=0;
        internal int Priority => Manual ? 0 : Operation ? 1 : 2;
        // 监听范围是父目录。文件操作的源/目标是对象，两类路径不得共用“再取一次父目录”的逻辑。
        internal readonly HashSet<string> Objects = new HashSet<string>(Info.CI);
        internal long Sequence;
        internal readonly HashSet<string> Paths=new HashSet<string>(Info.CI);
    }
    internal sealed class RefreshCoordinator
    {
        private readonly List<RefreshRequest> pending=new List<RefreshRequest>();
        private long sequence;
        internal int Count=>pending.Count;
        internal void Add(string volume, bool full, bool manual, IEnumerable<string> paths = null) =>
            Add(volume, full ? RefreshOrigin.FullScan : manual ? RefreshOrigin.User : RefreshOrigin.Watcher, paths);

        internal RefreshRequest AddConfirmed(IReadOnlyDictionary<string,string> roots,bool full=true)
        {
            if(roots==null || roots.Count==0)throw new ArgumentException("需要已确认的磁盘范围");
            var copy=roots.ToDictionary(p=>p.Key,p=>p.Value,Info.CI);
            var same=pending.FirstOrDefault(r=>r.ConfirmedRoots?.Count==copy.Count &&
                copy.All(p=>r.ConfirmedRoots.TryGetValue(p.Key,out var root) && Info.CI.Equals(p.Value,root)));
            if(same!=null)
            {
                if(full)same.Origin=RefreshOrigin.FullScan;
                return same;
            }
            var request=new RefreshRequest{Volume="*",Origin=full?RefreshOrigin.FullScan:RefreshOrigin.User,ConfirmedRoots=copy,Sequence=++sequence};
            pending.Add(request);
            return request;
        }

        internal void Offer(ChangeFeed.EarlyRead early)
        {
            if(pending.Count!=0)return;
            pending.Add(new RefreshRequest{Volume=early.Owner.Volume,Origin=RefreshOrigin.Watcher,
                Sequence=++sequence,Early=early});
        }
        internal void Add(string volume, RefreshOrigin origin, IEnumerable<string> paths = null)
        {
            if (string.IsNullOrWhiteSpace(volume)) throw new ArgumentException("需要卷标识");
            var r = pending.FirstOrDefault(x => x.ConfirmedRoots==null && (Info.CI.Equals(x.Volume, volume) || x.Volume == "*"));
            if (r == null)
            {
                r = new RefreshRequest { Volume = volume };
                if (volume == "*")
                {
                    foreach (var item in pending.Where(item=>item.ConfirmedRoots==null))
                    {
                        r.Origin |= item.Origin;
                        r.Paths.UnionWith(item.Paths);
                        r.Objects.UnionWith(item.Objects);
                    }
                    pending.RemoveAll(item=>item.ConfirmedRoots==null);
                }
                pending.Add(r);
            }
            // 新到的正常请求优先，不将未到期路径并入它。
            r.Early=null;
            r.Origin |= origin;
            r.Sequence = ++sequence;
            if (paths == null) return;
            var set = (origin & RefreshOrigin.Operation) != 0 ? r.Objects : r.Paths;
            set.UnionWith(paths.Select(Ntfs.Normalize).Where(Ntfs.IsDrivePath));
        }
        internal RefreshRequest Take()
        {
            if (pending.Count == 0) return null;
            var item = pending.OrderBy(x => x.Priority).First();
            pending.Remove(item);
            return item;
        }
        // 补齐操作只认本次请求的结果。旧代号、重新连接或同盘符的新设备都不表示本次成功。
        internal static async System.Threading.Tasks.Task<RefreshOutcome> CompleteMissing(
            Snapshot start,Func<string,Volume> current,Func<Volume,System.Threading.Tasks.Task<RefreshOutcome>> dispatch)
        {
            var targets=start.Volumes.Where(v=>v.Supported && (v.Generation==0 || v.IndexError!=null))
                .Select(v=>(v.Id,v.Root)).ToArray();
            foreach(var target in targets)
            {
                var disk=current(target.Id);
                if(disk?.Supported!=true || !Info.CI.Equals(disk.Root,target.Root))return RefreshOutcome.Offline;
                var outcome=await dispatch(disk);
                if(outcome!=RefreshOutcome.Completed)return outcome;
            }
            return RefreshOutcome.Completed;
        }

        // 发现结果提供本卷的最新登记，其他已计量卷只使用上次成功发布的根与读数。
        // 不把本轮尚未提交的目录或应用根带入下一次持久化。
        internal static Snapshot ForVolume(Snapshot committed,Snapshot discovered,string active)
        {
            var next=discovered.Copy();
            foreach(var prior in committed.Volumes.Where(v=>!Info.CI.Equals(v.Id,active)))
            {
                var current=next.Drive(prior.Id);
                if(current==null)continue;
                var copy=prior.Copy();
                if(!current.Online)copy.Online=false;
                else if(!Info.CI.Equals(copy.Root,current.Root))
                {
                    copy.AdoptSpace(current);
                    if(copy.Generation>0){copy.NeedsCheck=true;copy.IndexError="盘符已变更，请重新核对";}
                }
                next.Volumes[next.Volumes.IndexOf(current)]=copy;
            }
            return PreserveOtherVolumes(committed,next,active);
        }

        internal static Snapshot PreserveOtherVolumes(Snapshot previous, Snapshot next, string active)
        {
            var map=next.Apps.ToDictionary(a=>a.Id,Info.CI);
            var keep=new HashSet<string>(previous.Volumes.Where(x=>!Info.CI.Equals(x.Id,active) && (x.Whole || x.Generation>0)).Select(x=>x.Id),Info.CI);
            foreach(var a in next.Apps)a.Roots.RemoveAll(r=>keep.Contains(r.VolId));
            foreach(var old in previous.Apps)
            {
                var copy=old.Roots.Where(r=>keep.Contains(r.VolId)).Select(r=>r.Copy()).ToList();
                if(copy.Count==0) continue;
                if(!map.TryGetValue(old.Id,out var target))
                {
                    target=old.Copy();target.Roots.Clear();
                    next.Apps.Add(target);map.Add(target.Id,target);
                }
                foreach(var root in copy)
                {
                    var disk=next.Drive(root.VolId);
                    if(disk?.Online!=true || !Info.CI.Equals(Ntfs.Root(root.Path),disk.Root))root.Historical=true;
                }
                target.Roots.AddRange(copy);
            }
            return next;
        }
    }
}
