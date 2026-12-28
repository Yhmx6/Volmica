using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace SpaceManager
{
    // 网络层只接受由白名单生成的强类型摘要，禁止传递本机路径、文件名和自由文本。
    internal sealed class SafeFeatures
    {
        public string size_band {get;set;}
        public string file_count_band {get;set;}
        public string[] markers {get;set;}
        public string[] extensions {get;set;}
        public string[] owner_candidates {get;set;}
        public string local_kind {get;set;}
        public bool conflict {get;set;}
    }
    internal sealed class ReviewTarget
    {
        internal string Volume,Key,Path,Kind,Owner,Reason;
        // 仅本机比较。摘要、缓存键和请求均不包含隐私清单。
        internal string VisibilityStamp;
        internal long Generation,Revision,RuleRevision,Bytes,Files,Changed;
        internal SafeFeatures Features;
        internal Dictionary<string,string> Candidates=new Dictionary<string,string>();
        internal bool Conflict;
        internal string Hash(AiSettings settings)=>PrivacyFilter.Hash(settings.ProviderId+"|"+LocalClassifier.Edition+
            "|"+AiContract.Version+"|"+Info.Json(Features));
    }
    internal static class PrivacyFilter
    {
        internal static string Hash(string raw)
        {
            using var hash=SHA256.Create();
            return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(raw))).Replace("-","");
        }
        internal static readonly string[] AllowedMarkers={"CacheClip","ProxyMedia","Resolve Projects","Project.db","node_modules","src","assets","textures",
            "package.json","CMakeLists.txt","pyproject.toml","requirements.txt","Cargo.toml","go.mod","venv",".venv",".git","build","dist",
            "WeGameApps","WeGameLauncher","rail_files","steamapps","shadercache","workshop","QQMusicCache","GPUCache","Code Cache","cache",
            "saves","savegames","backup","archives","footage","proxies","renders","export","workflows","models","shared_media","Unity","Unreal Engine","CloudMusic Cache","Gamfs",
            ProductCatalog.Brown,ProductCatalog.Music,ProductCatalog.Hyper,ProductCatalog.Nte,ProductCatalog.Silver,ProductCatalog.Endfield,ProductCatalog.Arknights,
            ProductCatalog.MiHoYo,ProductCatalog.Zenless,ProductCatalog.Genshin,ProductCatalog.StarRail};
        private static readonly string[] AllowedExtensions=("mp4 mov mkv braw mxf avi wav flac mp3 wma ogg m4a jpg png psd blend max fbx obj stl sldprt sldasm "+
            "drp dra prproj aep ai svg sql sqlite db sln csproj cs py js ts cpp rs html css json ini xml yaml txt md pdf xls xlsx doc docx zip 7z rar "+
            "exe dll msi pak dat bin tmp cache bak sav safetensors gguf pth pt other").Split(' ');
        internal static readonly string[] Products={"WeGame","Steam","DaVinci Resolve","QQMusic","Visual Studio Code","Microsoft Edge","Google Chrome","Blender",
            ProductCatalog.Brown,ProductCatalog.Music,ProductCatalog.Hyper,ProductCatalog.Nte,ProductCatalog.Silver,ProductCatalog.Endfield,ProductCatalog.Arknights,
            ProductCatalog.MiHoYo,ProductCatalog.Zenless,ProductCatalog.Genshin,ProductCatalog.StarRail};
        private static readonly string[] Size={"<1MiB","1-10MiB","10-100MiB","100MiB-1GiB","1-10GiB","10-50GiB","50-100GiB",">=100GiB"};
        private static readonly string[] Count={"1-9","10-99","100-999","1000-9999","10000-99999","100000+"};
        private static string Band(long n)=>Count[n<10?0:n<100?1:n<1000?2:n<10000?3:n<100000?4:5];
        private static string BandSize(long n)=>Size[n<1048576?0:n<10485760?1:n<104857600?2:n<(1L<<30)?3:n<(10L<<30)?4:n<(50L<<30)?5:n<(100L<<30)?6:7];
        internal static string Extension(string name)
        {
            var ext=Path.GetExtension(name).TrimStart('.');
            return AllowedExtensions.FirstOrDefault(x=>Info.CI.Equals(x,ext))??"other";
        }
        internal static string Standard(string name)
        {
            var hint=ProductCatalog.Hint(name)??ProductCatalog.ClientCode(name);
            if(hint!=null)return hint;
            if(Kind.Is(name,"UnityPlayer.dll") || Kind.Is(name,"GameAssembly.dll") || Kind.Is(name,"UnityCrashHandler64.exe"))return "Unity";
            if(name!=null && name.EndsWith("-Win64-Shipping.exe",StringComparison.OrdinalIgnoreCase))return "Unreal Engine";
            if(Kind.Is(name,"cloudmusic.exe") || Kind.Is(name,"cloudmusic.dll"))return ProductCatalog.Music;
            if(Kind.Is(name,"NTELauncher.exe"))return ProductCatalog.Nte;
            if(Kind.Is(name,"SilverPalaceClient.exe"))return ProductCatalog.Silver;
            if(Kind.Is(name,"BrownDust II.exe") || Kind.Is(name,"BrownDust2.exe") || Kind.Is(name,"BrownDust2Starter.exe"))return ProductCatalog.Brown;
            if(name=="公共素材库" || name=="公共素材")return "shared_media";
            return AllowedMarkers.FirstOrDefault(x=>Info.CI.Equals(x,name));
        }
        internal static string Product(string name)
        {
            if(ProductCatalog.Hint(name) is string alias)return alias;
            if(name=="QQ 音乐" || name=="QQ音乐")return "QQMusic";
            if(name=="DaVinci Resolve Studio")return "DaVinci Resolve";
            return Products.FirstOrDefault(x=>Info.CI.Equals(x,name));
        }
        internal static string Code(string name)=>name switch{
            Kind.Game=>"game",Kind.Project=>"project",Kind.App=>"application",Kind.Media=>"media",Kind.Docs=>"document",
            Kind.Downloads=>"installer",Kind.Archive=>"archive",Kind.Shared=>"shared",_=>"unknown"};
        internal static SafeFeatures Summarize(ReviewTarget t,IEnumerable<string> markers,Dictionary<string,long> ext)
        {
            var clean=new SafeFeatures{size_band=BandSize(t.Bytes),file_count_band=Band(t.Files),
                markers=markers.Select(Standard).Where(x=>x!=null).Distinct().OrderBy(x=>x,StringComparer.Ordinal).Take(14).ToArray(),
                extensions=ext.Where(x=>AllowedExtensions.Contains(x.Key)).OrderByDescending(x=>x.Value).ThenBy(x=>x.Key,StringComparer.Ordinal)
                    .Take(12).Select(x=>x.Key+":"+Band(x.Value)).ToArray(),
                owner_candidates=t.Candidates.Keys.Where(x=>Products.Contains(x)).OrderBy(x=>x,StringComparer.Ordinal).ToArray(),
                local_kind=Code(t.Kind),conflict=t.Conflict};
            Check(clean);return clean;
        }
        internal static void Check(SafeFeatures f)
        {
            if(f==null || !Size.Contains(f.size_band) || !Count.Contains(f.file_count_band) || f.markers==null || f.extensions==null ||
                f.owner_candidates==null || f.markers.Length>14 || f.extensions.Length>12 || f.owner_candidates.Length>Products.Length ||
                !f.markers.All(AllowedMarkers.Contains) || !f.owner_candidates.All(Products.Contains) ||
                !f.extensions.All(s=>s!=null && s.Split(':').Length==2 && AllowedExtensions.Contains(s.Split(':')[0]) && Count.Contains(s.Split(':')[1])) ||
                !AiContract.Types.Contains(f.local_kind))
                throw new InvalidDataException("摘要含不允许发送的字段。");
        }
    }

    internal sealed partial class FileIndex
    {
        internal ReviewTarget[] ReviewCandidates(Snapshot snapshot,string vol,string mode,int page,int size,System.Threading.CancellationToken token,
            string onlyKey=null,Action<bool> remaining=null)
        {
            var disk=snapshot.Drive(vol);
            if(disk?.Supported!=true || disk.Generation==0)throw new IOException("请先为当前磁盘建立文件索引。");
            if(size<1 || size>20 || page<0 || page>1000000)throw new ArgumentOutOfRangeException();
            using var db=Read();
            using var cancel=db.CancelOn(token);
            long g=Active(db,disk);
            long revision=store.RuleRevision(vol);
            string raw=store.Get(PrivateSpace.Setting);
            var privacy=PrivateSpace.Read(raw,snapshot);
            if(privacy.Damaged)throw new IOException("隐私清单暂不可读，已暂停模型复核。");
            string stamp=PrivacyFilter.Hash(raw);
            // 目录聚合会包含隐藏文件的大小和类型。按索引中的实际身份逐级排除祖先，不能按旧路径猜测。
            var blocked=new HashSet<long>();
            foreach(var hidden in privacy.Items.Where(x=>x.Volume==vol && x.Key!=""))
            {
                token.ThrowIfCancellationRequested();
                db.Read(@"WITH RECURSIVE parents(n) AS (
 SELECT p FROM entry INDEXED BY by_identity WHERE g=$0 AND k<>'' AND k=$1
 UNION SELECT e.p FROM parents a JOIN entry e ON e.g=$0 AND e.n=a.n WHERE e.n>1)
 SELECT n FROM parents",r=>blocked.Add(r.GetInt64(0)),g,hidden.Key);
            }
            if(privacy.Active)db.Db.CreateFunction<string,bool>("private_owner",id=>privacy.Owner(id,vol));
            var list=new List<(long Id,ReviewTarget Item)>();
            // 隐私过滤发生在 LIMIT 之后，不能用返回的条数判断目录是否已经读完。
            bool hasMore=false;
            var protectedSet=new HashSet<string>(store.Reviews(vol).GroupBy(x=>x.Key).Select(x=>x.Last()).Where(x=>!x.Disabled).Select(x=>x.Key));
            // 排序只需要存疑量与总量。两个抽样范围共享汇总，只为本页计算详细归属。
            int known=onlyKey==null && mode=="balanced"?Math.Max(1,size/3):0;
            int first=onlyKey!=null?1:size-known;
            int Limit(int count)=>count==0 || remaining==null?count:count+1;
            var args=new List<object>{g,Limit(first),onlyKey!=null?0:page*first};
            string keyClause="";
            if(onlyKey!=null)
            {
                keyClause=" AND r.n IN (SELECT n FROM entry INDEXED BY by_identity WHERE g=$0 AND k<>'' AND k=$3)";
                args.Add(onlyKey);
            }
            string primary=onlyKey!=null || mode=="deep"?"":" WHERE unsure>0";
            string secondary="";
            if(known>0)
            {
                secondary=" UNION ALL SELECT * FROM (SELECT n,used,unsure,1 FROM eligible WHERE unsure=0 ORDER BY used DESC,n LIMIT $3 OFFSET $4)";
                args.Add(Limit(known));args.Add(page*known);
            }
            var visits=new int[2];
            db.Read(@"WITH q AS (
 SELECT r.n,sum(r.bytes) used,sum(CASE WHEN d.kind IN ('待确认','共享占用') THEN r.bytes ELSE 0 END) unsure
 FROM roll r CROSS JOIN decision d ON d.t=r.t WHERE r.g=$0 AND r.n<>1"+keyClause+@"
 GROUP BY r.n HAVING max(d.kind='系统')=0 AND sum(r.files)>0),
eligible AS (
 SELECT q.n,q.used,q.unsure FROM q CROSS JOIN entry e ON e.g=$0 AND e.n=q.n WHERE e.skip IS NULL AND e.k<>''),
picked AS MATERIALIZED (
 SELECT * FROM (SELECT n,used,unsure,0 pool FROM eligible"+primary+@"
 ORDER BY unsure DESC,used DESC,n LIMIT $1 OFFSET $2)"+secondary+@")
SELECT p.n,e.dir,e.k,p.used,sum(r.files),
 CASE WHEN count(DISTINCT d.kind)=1 THEN min(d.kind) ELSE '待确认' END,
 CASE WHEN count(DISTINCT d.owner)=1 THEN min(d.owner) ELSE '' END,
 max(d.kind='共享占用'),e.changed,p.pool"+(privacy.Active?",max(private_owner(d.owner))":"")+@"
 FROM picked p CROSS JOIN entry e ON e.g=$0 AND e.n=p.n
 CROSS JOIN roll r ON r.g=e.g AND r.n=e.n CROSS JOIN decision d ON d.t=r.t
 GROUP BY p.n ORDER BY p.pool,p.unsure DESC,p.used DESC,p.n",r=>
            {
                token.ThrowIfCancellationRequested();
                int pool=r.GetInt32(9);
                if(++visits[pool]>(pool==0?first:known)){hasMore=true;return;}
                if(protectedSet.Contains(r.GetString(2)) || LocalClassifier.IsPrivateData(r.GetString(1)))return;
                if(privacy.Active && (r.GetInt32(10)!=0 || blocked.Contains(r.GetInt64(0)) ||
                    privacy.Path(vol,r.GetString(1),r.GetString(2))))return;
                var t=new ReviewTarget{Volume=vol,Generation=g,Revision=disk.Revision,RuleRevision=revision,Path=r.GetString(1),VisibilityStamp=stamp,
                    Key=r.GetString(2),Bytes=r.GetInt64(3),Files=r.GetInt64(4),Kind=r.GetString(5),Owner=r.GetString(6),
                    Conflict=r.GetInt32(7)==1,Changed=r.GetInt64(8)};
                list.Add((r.GetInt64(0),t));
            },args.ToArray());
            var products=snapshot.Apps.Where(x=>!x.Offline && !privacy.Owner(x.Id,vol))
                .Select(app=>(app.Id,Code:ProductCatalog.Registered(app)??PrivacyFilter.Product(app.Name)))
                .Where(x=>x.Code!=null).ToArray();
            foreach(var pair in list)
            {
                token.ThrowIfCancellationRequested();
                var item=pair.Item;
                var marks=new HashSet<string>(Info.CI);
                var ext=new Dictionary<string,long>();
                void Mark(string name)
                {
                    string m=PrivacyFilter.Standard(name);
                    if(m!=null)marks.Add(m);
                }
                Mark(Path.GetFileName(item.Path));
                var parent=Path.GetDirectoryName(item.Path);
                if(!string.IsNullOrEmpty(parent))Mark(Path.GetFileName(parent));
                db.Read("SELECT name,folder FROM entry INDEXED BY by_parent WHERE g=$0 AND p=$1 AND skip IS NULL ORDER BY n LIMIT 8192",r=>
                {
                    string name=r.GetString(0);Mark(name);
                    if(r.GetInt32(1)==0)
                    {
                        var suffix=PrivacyFilter.Extension(name);
                        ext[suffix]=ext.TryGetValue(suffix,out var n)?n+1:1;
                    }
                },g,pair.Id);
                if(marks.Contains(ProductCatalog.Music) && marks.Contains("cache"))marks.Add("CloudMusic Cache");
                if(marks.Contains(ProductCatalog.Brown) && Path.GetFileName(item.Path).StartsWith("Gamfs_",StringComparison.OrdinalIgnoreCase))marks.Add("Gamfs");
                var involved=new HashSet<string>(Info.CI);
                db.Read("SELECT DISTINCT d.owner,d.related FROM roll r JOIN decision d ON r.t=d.t WHERE r.g=$0 AND r.n=$1 LIMIT 50",r=>
                {involved.Add(r.GetString(0));involved.UnionWith(r.GetString(1).Split('|'));},g,pair.Id);
                var ambiguous=new HashSet<string>(Info.CI);
                foreach(var app in products)
                {
                    var code=app.Code;
                    if(involved.Contains(app.Id) || marks.Contains(code) || (code=="DaVinci Resolve" && (marks.Contains("CacheClip")||marks.Contains("ProxyMedia"))) ||
                        (code=="QQMusic" && marks.Contains("QQMusicCache")) || (code=="WeGame" && (marks.Contains("WeGameApps")||marks.Contains("rail_files"))) ||
                        (code=="Steam" && marks.Contains("steamapps")))
                    {
                        if(item.Candidates.ContainsKey(code))ambiguous.Add(code);
                        item.Candidates[code]=app.Id;
                    }
                }
                foreach(string duplicate in ambiguous)item.Candidates.Remove(duplicate);
                item.Reason=item.Conflict?"共享争议":item.Kind==Kind.Pending?"归属待核对":"抽查已识别对象";
                item.Features=PrivacyFilter.Summarize(item,marks,ext);
            }
            if(raw!=store.Get(PrivateSpace.Setting))throw new IOException("隐私清单已更新，请重新选择目录。");
            remaining?.Invoke(hasMore);
            return list.Select(x=>x.Item).ToArray();
        }
    }
}
