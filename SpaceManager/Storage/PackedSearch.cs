using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SpaceManager
{
    internal sealed partial class IndexSql
    {
        // 所有读取共享一个只读事务。只排序目录，文件沿用 by_search_size 覆盖索引。
        // 聚合器逐项校验容量降序、n 升序及 NULL 顺序，遇到旧行整批回退。
        private const string FolderNames=@"SELECT vm_dirs(n,(SELECT sum(bytes) FROM roll WHERE g=e.g AND n=e.n),name,search_alias)
 FROM entry e INDEXED BY by_level WHERE e.g=$0 AND e.folder=1 AND e.n>1 AND e.skip IS NULL AND e.k<>''";
        private const int MaxBytes=32*1024*1024;
        private const string FileSet=" FROM entry INDEXED BY by_search_size WHERE g=$0 AND n>1 AND skip IS NULL AND k<>'' AND folder=0";
        private const string FileNames="SELECT vm_names(n,bytes,name,search_alias,$1)"+FileSet;
        private const string SampleNames="SELECT vm_estimate(n,bytes,name,search_alias) FROM (SELECT n,bytes,name,search_alias"+
            FileSet+" ORDER BY bytes DESC,n LIMIT 1024)";

        internal bool StreamNames {get;private set;}

        internal void EnableStreaming()
        {
            using var lease=RustKernel.AttachSearch(Db.Handle);
            // 内建函数由当前连接持有。释放托管引用，不缓存任何名称。
            StreamNames=lease!=null && !lease.IsInvalid;
        }

        // g 的顺序与 SQL 的并列顺序相同。低 48 位留给原 n，超出时整组走 SQL。
        internal const long Stride=1L<<48;
        internal RustKernel.SearchBuffer ReadNames(long generation,CancellationToken token)=>
            ReadNames(new[]{generation},token,null,out _);
        internal RustKernel.SearchBuffer ReadNames(long[] generations,CancellationToken token,string query,out bool hits,bool onlyHits=false)
        {
            hits=onlyHits;
            long generation=generations[0];
            token.ThrowIfCancellationRequested();
            var lease=RustKernel.AttachSearch(Db.Handle);
            if(lease==null)return null;
            bool keep=false;
            try
            {
                if(lease.IsInvalid)return null;
                // 先按实际编码抽取一小段。只在估算可能超预算时复核是否真有这么多行，
                // 避免把增量删除后留下的稀疏编号当成计数。估算只影响是否加速。
                string files=FileNames,folders=FolderNames,sampleSql=SampleNames;
                bool multi=generations.Length>1;
                long highest=0,largest=0;
                int main=0;
                List<string> staged=null;
                string stream=null;
                for(int i=0;i<generations.Length;i++)
                {
                    long n=Long("SELECT max(n) FROM entry WHERE g=$0",generations[i]);
                    if(multi && (n<1 || n>=Stride))return null;
                    highest+=n;
                    if(n>largest){largest=n;main=i;}
                }
                if(multi)
                {
                    // 仅拼入已核过的正整数代号和固定偏移，用户词始终通过参数绑定。
                    var parts=new List<string>();
                    var dirs=new List<string>();
                    // 较小的卷可以与所有目录一起交给现有的限额排序器。用编号上界
                    // 保守估算，按词预筛时预留 32 字节，整名时 64 字节。内核逐条核对实际容量。
                    bool stage=highest-largest<=8*1024*1024/(onlyHits?32:64) &&
                        (onlyHits || Long("SELECT 1 FROM pragma_function_list WHERE name='vm_side' AND narg=4 LIMIT 1")!=0);
                    if(stage)staged=new();
                    for(int i=0;i<generations.Length;i++)
                    {
                        string g=generations[i].ToString(System.Globalization.CultureInfo.InvariantCulture);
                        string id=i==0?"n":"n+"+(i*Stride).ToString(System.Globalization.CultureInfo.InvariantCulture);
                        string scan=FileSet.Replace("$0",g);
                        parts.Add("SELECT "+id+" AS packed,bytes,g,n,name,search_alias"+scan);
                        if(stage)
                        {
                            if(i==main)stream="SELECT vm_names("+id+",bytes,name,search_alias,$1)"+scan;
                            else staged.Add((onlyHits?"SELECT vm_side_hits("+id+",bytes,name,search_alias,$1)":
                                "SELECT vm_side("+id+",bytes,name,search_alias)")+scan);
                        }
                        dirs.Add("SELECT "+id+" AS packed,(SELECT sum(bytes) FROM roll WHERE g=e.g AND n=e.n) amount,name,search_alias"+
                            " FROM entry e INDEXED BY by_level WHERE e.g="+g+" AND e.folder=1 AND e.n>1 AND e.skip IS NULL AND e.k<>''");
                    }
                    string merge=string.Join(" UNION ALL ",parts)+" ORDER BY bytes DESC,g,n";
                    files="SELECT vm_names(packed,bytes,name,search_alias,$1) FROM ("+merge+")";
                    folders="SELECT vm_dirs(packed,amount,name,search_alias) FROM ("+string.Join(" UNION ALL ",dirs)+")";
                    sampleSql="SELECT vm_estimate(packed,bytes,name,search_alias) FROM ("+merge+" LIMIT 1024)";
                }
                long sample=onlyHits?4:Aggregate(sampleSql);
                if(sample<4)return null;
                long capacityRows=MaxBytes*1024L/sample;
                if(!onlyHits && highest>capacityRows)
                {
                    long remaining=capacityRows;
                    foreach(long g in generations)
                    {
                        if(Long("SELECT 1 FROM entry INDEXED BY by_parent WHERE g=$0 LIMIT 1 OFFSET $1",g,remaining)!=0)
                        {
                            hits=true;
                            break;
                        }
                        remaining-=Long("SELECT count(*) FROM entry INDEXED BY by_parent WHERE g=$0",g);
                    }
                }
                if(hits && query==null)return null;
                // 只让主卷沿覆盖索引直接流入。旁侧数据过长时暂存器拒绝整批，
                // 回到原有的 SQL 归并。取消和内核内部失败绝不能重试。
                // 单词快照在目录和小卷进入排序器前就筛选，只保留编号及排序键。
                if(onlyHits)folders=folders.Replace("vm_dirs(","vm_dir_hits(").Replace("name,search_alias)","name,search_alias,$1)");
                string filter=onlyHits?query:null;
                Phase?.Invoke("search-folders");
                if(Aggregate(folders,filter)!=1)return null;
                Phase?.Invoke("search-files");
                if((!hits || onlyHits) && staged!=null && sample<=40*1024)
                {
                    bool ready=true;
                    foreach(var segment in staged)
                    {
                        long sorted=Aggregate(segment,filter);
                        if(sorted==1)continue;
                        if(sorted!=-1 || Aggregate(folders,filter)!=1)return null;
                        ready=false;
                        break;
                    }
                    Phase?.Invoke(ready?"search-side-ready":"search-side-refused");
                    if(ready)files=stream;
                }
                long estimate=highest>0 && highest<=capacityRows?Math.Min(MaxBytes,highest*sample/1024+262144):0;
                long summary=hits?Aggregate(files.Replace("vm_names(","vm_hits("),query):Aggregate(files,estimate);
                int capacity=unchecked((int)summary),rows=(int)(summary>>32);
                if(capacity is <4 or >MaxBytes || rows<0 || rows>capacity/3 || hits && capacity>MaxBytes/4)
                {
                    StreamNames=hits;
                    return null;
                }
                lease.Account(capacity,rows);
                keep=true;
                return lease;
            }
            catch(Microsoft.Data.Sqlite.SqliteException e)when(!token.IsCancellationRequested && e.SqliteErrorCode is 1 or 18 or 20)
            {
                // 针对可选函数不可用、超长值或类型不符，仍执行原查询。
                // 忙等待、I/O、取消和数据库损坏由原来的错误处理路径报告。
                return null;
            }
            finally{if(!keep)lease.Dispose();}

            long Aggregate(string sql,object hint=null)
            {
                var result=hint!=null?Long(sql,generation,hint):Long(sql,generation);
                token.ThrowIfCancellationRequested();
                if(result==-3)RustKernel.DisableSearch();
                return result;
            }
        }
    }

    internal sealed partial class FileIndex
    {
        private sealed record SearchStamp(string Versions,FileKey Key,
            long Created,long Changed,long Modified,long Size);
        private const int SearchLifetimeMs=60000;
        private sealed class NameCache
        {
            internal readonly long Until=Environment.TickCount64+SearchLifetimeMs;
            internal SearchStamp Stamp;
            internal RustKernel.SearchBuffer Data;
            internal Timer Expiry;
            internal string Query;
        }
        // 每个索引串行读。所有卷共用预算，进程内不同索引也不能分别占满。
        private const int Budget=32*1024*1024;
        private static readonly object cacheGate=new object();
        private static int reserved;
        private readonly List<NameCache> names=new List<NameCache>();
        private int searchEpoch;

        // SQL 只保留最近一个词的总数与两段编号（合计最多 512 项、8 KiB）。
        // 目录、文件名、路径、归属和应用每次重读，隐私视图与旧字段不参与复用。
        private sealed record SqlRange(long Start,(long Generation,long Id)[] Keys)
        {
            internal bool Covers(long start,int count)=>start>=Start && start-Start+count<=Keys.Length;
        }

        private sealed record SqlPage(SearchStamp Stamp,string Key,long Rows,SqlRange Initial,SqlRange Recent=null)
        {
            internal readonly long Until=Environment.TickCount64+SearchLifetimeMs;

            internal SqlRange Find(long start,int count)=>
                Initial?.Covers(start,count)==true?Initial:Recent?.Covers(start,count)==true?Recent:null;
        }
        private SqlPage lastPage;
        private Timer pageExpiry;

        private SqlPage ReusePage(SearchStamp stamp,string query)
        {
            lock(cacheGate)
            {
                if(lastPage==null)return null;
                if(lastPage.Stamp==stamp && lastPage.Key==query && Environment.TickCount64<lastPage.Until)
                    return lastPage;
                DropPage();
                return null;
            }
        }

        private void PublishPage(SqlPage next,int epoch)
        {
            lock(cacheGate)
            {
                // 深跳替换最近一段，不延长首次发布的有效期。
                long remaining=next.Until-Environment.TickCount64;
                if(remaining<=0 || Volatile.Read(ref searchEpoch)!=epoch)return;
                DropPage();
                pageExpiry=new Timer(state=>
                {
                    lock(cacheGate)if(ReferenceEquals(state,lastPage))DropPage();
                },next,remaining,Timeout.Infinite);
                lastPage=next;
            }
        }

        private void DropPage()
        {
            pageExpiry?.Dispose();
            pageExpiry=null;
            lastPage=null;
        }

        // 关闭窗口或切换隐私时主动释放，并阻止仍在读取的旧快照重新挂回。
        internal void ClearSearchCache()
        {
            Interlocked.Increment(ref searchEpoch);
            ForgetNames();
        }

        private static bool ValidQuery(string query)
        {
            for(int i=0;i<query.Length;i++)
            {
                if(query[i]=='\uFFFD')return false;
                if(!char.IsSurrogate(query[i]))continue;
                if(!char.IsSurrogatePair(query,i))return false;
                i++;
            }
            return true;
        }
        private SearchStamp unsupported;
        private long retryAfter;
        private bool streamOnly;
        internal int CachedSearchBytes {get{lock(cacheGate)return names.Sum(x=>x.Data.Bytes);}}

        private void ForgetNames()
        {
            lock(cacheGate)
            {
                DropPage();
                while(names.Count>0)RemoveNames(names[0]);
            }
        }

        private static SearchStamp ReadStamp(IndexSql db,Volume[] disks)
        {
            try
            {
                string path=db.Db.DataSource;
                var fact=Ntfs.Fact(path);
                if(fact.Size<16*1024*1024 || fact.Links!=1 || Ntfs.Indirect(fact.Flags))return null;
                // 非空 WAL 可能含主文件尚未反映的修订。日志状态不确定时禁用加速。
                var wal=new FileInfo(path+"-wal");
                if(!wal.Exists || wal.Length!=0)return null;
                string versions=string.Join(";",disks.Select(d=>FormattableString.Invariant($"{d.Generation}/{d.Revision}/{d.LastFull}")));
                return new SearchStamp(versions,fact.Key,fact.Created,fact.Changed,fact.Modified,fact.Size);
            }
            catch(Exception e)when(e is Win32Exception or IOException or UnauthorizedAccessException){return null;}
        }

        private void RemoveNames(NameCache target)
        {
            lock(cacheGate)
            {
                if(!names.Remove(target))return;
                reserved-=target.Data.Bytes;
                target.Expiry.Dispose();
                target.Data.Dispose();
            }
        }

        // 等读事务和结果组装全部成功才接管句柄。取消、失效或超出预算时由调用方释放。
        private bool PublishNames(NameCache cache,int epoch)
        {
            lock(cacheGate)
            {
                long remaining=cache.Until-Environment.TickCount64;
                if(remaining<=0 || Volatile.Read(ref searchEpoch)!=epoch)return false;
                int slots=RustKernel.AutomaticSearch?1:12;
                while(names.Count>0 && (names.Count>=slots || reserved+cache.Data.Bytes>Budget))
                    RemoveNames(names[0]);
                if(reserved+cache.Data.Bytes>Budget)return false;
                cache.Expiry=new Timer(s=>RemoveNames((NameCache)s),cache,remaining,Timeout.Infinite);
                names.Add(cache);
                reserved+=cache.Data.Bytes;
                return true;
            }
        }

        // 首次双卷搜索只并行打开连接。BEGIN DEFERRED 在实际查询前不固定读快照。
        // 等主连接核对活动代和空 WAL，再独占各自的连接读取。未采纳时全部关闭。
        private sealed class FirstReaders(string path,CancellationToken token) : IDisposable
        {
            private readonly Task<IndexSql>[] opening=new Task<IndexSql>[2];
            internal void Start()
            {
                try
                {
                    var journal=new FileInfo(path+"-wal");
                    if(new FileInfo(path).Length<48L*1024*1024 || (journal.Exists && journal.Length!=0))return;
                }
                catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return;}
                for(int i=0;i<opening.Length;i++)opening[i]=Task.Run(()=>
                {
                    if(token.IsCancellationRequested)return null;
                    try{return new IndexSql(path,false,searchReader:true);}
                    catch(Exception ex)when(Discovery.Recoverable(ex) || ex is Microsoft.Data.Sqlite.SqliteException){return null;}
                });
            }
            internal IndexSql Take(int slot)=>Interlocked.Exchange(ref opening[slot],null)?.GetAwaiter().GetResult();
            public void Dispose()
            {
                try{Take(0)?.Dispose();}
                finally{Take(1)?.Dispose();}
            }
        }

        // 已有主读事务固定在无 WAL 内容的主库时，才允许两条独立只读连接并行。
        // 主读者在全部工作结束前不退出，后续写入不能越过该读者完成检查点。
        // 任何版本、日志或文件身份变化均丢弃临时结果，回到原连接。禁止并发使用同一个 SQLite 句柄。
        private RustKernel.SearchBuffer ParallelHits(IndexSql db,Volume[] disks,SearchStamp start,string query,CancellationToken token,FirstReaders ahead)
        {
            if(disks.Length!=2 || Environment.ProcessorCount<4 || (RustKernel.LoadAttempted && !RustKernel.CanMerge) ||
                disks[0].Generation>=disks[1].Generation || !Info.CI.Equals(db.Text("PRAGMA journal_mode"),"wal"))return null;
            long first=db.Long("SELECT max(n) FROM entry WHERE g=$0",disks[0].Generation);
            long second=db.Long("SELECT max(n) FROM entry WHERE g=$0",disks[1].Generation);
            // 两个卷都足够大才值得建连接。用编号上界限制暂存量，包含目录和分配余量。
            if(first is <16384 or >245760 || second is <16384 or >245760 || first+second>245760)return null;
            Phase?.Invoke("search-parallel-open");
            string database=db.Db.DataSource;
            var leases=new RustKernel.SearchBuffer[3];
            bool ReadPart(IndexSql part,int slot)
            {
                token.ThrowIfCancellationRequested();
                if(!RustKernel.Enabled(RustKernel.Search) || !RustKernel.CanMerge)return false;
                var lease=leases[slot]=RustKernel.AttachSearch(part.Db.Handle);
                if(lease==null || lease.IsInvalid)return false;
                const string tail=@",bytes,name,search_alias,$1)
 FROM entry INDEXED BY by_search_size WHERE g=$0 AND n>1 AND skip IS NULL AND k<>'' AND folder=0";
                const string firstFiles="SELECT vm_dir_hits(n"+tail;
                const string secondFiles="SELECT vm_dir_hits(n+$2"+tail;
                const string folders=@"SELECT vm_dir_hits(n+CASE g WHEN $0 THEN 0 ELSE $3 END,
 (SELECT sum(bytes) FROM roll WHERE g=e.g AND n=e.n),name,search_alias,$1)
 FROM entry e INDEXED BY by_level WHERE g IN ($0,$2) AND folder=1 AND n>1 AND skip IS NULL AND k<>''";
                long result=slot==2?part.Long(folders,disks[0].Generation,query,disks[1].Generation,IndexSql.Stride):
                    slot==0?part.Long(firstFiles,disks[0].Generation,query):
                    part.Long(secondFiles,disks[1].Generation,query,IndexSql.Stride);
                if(result==-3)RustKernel.DisableSearch();
                return result==1;
            }
            bool Files(int slot)
            {
                token.ThrowIfCancellationRequested();
                using var part=ahead?.Take(slot)??new IndexSql(database,false,searchReader:true);
                using var cancel=part.CancelOn(token);
                // 第一次实际读取固定快照，随后再核对空日志。不要在未确认的代上执行查询。
                if(!part.HasSearchIndex || start!=ReadStamp(part,disks))return false;
                Active(part,disks[slot]);
                return ReadPart(part,slot);
            }
            try
            {
                var a=Task.Run(()=>Files(0),token);
                var b=Task.Run(()=>Files(1),token);
                bool dirs;
                try{dirs=ReadPart(db,2);}
                finally{Task.WhenAll(a,b).GetAwaiter().GetResult();}
                token.ThrowIfCancellationRequested();
                if(!dirs || !a.Result || !b.Result || start!=ReadStamp(db,disks))return null;
                Phase?.Invoke("search-parallel-read");
                long result=RustKernel.MergeHits(leases[0],leases[1],leases[2]);
                token.ThrowIfCancellationRequested();
                if(result==-3)RustKernel.DisableSearch();
                int bytes=unchecked((int)result),rows=(int)(result>>32);
                if(bytes is <8 or >8388608 || rows<0 || rows>first+second || rows>(bytes-8)/4)return null;
                Phase?.Invoke("search-parallel-merged");
                var data=leases[2];
                data.Account(bytes,rows);
                leases[2]=null;
                return data;
            }
            catch(Microsoft.Data.Sqlite.SqliteException e)when(!token.IsCancellationRequested && e.SqliteErrorCode is 1 or 18 or 20)
            {return null;}
            finally{foreach(var lease in leases)lease?.Dispose();}
        }

        private bool PackedPage(IndexSql db,Volume[] disks,SearchStamp start,string query,long skip,int take,
            CancellationToken token,out long total,out (long Generation,long Id)[] page,out NameCache staged,FirstReaders ahead)
        {
            total=0;page=null;staged=null;
            if(start!=ReadStamp(db,disks)){ForgetNames();return false;}
            NameCache cache;
            lock(cacheGate)
            {
                if(names.Count!=0 && names[0].Stamp!=start)ForgetNames();
                // 定时器负责主动释放。线程池拥塞时回调可能晚到，查找前也按原期限逐项失效。
                long now=Environment.TickCount64;
                for(int i=names.Count-1;i>=0;i--)
                    if(now>=names[i].Until)RemoveNames(names[i]);
                cache=names.Find(x=>x.Query==null || x.Query==query);
                if(cache!=null){names.Remove(cache);names.Add(cache);}
            }
            bool fresh=cache==null;
            if(fresh && start==unsupported && Environment.TickCount64<retryAfter)
            {
                if(streamOnly)db.EnableStreaming();
                return false;
            }
            try
            {
                if(fresh)
                {
                    Phase?.Invoke("search-pack-begin");
                    db.Phase=Phase;
                    bool hits=RustKernel.AutomaticSearch;
                    var data=hits?ParallelHits(db,disks,start,query,token,ahead):null;
                    if(data==null && start!=ReadStamp(db,disks))return false;
                    if(data==null && RustKernel.Enabled(RustKernel.Search))
                        data=db.ReadNames(disks.Select(d=>d.Generation).ToArray(),token,query,out hits,RustKernel.AutomaticSearch);
                    cache=new NameCache{Stamp=start,Data=data,Query=hits?query:null};
                    Phase?.Invoke("search-packed");
                    token.ThrowIfCancellationRequested();
                    if(start!=ReadStamp(db,disks))return false;
                    if(data==null)
                    {
                        unsupported=start;
                        streamOnly=db.StreamNames;
                        retryAfter=Environment.TickCount64+60000;
                        return false;
                    }
                }
                int width=Encoding.UTF8.GetByteCount(query);
                var output=new byte[width+8*take];
                Encoding.UTF8.GetBytes(query,0,query.Length,output,0);
                int count=RustKernel.Find(cache.Data,output,token,width,skip);
                if(count<0 || count>cache.Data.Rows){ForgetNames();return false;}
                var ids=MemoryMarshal.Cast<byte,long>(output.AsSpan(width));
                int length=(int)Math.Min(take,Math.Max(0,count-skip));
                var selected=new (long Generation,long Id)[length];
                var seen=new HashSet<long>();
                for(int i=0;i<length;i++)
                {
                    if(ids[i]<2 || !seen.Add(ids[i]) || disks.Length>1 &&
                        (ids[i]/IndexSql.Stride>=disks.Length || ids[i]%IndexSql.Stride<2)){ForgetNames();return false;}
                    int volume=disks.Length==1?0:(int)(ids[i]/IndexSql.Stride);
                    selected[i]=(disks[volume].Generation,disks.Length==1?ids[i]:ids[i]%IndexSql.Stride);
                }
                token.ThrowIfCancellationRequested();
                if(start!=ReadStamp(db,disks)){ForgetNames();return false;}
                Phase?.Invoke("search-matched");
                total=count;
                page=selected;
                if(fresh)staged=cache;
                return true;
            }
            finally{if(fresh && staged==null)cache?.Data?.Dispose();}
        }
    }
}
