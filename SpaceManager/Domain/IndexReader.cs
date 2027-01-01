using System;
using System.IO;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;

namespace SpaceManager
{
    internal sealed class ScanPath
    {
        internal long Id,Parent,Changed,Links,Flags;
        internal int Depth;
        internal long? Bytes,Logical;
        internal string Name,Key="",Directory,Skip,Marker;
        internal bool Folder=>Directory!=null;
        internal static ScanPath From(string path,FileFact f,string name=null)=>new ScanPath{
            Name=name??(path.Length>3?Path.GetFileName(path):path),Key=f.TagKey,Directory=f.Folder?path:null,
            Bytes=f.Folder?null:(long?)f.Allocated,Logical=f.Folder?null:(long?)f.Size,
            Changed=f.Changed,Links=f.Links,Flags=f.Flags
        };
        internal void Insert(IndexSql s,long g)
        {
            // 复用已有标记索引。枚举只看文件名，结构化字段留到进入详情或画板时再读取。
            if(Marker==null && Skip==null)
                Marker=Folder?(Id==1 && Parent==0?"ref:root3":null):ReferenceReader.IndexMarker(Name);
            s.InsertEntry(g,this);
        }
    }
    // 只枚举本机已确认的卷。完整扫描走有界队列，局部复核使用同一个目录读取器。
    internal sealed partial class TreeReader
    {
        internal readonly Volume Disk;
        internal readonly string Root;
        internal readonly string Data;
        internal readonly CancellationToken Token;
        internal long Next;
        internal bool VerifyFinalPaths;
        internal bool Sequential;
        internal bool BatchMetadata;
        // 测试宿主按批观察生产者和写线程。两侧重叠，不能把分段直接相加。
        internal Action<string,long> Profile {get;set;}
        internal Func<string,IEnumerable<DiskItem>> Enumerate {get;set;}=Ntfs.Enumerate;
        private NtfsBatch metadata;
        private bool metadataOnly;
        private readonly string rootKey;
        internal TreeReader(Volume disk,string root,string data,CancellationToken token,long lastId=0)
        {
            Disk=disk;Data=data;Token=token;Next=lastId;
            Root=Ntfs.Normalize(root);
            if(!disk.Supported || !Ntfs.Inside(Root,disk.Root) || !Ntfs.SafeParents(Root,out _) ||
               Ntfs.VolumeAt(Root).Id!=Disk.Id || Ntfs.Inside(Root,Data))throw new IOException("目标卷不可核对。");
            var fact=Ntfs.Fact(Root);
            if(!fact.Folder)throw new IOException("索引范围必须为目录。");
            rootKey=fact.TagKey;
        }
        internal Volume CheckVolume()
        {
            var now=Ntfs.VolumeAt(Root);
            if(now.Id!=Disk.Id || !Ntfs.SafeParents(Root,out _) || Ntfs.Fact(Root).TagKey!=rootKey)
                throw new IOException("核对期间磁盘或根目录已被替换。");
            return now;
        }
        private static bool Expected(Exception ex)=>ex is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException or NotSupportedException;
        private static string Reason(Exception ex)=>ex is UnauthorizedAccessException || ex is Win32Exception {NativeErrorCode:5} ?
            "没有访问权限" : ex is Win32Exception { NativeErrorCode: 32 } ? "文件正被占用" :
            ex is Win32Exception { NativeErrorCode: 33 } ? "文件已锁定" : ex is PathTooLongException ? "路径过长" : "无法读取或正在变化";
        private ScanPath Inspect(DiskItem item)
        {
            var name=item.Name??Path.GetFileName(item.Path);
            string skip=null;
            if(item.Indirect)skip="链接、脱机文件或云占位";
            else if(Ntfs.Same(item.Path,Data))skip="本程序数据库";
            else if(name.Length==42 && name.StartsWith(".WSM-",StringComparison.OrdinalIgnoreCase) && name.EndsWith(".part",StringComparison.OrdinalIgnoreCase)
                    && Guid.TryParseExact(name.Substring(5,32),"N",out _))skip="本程序未提交的暂存项目";
            else if(item.Directory && Info.CI.Equals(Path.GetDirectoryName(item.Path),Disk.Root) &&
                (Info.CI.Equals(name,"$Recycle.Bin") || Info.CI.Equals(name,"System Volume Information")))skip="系统保留或回收站";
            if(skip==null)
            {
                try
                {
                    if(!VerifyFinalPaths && item.BatchFact is FileFact candidate && metadata!=null &&
                        metadata.Confirm(name,candidate))
                    {
                        Profile?.Invoke("confirmed",1);
                        var fast=ScanPath.From(item.Path,candidate,name);
                        if(!metadataOnly)fast.Marker=ReadMarker(item.Path,candidate);
                        return fast;
                    }
                    using var handle = Ntfs.Open(item.Path);
                    if (VerifyFinalPaths && !Ntfs.Same(Ntfs.FinalName(handle),item.Path))
                        throw new IOException("受限位置最终路径不符。");
                    var f=Ntfs.Fact(handle,item.Path);
                    if(f.Folder!=item.Directory)throw new IOException();
                    var row=ScanPath.From(item.Path,f,name);
                    if(!metadataOnly && !f.Folder)row.Marker=ReadMarker(item.Path,f);
                    return row;
                }
                catch(Exception ex) when(Expected(ex)){skip=Reason(ex);}
            }
            return new ScanPath{Name=name,Flags=item.Flags,Directory=item.Directory?item.Path:null,Skip=skip};
        }
        private static partial string ReadMarker(string path,FileFact fact);
        // 只在同一目录内并行读取属性。顺序编号、归属和 SQLite 写入仍由单个线程依次完成。
        // 增量按上次的直接成员数判断是否值得分批。严格路径核验始终逐项执行。
        private const int MinParallelRows=48;
        // 小范围增量仍复用 NTFS 目录页。避免为几十条记录同时启动任务和并行循环。
        internal const int ParallelRefreshRows=160;
        private sealed class Batch
        {
            internal readonly DiskItem[] Files=new DiskItem[256];
            internal readonly ScanPath[] Results=new ScanPath[256];
            internal readonly ParallelOptions Options;
            internal Batch(CancellationToken stop,int degree)
            {
                Options=new ParallelOptions{CancellationToken=stop,MaxDegreeOfParallelism=degree};
            }
            private bool SingleConfirmation(TreeReader reader,int count)
            {
                if(reader.refreshing!=0 && count<ParallelRefreshRows)return true;
                // Win11 上同一目录句柄的密集相对查询会互等。只对完整预读的普通项
                // 依次确认，仍逐项执行 Confirm 和必要的句柄回退。读取旧索引可继续重叠。
                if(reader.metadata==null || !OperatingSystem.IsWindowsVersionAtLeast(10,0,22000))return false;
                for(int i=0;i<count;i++)if(!Files[i].BatchFact.HasValue)return false;
                return true;
            }
            internal void Inspect(int count,TreeReader reader,ScanPath parent)
            {
                var stop=Options.CancellationToken;
                stop.ThrowIfCancellationRequested();
                reader.CheckRefresh();
                long started=reader.Profile==null?0:Stopwatch.GetTimestamp();
                bool group=count>=MinParallelRows && Options.MaxDegreeOfParallelism>1 && !reader.VerifyFinalPaths;
                if(group && Ntfs.TryTag(parent.Directory)!=parent.Key)
                    throw new IOException("读取期间目录身份发生变化。");
                if(group && !SingleConfirmation(reader,count))
                {
                    try
                    {
                        Parallel.For(0,count,Options,i=>Results[i]=reader.Inspect(Files[i]));
                    }
                    catch(AggregateException error)when(error.Flatten().InnerExceptions.All(Expected))
                    {throw new IOException("部分目录属性无法读取。",error);}
                }
                else for(int i=0;i<count;i++)
                {
                    stop.ThrowIfCancellationRequested();
                    Results[i]=reader.Inspect(Files[i]);
                }
                reader.Profile?.Invoke("metadata",Stopwatch.GetTimestamp()-started);
                for(int i=0;i<count;i++)
                {
                    var row=Results[i];
                    row.Id=++reader.Next;row.Parent=parent.Id;row.Depth=parent.Depth+1;
                }
            }
        }
        internal sealed class SupersededException:Exception { }
        internal EarlyMembers Prefetch;
        internal Func<bool> Superseded;
        private void CheckRefresh()
        {
            if((Early is { } read && !read.Owner.Current(read)) || Superseded?.Invoke()==true)
                throw new SupersededException();
        }

