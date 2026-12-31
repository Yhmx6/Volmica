using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace SpaceManager
{
    internal sealed partial class FileIndex
    {
        private readonly SemaphoreSlim searches=new SemaphoreSlim(1);
        private SearchStamp measured;
        private bool largeSearch;

        // 旧代、空闲页和其他卷都会放大数据库。只看当前可查的代，达到下限即停。
        // 同一只读快照只判一次。结果仅决定走哪条路径，不参与匹配或总数。
        private bool LargeSearch(IndexSql db,Volume[] disks,SearchStamp stamp)
        {
            if(stamp is not {Size:>=48L*1024*1024})return false;
            if(measured==stamp)return largeSearch;
            const int lowerBound=65536;
            // 大卷只需在窄索引上定位一次。多卷合计过线时再累计小卷的实际行数，
            // 不让 UNION ALL 的协程逐条转发，也不以稀疏编号代替计数。
            int remaining=lowerBound;
            bool large=false;
            for(int i=0;i<disks.Length;i++)
            {
                long g=disks[i].Generation;
                if(db.Long("SELECT 1 FROM entry WHERE g=$0 LIMIT 1 OFFSET $1",g,remaining-1)==1)
                {large=true;break;}
                if(i+1<disks.Length)
                    remaining-=(int)db.Long("SELECT count(*) FROM entry WHERE g=$0",g);
            }
            largeSearch=large;
            measured=stamp;
            return largeSearch;
        }

        // 文件和目录选择同样的身份与显示条件。索引仅支持包含匹配的顺序扫描，
        // 不用精确匹配或前缀结果冒充全部子串结果。旧记录逐项核对。
        private static string NameMatch(IndexSql db,string key,List<object> args)
        {
            if(!db.HasAlias)return "legacy_contains(e.name)";
            if(key.Length>4096)return "name_contains(e.name,$0)";
            // SQLite 默认 LIKE 仅折叠 ASCII 字母。别名与查询键已经统一其他字符的
            // 大小写和组合形式，纯数字、中文及符号可以直接查字面子串。
            if(!key.Any(char.IsAsciiLetter) && ValidQuery(key))
                return "CASE WHEN e.search_alias='' THEN instr(e.name,$0) "+
                    "WHEN e.search_alias IS NULL THEN name_contains(e.name,$0) ELSE instr(e.search_alias,$0) END";
            string like=" LIKE $"+args.Count;
            if(key.AsSpan().IndexOfAny('%','_','\\')>=0)like+=@" ESCAPE '\'";
            args.Add(SearchText.Pattern(key));
            return "CASE WHEN e.search_alias='' THEN e.name"+like+
                   " WHEN e.search_alias IS NULL THEN name_contains(e.name,$0) ELSE e.search_alias"+like+" END";
        }

        internal AnalysisPage Search(NavFrame f,Snapshot snapshot,Dictionary<string,Preference> prefs,CancellationToken token,PrivateSpace privacy=null)
        {
            token.ThrowIfCancellationRequested();
            bool hidden=privacy?.Active==true || privacy?.Damaged==true;
            if(hidden)ClearSearchCache();
            int epoch=Volatile.Read(ref searchEpoch);
            var output=new AnalysisPage {Note="查找应用、游戏、项目、文件夹及文件。每项标注所在磁盘。"};
            string query=SearchText.Key(f.Query.Trim());
            if(query.Length==0)return output;
            if(f.Size<1 || f.Page<0)throw new ArgumentOutOfRangeException();
            SqlPage nextPage=null;
            NameCache nextNames=null;
            searches.Wait(token);
            try
            {
                ReadPage();
                // 读事务已关闭。先复核取消并发布编号，再允许下一次查询进入，
                // 避免上一页晚到时替换了新的搜索词。
                Phase?.Invoke("search-closed");
                token.ThrowIfCancellationRequested();
                if(nextPage!=null)PublishPage(nextPage,epoch);
                if(nextNames!=null && PublishNames(nextNames,epoch))nextNames=null;
                return output;
            }
            finally
            {
                try{nextNames?.Data.Dispose();}
                finally{searches.Release();}
            }

            void ReadPage()
            {
                var hits=SearchOrder.Objects(f,snapshot,prefs,privacy,query,token);
                long offset=(long)f.Page*f.Size;
                if(offset<hits.Count)output.Items.AddRange(hits.Skip((int)offset).Take(f.Size));
                output.Total=hits.Count;
                var disks=snapshot.Volumes.Where(v=>v.Generation>0 && v.IndexError==null)
                    .GroupBy(v=>v.Id,Info.CI).Select(group=>group.First()).ToArray();
                token.ThrowIfCancellationRequested();
                // 文件名不可能包含 NUL，不能让 SQLite 把查询截成前缀。
                if(disks.Length==0)ForgetNames();
                if(disks.Length==0 || query.IndexOf('\0')>=0)return;
                bool eligible=disks.Length<=32 && !hidden && !f.ByName && f.Size<=512 && query.Length<=4096 &&
                    ValidQuery(query);
                bool adaptive=eligible && RustKernel.AutomaticSearch;
                string file=FileName;
                using var ahead=adaptive && disks.Length==2 && measured==null && Environment.ProcessorCount>=4 &&
                    !RustKernel.LoadAttempted?new FirstReaders(file,token):null;
                using var db=IndexSql.OpenSearch(file,ahead==null?null:ahead.Start);
                using var cancel=db.CancelOn(token);
                bool canPack=eligible && !adaptive && RustKernel.Enabled(RustKernel.Search);
                if((canPack || adaptive) && disks.Length>1)Array.Sort(disks,(a,b)=>a.Generation.CompareTo(b.Generation));
                var start=eligible?ReadStamp(db,disks):null;
                bool indexed=db.HasSearchIndex;
                if(!indexed || eligible && start==null)ForgetNames();
                var args=new List<object>{query,0,0};
                var pages=new List<string>();
                var counts=new List<string>();
                int take=f.Size-output.Items.Count;
                long skip=Math.Max(0,offset-hits.Count);
                long rows=0;
                long Count()=>db.Long("SELECT sum(c) FROM ("+string.Join(" UNION ALL ",counts)+")",args.ToArray());

                // 先固定当前的代和修订，再决定能否复用缓存。查询的所有步骤共用一个读事务。
                foreach(var disk in disks)Active(db,disk);
                bool large=adaptive && indexed && LargeSearch(db,disks,start);
                // 双卷首次读取时让辅助连接的准备与原生库校验重叠。未启用或未能加载时，
                // 仍按实际状态走 SQL 计数和邻页缓存，不为缺失的原生库反复创建连接。
                bool firstPair=large && disks.Length==2 && !RustKernel.LoadAttempted;
                if(large && !firstPair)canPack=RustKernel.Enabled(RustKernel.Search);
                (long Generation,long Id)[] ids=null;
                bool packed=(canPack || firstPair) && indexed && start!=null &&
                    PackedPage(db,disks,start,query,skip,take,token,out rows,out ids,out nextNames,ahead);
                token.ThrowIfCancellationRequested();
                if(firstPair)canPack=RustKernel.Enabled(RustKernel.Search);
                bool canRemember=!packed && !canPack && indexed && start!=null;
                var cached=canRemember?ReusePage(start,query):null;
                // 只在可能命中时额外核对事务开始前后的身份。新结果在发布前再核实。
                if(cached!=null && start!=ReadStamp(db,disks))
                {
                    cached=null;
                    canRemember=false;
                    ForgetNames();
                }
                long requested=skip;
                int needed=cached==null?0:(int)Math.Min(take,Math.Max(0,cached.Rows-skip));
                var range=needed>0?cached.Find(skip,needed):null;
                // 有空位时顺带取相邻三页的编号。初次位置保留，之后只更换最近一段。
                int room=512-(cached?.Initial?.Keys.Length??0);
                bool collect=canRemember && range==null && room>=take && take>0 && (cached==null || needed>0);
                int window=collect?Math.Min(room,take+3*f.Size):take;
                // 往回翻到最近一段前面时，沿相反方向准备邻页。仅改变 SQL 的窗口，
                // 显示顺序、总数、对象行使用的名额和当前页的起点均保持不变。
                int preceding=collect && cached?.Recent is SqlRange recent && recent.Start>requested &&
                    recent.Start-requested<=f.Size?(int)Math.Min(requested,window-take):0;
                List<(long Generation,long Id)> keysRead=collect?new(window):null;

                // 编号已核为正整数，始终通过参数传入。最先显示的应用和项目可能
                // 已经变化，只有整个文件片段落在缓存范围内才可以直接按编号取回。
                void ById((long Generation,long Id)[] selected,int begin,int count)
                {
                    // 至多 32 个卷和 512 项。只绑定命中的卷，按原编号构造整数数组。
                    var batch=new System.Text.StringBuilder();
                    foreach(var disk in disks)
                    {
                        batch.Clear();
                        for(int i=begin;i<begin+count;i++)
                        {
                            var row=selected[i];
                            if(row.Generation==disk.Generation)
                                batch.Append(batch.Length==0?'[':',').Append(row.Id);
                        }
                        if(batch.Length==0)continue;
                        string g="$"+args.Count;
                        args.Add(disk.Generation);
                        string keys="$"+args.Count;
                        args.Add(batch.Append(']').ToString());
                        pages.Add(@"SELECT e.g g,e.n n,
 CASE WHEN e.folder=1 THEN (SELECT sum(bytes) FROM roll WHERE g=e.g AND n=e.n) ELSE e.bytes END amount
 FROM entry e WHERE e.g="+g+" AND e.n IN (SELECT value FROM json_each("+keys+"))");
                    }
                    skip=0;
                    take=count;
                }
                if(cached!=null)Phase?.Invoke("search-count-reused");
                if(range!=null)
                {
                    rows=cached.Rows;
                    ById(range.Keys,(int)(skip-range.Start),needed);
                    Phase?.Invoke("search-page-reused");
                }
                else if(packed)
                {
                    ById(ids,0,ids.Length);
                }
                else
                {
                    db.EnableNameSearch(query);
                    var match=NameMatch(db,query,args);
                    if(db.StreamNames)
                    {
                        Phase?.Invoke("search-stream");
                        match="coalesce(vm_literal($0,CASE WHEN e.search_alias='' THEN e.name ELSE e.search_alias END),"+match+")";
                    }
                    foreach(var disk in disks)
                    {
                        token.ThrowIfCancellationRequested();
                        string g="$"+args.Count;
                        args.Add(disk.Generation);
                        string visible=SearchVisibility.Where(db,privacy,disk,g,args);
                        void Add(bool folder)
                        {
                            string table=folder?" INDEXED BY by_level":indexed?" INDEXED BY by_search_size":"";
                            string where=" FROM entry e"+table+" WHERE e.g="+g+" AND e.n>1 AND e.skip IS NULL AND e.k<>''"+
                                " AND e.folder="+(folder?"1":"0")+" AND "+match+visible;
                            string bytes=folder?"(SELECT sum(bytes) FROM roll WHERE g=e.g AND n=e.n)":"e.bytes";
                            pages.Add("SELECT e.g g,e.n n,"+bytes+" amount"+(f.ByName?",e.name COLLATE NOCASE title":"")+where);
                            counts.Add("SELECT count(*) c"+where);
                        }
                        Add(false);
                        Add(true);
                    }
                    rows=cached?.Rows??-1;
                    if(rows<0 && (take==0 || skip>=4096))rows=Count();
                }
                Phase?.Invoke("search-page");
                if(take>0 && (rows<0 || skip<rows))
                {
                    int seen=0;
                    bool reverse=false;
                    int limit=collect?window:take;
                    if(rows>=0)(reverse,skip,limit)=SearchOrder.Slice(rows,skip-preceding,limit);
                    args[1]=rows<0?(long)limit+1:limit;
                    args[2]=skip;
                    string forward=f.ByName?"title,g,n":"amount DESC,g,n";
                    string backward=f.ByName?"title DESC,g DESC,n DESC":"amount,g DESC,n DESC";
                    string sql="WITH matches AS MATERIALIZED ("+string.Join(" UNION ALL ",pages)+
                        " ORDER BY "+(reverse?backward:forward)+@" LIMIT $1 OFFSET $2)
SELECT h.vol,e.name,e.k,e.folder,ifnull(e.dir,p.dir),hit.amount,
 e.logical,d.kind,d.owner,d.role,d.why,d.related,e.bill,hit.g,hit.n
 FROM matches hit CROSS JOIN head h ON h.g=hit.g CROSS JOIN entry e ON e.g=hit.g AND e.n=hit.n
 LEFT JOIN entry p ON p.g=e.g AND p.n=e.p LEFT JOIN decision d ON d.t=CASE WHEN e.bill=0 THEN e.tag ELSE e.bill END
 ORDER BY "+(f.ByName?"hit.title COLLATE NOCASE":"hit.amount DESC")+",hit.g,hit.n";
                    db.Read(sql,r=>
                    {
                        if(++seen>limit)return;
                        keysRead?.Add((r.GetInt64(13),r.GetInt64(14)));
                        if(seen<=preceding || seen>preceding+take)return;
                        var disk=snapshot.Drive(r.GetString(0));
                        bool dir=r.GetInt32(3)!=0;
                        string name=r.GetString(1);
                        string Column(int i)=>r.IsDBNull(i)?"":r.GetString(i);
                        var path=dir?r.GetString(4):Ntfs.Combine(r.GetString(4),name);
                        output.Items.Add(new AnalysisRow{Volume=disk.Id,Name=name,Directory=dir,Key=r.GetString(2),Path=path,
                            Bytes=r.IsDBNull(5)?null:(long?)r.GetInt64(5),Logical=r.IsDBNull(6)?null:(long?)r.GetInt64(6),
                            Category=Column(7),Owner=Column(8),Role=disk.Name+" · "+(!disk.Online?"离线 · ":"")+
                                (dir?"文件夹":r.GetInt64(12)==0?"硬链接 · 未重复计入":Column(9)),
                            Reason=Column(10),Related=Column(11)});
                    },args.ToArray());
                    if(rows<0 && seen<=limit && (seen!=0 || skip==0))rows=skip+seen;
                }
                if(rows<0)rows=Count();
                token.ThrowIfCancellationRequested();
                if(canRemember && (cached==null || collect) && !db.UsedNameFallback && start==ReadStamp(db,disks))
                {
                    var part=keysRead?.Count>0?new SqlRange(requested-preceding,keysRead.ToArray()):null;
                    nextPage=cached==null?new SqlPage(start,query,rows,part):cached with{Recent=part};
                }
                output.Total=(int)Math.Min(int.MaxValue,hits.Count+rows);
                output.Note="跨盘搜索 · "+hits.Count+" 个应用或分类对象，"+rows.ToString("N0")+" 个文件或目录。搜索结果按路径展示，不参与容量合计。";
                output.CanAccelerate=!indexed || query.Length<=4096 && db.UsedNameFallback;
                if(output.CanAccelerate)output.Note+="可用“加速搜索”更新旧索引，无需重新扫描磁盘。";
            }
        }

    }
}
