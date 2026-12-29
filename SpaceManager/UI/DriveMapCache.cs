using System;
using System.Collections.Generic;
using System.Linq;

namespace SpaceManager
{
    // 仅由窗口线程使用。缓存按当前快照与隐私视图隔离，不持有数据库、文件明细或后台任务。
    internal sealed class DriveMapCache
    {
        private const int Limit=5;
        private readonly List<DriveData> recent=new List<DriveData>();
        private Snapshot source;
        private long saved;
        private PrivateSpace privacy;
        private Dictionary<string,Preference> prefs;
        private (string id, Preference item, string name, string exe, string tags, bool keep, bool excluded, bool always, bool portable)[] choices;
        private (Installed app,string id)[] products;
        private DiskState[] disks;

        // 一块盘的目标菜单依赖其余盘的连接、身份与可写状态，不能只按盘符命中。
        private sealed class DiskState
        {
            private readonly Volume disk;
            private readonly (string id,string root,string format,bool online,bool removable,bool connecting) identity;
            private readonly (long generation,long revision,long cursor,long journal,bool whole,bool pending,string error,string root,long? historical) index;
            private readonly (long measured,long other,long shared) ledger;
            private (long total,long free,long available,bool known,long? reserved,long? storage) amounts;
            private static (long,long,long,bool,long?,long?) Capacity(Volume d)=>
                (d.Total,d.Free,d.Available,d.WholeVolumeKnown,UsageSplit.ReserveOf(d),d.Capacity?.StorageReserve);
            private readonly (StoragePart part,string kind,string owner,string title,string role,string path,long bytes)[] parts;
            internal DiskState(Volume d)
            {
                disk=d;
                identity=(d.Id,d.Root,d.Format,d.Online,d.Removable,d.ConnectionPending);
                index=(d.Generation,d.Revision,d.Cursor,d.Journal,d.Whole,d.NeedsCheck,d.IndexError,d.IndexRoot,d.HistoricalUsed);
                ledger=(d.Measured,d.Other,d.Shared);
                amounts=Capacity(d);
                parts=d.Breakdown.Select(p=>(p,p.Kind,p.Owner,p.Title,p.Role,p.Path,p.Bytes)).ToArray();
            }
            internal bool Matches(Volume d)
            {
                if(disk!=d || identity!=(d.Id,d.Root,d.Format,d.Online,d.Removable,d.ConnectionPending) ||
                    index!=(d.Generation,d.Revision,d.Cursor,d.Journal,d.Whole,d.NeedsCheck,d.IndexError,d.IndexRoot,d.HistoricalUsed) ||
                    ledger!=(d.Measured,d.Other,d.Shared) ||
                    parts.Length!=d.Breakdown.Count)return false;
                for(int i=0;i<parts.Length;i++)
                {
                    var p=d.Breakdown[i];
                    if(parts[i]!=(p,p.Kind,p.Owner,p.Title,p.Role,p.Path,p.Bytes))return false;
                }
                return true;
            }
            internal bool UpdateCapacity()
            {
                var next=Capacity(disk);
                if(amounts==next)return false;
                amounts=next;
                return true;
            }
        }

        internal void Clear()
        {
            foreach(var entry in recent)entry.Reusable=false;
            recent.Clear();
            source=null;privacy=null;prefs=null;disks=null;choices=null;products=null;
        }

        private bool Current(Snapshot data,Dictionary<string,Preference> settings,PrivateSpace view)
        {
            if(source!=data || saved!=data.Saved || privacy!=view || prefs!=settings ||
                disks.Length!=data.Volumes.Count || choices.Length!=settings.Count || products.Length!=data.Apps.Count)return false;
            for(int i=0;i<disks.Length;i++)if(!disks[i].Matches(data.Volumes[i]))return false;
            for(int i=0;i<products.Length;i++)if(products[i]!=(data.Apps[i],data.Apps[i].Id))return false;
            foreach(var c in choices)
                if(!settings.TryGetValue(c.id,out var p) ||
                    c!=(c.id,p,p.ManualName,p.ManualExe,p.Tags,p.Keep,p.Excluded,p.Always,p.Portable))return false;
            return true;
        }