        // 仅覆盖提前核对票据上的一个目录。后台不接触数据库，不写入或确认事件。
        // 在同一写队列持久化待办、检查旧代和规则时并行核实每个成员。
        internal sealed class EarlyMembers : IDisposable
        {
            private readonly CancellationTokenSource stop;
            private readonly Task<List<ScanPath>> job;
            private readonly TaskCompletionSource<List<ScanPath>> ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
            // 至少先核完五批。仅将末尾约二到六批的核验与未提交的归属、汇总重叠。
            private const int Lead=5*256,MinTail=2*256,MaxTail=6*256;
            private int confirmed;
            private List<ScanPath> preview;
            internal bool AwaitingVerification=>preview!=null;
            private long directoryTime;
            private readonly ChangeFeed.EarlyRead ticket;
            private readonly ScanPath parent;
            private readonly int count;
            private readonly string data;
            private readonly long generation,revision;

            internal EarlyMembers(Volume disk,string data,ScanPath folder,int previous,ChangeFeed.EarlyRead read,CancellationToken token)
            {
                ticket=read;
                this.data=data;
                generation=disk.Generation;
                revision=disk.Revision;
                parent=folder;
                count=previous;
                stop=CancellationTokenSource.CreateLinkedTokenSource(token);
                var ct=stop.Token;
                job=Task.Run(()=>
                {
                    ct.ThrowIfCancellationRequested();
                    if(!read.Owner.Current(read))throw new SupersededException();
                    var scan=new TreeReader(disk,read.Owner.Root,data,ct){Early=read};
                    var rows=new List<ScanPath>(previous);
                    long start=Stopwatch.GetTimestamp();
                    bool offered=false;
                    foreach(var row in scan.Children(folder,previous))
                    {
                        if(rows.Count>=NtfsBatch.RefreshLimit)throw new SupersededException();
                        rows.Add(row);
                        if(offered || (rows.Count&255)!=0 || rows.Count<Lead ||
                            previous-rows.Count is <MinTail or >MaxTail-256 ||
                            Stopwatch.GetElapsedTime(start).TotalMilliseconds<ChangeFeed.QuietMs ||
                            scan.metadata?.Members is not { } all || all.Count-rows.Count is <MinTail or >MaxTail)continue;
                        offered=true;
                        // 仅提出普通文件行。前段已经完全验证，末段每个文件仍由原枚举逐项核实。
                        var plan=new List<ScanPath>(all.Count);
                        plan.AddRange(rows);
                        for(int i=rows.Count;i<all.Count;i++)
                        {
                            ct.ThrowIfCancellationRequested();
                            var item=all[i];
                            if(item.BatchFact is not FileFact fact || item.Indirect || item.Directory ||
                                Ntfs.Same(item.Path,data) || item.Name.StartsWith(".WSM-",StringComparison.OrdinalIgnoreCase) ||
                                item.Name.Equals("rail_game_identify.json",StringComparison.OrdinalIgnoreCase))break;
                            var next=ScanPath.From(item.Path,fact,item.Name);
                            next.Parent=folder.Id;
                            next.Depth=folder.Depth+1;
                            plan.Add(next);
                        }
                        if(plan.Count==all.Count)
                        {
                            confirmed=rows.Count;
                            ready.TrySetResult(plan);
                        }
                    }
                    scan.CheckVolume();
                    return rows;
                },ct);
            }

