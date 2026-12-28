using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace SpaceManager
{
    internal sealed partial class FileIndex
    {
        private readonly SemaphoreSlim searches=new SemaphoreSlim(1);

        // 文件和目录选择同样的身份与显示条件。索引仅支持包含匹配的顺序扫描，
        // 不用精确匹配或前缀结果冒充全部子串结果。旧记录逐项核对。
        internal static string NameMatch(IndexSql db,string pattern,bool escape=true)
        {
            if(!db.HasAlias)return "legacy_contains(e.name)";
            if(pattern==null)return "name_contains(e.name,$0)";
            string like=" LIKE "+pattern+(escape?@" ESCAPE '\'":"");
            return "CASE WHEN e.search_alias='' THEN e.name"+like+
                   " WHEN e.search_alias IS NULL THEN name_contains(e.name,$0) ELSE e.search_alias"+like+" END";
        }

        internal AnalysisPage Search(NavFrame f,Snapshot snapshot,Dictionary<string,Preference> prefs,CancellationToken token,PrivateSpace privacy=null)
        {
            token.ThrowIfCancellationRequested();
            var output=new AnalysisPage {Note="查找应用、游戏、项目、文件夹及文件。每项标注所在磁盘。"};
            string query=SearchText.Key(f.Query.Trim());
            if(query.Length==0)return output;
            if(f.Size<1 || f.Page<0)throw new ArgumentOutOfRangeException();
            searches.Wait(token);
            try{ReadPage();}
            finally{searches.Release();}
            // 读事务和连接释放也可能耗时。全部收尾后再决定是否把这一页交给调用方。
            Phase?.Invoke("search-closed");
            token.ThrowIfCancellationRequested();
            return output;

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
                if(disks.Length==0 || query.IndexOf('\0')>=0)return;
                using var db=new IndexSql(FileName,false,searchReader:true);
                using var cancel=db.CancelOn(token);
                db.EnableNameSearch(query);
                var args=new List<object>{query,0,0};
                string pattern=null;
                if(db.HasAlias && query.Length<=4096)
                {
                    pattern="$"+args.Count;
                    args.Add(SearchText.Pattern(query));
                }
                var match=NameMatch(db,pattern,query.IndexOfAny(new[]{'%','_','\\'})>=0);
                bool indexed=db.HasSearchIndex;
                var pages=new List<string>();
                var counts=new List<string>();
                foreach(var disk in disks)
                {
                    token.ThrowIfCancellationRequested();
                    string g="$"+args.Count;
                    args.Add(Active(db,disk));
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

                // 同一读事务固定 head、修订、可见数和当前页。深页先计数，末尾可反向读取。
                long Count()=>db.Long("SELECT sum(c) FROM ("+string.Join(" UNION ALL ",counts)+")",args.ToArray());
                int take=f.Size-output.Items.Count;
                long skip=Math.Max(0,offset-hits.Count);
                long rows=take==0 || skip>=4096 ? Count() : -1;
                if(take>0 && (rows<0 || skip<rows))
                {
                    int seen=0;
                    bool reverse=false;
                    if(rows>=0)(reverse,skip,take)=SearchOrder.Slice(rows,skip,take);
                    args[1]=rows<0?(long)take+1:take;
                    args[2]=skip;
                    string forward=f.ByName?"title,g,n":"amount DESC,g,n";
                    string backward=f.ByName?"title DESC,g DESC,n DESC":"amount,g DESC,n DESC";
                    string sql="WITH matches AS MATERIALIZED ("+string.Join(" UNION ALL ",pages)+
                        " ORDER BY "+(reverse?backward:forward)+@" LIMIT $1 OFFSET $2)
SELECT h.vol,e.name,e.k,e.folder,ifnull(e.dir,p.dir),hit.amount,
 e.logical,d.kind,d.owner,d.role,d.why,d.related,e.bill
 FROM matches hit CROSS JOIN head h ON h.g=hit.g CROSS JOIN entry e ON e.g=hit.g AND e.n=hit.n
 LEFT JOIN entry p ON p.g=e.g AND p.n=e.p LEFT JOIN decision d ON d.t=CASE WHEN e.bill=0 THEN e.tag ELSE e.bill END
 ORDER BY "+(f.ByName?"hit.title COLLATE NOCASE":"hit.amount DESC")+",hit.g,hit.n";
                    db.Read(sql,r=>
                    {
                        if(++seen>take)return;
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
                    if(rows<0 && seen<=take && (seen!=0 || skip==0))rows=skip+seen;
                }
                if(rows<0)rows=Count();
                token.ThrowIfCancellationRequested();
                output.Total=(int)Math.Min(int.MaxValue,hits.Count+rows);
                output.Note="跨盘搜索 · "+hits.Count+" 个应用或分类对象，"+rows.ToString("N0")+" 个文件或目录。搜索结果按路径展示，不参与容量合计。";
                output.CanAccelerate=!indexed || pattern!=null && db.UsedNameFallback;
                if(output.CanAccelerate)output.Note+="可用“加速搜索”更新旧索引，无需重新扫描磁盘。";
            }
        }

    }
}
