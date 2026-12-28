using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Data.Sqlite;

namespace SpaceManager
{
    public enum WorkType
    {
        Move, Recycle, Cache, Copy, Rename, NewFolder, Platform
    }
    public enum Conflict
    {
        Skip, Both, Folders
    }
    public enum ItemStep
    {
        Ready, Skipped, Copying, Copied, Staged, Submitting, Committed, Recycling, Complete, Retained, Stopped, Check
    }
    public sealed class ManifestFile
    {
        public string Relative
        {
            get; set;
        }
        public bool Folder
        {
            get; set;
        }
        public string Key
        {
            get; set;
        }
        public string NewKey
        {
            get; set;
        }
        public long Modified
        {
            get; set;
        }
        public long Changed
        {
            get; set;
        }
        public long Created
        {
            get; set;
        }
        public long Size
        {
            get; set;
        }
        public long Allocated
        {
            get; set;
        }
        public uint Flags
        {
            get; set;
        }
        public string Digest
        {
            get; set;
        }
        public string Original(string path)
        {
            if (string.IsNullOrEmpty(Relative))
                return path;
            if (Relative.IndexOfAny(new[] { ':', '/', '\0', '*', '?', '"', '<', '>', '|' }) >= 0 ||
                Relative.Split('\\').Any(s => s == "" || s.EndsWith(".", StringComparison.Ordinal) || s.EndsWith(" ", StringComparison.Ordinal)))
                throw new InvalidDataException("操作清单含非规范相对路径，已停止。");
            return Path.Combine(path, Relative);
        }
    }
    public sealed class PlanItem
    {
        public string Source
        {
            get; set;
        }
        public string Target { get; set; } = "";
        public string SourceVolume
        {
            get; set;
        }
        public string Stage { get; set; } = "";
        public string StageKey { get; set; } = "";
        public string ParentKey { get; set; } = "";
        public string RecycleToken { get; set; } = "";
        public bool Restored { get; set; }
        public bool Returning { get; set; }
        public string RestoreNote { get; set; } = "";
        public bool Folder
        {
            get; set;
        }
        public ItemStep Step
        {
            get; set;
        }
        public string Note { get; set; } = "";
        public long Length
        {
            get; set;
        }
        public long Allocated
        {
            get; set;
        }
        public int Count
        {
            get; set;
        }
        public long Projected
        {
            get; set;
        }
        public bool Submitted
        {
            get; set;
        }
        public bool LocalMove {get;set;}
        public bool Relocated {get;set;}
        public string Subfolder {get;set;}="";
        public string SubfolderKey {get;set;}="";
        public string Impact {get;set;}="";
        public bool Project {get;set;}
        public bool PortableCopy {get;set;}
        public bool ReviewOnly {get;set;}
        public bool MappingPending {get;set;}
        public bool Recycled
        {
            get; set;
        }
        public List<ManifestFile> Files { get; set; } = new List<ManifestFile>();
        [ScriptIgnore,System.Runtime.Serialization.IgnoreDataMember] public string Review { get; set; } = "";
        [ScriptIgnore] public bool Included => Step != ItemStep.Skipped;
        [ScriptIgnore] public string Name => Path.GetFileName(Source);
        [ScriptIgnore] public string SizeText => Info.Bytes(Length);
        [ScriptIgnore]
        public string StateText => Restored?"已恢复":Returning?"恢复待核对":Step switch
        {
            ItemStep.Skipped => "跳过",
            ItemStep.Ready => "待确认",
            ItemStep.Copying => "复制中",
            ItemStep.Copied => "已复制",
            ItemStep.Staged => "已校验",
            ItemStep.Submitting => "正在提交",
            ItemStep.Committed => "目标已提交",
            ItemStep.Recycling => "正在回收",
            ItemStep.Complete => "已完成",
            ItemStep.Retained => "源仍保留",
            ItemStep.Stopped => "已中止",
            _ => "待核对"
        };
    }

