using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace SpaceManager
{
    // 目录项是一次只读查询结果。实体的身份由卷和带创建时间的文件标识组成。
    // 单独保留最后路径，原位新文件不继承旧项目的身份。
    internal sealed class CatalogEntry
    {
        internal string Volume="",Key="",Path="",Kind="",Owner="",Title="",Role="",Reason="",Related="";
        internal long Bytes,Logical,Changed,Count,Flags;
        internal bool Folder,Charged,Offline;
        internal CatalogEntry Poster;
        internal string Name => System.IO.Path.GetFileName(Path);
        internal string Identity => Volume+"|"+Key;
        internal string Type => Folder?"文件夹":System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant();
        internal bool MatchesCurrent(bool requireVersion=false)
        {
            try
            {
                if(Offline || Key.Length==0 || !Ntfs.IsDrivePath(Path) || !Ntfs.LocalDrive(Path) ||
                    !Ntfs.SafeParents(Path,out _) || Ntfs.VolumeAt(Path).Id!=Volume)return false;
                using var h=Ntfs.Open(Path);
                var f=Ntfs.Fact(h,Path);
                return !Ntfs.Indirect(f.Flags) && f.Folder==Folder && f.TagKey==Key &&
                    (!requireVersion || Changed==f.Changed) && Ntfs.Same(Ntfs.FinalName(h),Path);
            }
            catch(Exception e) when(Discovery.Recoverable(e)){return false;}
        }
        internal StoragePart ToPart()=>new StoragePart{
            Owner=Owner,Kind=Kind,Title=Name,Role=Role,Reason=Reason,Path=Path,Bytes=Bytes,
            Files=Count,Association=Related,Entry=this
        };
    }

    internal sealed class CatalogPage
    {
        internal readonly List<CatalogEntry> Rows=new List<CatalogEntry>();
        internal bool HasMore;
        internal long TotalBytes,TotalFiles,HiddenBytes;
        internal long VisibleBytes=>TotalBytes-HiddenBytes;
    }

    internal sealed partial class FileIndex
    {
        private static void RegisterVisibility(IndexSql db,PrivateSpace privacy)
        {
            db.Db.CreateFunction<string,string,string,string,bool>("display_entry",(volume,key,owner,path)=>
                !privacy.Owner(owner,volume) && !privacy.Path(volume,path,key));
        }
        // volume 仅为内部列名或参数名，文件名、路径和查询均保持参数化。
        private static string VisibleEntry(string volume)=>@" AND display_entry("+volume+@",e.k,
(SELECT owner FROM decision WHERE t=CASE WHEN e.bill>0 THEN e.bill ELSE e.tag END),
CASE WHEN e.folder=1 THEN e.dir ELSE rtrim((SELECT dir FROM entry WHERE g=e.g AND n=e.p),'\')||'\'||e.name END) ";
        private const string ChargedFiles="folder=0 AND skip IS NULL AND bill>0 AND bytes>0";
        private const string EmptyFiles="folder=0 AND skip IS NULL AND bill>0 AND bytes=0";
        internal const string CatalogSchema="CREATE INDEX IF NOT EXISTS by_size ON entry(g,bytes DESC,n,bill) WHERE "+ChargedFiles+
            ";CREATE INDEX IF NOT EXISTS by_empty_charge ON entry(g,bill) WHERE "+EmptyFiles;

        private const string CatalogColumns=@"e.k,ifnull(e.dir,p.dir),e.name,e.folder,e.flags,e.changed,
CASE WHEN e.folder=1 THEN (SELECT coalesce(sum(bytes),0) FROM roll WHERE g=e.g AND n=e.n) ELSE e.bytes END,
ifnull(e.logical,0),CASE WHEN e.folder=1 THEN (SELECT coalesce(sum(files),0) FROM roll WHERE g=e.g AND n=e.n) ELSE 1 END,
e.bill,d.kind,d.owner,d.title,d.role,d.why,d.related";
        private const string CatalogJoins=@" LEFT JOIN entry p ON p.g=e.g AND p.n=e.p
LEFT JOIN decision d ON d.g=e.g AND d.t=CASE WHEN e.bill>0 THEN e.bill ELSE e.tag END ";
        private static CatalogEntry ReadEntry(SqliteDataReader row,Volume v)
        {
            string Text(int n)=>row.IsDBNull(n)?"":row.GetString(n);
            bool folder=row.GetInt64(3)==1;
            return new CatalogEntry{Volume=v.Id,Key=Text(0),Path=folder?Text(1):Ntfs.Combine(Text(1),Text(2)),
                Folder=folder,Flags=row.GetInt64(4),Changed=row.GetInt64(5),Bytes=row.GetInt64(6),Logical=row.GetInt64(7),
                Count=row.GetInt64(8),Charged=folder || row.GetInt64(9)>0,Kind=Text(10),Owner=Text(11),Title=Text(12),
                Role=Text(13),Reason=Text(14),Related=Text(15),Offline=!v.Online};
        }

        // 在同一只读事务里解析一批引用，可跨盘。优先返回原路径，硬链接的其他名称不产生第二份占用。
        internal static CatalogEntry ByKey(IndexSql db,Volume v,string key,string preferred="")
        {
            if(v==null || v.Generation<=0 || string.IsNullOrEmpty(key))return null;
            var g=Active(db,v);
            CatalogEntry result=null;
            db.Read("SELECT "+CatalogColumns+" FROM entry e INDEXED BY by_identity "+CatalogJoins+@"
WHERE e.g=$0 AND e.k=$1 AND e.k<>'' AND e.n>1 AND e.skip IS NULL ORDER BY e.bill DESC,e.n",r=>{
                var current=ReadEntry(r,v);
                if(result==null || Ntfs.Same(preferred,current.Path))result=current;
            },g,key);
            return result;
        }
        internal static CatalogEntry AtPath(IndexSql db,Volume v,string path)
        {
            if(v==null || v.Generation<=0 || !Ntfs.IsDrivePath(path) || !Ntfs.Under(path,v.IndexRoot))return null;
            var g=Active(db,v);
            var parent=FindFolder(db,g,Path.GetDirectoryName(path));
            if(parent==null)return null;
            CatalogEntry result=null;
            db.Read("SELECT "+CatalogColumns+" FROM entry e INDEXED BY by_parent "+CatalogJoins+@"
WHERE e.g=$0 AND e.p=$1 AND e.name=$2 COLLATE NOCASE AND e.k<>'' AND e.skip IS NULL ORDER BY e.name=$2",r=>{
                var current=ReadEntry(r,v);
                if(Ntfs.Same(path,current.Path))result=current;
            },g,parent.Id,Path.GetFileName(path));
            return result;
        }
        internal CatalogEntry AtPath(Volume v,string path)
        {
            if(!Exists)return null;
            using var db=Read();
            return AtPath(db,v,path);
        }

        // 文件类直接投影为实际计量的文件。只读取每盘需要的前若干项，跨盘归并保留稳定顺序。
        // 对旧索引可读，下一次写入时自动创建大小索引。
        internal CatalogPage CategoryFiles(IEnumerable<Volume> volumes,string kind,int offset,int size,CancellationToken token,PrivateSpace privacy=null)
        {
            if(!Kind.ByFile(kind) || size is <1 or >512 || offset<0)
                throw new ArgumentOutOfRangeException();
            var page=new CatalogPage();
            using var db=Read();
            using var cancel=db.CancelOn(token);
            bool ordered=db.Long("SELECT 1 FROM sqlite_master WHERE type='index' AND name='by_size'")!=0;
            var hint=ordered?" INDEXED BY by_size ":" ";
            bool hasEmpty=db.Long("SELECT 1 FROM sqlite_master WHERE type='index' AND name='by_empty_charge'")!=0;
            var scope=new List<Volume>();
            var sources=new List<string>();
            var args=new List<object>{kind,offset,size+1};
            string firstPage=null;
            var omitted=new Dictionary<long,HashSet<string>>();
            if(privacy?.Active==true)
                db.Db.CreateFunction<long,string,bool>("display_owner",(g,owner)=>!omitted.TryGetValue(g,out var ids) || !ids.Contains(owner));
            foreach(var v in volumes.GroupBy(x=>x.Id,Info.CI).Select(x=>x.First()).OrderBy(x=>x.Id,Info.CI))
            {
                token.ThrowIfCancellationRequested();
                if(v.Generation<=0 || !v.Breakdown.Any(p=>p.Kind==kind && p.Bytes>0))continue;
                var g=Active(db,v);
                var parts=v.Breakdown.Where(x=>x.Kind==kind).ToArray();
                page.TotalBytes=checked(page.TotalBytes+parts.Sum(x=>x.Bytes));
                string extra="",skip="";
                var visible=parts;
                if(privacy?.Active==true)
                {
                    var excluded=parts.Where(p=>privacy.Hidden(p,v.Id)).ToArray();
                    if(excluded.Length>0)
                    {
                        var owners=omitted[g]=new HashSet<string>(excluded.Select(p=>p.Owner),Info.CI);
                        visible=parts.Where(p=>!owners.Contains(p.Owner)).ToArray();
                        page.HiddenBytes+=excluded.Sum(p=>p.Bytes);
                        extra=" AND display_owner(g,owner)";
                    }
                }
                bool noEmpty=hasEmpty && db.Long("SELECT 1 FROM entry INDEXED BY by_empty_charge WHERE g=$0 AND "+EmptyFiles+" LIMIT 1",g)==0;
                long zero=noEmpty?0:db.Long("SELECT count(*) FROM entry "+(hasEmpty?"INDEXED BY by_empty_charge ":"")+
                    "WHERE g=$0 AND "+EmptyFiles+" AND bill IN (SELECT t FROM decision WHERE g=$0 AND kind=$1"+extra+")",g,kind);
                long total=Math.Max(0,visible.Sum(x=>x.Files)-zero);
                if(privacy?.HasFiles==true)
                {
                    // 用带创建时间的文件身份点查实际计费行，处理重命名、硬链接和同名替换。
                    var hidden=new HashSet<long>();
                    foreach(var item in privacy.Items.Where(i=>i.Key!="" && Info.CI.Equals(i.Volume,v.Id)))
                    {
                        token.ThrowIfCancellationRequested();
                        db.Read("SELECT n,bytes FROM entry INDEXED BY by_identity WHERE g=$0 AND k<>'' AND k=$1 AND "+ChargedFiles+
                            " AND bill IN (SELECT t FROM decision WHERE g=$0 AND kind=$2"+extra+")",r=>{
                                if(hidden.Add(r.GetInt64(0)))page.HiddenBytes+=r.GetInt64(1);
                            },g,item.Key,kind);
                    }
                    total-=hidden.Count;
                    // 仅拼接来自整型列的内部行号，避免大量隐藏项超过 SQLite 的参数上限。
                    if(hidden.Count>0)skip=" AND n NOT IN ("+string.Join(",",hidden.Select(x=>x.ToString(System.Globalization.CultureInfo.InvariantCulture)))+")";
                }
                page.TotalFiles=checked(page.TotalFiles+Math.Max(0,total));
                var parameter="$"+args.Count;
                // 只在单盘、无隐藏条件、浅页时试读大小索引前段。找不到额外一项时仍执行完整查询。
                if(scope.Count==0 && ordered && privacy?.Active!=true && (long)offset+size<=256 && total>(long)offset+size)
                    firstPage="SELECT e.g,e.n,e.bytes,0 AS disk FROM (SELECT g,n,bytes,bill FROM entry"+hint+
                        " WHERE g="+parameter+" AND "+ChargedFiles+@" ORDER BY bytes DESC,n LIMIT 1024) e
 CROSS JOIN decision d ON d.t=e.bill AND d.g=e.g WHERE d.kind=$0 ORDER BY e.bytes DESC,e.n";
                sources.Add("SELECT g,n,bytes,"+scope.Count+" AS disk FROM entry"+hint+" WHERE g="+parameter+" AND "+ChargedFiles+
                    " AND bill IN (SELECT t FROM decision WHERE g="+parameter+" AND kind=$0"+extra+")"+skip+" ORDER BY bytes DESC,n");
                args.Add(g);scope.Add(v);
            }
            if(sources.Count==0)return page;
            // 同大小文件可能有数十万，单盘按索引直接截取，多盘先限制每支，再归并可见页。
            string ranked=sources.Count==1?sources[0]:string.Join(" UNION ALL ",sources.Select(q=>
                "SELECT * FROM ("+q+" LIMIT ($1+$2))"))+" ORDER BY bytes DESC,disk,n";
            void Fetch(string selection)
            {
                var sql="WITH ranked AS MATERIALIZED ("+selection+
                    " LIMIT $2 OFFSET $1) SELECT "+CatalogColumns+
                    ",a.disk FROM ranked a CROSS JOIN entry e ON e.g=a.g AND e.n=a.n "+CatalogJoins+
                    " ORDER BY a.bytes DESC,a.disk,a.n";
                db.Read(sql,r=>{
                    if(page.Rows.Count==size){page.HasMore=true;return;}
                    page.Rows.Add(ReadEntry(r,scope[r.GetInt32(16)]));
                },args.ToArray());
            }
            if(sources.Count==1 && firstPage!=null)
            {
                Fetch(firstPage);
                if(page.HasMore)return page;
                page.Rows.Clear();
            }
            Fetch(ranked);
            return page;
        }

        // 合集和关系选择器只返回已发布索引中的具体文件或目录。路径查找将反斜杠、% 和 _ 视为普通字符。
        internal CatalogPage BrowseCatalog(IEnumerable<Volume> volumes,string query,int offset,int size,CancellationToken token,
            string parentPath=null,string kind=null,PrivateSpace privacy=null)
        {
            if(size is <1 or >200 || offset<0)throw new ArgumentOutOfRangeException();
            var page=new CatalogPage();
            if(!Exists)return page;
            using var db=Read();
            using var cancel=db.CancelOn(token);
            query=(query??"").Trim().Replace('/','\\');
            var pathQuery=query.Contains("\\");
            var pattern="%"+query.Replace(@"\",@"\\").Replace("%",@"\%").Replace("_",@"\_")+"%";
            var sources=new List<string>();
            var scope=new List<Volume>();
            var args=new List<object>{pattern,size+1,offset};
            if(privacy?.Active==true)RegisterVisibility(db,privacy);
            string byName=pathQuery?@"(CASE WHEN e.folder=1 THEN e.dir ELSE rtrim(p.dir,'\')||'\'||e.name END) LIKE $0 ESCAPE '\'":
                @"e.name LIKE $0 ESCAPE '\'";
            foreach(var v in volumes.Where(v=>v.Generation>0 && v.IndexError==null).GroupBy(v=>v.Id,Info.CI).Select(g=>g.First()).OrderBy(v=>v.Name,Info.CI))
            {
                token.ThrowIfCancellationRequested();
                if(parentPath!=null && !Ntfs.Inside(parentPath,v.IndexRoot))continue;
                long g=Active(db,v);
                var parent=parentPath==null?null:FindFolder(db,g,parentPath);
                if(parentPath!=null && parent==null)continue;
                string table=pathQuery?
                    "entry p INDEXED BY by_directory CROSS JOIN entry e INDEXED BY by_parent ON e.g=p.g AND e.p=p.n":"entry e";
                string joins=" ";
                if(kind!=null)joins+=" JOIN decision d ON d.g=e.g AND d.t=CASE WHEN e.bill>0 THEN e.bill ELSE e.tag END ";
                string where=" WHERE "+(pathQuery?"p.folder=1 AND p.g=$"+args.Count+" AND ":"")+
                    "e.g=$"+args.Count+" AND e.n>1 AND e.skip IS NULL AND e.k<>'' AND "+byName;
                args.Add(g);
                if(privacy?.Active==true){where+=VisibleEntry("$"+args.Count);args.Add(v.Id);}
                if(pathQuery && query.LastIndexOf('\\')>0)
                {
                    string pre=query.Substring(0,query.LastIndexOf('\\'));
                    where+=" AND p.dir LIKE $"+args.Count+@" ESCAPE '\'";
                    args.Add("%"+pre.Replace(@"\",@"\\").Replace("%",@"\%").Replace("_",@"\_")+"%");
                }
                if(parent!=null){where+=" AND e.p=$"+args.Count;args.Add(parent.Id);}
                if(kind!=null){where+=" AND d.kind=$"+args.Count+" AND (e.folder=1 OR e.bill>0)";args.Add(kind);}
                sources.Add("SELECT e.g,e.n,e.name,e.folder,"+scope.Count+" AS disk FROM "+table+joins+where);
                scope.Add(v);
            }
            if(sources.Count==0)return page;
            string order=parentPath!=null?"5,4 DESC,3 COLLATE NOCASE,2":"5,2";
            string whereOrder=parentPath!=null?"a.disk,a.folder DESC,a.name COLLATE NOCASE,a.n":"a.disk,a.n";
            db.Read("WITH ranked AS MATERIALIZED ("+string.Join(" UNION ALL ",sources)+" ORDER BY "+order+
                " LIMIT $1 OFFSET $2) SELECT "+CatalogColumns+",a.disk FROM ranked a CROSS JOIN entry e ON e.g=a.g AND e.n=a.n "+
                CatalogJoins+" ORDER BY "+whereOrder,r=>{
                    if(page.Rows.Count==size){page.HasMore=true;return;}
                    page.Rows.Add(ReadEntry(r,scope[r.GetInt32(16)]));
                },args.ToArray());
            return page;
        }
    }
}
