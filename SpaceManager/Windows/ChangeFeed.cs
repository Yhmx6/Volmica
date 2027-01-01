using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SpaceManager
{
    // 监听回调只产生待核对范围。事件可能重复或乱序，最终状态始终重新枚举。
    internal sealed class ChangeFeed:IDisposable
    {
        private readonly object gate=new object();
        private readonly string ignore;
        internal readonly string Root,Volume;
        private FileSystemWatcher watcher;
        // 连续写入保留 30 秒上限。安静后留出枚举、事务和显示时间。
        internal const int QuietMs = 120, MaxWaitMs = 30000;
        internal const int BatchIntervalMs = 900;
        // 单次保存或同卷移动常通知两个目录及其共同上级。短序列可尽快跟上，
        // 仅在所有目录都已安静时启用。持续写入和积压仍按原卷级速率合并。
        internal const int QuickIntervalMs=220,QuickLimit=4,ResetAfterMs=4000;
        private int quickBatches;
        private bool offered;
        internal sealed record EarlyRead(ChangeFeed Owner,string Folder,long Version,long Epoch);
        private long lastBatch;
        private long nextBatch;
        internal event Action FirstPending;
        private readonly Func<long> clock;
        private long sequence;
        private readonly Dictionary<string, (long First, long Last, long Version)> pending =
            new Dictionary<string, (long, long, long)>(Info.CI);
        private long lost, retryAt;
        private int failures;
        internal int Count { get { lock (gate) return pending.Count; } }
        internal bool Listening { get { lock (gate) return !disposed && watcher?.EnableRaisingEvents == true; } }
        private bool disposed,continuous;
        private const int MaxFolders=2048;
        internal ChangeFeed(Volume v,string ignore,string testRoot=null,Func<long> monotonic=null)
        {
            Root=testRoot??v.Root;Volume=v.Id;this.ignore=ignore;
            clock = monotonic ?? LocalProgram.GetTickCount64;
            if(!v.Supported)return;
            try
            {
                if(Ntfs.VolumeAt(Root).Id!=v.Id || !Ntfs.SafeParents(Root,out _))return;
                watcher=new FileSystemWatcher(Root){
                    IncludeSubdirectories=true,InternalBufferSize=32768,
                    NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.Size|NotifyFilters.LastWrite|NotifyFilters.Attributes
                };
                watcher.Changed+=Changed;watcher.Deleted+=Changed;watcher.Created+=Changed;
                watcher.Renamed+=(s,e)=>{Queue(e.OldFullPath);Queue(e.FullPath);};
                watcher.Error+=(s,e)=>Lost();
                watcher.EnableRaisingEvents=true;
            }
            catch {watcher?.Dispose();watcher=null;}
        }
        internal long Epoch {get{lock(gate)return lost;}}
        internal bool Reliable {get{lock(gate)return !disposed && continuous && watcher?.EnableRaisingEvents==true;}}
        internal bool HasPending {get{lock(gate)return pending.Count>0;}}
        internal void Acknowledge(long epoch)
        {
            lock (gate) { if (epoch == lost && !disposed) continuous = true; failures = 0; retryAt = 0; }
        }
        internal void Lost()
        {
            // 可能已丢失部分事件。留下已知范围，缺口必须由日志或人工补扫消除。
            lock (gate) { continuous = false; lost++; }
        }
        private void Changed(object sender,FileSystemEventArgs e)=>Queue(e.FullPath);
        internal void Queue(string path)
        {
            if(string.IsNullOrEmpty(path)||Ntfs.Inside(path,ignore) || !Ntfs.Under(path,Root))return;
            try
            {
                var parent=Path.GetDirectoryName(path);
                if(!Ntfs.Inside(parent,Root))return;
                Action notify=null;
                lock(gate)
                {
                    if(disposed)return;
                    if(pending.Count==0){offered=false;notify=FirstPending;}
                    else if(!offered && pending.Count==1 && pending.ContainsKey(Root) &&
                        !Ntfs.Same(parent,Root) && Ntfs.Same(Path.GetDirectoryName(parent),Root))
                        notify=FirstPending;
                    long now = clock();
                    if (pending.TryGetValue(parent, out var times))
                        pending[parent] = (times.First, now, ++sequence);
                    else if (pending.Count < MaxFolders)
                        pending.Add(parent, (now, now, ++sequence));
                    else if (continuous) Lost();
                    else { lost++; }
                }
                // 从空到有或卷根先到后补入直接子目录时唤醒。锁外通知，不向界面传递路径。
                notify?.Invoke();
            }
            catch {Lost();}
        }
        internal void Requeue(IEnumerable<string> directories)
        {
            lock (gate)
            {
                if (disposed) return;
                long now = clock();
                failures = Math.Min(failures + 1, 5);
                retryAt = now + Math.Min(300000, 15000 << failures - 1);
                foreach (var folder in directories)
                {
                    if (!Ntfs.Inside(folder, Root) || Ntfs.Inside(folder, ignore) || pending.ContainsKey(folder)) continue;
                    if (pending.Count >= MaxFolders) { Lost(); break; }
                    pending.Add(folder, (now, now, ++sequence));
                }
            }
        }
        // 全量扫描借阅当前事件。相同毫秒内同一目录也可能再次写入，不能靠时间戳确认。
        internal Dictionary<string,long> Capture()
        {
            lock(gate) return pending.ToDictionary(x=>x.Key,x=>x.Value.Version,Info.CI);
        }
        internal long PendingVersion(string folder,bool quietOnly=false)
        {
            lock(gate)
            {
                if(!pending.TryGetValue(folder,out var item))return 0;
                if(quietOnly)
                {
                    long now=clock();
                    if(now<retryAt || now-item.Last<QuietMs)return 0;
                }
                return item.Version;
            }
        }
        internal void Confirm(Dictionary<string,long> batch)
        {
            lock(gate)
                foreach(var item in batch)
                    if(pending.TryGetValue(item.Key,out var current) && current.Version==item.Value)
                        pending.Remove(item.Key);
        }
        internal void Completed()
        {
            lock (gate) { failures = 0; retryAt = 0; }
        }
        // 一次增删可能先报告成员，再单独报告父目录时间。共同根下至多三个
        // 直接相连的目录一起等到安静。只推迟一小段时间，不消费或改写事件版本。
        // 相互独立的目录、持续写入造成的长间隔和最长等待仍按各目录处理。
        private long PublicationFloor()
        {
            if(pending.Count is <2 or >3)return nextBatch;
            long earliest=long.MaxValue,latest=long.MinValue;
            int joined=0;
            foreach(var item in pending)
            {
                string parent=Path.GetDirectoryName(item.Key);
                if(parent!=null && pending.ContainsKey(parent))joined++;
                earliest=Math.Min(earliest,item.Value.Last);
                latest=Math.Max(latest,item.Value.Last);
            }
            // 允许两个相邻的时钟读数横跨一个 Windows 计时刻度。
            return joined==pending.Count-1 && latest-earliest<=QuietMs+16
                ?Math.Max(nextBatch,latest+QuietMs):nextBatch;
        }
        // 只计算下次检查时间，不消费队列。真正提交仍经过 TakeForPublication 的全部条件。
        internal int DelayUntilCheck(int ceiling)
        {
            lock(gate)
            {
                if(disposed || pending.Count==0)return ceiling;
                long now=clock(),due=now+ceiling;
                long floor=PublicationFloor();
                foreach(var times in pending.Values)
                {
                    long quiet=Math.Max(floor,times.Last+QuietMs);
                    due=Math.Min(due,Math.Min(quiet,times.First+MaxWaitMs));
                }
                return (int)Math.Clamp(Math.Max(due,retryAt)-now,0L,ceiling);
            }
        }
        // 只在一次短写入刚开始时尝试一次。候选不是派发，不消费版本、退避或快速批次。
        internal EarlyRead OfferEarlyRead()
        {
            lock(gate)
            {
                if(offered || disposed || !continuous || failures!=0 || pending.Count is 0 or >2)return null;
                long now=clock();
                if(nextBatch-now>QuickIntervalMs || quickBatches>=QuickLimit && now-lastBatch<ResetAfterMs)return null;
                var item=pending.Count==1?pending.First():pending.MaxBy(x=>x.Key.Length);
                if(Ntfs.Same(item.Key,Root) || now-item.Value.First>=QuietMs ||
                    pending.Count==2 && !pending.ContainsKey(Path.GetDirectoryName(item.Key)))return null;
                offered=true;
                return new EarlyRead(this,item.Key,item.Value.Version,lost);
            }
        }
        internal bool Current(EarlyRead read)
        {
            lock(gate)return read.Owner==this && !disposed && continuous && lost==read.Epoch && failures==0 &&
                pending.TryGetValue(read.Folder,out var item) && item.Version==read.Version;
        }
        // 读完再经过正常派发门槛。没有签收权时，调用者回滚尚未提交的事务。
        internal bool ClaimEarlyRead(EarlyRead read,Dictionary<string,long> reviewed=null)
        {
            lock(gate)
            {
                if(!Current(read) || pending.Count>2)return false;
                if(pending.Count==2)
                {
                    string parent=Path.GetDirectoryName(read.Folder);
                    if(!pending.TryGetValue(parent,out var item) || reviewed==null ||
                        !reviewed.TryGetValue(parent,out long seen) || seen!=item.Version)return false;
                }
                long now=clock();
                long due=Math.Max(PublicationFloor(),pending.Values.Max(x=>x.Last)+QuietMs);
                if(now<due || now<retryAt)return false;
                // 正常批次从派发算间隔，提前读也从满足派发条件时算。最多抵扣一个静默窗口。
                RecordBatch(Math.Max(now-QuietMs,due),pending.Count,pending.Count);
                return true;
            }
        }
        // 普通监听批次可能在排队、枚举或提交前被同目录的新写入赶上。
        // 只保护短批次。持续写入到达原来的最长等待后继续推进，后续版本仍由 Confirm 区分。
        internal bool Superseded(string directory,long version)
        {
            lock(gate)return pending.TryGetValue(directory,out var item) && item.Version!=version &&
                clock()-item.First<MaxWaitMs;
        }
        internal bool CanPublish(Dictionary<string,long> observed)
        {
            lock(gate)
            {
                long now=clock();
                foreach(var pair in observed)
                    if(pending.TryGetValue(pair.Key,out var item) && now-item.First<MaxWaitMs &&
                        (item.Version!=pair.Value || now-item.Last<QuietMs))return false;
                return !disposed;
            }
        }
        private void RecordBatch(long start,int count,int ready)
        {
            if(start-lastBatch>=ResetAfterMs)quickBatches=0;
            bool quick=count<=3 && ready==count && failures==0 && quickBatches<QuickLimit;
            if(quick)quickBatches++;
            lastBatch=start;
            nextBatch=start+(quick?QuickIntervalMs:BatchIntervalMs);
        }
        // 不同目录错峰写入时，将同一卷上已安静的目录一起交给索引。
        // 用户刷新、操作完成和 30 秒内仍在写入的热点目录不受额外间隔影响。
        internal string[] TakeForPublication(bool consume=true)
        {
            lock(gate)
            {
                if(disposed || pending.Count==0)return Array.Empty<string>();
                long now=clock();
                if(now<PublicationFloor() && !pending.Values.Any(x=>now-x.First>=MaxWaitMs))
                    return Array.Empty<string>();
                int count=pending.Count;
                var ready=Take(false,consume);
                if(ready.Length>0)RecordBatch(now,count,ready.Length);
                return ready;
            }
        }
        internal string[] Take(bool immediate,bool consume=true)
        {
            lock (gate)
            {
                if (disposed || pending.Count == 0) return Array.Empty<string>();
                long now = clock();
                if (!immediate && now < retryAt) return Array.Empty<string>();
                var due = pending.Where(x => immediate || now - x.Value.Last >= QuietMs ||
                    now - x.Value.First >= MaxWaitMs).Select(x => x.Key).ToArray();
                if(consume)foreach (var dir in due) pending.Remove(dir);
                return due;
            }
        }
        internal string[] StopAndCapture()
        {
            string[] paths;
            lock(gate)
            {
                if(disposed)return Array.Empty<string>();
                disposed=true;
                FirstPending=null;
                paths=pending.Keys.ToArray();
                pending.Clear();
            }
            watcher?.Dispose();
            return paths;
        }
        public void Dispose()=>StopAndCapture();
    }

    // 仅尝试读取已有 NTFS 日志，不创建日志、不提权。版本、范围或权限不满足就返回 false。
    internal static partial class ChangeJournal
    {
        private const uint Query=0x000900F4,Read=0x000900BB;
        [DllImport("kernel32", CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern SafeFileHandle CreateFileW(string file,uint access,uint share,IntPtr sa,uint mode,uint flags,IntPtr template);
        [DllImport("kernel32",SetLastError=true)]
        private static extern bool DeviceIoControl(SafeFileHandle file,uint code,byte[] input,int length,[Out] byte[] output,int capacity,out int returned,IntPtr overlapped);
        private static SafeFileHandle Open(Volume v)=>CreateFileW(@"\\.\"+v.Root.Substring(0,2),0x80000000,7,IntPtr.Zero,3,0,IntPtr.Zero);
        private static bool Cursor(SafeFileHandle h,out long id,out long first,out long next)
        {
            id=first=next=0;
            var buffer=new byte[128];
            if(h.IsInvalid || !DeviceIoControl(h,Query,null,0,buffer,buffer.Length,out int count,IntPtr.Zero) || count<56)return false;
            id=BitConverter.ToInt64(buffer,0);first=Math.Max(BitConverter.ToInt64(buffer,8),BitConverter.ToInt64(buffer,24));
            next=BitConverter.ToInt64(buffer,16);return next>=first && id!=0;
        }
        internal static (long Id,long Next) Current(Volume v)
        {
            if(!v.Supported)return default;
            using var h=Open(v);
            return Cursor(h,out var id,out _,out var next)?(id,next):default;
        }
        // 少量变更按索引中原卷号与文件号定位。创建时间仍由真实目录复核，
        // 旧格式、未命中或大批量则沿用完整目录查找和后续父链验证。
        internal static void ResolveParents(IndexSql db,long generation,HashSet<ulong> folders,
            HashSet<ulong> parents,HashSet<string> checkedPaths,CancellationToken ct)
        {
            void Match(Microsoft.Data.Sqlite.SqliteDataReader r)
            {
                var key=r.GetString(0);
                if(key.Length<49 || !ulong.TryParse(key.Substring(33,16),System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture,out var frn) || !folders.Remove(frn))return;
                if(r.IsDBNull(2))
                {
                    parents.Add(frn);
                    checkedPaths.Add(r.GetString(1));
                }
                else if(r.GetString(2) is not ("系统保留或回收站" or "本程序数据库" or "链接、脱机文件或云占位"))folders.Add(frn);
            }
            if(folders.Count is >0 and <=64)
            {
                string root=db.Text("SELECT k FROM entry WHERE g=$0 AND n=1 AND folder=1",generation);
                if(root?.Length==66 && root.Substring(16,17)=="-0000000000000000")
                {
                    string volume=root.Substring(0,33);
                    foreach(var number in folders.ToArray())
                    {
                        ct.ThrowIfCancellationRequested();
                        var prefix=volume+number.ToString("X16");
                        db.Read(@"SELECT k,dir,skip FROM entry WHERE g=$0 AND k<>'' AND k>=$1 AND k<$2 AND folder=1",
                            Match,generation,prefix+"-",prefix+".");
                    }
                }
            }
            if(folders.Count!=0)
                db.Read("SELECT k,dir,skip FROM entry WHERE g=$0 AND folder=1",Match,generation);
        }
        internal static bool Replay(Volume v,FileIndex index,HashSet<string> output,CancellationToken ct,
            out (long Id,long Next)? replayed)=>Replay(v,index,output,ct,out replayed,out _);
        internal static bool Replay(Volume v,FileIndex index,HashSet<string> output,CancellationToken ct,
            out (long Id,long Next)? replayed,out string reason)
        {
            reason="没有可用的变更日志断点";
            replayed=null;
            ct.ThrowIfCancellationRequested();
            if(v.Journal==0 || v.Cursor<=0 || !v.Supported || !index.Exists || v.Generation==0)return false;
            using var h=Open(v);
            if(h.IsInvalid)
            {
                reason=Marshal.GetLastWin32Error()==5?"无权读取卷日志":"卷日志不可用";
                return false;
            }
            reason="变更日志不连续或无法核实变更范围";
            if(!Continuous(Cursor(h,out var id,out var first,out var end),id,first,end,v.Journal,v.Cursor,v.Cursor))return false;
            if(v.Cursor==end){ct.ThrowIfCancellationRequested();replayed=(id,end);return true;}
            var folders=new HashSet<ulong>();
            var created=new HashSet<ulong>();
            long cursor=v.Cursor;
            var input=new byte[40];var bytes=new byte[65536];
            var hits=new JournalHit[1024];
            BitConverter.GetBytes(uint.MaxValue).CopyTo(input,8);
            BitConverter.GetBytes(id).CopyTo(input,32);
            int calls=0;
            while(cursor<end)
            {
                ct.ThrowIfCancellationRequested();
                BitConverter.GetBytes(cursor).CopyTo(input,0);
                if(++calls>256 || !DeviceIoControl(h,Read,input,input.Length,bytes,bytes.Length,out int got,IntPtr.Zero) || got<8)return false;
                if(!Collect(bytes,got,cursor,end,hits,folders,created,ct,out long next))return false;
                cursor=next;
            }
            using var db=index.Read();
            using var cancel=db.CancelOn(ct);
            if(FileIndex.Head(db,v.Id)!=v.Generation)return false;
            var parents=new HashSet<ulong>();
            var checkedPaths=new HashSet<string>(Info.CI);
            ResolveParents(db,v.Generation,folders,parents,checkedPaths,ct);
            if(folders.Count!=0 && (v.Removable || !folders.IsSubsetOf(created) ||
                !ConfirmNewBranches(h,folders,parents,v.Cursor,end,ct)))return false;
            if(!Continuous(Cursor(h,out long latestId,out long oldest,out long latest),latestId,oldest,latest,id,v.Cursor,end))return false;
            ct.ThrowIfCancellationRequested();
            output.UnionWith(checkedPaths);
            replayed=(id,end);
            return true;
        }
    }
}