    public sealed class VolumeReading
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public long Before { get; set; }
        public long? After { get; set; }
        public long Began { get; set; }
        public long Ended { get; set; }
        public long Required { get; set; }
        [ScriptIgnore] public long? Delta => After-Before;
    }

    public sealed class SpaceForecast
    {
        public string Id {get;set;}="";
        public string Name {get;set;}="";
        public long Before {get;set;}
        public long CopyBytes {get;set;}
        public long Peak {get;set;}
        public long Recycle {get;set;}
        public bool Source {get;set;}
        public bool Target {get;set;}
        [ScriptIgnore] public long After=>Math.Max(0,Before-CopyBytes);
    }

    public sealed class WorkPlan
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public long Started { get; set; } = DateTime.UtcNow.Ticks;
        public long Updated
        {
            get; set;
        }
        public WorkType Type
        {
            get; set;
        }
        public Conflict Conflict
        {
            get; set;
        }
        public string Destination { get; set; } = "";
        public string DestinationVolume { get; set; } = "";
        public string DestinationKey { get; set; } = "";
        public long Available
        {
            get; set;
        }
        public long Required
        {
            get; set;
        }
        public PlatformTicket Platform {get;set;}
        public List<SpaceForecast> Forecast {get;set;}=new List<SpaceForecast>();
        public long? FreeChange
        {
            get; set;
        }
        public string State { get; set; } = "待确认";
        public string Note { get; set; } = "";
        public string RuleId { get; set; } = "";
        public string RuleVersion { get; set; } = "";
        public string FormatStamp { get; set; } = "";
        public List<VolumeReading> Readings { get; set; } = new List<VolumeReading>();
        public string PreviousMove { get; set; } = "";
        public string ReturnOf {get;set;}="";
        public string IndexNote { get; set; } = "";
        public bool Finished
        {
            get; set;
        }
        public List<PlanItem> Items { get; set; } = new List<PlanItem>();
        internal bool Prepared;
        internal string Fingerprint;
        internal volatile bool Executing;
        [ScriptIgnore] public int JobCount => Items.Count(i => i.Included);
        [ScriptIgnore] public long FileCount => Items.Where(i => i.Included).Sum(i => (long)i.Count);
        [ScriptIgnore] public long Total => Items.Where(i => i.Included).Sum(i => i.Length);
        [ScriptIgnore] public long TotalAllocated => Items.Where(i=>i.Included).Sum(i=>i.Allocated);
        [ScriptIgnore] public long SentAllocated => Items.Where(i=>i.Recycled).Sum(i=>i.Allocated);
        [ScriptIgnore] public long Sent => Items.Where(i => i.Recycled).Sum(i => i.Length);
        [ScriptIgnore] public int Skips => Items.Count(i => !i.Included);
        [ScriptIgnore] public string Action => Type switch
        {
            WorkType.Platform=>Platform?.Provider+" 迁移核对",
            WorkType.Copy=>string.IsNullOrEmpty(ReturnOf)?"复制":"复制回原位置",WorkType.Rename=>"重命名",WorkType.NewFolder=>"新建文件夹",
            WorkType.Move=>Items.Any(i=>i.Included && i.LocalMove)?
                Items.Any(i=>i.Included && !i.LocalMove)?"移动":"同盘移动":"跨盘移动",WorkType.Cache=>"缓存回收",_=>"移入回收站"
        };
        [ScriptIgnore] public string When => Info.Time(new DateTime(Started, DateTimeKind.Utc));
        [ScriptIgnore] public string Status => Finished ? State : "中断待核对";
        [ScriptIgnore] public string Label => Type==WorkType.Platform?Platform?.Title??"平台任务":Type==WorkType.Cache ? CacheBook.Label(RuleId) : Items.Count == 0 ? Action : Items.Count == 1 ? Items[0].Name : Items[0].Name + " 等 " + Items.Count + " 项";
        [ScriptIgnore] public string Summary => Type==WorkType.Platform?Platform?.Summary??"缺少平台记录":Type==WorkType.NewFolder?"新建了一个空文件夹":Type==WorkType.Rename?"原位置更名，未创建副本":JobCount + " 个项目 · " + FileCount.ToString("N0", Info.Display) + " 个文件 · " + Info.Bytes(Type==WorkType.Cache?TotalAllocated:Total)+(Type==WorkType.Cache?" 实际占用":"");
        internal string FreezeKey()
        {
            // .NET Framework 的反射顺序会随缓存变化。预检仅在内存中比较，使用按名称
            // 稳定排序的数据契约，并保留每组清单的原顺序。持久化格式继续使用 Info.Json。
            var writer=new System.Runtime.Serialization.DataContractSerializer(typeof(WorkPlan),
                new System.Runtime.Serialization.DataContractSerializerSettings{MaxItemsInObjectGraph=int.MaxValue});
            using var hash=System.Security.Cryptography.SHA256.Create();
            using var sink=new System.Security.Cryptography.CryptoStream(Stream.Null,hash,System.Security.Cryptography.CryptoStreamMode.Write);
            writer.WriteObject(sink,this);
            sink.FlushFinalBlock();
            return Convert.ToBase64String(hash.Hash);
        }
    }

    internal sealed class JobHeader
    {
        public string Id
        {
            get; set;
        }
        public long Stamp
        {
            get; set;
        }
        public string Label
        {
            get; set;
        }
        public string Action
        {
            get; set;
        }
        public string Summary
        {
            get; set;
        }
        public string Status
        {
            get; set;
        }
        public string Note
        {
            get; set;
        }
        public bool Finished
        {
            get; set;
        }
        public bool HasStage { get; set; }
        internal bool Damaged { get; set; }
        public string Time => Stamp>0 && Stamp<=DateTime.MaxValue.Ticks ? Info.Time(new DateTime(Stamp, DateTimeKind.Utc)) : "日期未知";
    }
    internal static class StaThread
    {
        public static Task<T> Run<T>(Func<T> main)
        {
            var pending = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var t = new Thread(() =>
            {
                try
                {
                    pending.TrySetResult(main());
                }
                catch (OperationCanceledException) { pending.TrySetCanceled(); }
                catch (Exception e) { pending.TrySetException(e); }
            })
            {
                IsBackground = true,
                Name = "Volmica file operations"
            };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            return pending.Task;
        }
    }

    internal sealed partial class Store
    {
        private int jobVersion;
        internal int JobVersion=>System.Threading.Volatile.Read(ref jobVersion);
        public void SaveJob(WorkPlan job)
        {
            lock(gate)
            {
                var stored=Scalar("SELECT json_extract(doc,'$.Updated') FROM jobs WHERE id=$0",job.Id);
                job.Updated = Math.Max(DateTime.UtcNow.Ticks,checked(Convert.ToInt64(stored)+1));
                var header = new JobHeader
                {
                    Id = job.Id,
                    Stamp = job.Started,
                    Label = job.Label,
                    Action = job.Action,
                    Summary = job.Summary,
                    Status = job.Status,
                    Note = job.Note,
                    HasStage = job.Items.Any(i=>!string.IsNullOrEmpty(i.Stage)),
                    Finished = job.Finished
                };
                var meta = Info.Json(header);
                var body = Info.Json(job);
                Transaction(tx =>
                {
                    Execute("INSERT INTO jobs(id,stamp,state,doc) VALUES ($0,$1,$2,$3) ON CONFLICT(id) DO UPDATE SET state=$2,doc=$3", tx, job.Id, job.Started, meta, body);
                    Execute("DELETE FROM jobparts WHERE job=$0", tx, job.Id);
                });
                System.Threading.Interlocked.Increment(ref jobVersion);
            }
        }
        // 索引复查可能晚于人工核对、恢复或删除。旧版本及有更新步骤的任务不可覆盖。
        internal bool TrySetIndexNote(string id,long expected,string note)
        {
            long next=Math.Max(DateTime.UtcNow.Ticks,checked(expected+1));
            int count=Execute(@"UPDATE jobs SET doc=json_set(doc,'$.IndexNote',$2,'$.Updated',$3)
                WHERE id=$0 AND json_extract(doc,'$.Updated')=$1
                AND NOT EXISTS(SELECT 1 FROM jobparts WHERE job=$0)",null,id,expected,note,next);
            if(count!=0)Interlocked.Increment(ref jobVersion);
            return count==1;
        }
        public void SaveStep(WorkPlan job, PlanItem item)
        {
            // 一个项目完成一个阶段时只更新它自己的清单。大批量回收不会反复重写全部项目。
            Execute("INSERT OR REPLACE INTO jobparts(job,source,doc) VALUES($0,$1,$2)", null, job.Id, item.Source, Info.Json(item));
            Interlocked.Increment(ref jobVersion);
        }
        // 启动与空间核算不受记录页大小影响。中断步骤也要进入核对范围。
        // 一条坏摘要不能挡住整页或使启动失败。始终使用表内的主键，不能借摘要跳转到别的任务。
        // 旧表允许空主键，列也可能含二进制数据。不要将异常编号转成另一条任务的文本主键。
        private const string BadId="(typeof(id)<>'text' OR id='' OR instr(id,char(0))>0)";
        private const string SafeId="CASE WHEN "+BadId+" THEN NULL ELSE id END";
        private const string BadStamp="(typeof(stamp)<>'integer' OR stamp NOT BETWEEN 0 AND 3155378975999999999)";
        private const string BadHeader=@"(CASE WHEN "+BadId+" OR "+BadStamp+@" THEN 1 WHEN json_valid(state) THEN
            json_extract(state,'$.Id') IS NOT id OR json_type(state,'$.Status') IS NOT 'text' OR
            coalesce(json_type(state,'$.Finished'),'') NOT IN ('true','false')
            ELSE 1 END)";
        private const string Unresolved = "(CASE WHEN "+BadHeader+@" THEN 1 ELSE
            json_extract(state,'$.Finished')=0 OR json_extract(state,'$.Status')='需核对' OR
            EXISTS(SELECT 1 FROM jobparts WHERE job=jobs.id) END)";
        internal bool HasUnresolvedJobs() => Convert.ToInt64(Scalar("SELECT EXISTS(SELECT 1 FROM jobs WHERE "+Unresolved+")"))!=0;
        internal IEnumerable<string> ProtectedJobIds()
        {
            // 人工核对不会清除临时位置。旧版任务头没有 HasStage，按旧清单核实。
            var ids=new List<string>();
            Query("SELECT "+SafeId+" FROM jobs WHERE CASE WHEN "+Unresolved+@" THEN 1 ELSE coalesce(json_extract(state,'$.HasStage'),
                CASE WHEN json_valid(doc) THEN EXISTS(SELECT 1 FROM json_each(jobs.doc,'$.Items')
                    WHERE CASE WHEN type='object' THEN json_extract(value,'$.Stage')<>'' ELSE 1 END) ELSE 1 END) END",
                r=>ids.Add(r.GetValue(0) as string));
            return ids;
        }

        // 同一次读取中先筛选再计数及分段。时间戳可能相同，用不可变的任务 ID 决定次序。
        internal (List<JobHeader> Rows,int Total) JobPage(int filter,string query,int offset,int limit,CancellationToken token=default)
        {
            if(offset<0 || limit<0)throw new ArgumentOutOfRangeException();
            token.ThrowIfCancellationRequested();
            const string source=" FROM (SELECT stamp,id,CASE WHEN "+BadHeader+@" THEN
                json_object('Status','需核对','Label','任务摘要异常',
                            'Note','摘要或时间不完整，原始记录已保留。请先核对任务清单。','Finished',json('false'))
                WHEN json_extract(state,'$.Finished')=1
                AND EXISTS(SELECT 1 FROM jobparts WHERE job=jobs.id)
                THEN json_set(state,'$.Status','需核对') ELSE state END AS state FROM jobs";
            const string done="(json_extract(state,'$.Finished')=1 AND json_extract(state,'$.Status') IN ('已完成','已恢复'))";
            string where=filter switch
            {
                1=>"NOT "+done+" AND json_extract(state,'$.Status')<>'已核对'",
                2=>done,
                _=>"1"
            };
            if(!string.IsNullOrEmpty(query))
                where+=@" AND job_contains(coalesce(json_extract(state,'$.Label'),'')||' '||
                    coalesce(json_extract(state,'$.Action'),'')||' '||coalesce(json_extract(state,'$.Status'),'')||' '||
                    coalesce(json_extract(state,'$.Note'),''),$0)";
            var rows=new List<JobHeader>();
            // 专用短连接固定相同的 WAL 快照。取消只中断本次查询，不抢占主库写入和设置读取。
            lock(gate)if(disposed)throw new ObjectDisposedException("数据文件");
            string file=Path.Combine(DirectoryPath,"space.db");
            if(!Ntfs.CheckDatabasePath(file))throw new IOException("找不到任务资料库。");
            using var reader=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=file,Mode=SqliteOpenMode.ReadOnly,Pooling=false,DefaultTimeout=2
            }.ToString());
            reader.Open();
            reader.CreateFunction<string,string,bool>("job_contains",
                (text,term)=>text.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0,isDeterministic:true);
            using var cmd=reader.CreateCommand();
            cmd.CommandText="PRAGMA trusted_schema=OFF; PRAGMA query_only=ON;";
            cmd.ExecuteNonQuery();
            using var tx=reader.BeginTransaction(deferred:true);
            cmd.Transaction=tx;
            using var stop=token.Register(()=>SQLitePCL.raw.sqlite3_interrupt(reader.Handle));
            int total=0;
            try
            {
                token.ThrowIfCancellationRequested();
                bool all=filter is not (1 or 2) && string.IsNullOrEmpty(query);
                if(all)
                {
                    cmd.CommandText="SELECT count(*) FROM jobs";
                    total=Convert.ToInt32(cmd.ExecuteScalar());
                    cmd.Parameters.AddWithValue("$1",limit);
                    cmd.Parameters.AddWithValue("$2",offset);
                }
                if(!string.IsNullOrEmpty(query))cmd.Parameters.AddWithValue("$0",query);
                // 有筛选时禁止 SQLite 展开子查询，否则标签、动作、状态和备注各会重算一次步骤状态。
                // 无筛选时仍可直接按时间索引定位本页。
                cmd.CommandText="SELECT "+SafeId+",stamp,state"+source+(all?"":" LIMIT -1 OFFSET 0")+
                    ") WHERE "+where+" ORDER BY stamp DESC,id DESC"+
                    (all?" LIMIT $1 OFFSET $2":"");
                using var r=cmd.ExecuteReader();
                while(r.Read())
                {
                    token.ThrowIfCancellationRequested();
                    // 有条件时同一次遍历得到总数与当前页，仅反序列化需要显示的摘要。
                    if(!all)
                    {
                        total++;
                        if(total<=offset || rows.Count>=limit)continue;
                    }
                    JobHeader header;
                    try{header=Info.Read<JobHeader>(r.GetString(2));}
                    catch(Exception e)when(Discovery.Recoverable(e) || e is InvalidCastException)
                    {
                        header=new JobHeader{Label="任务摘要异常",Status="需核对",Note="摘要无法读取，原始记录已保留。"};
                    }
                    header.Damaged=string.IsNullOrEmpty(header.Id);
                    header.Id=r.GetValue(0) as string;
                    if(header.Id==null)header.Note="任务编号异常，原始记录已保留。请先核对备份。";
                    header.Stamp=r.GetValue(1) is long value && value>=0 && value<=DateTime.MaxValue.Ticks ? value : 0;
                    rows.Add(header);
                }
            }
            catch(SqliteException)when(token.IsCancellationRequested){throw new OperationCanceledException(token);}
            token.ThrowIfCancellationRequested();
            return (rows,total);
        }
        public List<JobHeader> Jobs(int limit=250)=>JobPage(0,"",0,limit).Rows;
        public WorkPlan Job(string id)
        {
            if(string.IsNullOrEmpty(id) || id.IndexOf('\0')>=0)
                throw new InvalidDataException("任务编号异常，不能打开或修改该记录。请先核对备份。");
            lock (gate)
            {
                var raw = Scalar("SELECT doc FROM jobs WHERE id=$0", id);
                if (raw == null)
                    return null;
                const string damaged="任务清单或步骤与记录不符，已停止操作。请保留原库和暂存文件，先核对备份。";
                T Read<T>(object value) where T:class
                {
                    if(value is not string json)throw new InvalidDataException(damaged);
                    try{return Info.Read<T>(json)??throw new InvalidDataException(damaged);}
                    catch(Exception e)when(Discovery.Recoverable(e) || e is InvalidCastException)
                    {throw new InvalidDataException(damaged,e);}
                }
                var record = Read<WorkPlan>(raw);
                if(record.Id!=id || record.Items==null || record.Started<0 || record.Started>DateTime.MaxValue.Ticks ||
                    record.Items.Any(x=>x==null || x.Files==null || x.Files.Any(f=>f==null)))
                    throw new InvalidDataException(damaged);
                var steps = new Dictionary<string, PlanItem>(Info.CI);
                Query("SELECT source,doc FROM jobparts WHERE job=$0", r =>
                {
                    string source=r.GetString(0);
                    var step=Read<PlanItem>(r.GetValue(1));
                    if(step.Source!=source || steps.ContainsKey(source) || step.Files==null || step.Files.Any(f=>f==null))
                        throw new InvalidDataException(damaged);
                    steps.Add(source,step);
                }, id);
                if(record.Finished && steps.Count>0)record.State="需核对";
                // 预检跳过的重复来源仍在原清单里。一个步骤只允许补到唯一参与操作的项目。
                if(steps.Count>0)
                {
                    int matched=0;
                    for(int i=0;i<record.Items.Count;i++)
                    {
                        var item=record.Items[i];
                        if(!item.Included || item.Source==null || !steps.TryGetValue(item.Source,out var stage))continue;
                        if(stage==null)throw new InvalidDataException(damaged);
                        record.Items[i]=stage;
                        steps[item.Source]=null;
                        matched++;
                    }
                    if(matched!=steps.Count)throw new InvalidDataException(damaged);
                }
                return record;
            }
        }
        public void MarkReviewed(string id)
        {
            lock(gate)
            {
                var record = Job(id);
                if (record == null)
                    return;
                record.Finished = true;
                record.State = "已核对";
                record.Note = "用户已核对现有文件，程序未改动原件。";
                SaveJob(record);
            }
        }
        public void ForgetJob(string id)
        {
            lock(gate)
            {
                var item = Job(id);
                if (item != null && item.Finished && item.Items.All(x => string.IsNullOrEmpty(x.Stage)))
                {
                    Execute("DELETE FROM jobs WHERE id=$0", null, id);
                    Interlocked.Increment(ref jobVersion);
                }
                else
                    throw new InvalidOperationException("该任务仍有未核对的副本，请先核对位置。");
            }
        }
    }
}