        private void Prepare(Snapshot data,Dictionary<string,Preference> settings,PrivateSpace view)
        {
            if(Current(data,settings,view))
            {
                // 周期读数只影响本盘与全部磁盘。先通过完整的身份、索引及偏好核对，
                // 再更新读数基线，避免容量与换盘同时发生时误用旧菜单。
                for(int i=0;i<disks.Length;i++)
                {
                    if(!disks[i].UpdateCapacity())continue;
                    string id=data.Volumes[i].Id;
                    for(int j=recent.Count-1;j>=0;j--)
                    {
                        var entry=recent[j];
                        if(entry.Disk.Id!=VolumeScreen.EveryDisk && !Info.CI.Equals(entry.Disk.Id,id))continue;
                        entry.Reusable=false;
                        recent.RemoveAt(j);
                    }
                }
                return;
            }
            Clear();
            disks=data.Volumes.Select(v=>new DiskState(v)).ToArray();
            products=data.Apps.Select(a=>(a,a.Id)).ToArray();
            choices=settings.Select(k=>(k.Key,k.Value,k.Value.ManualName,k.Value.ManualExe,k.Value.Tags,
                k.Value.Keep,k.Value.Excluded,k.Value.Always,k.Value.Portable)).ToArray();
            saved=data.Saved;privacy=view;prefs=settings;source=data;
        }

        internal DriveData Read(Snapshot data,Dictionary<string,Preference> settings,PrivateSpace view,string id)
        {
            // 超大或旧格式快照不再复制一整份校验表；沿用按需构造，切页后即可释放。
            if(data.Apps.Count>8192 || settings.Count>8192 || data.Volumes.Any(v=>v.Breakdown==null) ||
                data.Volumes.Sum(v=>(long)v.Breakdown.Count)>16384)
            {
                Clear();
                return (id==VolumeScreen.EveryDisk?new DriveData(data,settings):
                    data.Drive(id) is Volume volume?new DriveData(volume,data,settings):null)?.VisibleTo(view);
            }
            Prepare(data,settings,view);
            int at=recent.FindIndex(m=>m.Reusable && m.Disk.Id==id);
            if(at<0)return Create(id);
            var result=recent[at];
            if(at>0){recent.RemoveAt(at);recent.Insert(0,result);}
            return result;
        }

        private DriveData Create(string id)
        {
            var result=id==VolumeScreen.EveryDisk?new DriveData(source,prefs):
                source.Drive(id) is Volume volume?new DriveData(volume,source,prefs):null;
            if(result==null)return null;
            result.VisibleTo(privacy);
            recent.RemoveAll(m=>!m.Reusable);
            if(recent.Count==Limit){recent[Limit-1].Reusable=false;recent.RemoveAt(Limit-1);}
            result.Reusable=true;
            recent.Insert(0,result);
            return result;
        }

        internal bool WarmNext(Snapshot data,Dictionary<string,Preference> settings,PrivateSpace view,string selected)
        {
            // 每次空闲只准备一张小地图，避免大卷合并、未建索引的慢路径或反复挤掉当前盘。
            if(data.Apps.Count>2048 || settings.Count>2048 || data.Volumes.Any(v=>v.Breakdown==null) ||
                data.Volumes.Sum(v=>(long)v.Breakdown.Count)>4096)return false;
            Prepare(data,settings,view);
            if(recent.Count>=Limit)return false;
            var ids=data.Volumes.Where(v=>v.Online && v.Generation>0 && v.Breakdown.Count<=1024)
                .Select(v=>v.Id).Where(id=>id!=selected && !string.IsNullOrEmpty(id)).Take(3).ToList();
            if(selected!=VolumeScreen.EveryDisk && data.Volumes.All(v=>!v.Online || v.Generation>0) &&
                data.Volumes.Sum(v=>v.Breakdown.Count)<=512)ids.Add(VolumeScreen.EveryDisk);
            ids.RemoveAll(id=>recent.Any(m=>m.Reusable && m.Disk.Id==id));
            if(ids.Count==0)return false;
            Create(ids[0]);
            return ids.Count>1 && recent.Count<Limit;
        }
    }
}