            // 目录预读没有链接数和有效权限。必须取得真实检查结果，不能仅靠大小和时间确认。
            internal static bool SameFile(ScanPath a,ScanPath b)=>!a.Folder && !b.Folder && a.Skip==null && b.Skip==null &&
                a.Links==1 && !string.IsNullOrEmpty(a.Key) &&
                a.Name==b.Name && a.Key==b.Key && a.Flags==b.Flags && a.Changed==b.Changed && a.Marker==b.Marker &&
                a.Links==b.Links && a.Bytes==b.Bytes && a.Logical==b.Logical && a.Parent==b.Parent && a.Depth==b.Depth;

            private List<ScanPath> Finish(CancellationToken token)
            {
                try{return job.GetAwaiter().GetResult();}
                catch(OperationCanceledException)when(token.IsCancellationRequested){throw new OperationCanceledException(token);}
            }

            // 在事务接触发布记录前等待并核对全部结果。过期、拒绝访问或硬链接变化都会回滚。
            internal bool Verify(CancellationToken token)
            {
                if(preview==null)return true;
                List<ScanPath> rows;
                try{rows=Finish(token);}
                catch(SupersededException){token.ThrowIfCancellationRequested();return false;}
                token.ThrowIfCancellationRequested();
                if(!ticket.Owner.Current(ticket) || rows.Count!=preview.Count)return false;
                for(int i=confirmed;i<rows.Count;i++)if(!SameFile(rows[i],preview[i]))return false;
                var fact=Ntfs.Fact(parent.Directory);
                return fact.TagKey==parent.Key && fact.Changed==directoryTime;
            }

