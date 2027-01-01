using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SpaceManager
{
    internal sealed partial class FileIndex
    {
        internal static void BeginWork(IndexSql db)
        {
            db.Exec(@"CREATE TEMP TABLE IF NOT EXISTS work(n INTEGER PRIMARY KEY,assign INTEGER NOT NULL);
CREATE TEMP TABLE IF NOT EXISTS touched(k TEXT PRIMARY KEY) WITHOUT ROWID;
DELETE FROM work; DELETE FROM touched;");
        }
        private static void Parents(IndexSql db,long g)
        {
            db.Exec(@"WITH RECURSIVE ancestors(n) AS (
 SELECT n FROM work UNION SELECT e.p FROM ancestors a CROSS JOIN entry e ON e.g=$0 AND e.n=a.n WHERE e.p>0)
INSERT OR IGNORE INTO work SELECT n,0 FROM ancestors",g);
        }
        internal static void Assign(IndexSql db,long g,LocalClassifier classifier,Definitions defs,bool all,bool staging,
            CancellationToken token,IProgress<ProgressInfo> progress,bool localRefresh=false)
        {
            // 只有事件范围完全位于根目录下方时，根目录才可能只受子目录汇总影响。
            bool patchRoot=localRefresh && !all && !staging && db.Long("SELECT 1 FROM work WHERE n=1")==0;
            if(all)db.Exec("INSERT OR REPLACE INTO work SELECT n,1 FROM entry INDEXED BY by_level WHERE g=$0 AND folder=1 AND k<>''",g);
            else Parents(db,g);
            classifier.UseEvidence(db,g);
            classifier.LoadGameEvidence(db,g);
            classifier.LoadPlatforms(db,g);
            classifier.LoadPackageEvidence(db,g);
            if (all && db.Long("SELECT count(*) FROM sqlite_master WHERE name='package_root' AND type='table'")>0)
                db.Exec(@"INSERT OR IGNORE INTO work SELECT e.p,0 FROM package_root b CROSS JOIN entry e ON b.g=e.g AND b.n=e.n WHERE b.g=$0 AND b.attached=1",g);
            // 只保留后续还有子目录要分类的父级。最后一个直接子目录用完即可释放路径和边界信息。
            var ordered=new List<(long Id,bool Assign)>();
            var parents=new Dictionary<long,(int Last,FolderFacts Folder)>();
            db.Read(@"SELECT e.n,w.assign,e.p FROM work w CROSS JOIN entry e ON e.g=$0 AND e.n=w.n
 WHERE e.folder=1 AND e.k<>'' ORDER BY e.depth,e.n",r=>
            {
                parents[r.GetInt64(2)]=(ordered.Count,null);
                ordered.Add((r.GetInt64(0),r.GetInt32(1)==1));
            },g);
            var children=new List<IndexedChild>();
            var timer=Stopwatch.StartNew();
            var commit=Stopwatch.StartNew();
            int count=0,steps=0;
            for(int pos=0;pos<ordered.Count;pos++)
            {
                var item=ordered[pos];
                token.ThrowIfCancellationRequested();
                var folder=new FolderFacts{Id=item.Id};
                long lastTag=0;
                db.Read("SELECT p,dir,k,tag,marker FROM entry WHERE g=$0 AND n=$1",r=>{
                    folder.Parent=r.GetInt64(0);folder.Path=r.GetString(1);folder.Key=r.GetString(2);lastTag=r.GetInt64(3);
                    if(!r.IsDBNull(4))folder.Mark=r.GetString(4);
                },g,item.Id);
                var prior=parents[folder.Parent];
                var parent=prior.Folder;
                if(prior.Last==pos)parents.Remove(folder.Parent);
                if(parents.TryGetValue(folder.Id,out var needed))parents[folder.Id]=(needed.Last,folder);
                if(!item.Assign)
                {
                    folder.Boundary=defs.Get(lastTag);
                    folder.Scope=classifier.Location(folder,parent);
                    folder.Extra=classifier.Extra(folder,parent);
                    continue;
                }
                children.Clear();
                // 无人工规则及登记文件时，局部核对只需要旧分类。仅在分类改变时，
                // 在同一事务内把对应的文件身份交给硬链接核对，不逐项解码未变的键。
                bool needKeys=classifier.NeedsChildKeys(folder);
                bool tagOnly=!all && !needKeys;
                bool fresh=staging && all && !needKeys;
                const string scope=" FROM entry INDEXED BY by_parent WHERE g=$0 AND p=$1 AND skip IS NULL ORDER BY n";
                string query=fresh?"SELECT n,name,folder,marker"+scope:
                    tagOnly?"SELECT n,name,folder,marker,tag"+scope:"SELECT n,name,folder,marker,k,tag,bill"+scope;
                db.Read(query,r=>
                {
                    if((children.Count&255)==0)token.ThrowIfCancellationRequested();
                    var child=new IndexedChild{Id=r.GetInt64(0),Name=r.GetString(1),Folder=r.GetInt32(2)==1,
                        Marker=r.IsDBNull(3)?"":r.GetString(3)};
                    if(tagOnly)child.Tag=r.GetInt64(4);
                    else if(!fresh)
                    {
                        child.Key=r.GetString(4);child.Tag=r.GetInt64(5);child.Bill=r.GetInt64(6);
                    }
                    children.Add(child);
                },g,item.Id);
                classifier.DecideFolder(folder,parent,children);
                if(folder.Protect!=(folder.Mark=="protect"))db.Exec("UPDATE entry SET marker=$2 WHERE g=$0 AND n=$1",g,item.Id,folder.Protect?"protect":null);
                long dirTag=defs.Index(folder.Boundary);
                if(dirTag!=lastTag)db.Exec("UPDATE entry SET tag=$2 WHERE g=$0 AND n=$1",g,item.Id,dirTag);
                foreach(var child in children)
                {
                    if(child.Folder)continue;
                    if((steps++ & 255)==0)token.ThrowIfCancellationRequested();
                    var owner=classifier.DecideFile(folder,child);
                    var tag=ReferenceEquals(owner,folder.Boundary)?dirTag:defs.Index(owner);
                    if(tag==0)throw new InvalidDataException("未生成文件分类。");
                    if(child.Tag!=tag || all && child.Bill!=tag)
                    {
                        db.AssignEntry(g,child.Id,tag);
                        if(!all)db.TouchEntry(g,child.Id);
                    }
                    if(staging && (steps>=24576 || (steps&255)==0 && commit.ElapsedMilliseconds>=450))
                    {
                        db.Commit();db.Begin();steps=0;commit.Restart();
                    }
                }
                count++;
                if(timer.ElapsedMilliseconds>220)
                {
                    progress?.Report(new ProgressInfo{Step=IndexStep.Ownership,Stage="在本机识别归属",Caption=count.ToString("N0")+" / "+ordered.Count.ToString("N0")+" 个目录",Progress=(double)count/ordered.Count});
                    timer.Restart();
                }
            }
            db.Phase?.Invoke("classified");
            progress?.Report(new ProgressInfo{Step=IndexStep.Totals,Stage="去重汇总"});
            if(ResolveLinks(db,g,defs,all,token))patchRoot=false;
            db.Phase?.Invoke("deduplicated");
            if(!all)Parents(db,g);
            Summarize(db,g,staging,token,progress,patchRoot);
            db.Phase?.Invoke("summarized");
        }
        private static IEnumerable<string> TouchedKeys(IndexSql db,long g,bool all)
        {
            // 同一事务内 touched 到此已固定。用主键续读，避免一次持有全部文件身份。
            // 批量改归属可能触及数千项。只剩一个有效路径且已经按其分类计量时，
            // Apply 没有任何字段要改。多路径、主路径刚被移除后未重新计量的行、旧库空值及异常类型仍逐一读取。
            bool filter=!all && db.Long("SELECT 1 FROM touched LIMIT 1 OFFSET 127")!=0;
            const string pending=@"SELECT k FROM touched t WHERE t.k>$0 AND (
 SELECT count(*)>1 OR max(e.tag IS NOT e.bill OR typeof(e.n)<>'integer' OR typeof(e.p)<>'integer'
  OR typeof(e.tag)<>'integer' OR typeof(e.bill)<>'integer' OR typeof(e.changed)<>'integer'
  OR typeof(e.bytes)<>'integer' OR typeof(e.logical)<>'integer' OR typeof(e.links)<>'integer')
 FROM entry e INDEXED BY by_identity WHERE e.g=$1 AND e.k=t.k AND e.k<>'' AND e.folder=0 AND e.skip IS NULL)
 ORDER BY t.k LIMIT 1024";
            var page=new List<string>(1024);
            string after="";
            do
            {
                page.Clear();
                if(filter)db.Read(pending,r=>page.Add(r.GetString(0)),after,g);
                else db.Read("SELECT k FROM touched WHERE k>$0 ORDER BY k LIMIT 1024",r=>page.Add(r.GetString(0)),after);
                foreach(var key in page)yield return key;
                if(page.Count!=1024)yield break;
                after=page[page.Count-1];
            }while(true);
        }
        private readonly record struct LinkDetail(long Id,long Parent,long Tag,long Bytes,long Bill,long Changed,long Logical,long Links)
        {
            internal bool NewerThan(LinkDetail other)=>Changed>other.Changed || Changed==other.Changed && Id>other.Id;
        }
        [StructLayout(LayoutKind.Sequential)]
        private readonly record struct LinkInput(long Id,long Changed,long Bill,long Charge);
        [StructLayout(LayoutKind.Sequential)]
        private readonly record struct LinkGroup(long Start,long Latest,long End,long Charge);
        private static bool ResolveLinks(IndexSql db,long g,Definitions defs,bool all,CancellationToken token)
        {
            bool rootChanged=false;
            // 先从身份索引筛出重复键，再在下方核对有效文件。唯一键不必逐个回表。
            if(all)db.Exec(@"INSERT OR IGNORE INTO touched SELECT k FROM entry INDEXED BY by_identity WHERE g=$0 AND k<>'' GROUP BY k HAVING count(*)>1",g);
            var links=new List<LinkDetail>();
            bool native=RustKernel.Enabled(RustKernel.Links);
            var batch=native?new List<LinkDetail>():null;
            var input=native?new List<LinkInput>():null;
            var groups=native?new List<LinkGroup>():null;
            foreach(string key in TouchedKeys(db,g,all))
            {
                token.ThrowIfCancellationRequested();
                links.Clear();
                db.Read(@"SELECT n,p,tag,bytes,bill,changed,logical,links FROM entry INDEXED BY by_identity WHERE g=$0 AND k=$1 AND k<>'' AND folder=0 AND skip IS NULL ORDER BY n",
                    r=>links.Add(new LinkDetail(r.GetInt64(0),r.GetInt64(1),r.GetInt64(2),r.GetInt64(3),r.GetInt64(4),r.GetInt64(5),r.GetInt64(6),r.GetInt64(7))),g,key);
                if(links.Count==0)continue;
                long bill=links[0].Tag;
                if(links.Count>1)
                {
                    var uses=links.Select(l=>defs.Get(l.Tag)).ToArray();
                    if(uses.Any(x=>x==null))throw new InvalidDataException("硬链接归属缺失。");
                    if(uses.Select(x=>x.Owner).Distinct(Info.CI).Count()>1)
                    {
                        var parties=Ownership.MergeLinks(uses.Select(x=>x.Category==Kind.Shared?x.Related:x.Owner).ToArray());
                        bill=defs.Index(Ownership.Shared("同一文件多个路径","同卷文件标识相同，跨对象只记一次。",parties));
                    }
                }
                if(!native || links.Count>8192){Apply(links,0,links.Count,bill,-1);continue;}
                if(batch.Count+links.Count>8192)Flush();
                groups.Add(new LinkGroup(batch.Count,-1,batch.Count+links.Count,bill));
                batch.AddRange(links);
                for(int i=0;i<links.Count;i++)
                    input.Add(new LinkInput(links[i].Id,links[i].Changed,links[i].Bill,i==0?bill:0));
            }
            if(native)Flush();
            return rootChanged;

            void Flush()
            {
                if(groups.Count==0)return;
                var result=new LinkGroup[groups.Count];
                int n=RustKernel.Process(RustKernel.Links,MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(input)),
                    MemoryMarshal.AsBytes(result.AsSpan()),token);
                bool valid=n==groups.Count;
                for(int j=0;valid && j<n;j++)
                {
                    var r=result[j];
                    valid=r.Start==groups[j].Start && r.End==groups[j].End && r.Charge==groups[j].Charge &&
                        r.Latest>=r.Start && r.Latest<r.End;
                    // 边界合法的编号仍可能指向旧属性。写入前核对时间和同时间下的编号优先级。
                    if(valid)
                    {
                        var latest=batch[(int)r.Latest];
                        for(int i=(int)r.Start;i<r.End;i++)
                            if(batch[i].NewerThan(latest)){valid=false;break;}
                    }
                }
                for(int j=0;j<groups.Count;j++)
                {
                    token.ThrowIfCancellationRequested();
                    var r=valid?result[j]:groups[j];
                    Apply(batch,(int)r.Start,(int)r.End,r.Charge,(int)r.Latest);
                }
                batch.Clear();groups.Clear();input.Clear();
            }

            // 每个卷、每个实体单独按 n 升序。主计费路径与最新属性来源可能不同。
            void Apply(List<LinkDetail> rows,int start,int end,long bill,int source)
            {
                var latest=rows[source<0?start:source];
                if(source<0)
                    for(int i=start+1;i<end;i++)
                        if(rows[i].NewerThan(latest))latest=rows[i];
                for(int i=start;i<end;i++)
                {
                    var link=rows[i];
                    var charge=i==start?bill:0;
                    if(charge==link.Bill && link.Bytes==latest.Bytes && link.Logical==latest.Logical && link.Links==latest.Links &&
                       link.Changed==latest.Changed)continue;
                    db.Exec("UPDATE entry SET bill=$2,bytes=$3,logical=$4,changed=$5,links=$6 WHERE g=$0 AND n=$1",
                        g,link.Id,charge,latest.Bytes,latest.Logical,latest.Changed,latest.Links);
                    db.Exec("INSERT OR IGNORE INTO work VALUES($0,0)",link.Parent);
                    if(link.Parent==1)rootChanged=true;
                }
            }
        }

        // 只读出本次处理的一级子目录，改动前减、改动后加，计算每个归属在根目录的净变化。
        private const string BranchTotals=@"SELECT r.t,sum(r.bytes),sum(r.logical),sum(r.files)
 FROM work w CROSS JOIN entry e ON e.g=$0 AND e.n=w.n
 CROSS JOIN roll r ON r.g=e.g AND r.n=e.n WHERE e.p=1 AND e.folder=1 GROUP BY r.t";
        private static bool ApplyRootDelta(IndexSql db,long g)
        {
            db.Exec(@"UPDATE root_delta SET bytes=-bytes,logical=-logical,files=-files;
INSERT INTO root_delta "+BranchTotals+@"
 ON CONFLICT(t) DO UPDATE SET bytes=excluded.bytes+root_delta.bytes,
 logical=excluded.logical+root_delta.logical,files=excluded.files+root_delta.files",g);
            db.Exec(@"
INSERT INTO roll(g,n,t,bytes,logical,files)
 SELECT $0,1,t,bytes,logical,files FROM root_delta WHERE bytes<>0 OR logical<>0 OR files<>0
 ON CONFLICT(g,n,t) DO UPDATE SET bytes=roll.bytes+excluded.bytes,
 logical=roll.logical+excluded.logical,files=roll.files+excluded.files",g);
            if(db.Long(@"SELECT 1 FROM root_delta x CROSS JOIN roll r ON r.g=$0 AND r.n=1 AND r.t=x.t
 WHERE r.bytes<0 OR r.logical<0 OR r.files<0 OR (r.files=0 AND (r.bytes<>0 OR r.logical<>0))
 OR typeof(r.bytes)<>'integer' OR typeof(r.logical)<>'integer' OR typeof(r.files)<>'integer' LIMIT 1",g)!=0)return false;
            db.Exec("DELETE FROM roll WHERE g=$0 AND n=1 AND t IN (SELECT t FROM root_delta) AND files=0",g);
            return true;
        }

        private static void Summarize(IndexSql db,long g,bool staging,CancellationToken token,IProgress<ProgressInfo> progress,bool patchRoot)
        {
            var ids=new List<long>();
            db.Read(@"SELECT e.n FROM work w CROSS JOIN entry e ON e.g=$0 AND e.n=w.n WHERE e.folder=1 ORDER BY e.depth DESC",
                r=>ids.Add(r.GetInt64(0)),g);
            patchRoot=patchRoot && ids.Count is >1 and <=128 && ids[ids.Count-1]==1 &&
                db.Long("SELECT 1 FROM roll WHERE g=$0 AND n=1 LIMIT 1 OFFSET 512",g)!=0;
            if(patchRoot)
                db.Exec(@"CREATE TEMP TABLE root_delta(t INTEGER PRIMARY KEY,bytes INTEGER,logical INTEGER,files INTEGER);
INSERT INTO root_delta(t,bytes,logical,files) "+BranchTotals,g);
            var sw=Stopwatch.StartNew();int count=0;
            RollBatch batch=null;
            foreach(var dir in ids)
            {
                token.ThrowIfCancellationRequested();
                if(patchRoot && dir==1 && ApplyRootDelta(db,g))continue;
                if(!RustKernel.Enabled(RustKernel.Totals) || !TryTotals(db,g,dir,token,batch??=new RollBatch()))
                    db.Exec(@"DELETE FROM roll WHERE g=$0 AND n=$1;
INSERT INTO roll(g,n,t,bytes,logical,files)
SELECT $0,$1,t,sum(bytes),sum(logical),sum(files) FROM ("+RollInput+") GROUP BY t;",g,dir);
                if(staging && ++count%4000==0){db.Commit();db.Begin();}
                if(sw.ElapsedMilliseconds>240)
                {
                    progress?.Report(new ProgressInfo{Step=IndexStep.Totals,Stage="核对目录与磁盘用量",Detail="按文件身份去重",Caption="正在汇总目录"});
                    sw.Restart();
                }
            }
        }
        internal const string RollInput=@"SELECT bill t,bytes,logical,1 files FROM entry INDEXED BY by_parent WHERE g=$0 AND p=$1 AND bill>0
 UNION ALL
 SELECT r.t,r.bytes,r.logical,r.files FROM entry c INDEXED BY by_parent CROSS JOIN roll r ON r.g=c.g AND r.n=c.n
 WHERE c.g=$0 AND c.p=$1 AND c.folder=1";
        [StructLayout(LayoutKind.Sequential)]
        internal readonly record struct RollRow(long Tag,long Bytes,long Logical,long Files);
        private sealed class RollBatch
        {
            internal readonly List<RollRow> Rows=new();
            internal RollRow[] Result=Array.Empty<RollRow>();
            private readonly Dictionary<long,(long Bytes,long Logical,long Files)> remaining=new();

            // 在替换原账目前按标签逐项扣回，防止有效长度掩盖错误数值或漏组。
            internal bool Matches(ReadOnlySpan<RollRow> output,CancellationToken token)
            {
                remaining.Clear();
                long last=0;
                foreach(var item in output)
                {
                    if(item.Tag<=last || item.Bytes<0 || item.Logical<0 || item.Files<=0)return false;
                    remaining.Add(item.Tag,(item.Bytes,item.Logical,item.Files));
                    last=item.Tag;
                }
                int step=0;
                foreach(var row in Rows)
                {
                    if((step++&255)==0)token.ThrowIfCancellationRequested();
                    if(!remaining.TryGetValue(row.Tag,out var sum) || row.Bytes<0 || row.Logical<0 || row.Files<=0 ||
                       row.Bytes>sum.Bytes || row.Logical>sum.Logical || row.Files>sum.Files)return false;
                    if(row.Files==sum.Files)
                    {
                        if(row.Bytes!=sum.Bytes || row.Logical!=sum.Logical)return false;
                        remaining.Remove(row.Tag);
                    }
                    else remaining[row.Tag]=(sum.Bytes-row.Bytes,sum.Logical-row.Logical,sum.Files-row.Files);
                }
                return remaining.Count==0;
            }
        }

        private static bool TryTotals(IndexSql db,long g,long dir,CancellationToken token,RollBatch batch)
        {
            // 仍由 C# 在同一事务内读写，仅借出当前目录的整数。无效输入及溢出走原 SQL。
            var rows=batch.Rows;
            rows.Clear();
            if(!db.ReadRollRows(g,dir,rows,token) || rows.Count==0)return false;
            if(batch.Result.Length<rows.Count)batch.Result=new RollRow[rows.Capacity];
            var result=batch.Result.AsSpan(0,rows.Count);
            result.Clear();
            int n=RustKernel.Process(RustKernel.Totals,MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(rows)),
                MemoryMarshal.AsBytes(result),token);
            if(n<1 || n>result.Length || !batch.Matches(result[..n],token))return false;
            db.Exec("DELETE FROM roll WHERE g=$0 AND n=$1",g,dir);
            for(int i=0;i<n;i++)
            {
                token.ThrowIfCancellationRequested();
                var r=result[i];
                db.Exec("INSERT INTO roll(g,n,t,bytes,logical,files) VALUES($0,$1,$2,$3,$4,$5)",g,dir,r.Tag,r.Bytes,r.Logical,r.Files);
            }
            return true;
        }
        internal const int PositionLimit=180;
        private static IEnumerable<StoragePart> Compact(IEnumerable<StoragePart> original)
        {
            // 汇总快照不随顶层文件夹数无限膨胀。尾部的每一项仍保存在卷索引，可按需分页。
            foreach(var bucket in original.GroupBy(x=>x.Kind))
            {
                var loose=new List<StoragePart>();
                foreach(var part in bucket)
                {
                    if(part.Owner.StartsWith("location:",StringComparison.Ordinal) || part.Owner.StartsWith("candidate:",StringComparison.Ordinal))loose.Add(part);
                    else yield return part;
                }
                var ordered=loose.OrderByDescending(x=>x.Bytes).ThenBy(x=>x.Owner,StringComparer.Ordinal).ToArray();
                foreach(var part in ordered.Take(PositionLimit))yield return part;
                if(ordered.Length<=PositionLimit)continue;
                var tail=ordered.Skip(PositionLimit).ToArray();
                yield return new StoragePart{Owner="more:"+bucket.Key,Title="其余 "+tail.Length.ToString("N0")+" 个位置",Kind=bucket.Key,
                    Files=tail.Sum(x=>x.Files),Bytes=tail.Sum(x=>x.Bytes),Reason="按位置汇总，展开查看所有目录"};
            }
        }
        private const string OverviewRows = @"SELECT d.kind,d.owner,d.title,d.role,d.why,d.related,d.origin,r.bytes,r.files,r.logical FROM roll r
CROSS JOIN decision d ON d.g=r.g AND d.t=r.t WHERE r.g=$0 AND r.n=1";
        // 大量零散位置的尾项在 SQL 中归并，保持与 More 的排序、分页和字节口径一致。
        private const string Loose = "(d.owner LIKE 'location:%' OR d.owner LIKE 'candidate:%')";
        private const string PositionSource=@" FROM roll r CROSS JOIN decision d ON d.t=r.t AND d.g=r.g
 WHERE r.g=$0 AND r.n=1 AND "+Loose;
        private const string SimplePositions=@"SELECT d.kind,d.owner,d.t,r.bytes amount,r.files,r.logical,1 same"+PositionSource;
        private const string GroupedPositions=@"SELECT d.kind,d.owner,min(d.t) t,sum(r.bytes) amount,sum(r.files) files,
 sum(r.logical) logical,min(d.origin)=max(d.origin) same"+PositionSource+" GROUP BY d.kind,d.owner";
        private const string RankedOverview=@"),
ranked AS (SELECT kind,t,amount,files,logical,same,row_number() OVER(PARTITION BY kind ORDER BY amount DESC,owner) num FROM positions)
SELECT d.kind,d.owner,d.title,d.role,d.why,d.related,CASE WHEN x.same THEN d.origin ELSE '' END,x.amount,x.files,x.logical
FROM ranked x CROSS JOIN decision d ON x.t=d.t WHERE num<=$1
UNION ALL SELECT kind,'more:'||kind,'其余 '||count(*)||' 个位置','','按位置汇总，展开查看所有目录','','',
sum(amount),sum(files),sum(logical) FROM ranked WHERE num>$1 GROUP BY kind
UNION ALL "+OverviewRows+" AND NOT "+Loose+" ORDER BY 8 DESC";
        private static string BoundedOverview(IndexSql db,long g)
        {
            // 覆盖索引先判定是否一处位置有多条决定。只有存在重复归属时才需分组与路径合并。
            bool grouped=db.Long(@"SELECT 1 FROM decision d INDEXED BY by_owner WHERE d.g=$0 AND "+Loose+
                " GROUP BY d.owner HAVING count(*)>1 LIMIT 1",g)!=0;
            return "WITH positions AS ("+(grouped?GroupedPositions:SimplePositions)+RankedOverview;
        }
        internal static void Account(IndexSql db,long g,Snapshot snapshot,Volume v,bool verifyAll)
        {
            var parts=new Dictionary<(string,string),StoragePart>();
            v.VerifiedProtected.Clear();
            db.Read("SELECT dir FROM entry INDEXED BY markers WHERE g=$0 AND folder=1 AND marker='protect' AND marker IS NOT NULL",r=>v.VerifiedProtected.Add(r.GetString(0)),g);
            var appMap=snapshot.Apps.ToDictionary(a=>a.Id,Info.CI);
            foreach(var app in snapshot.Apps)app.Roots.RemoveAll(r=>r.FromIndex && r.VolId==v.Id);
            var roots=snapshot.Apps.ToDictionary(a=>a.Id,a=>a.Roots.Where(r=>r.VolId==v.Id && !r.RequiresReview && !r.Historical).ToList(),Info.CI);
            foreach(var rr in roots.Values.SelectMany(x=>x))
            {
                rr.Reset();rr.Scanned=v.SweepTime;rr.Status="索引中未核实";
                if(rr.Manual && rr.ConfirmedIdentity!="" && db.Text(@"SELECT k FROM entry INDEXED BY by_directory WHERE g=$0 AND folder=1 AND dir=$1 COLLATE NOCASE",g,rr.Path)!=rr.ConfirmedIdentity &&
                    (!Ntfs.SafeParents(rr.Path,out _) || Ntfs.TryTag(rr.Path)!=rr.ConfirmedIdentity))
                {rr.RequiresReview=true;rr.Historical=true;rr.Status="原目录已替换，请重新确认";rr.Skip=1;}
            }
            long classified=0,files=0,measured=0;
            v.PendingBytes=v.ConflictBytes=v.SharedCount=v.Shared=v.UnresolvedGames=0;
            bool bounded=db.Long("SELECT 1 FROM roll WHERE g=$0 AND n=1 LIMIT 1 OFFSET 4096",g)!=0;
            db.Read(bounded?BoundedOverview(db,g):OverviewRows+" ORDER BY r.bytes DESC",r=>
            {
                var kind=r.GetString(0);var id=r.GetString(1);var title=r.GetString(2);var role=r.GetString(3);
                var why=r.GetString(4);var links=r.GetString(5);var path=r.GetString(6);
                var amount=r.GetInt64(7);var count=r.GetInt64(8);var length=r.GetInt64(9);
                if(amount<0 || count<0)throw new InvalidDataException("容量或文件计数无效。");
                files+=count;measured=checked(measured+amount);
                if(kind==Kind.Shared)
                {
                    v.Shared+=amount;v.SharedCount+=count;
                    if(role=="共用安装目录")v.ConflictBytes+=amount;
                    foreach(string party in links.Split('|'))
                        if(roots.TryGetValue(party,out var members))
                            foreach(var m in members.Where(m=>Ntfs.Same(m.Path,path)))m.Status="登记冲突，容量计入共享";
                }
                else if(kind==Kind.Pending)v.PendingBytes+=amount;
                else classified+=amount;
                if(role=="待识别游戏")v.UnresolvedGames+=amount;
                if((kind==Kind.App||kind==Kind.Game) && roots.TryGetValue(id,out var list))
                {
                    var root=list.FirstOrDefault(rr=>Ntfs.Same(rr.Path,path) && !rr.Historical);
                    if(root==null && Ntfs.IsDrivePath(path) && !list.Any(rr=>rr.RequiresReview && Ntfs.Same(rr.Path,path)))
                    {
                        root=new RootInfo{Path=path,Role=role,Source=why,VolId=v.Id,FromIndex=true,Scanned=v.SweepTime};
                        list.Add(root);appMap[id].Roots.Add(root);
                        if(appMap[id].Note=="没有可靠的安装目录，可手动关联")appMap[id].Note="已由文件索引核对所在位置";
                    }
                    if(root!=null)
                    {
                        root.Bytes=(root.Bytes??0)+amount;root.Count+=count;root.Logical+=length;root.Status="索引实测";
                    }
                }
                if(!parts.TryGetValue((kind,id),out var part))
                {
                    part=new StoragePart{Kind=kind,Owner=id,Title=title,Path=path,Reason=why,Role=role,Association=links};
                    parts.Add((kind,id),part);
                }
                if(!Info.CI.Equals(part.Path,path))part.Path="";
                part.Bytes+=amount;part.Files+=count;
            },bounded?new object[]{g,PositionLimit}:new object[]{g});
            // 某些游戏的卸载登记指向平台根。已按已验证的子目录结算时，空父登记不再表示漏测。
            foreach(var app in snapshot.Apps)
            {
                if(ProductCatalog.Platform(ProductCatalog.Registered(app))==null)continue;
                var nodes=app.Roots.Where(x=>x.VolId==v.Id && !x.Historical && !x.RequiresReview).ToArray();
                foreach(var parent in nodes.Where(x=>!x.Bytes.HasValue && !x.Manual && !x.FromIndex))
                {
                    if(!nodes.Any(n=>n.FromIndex && n.Bytes>0 && Ntfs.Under(n.Path,parent.Path)))continue;
                    parent.Status="平台登记入口，游戏已按下方独立目录计量";parent.Bytes=0;
                }
            }
            if(verifyAll)
            {
                // 独立复核。顺序读一次主表，身份索引只对重复键取回路径，包含被跳过目录的旧索引也适用。
                long raw=0,paths=0;
                db.Read(@"SELECT coalesce(sum(bytes) FILTER(WHERE bill>0),0),
 count(*) FILTER(WHERE k<>'' AND folder=0 AND skip IS NULL) FROM entry WHERE g=$0",r=>{
                    raw=r.GetInt64(0);paths=r.GetInt64(1);
                },g);
                long aliases=db.Long(@"SELECT coalesce(sum(c-1),0) FROM (
 SELECT count(*) c FROM (
   SELECT k FROM entry INDEXED BY by_identity WHERE g=$0 AND k<>'' GROUP BY k HAVING count(*)>1
 ) dup CROSS JOIN entry e INDEXED BY by_identity ON e.g=$0 AND e.k=dup.k AND e.k<>''
 WHERE e.folder=0 AND e.skip IS NULL GROUP BY e.k)",g);
                long entities=paths-aliases;
                if(raw!=measured || entities!=files)throw new InvalidDataException("文件实体与目录汇总不符，保留上次索引。");
            }
            if(measured!=checked(classified+v.Shared+v.PendingBytes))throw new InvalidDataException("分类空间账不一致。");
            v.Measured=measured;v.Files=files;
            v.Breakdown=Compact(parts.Values).OrderByDescending(x=>x.Bytes).ToList();
            ProductArtwork.Match(db,v,g,v.Breakdown);
            foreach (var part in v.Breakdown.Where(p=>p.Kind is Kind.Game or Kind.App))
            {
                if(!appMap.TryGetValue(part.Owner,out var app))continue;
                part.ArtworkFamily=app.PackageFamily;
                part.ArtworkSteamId=app.SteamId;
                part.ArtworkVersion=app.Version;
                if (!string.IsNullOrEmpty(app.PackageFamily)) part.PackageLocations=ProductArtwork.PackageLocations(app);
            }
            v.Other=measured-v.Shared-parts.Values.Where(x=>x.Kind==Kind.App || x.Kind==Kind.Game).Sum(x=>x.Bytes);
            v.Skipped=db.Long("SELECT count(*) FROM entry INDEXED BY skipped WHERE g=$0 AND skip IS NOT NULL",g);
            PackageTotals(db,g,v);
            v.ScanError=v.WholeVolumeKnown && v.Used<measured?"扫描期间空间读数变化，需复核":null;
            v.Whole=true;v.Generation=g;
            VolumeLedger.Verify(v);
        }
    }
}