            internal List<ScanPath> Take(TreeReader reader,ScanPath dir,int previous,Func<ScanPath,bool> unchanged)
            {
                reader.Token.ThrowIfCancellationRequested();
                if(!ReferenceEquals(ticket,reader.Early) || count!=previous || reader.Sequential || reader.VerifyFinalPaths ||
                    reader.Disk.Id!=ticket.Owner.Volume || reader.Disk.Generation!=generation || reader.Disk.Revision!=revision ||
                    !Ntfs.Same(reader.Root,ticket.Owner.Root) || !Ntfs.Same(reader.Data,data) ||
                    dir.Id!=parent.Id || dir.Key!=parent.Key || dir.Depth!=parent.Depth ||
                    !Ntfs.Same(dir.Directory,parent.Directory) || !ticket.Owner.Current(ticket))
                    throw new SupersededException();
                List<ScanPath> result=null;
                if(!job.IsCompleted && Task.WhenAny(job,ready.Task).GetAwaiter().GetResult()==ready.Task)
                {
                    var plan=ready.Task.GetAwaiter().GetResult();
                    // 末段只允许与已提交内容逐字段相同的行。不得使用未核实的新增或变化信息。
                    var names=new HashSet<string>(plan.Count,StringComparer.Ordinal);
                    if(plan.All(x=>names.Add(x.Name)) && plan.Skip(confirmed).All(unchanged))
                    {
                        var fact=Ntfs.Fact(dir.Directory);
                        if(fact.TagKey!=dir.Key)throw new SupersededException();
                        directoryTime=fact.Changed;
                        preview=result=plan;
                    }
                }
                result??=Finish(reader.Token);
                reader.Token.ThrowIfCancellationRequested();
                if(!ticket.Owner.Current(ticket))throw new SupersededException();
                // 只有事务内的编号起点有效。沿用枚举顺序，后续新增子树从最后一项之后开始。
                foreach(var row in result)row.Id=++reader.Next;
                return result;
            }

            public void Dispose()
            {
                if(!job.IsCompleted)stop.Cancel();
                try{job.GetAwaiter().GetResult();}
                catch(Exception)when(job.IsCanceled || job.IsFaulted){/* 未采纳的预读不覆盖主任务结果。 */}
                finally{stop.Dispose();}
            }
        }
        internal ChangeFeed.EarlyRead Early;
        private Batch refreshBatch;
        private NtfsBatch refreshPages;
        private int refreshing;
        internal bool CanBatchRefresh(int count)=>count>=MinParallelRows && Parallelism>1;
        internal IEnumerable<ScanPath> Children(ScanPath folder,int previousCount=0)=>Children(folder,previousCount,Token);
        internal IEnumerable<ScanPath> Children(ScanPath folder,int previousCount,CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            CheckRefresh();
            // 读取器逐层独占。交接给另一任务时也必须完整结束上一层，才可复用批次和父目录页。
            if(metadata!=null || Interlocked.Exchange(ref refreshing,1)!=0)
                throw new InvalidOperationException("上一个目录仍在核对。");
            Batch batch=null;
            try
            {
                if(CanBatchRefresh(previousCount))
                {
                    batch=refreshBatch??=new Batch(Token,Parallelism);
                    batch.Options.CancellationToken=stop;
                    // 超过预读上限、权限或身份核对不满足时仍逐项读取。
                    if(previousCount<NtfsBatch.RefreshLimit && Disk.Supported)
                        metadata=refreshPages??=new NtfsBatch();
                }
                foreach(var row in Children(folder,batch,stop))yield return row;
            }
            finally
            {
                metadata?.EndRefresh();
                metadata=null;
                if(batch!=null)
                {
                    batch.Options.CancellationToken=Token;
                    Array.Clear(batch.Files);
                    Array.Clear(batch.Results);
                }
                Volatile.Write(ref refreshing,0);
            }
        }
        private IEnumerable<ScanPath> Children(ScanPath folder,Batch batch,CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            if(!Ntfs.SafeParents(folder.Directory,out _))
                throw new IOException("目录边界已变化。");
            IEnumerable<DiskItem> items;
            if(metadata==null || VerifyFinalPaths || !metadata.TryRead(folder.Directory,folder.Key,stop,out items))
            {
                if(Ntfs.TryTag(folder.Directory)!=folder.Key)throw new IOException("目录边界已变化。");
                items=Enumerate(folder.Directory);
            }
            int count=0,serial=0;
            foreach(var item in items)
            {
                stop.ThrowIfCancellationRequested();
                if(batch!=null)
                {
                    batch.Files[count++]=item;
                    if(count<batch.Files.Length)continue;
                    batch.Inspect(count,this,folder);
                    for(int i=0;i<count;i++)
                    {
                        stop.ThrowIfCancellationRequested();
                        yield return batch.Results[i];
                    }
                    count=0;
                    continue;
                }
                if((serial++&63)==0)CheckRefresh();
                var row=Inspect(item);
                stop.ThrowIfCancellationRequested();
                row.Id=++Next;row.Parent=folder.Id;row.Depth=folder.Depth+1;
                yield return row;
            }
            if(count!=0)
            {
                batch.Inspect(count,this,folder);
                for(int i=0;i<count;i++)
                {
                    stop.ThrowIfCancellationRequested();
                    yield return batch.Results[i];
                }
            }
            stop.ThrowIfCancellationRequested();
            if(Ntfs.TryTag(folder.Directory)!=folder.Key)throw new IOException("枚举期间目录已变化。");
        }
        // 元数据读取与 SQLite 写入并行。同目录的请求过多时会相互等待，限制 CPU 和同时打开的句柄。
        internal int Parallelism=>Sequential || Disk.Removable || VerifyFinalPaths?1:Math.Max(1,Math.Min(2,Environment.ProcessorCount/3));
        internal void Walk(Action<ScanPath> accept,CancellationToken stop,int? workers=null)
        {
            int count=workers??Parallelism;
            if(count<1 || count>4)throw new ArgumentOutOfRangeException(nameof(workers));
            var batch=count>1?new Batch(stop,count):null;
            var top=ScanPath.From(Root,Ntfs.Fact(Root));
            top.Id=++Next;accept(top);
            var todo=new Stack<ScanPath>();
            todo.Push(top);
            while(todo.Count>0)
            {
                stop.ThrowIfCancellationRequested();
                var parent=todo.Pop();
                try
                {
                    foreach(var item in Children(parent,batch,stop))
                    {
                        stop.ThrowIfCancellationRequested();
                        accept(item);
                        if(item.Folder && item.Skip==null)todo.Push(item);
                    }
                }
                catch(Exception ex) when(Expected(ex) && parent!=top)
                {
                    // 不修改已经入队的对象，避免在写线程之前发布半更新的状态。
                    accept(new ScanPath{Id=parent.Id,Skip=Reason(ex)});
                }
            }
        }
        // 只测枚举与属性核对。不开数据库，不读游戏标记，不向调用者返回名称或文件身份。
        internal (long Files,long Folders,long Skipped) CountMetadata(Action<long> progress=null)
        {
            if(metadataOnly || metadata!=null || refreshing!=0 || Next!=0)throw new InvalidOperationException();
            long files=0,folders=0,skipped=0;
            metadataOnly=true;
            try
            {
                if(BatchMetadata && !Sequential && !VerifyFinalPaths)metadata=new NtfsBatch{Profile=Profile};
                Walk(row=>
                {
                    if(row.Marker!=null)throw new InvalidOperationException();
                    if(row.Skip!=null)skipped++;
                    else if(row.Folder)folders++;
                    else files++;
                    long n=files+folders+skipped;
                    if((n&4095)==0)progress?.Invoke(n);
                },Token);
                Token.ThrowIfCancellationRequested();
                CheckVolume();
                return (files,folders,skipped);
            }
            finally{metadata?.Dispose();metadata=null;metadataOnly=false;}
        }

        internal void Populate(IndexSql db,long g,IProgress<ProgressInfo> progress)
        {
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(Token);
            using var queue=new BlockingCollection<ScanPath[]>(5);
            var producer=Task.Run(()=>
            {
                try
                {
                    // 提前交给单写线程第一批，后续仍批量写入并沿用同一提交阈值。
                    var rows=new List<ScanPath>(2048);
                    int sendAt=BatchMetadata || Sequential?256:2048;
                    if(BatchMetadata && !Sequential && !VerifyFinalPaths)metadata=new NtfsBatch{Profile=Profile};
                    Walk(row=>{
                        rows.Add(row);
                        if(rows.Count<sendAt)return;
                        sendAt=2048;
                        queue.Add(rows.ToArray(),linked.Token);rows.Clear();
                    },linked.Token);
                    if(rows.Count>0)queue.Add(rows.ToArray(),linked.Token);
                }
                finally{metadata?.Dispose();metadata=null;queue.CompleteAdding();}
            });
            var timer=Stopwatch.StartNew();
            var space=Stopwatch.StartNew();
            long files=0,bytes=0,skipped=0;
            void Report()=>progress?.Report(new ProgressInfo{Step=IndexStep.Attributes,Stage="建立文件索引",Detail=Disk.Name+"  ·  正在读取属性，尚未去重",Count=files,Bytes=bytes,Skipped=skipped});
            int pending=0;
            var flush=Stopwatch.StartNew();
            try
            {
                while(!queue.IsCompleted)
                {
                    int wait=pending==0?Timeout.Infinite:(int)Math.Max(0L,480-flush.ElapsedMilliseconds);
                    long queued=Profile==null?0:Stopwatch.GetTimestamp();
                    if(!queue.TryTake(out var rows,wait,Token))
                    {
                        if(pending>0){db.Commit();pending=0;}
                        continue;
                    }
                    Profile?.Invoke("queue",Stopwatch.GetTimestamp()-queued);
                    if(space.Elapsed.TotalSeconds>1.5)
                    {
                        FileIndex.CheckStorage(Data);
                        space.Restart();
                    }
                    long started=Profile==null?0:Stopwatch.GetTimestamp();
                    if(pending==0){db.Begin();flush.Restart();}
                    foreach(var row in rows)
                    {
                        if(row.Skip!=null)skipped++;
                        if(row.Name==null)db.Exec("UPDATE entry SET skip=$2 WHERE g=$0 AND n=$1",g,row.Id,row.Skip);
                        else
                        {
                            row.Insert(db,g);
                            if(row.Bytes!=null){files++;bytes+=row.Bytes.Value;}
                        }
                    }
                    Profile?.Invoke("insert",Stopwatch.GetTimestamp()-started);
                    // 生产者仍以小块交接。仅未发布的新一代合并写事务，限制日志重复改写与锁定时间。
                    pending+=rows.Length;
                    if(pending>=16384 || flush.ElapsedMilliseconds>=480)
                    {
                        db.Commit();
                        pending=0;
                    }
                    if(timer.ElapsedMilliseconds>=220)
                    {
                        Report();
                        timer.Restart();
                    }
                }
                producer.GetAwaiter().GetResult();
                Token.ThrowIfCancellationRequested();
                if(pending>0)db.Commit();
                Report();
            }
            finally
            {
                linked.Cancel();
                try{producer.GetAwaiter().GetResult();}catch{ /* 前一异常或取消优先 */ }
            }
        }
    }
}
