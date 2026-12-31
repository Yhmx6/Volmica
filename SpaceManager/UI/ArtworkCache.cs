using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;

namespace SpaceManager
{
    internal sealed class ArtworkInfo
    {
        internal string Source="", Note="", Path="", Entity="";
        internal long Changed;
        internal int Candidates;
        internal bool Decoded;
        internal string Label => (Decoded ? "图标来自"+Source : "正在使用占位图") +
            (string.IsNullOrEmpty(Note) ? "" : "  ·  "+Note);
    }

    internal static partial class Icons
    {
        private static readonly ConcurrentDictionary<string,ArtworkInfo> reports=new ConcurrentDictionary<string,ArtworkInfo>(Info.CI);
        private static readonly ConcurrentDictionary<string,ArtworkInfo> traces=new ConcurrentDictionary<string,ArtworkInfo>(Info.CI);
        private sealed class OwnerState
        {
            internal readonly LinkedListNode<string> Node;
            internal readonly long Ticket;
            internal string Latest;
            internal int Pending;
            internal OwnerState(string owner,long ticket){Node=new LinkedListNode<string>(owner);Ticket=ticket;}
        }
        private static readonly Dictionary<string,OwnerState> versions=new Dictionary<string,OwnerState>(Info.CI);
        private static readonly LinkedList<string> recent=new LinkedList<string>();
        private static readonly ConcurrentDictionary<string,long> misses=new ConcurrentDictionary<string,long>(Info.CI);
        private static readonly ConcurrentQueue<string> insertionOrder=new ConcurrentQueue<string>();
        internal const int RetainedIcons=512;
        // 只读观察工作线程的待解码量，不取消其他页面可能共享的请求。
        internal static bool DecodeBusy=>queue.Count>=48;
        private static int scale=96;
        internal static event Action<string> Invalidated;
        private static long serial;
        private static int shellRefresh;
        private static string Prefix(string owner) => (owner??"").Length+":"+(owner??"")+"|";
        // 在 versions 锁内更新。等待解码的对象暂不淘汰，最后一个请求返回后再计入上限。
        // 无候选、失败和仅查询版本的对象也使用相同的回收策略。
        private static OwnerState Touch(string owner)
        {
            if(!versions.TryGetValue(owner,out var state))
                versions.Add(owner,state=new OwnerState(owner,++serial));
            if(state.Pending!=0)return state;
            if(state.Node.List!=null)recent.Remove(state.Node);
            recent.AddFirst(state.Node);
            if(recent.Count>2048)
            {
                var oldest=recent.Last.Value;
                recent.RemoveLast();
                versions.Remove(oldest);
                reports.TryRemove(oldest,out _);
            }
            return state;
        }
        internal static long Ticket(string owner){lock(versions)return Touch(owner??"").Ticket;}
        internal static int SetScale(double ppd) => Interlocked.Exchange(ref scale,
            Math.Max(96,Math.Min(192,(int)Math.Round(ppd*96))));
        internal static ArtworkInfo InfoFor(string owner)=>owner!=null && reports.TryGetValue(owner,out var result)?result:null;
        internal static void Invalidate()
        {
            // 仅限初始化或切换资料库。按对象重试和后台刷新均不经过此入口。
            lock(versions)
            {
                versions.Clear();recent.Clear();icons.Clear();reports.Clear();traces.Clear();misses.Clear();
                while(insertionOrder.TryDequeue(out _)){}
            }
        }
        internal static void InvalidateOne(string owner,bool refreshShell=true)
        {
            if(string.IsNullOrWhiteSpace(owner))return;
            lock(versions)
            {
                if(versions.TryGetValue(owner,out var state) && state.Node.List!=null)recent.Remove(state.Node);
                versions.Remove(owner);
                reports.TryRemove(owner,out _);
                string prefix=Prefix(owner);
                foreach(var k in icons.Keys.Where(k=>k.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)))
                {
                    icons.TryRemove(k,out _);misses.TryRemove(k,out _);traces.TryRemove(k,out _);
                }
            }
            if(refreshShell){ShortcutArtwork.Refresh();Interlocked.Exchange(ref shellRefresh,1);}
            Invalidated?.Invoke(owner);
        }
        internal static void ExpireChanged(IEnumerable<string> paths,bool manualCheck)
        {
            var scope=new HashSet<string>(paths??Array.Empty<string>(),Info.CI);
            ContentPreview.Expire(scope,manualCheck);
            foreach(var item in reports)
            {
                var saved=item.Value;
                if(saved.Path=="")continue;
                if(!manualCheck && !scope.Contains(Path.GetDirectoryName(saved.Path)))continue;
                try
                {
                    if(Ntfs.SafeParents(saved.Path,out _))
                    {
                        var now=Ntfs.Fact(saved.Path);
                        if(now.TagKey==saved.Entity && now.Changed==saved.Changed)continue;
                    }
                }
                catch(Exception ex) when(Discovery.Recoverable(ex)){}
                InvalidateOne(item.Key,false);
            }
        }
        private static void RetainCompleted(string key)
        {
            // 只让已完成的任务进入淘汰队列。大批请求同时入队时，最后一项完成也会收敛至上限。
            insertionOrder.Enqueue(key);
            while(insertionOrder.Count>RetainedIcons && insertionOrder.TryDequeue(out var oldest))
            {
                if(!icons.TryGetValue(oldest,out var task) || !task.IsCompleted)continue;
                // 同一个键的失败项可能已过期重试，不能移除刚启动的新任务。
                var pair=new KeyValuePair<string,Task<ImageSource>>(oldest,task);
                if(!((ICollection<KeyValuePair<string,Task<ImageSource>>>)icons).Remove(pair))continue;
                misses.TryRemove(oldest,out _);
                traces.TryRemove(oldest,out _);
            }
        }
        private static bool Alive(IconRequest req) => versions.TryGetValue(req.Owner,out var state) && state.Ticket==req.Ticket &&
            icons.TryGetValue(req.CacheId,out var active) && ReferenceEquals(active,req.Source.Task);

        private static void Loop()
        {
            foreach(var req in queue.GetConsumingEnumerable())
            {
                var trace=new ArtworkInfo();
                ImageSource image=null;
                try
                {
                    lock(versions)if(!Alive(req))continue;
                    if(Interlocked.Exchange(ref shellRefresh,0)!=0)ShellArtwork.Refresh();
                    var result=Find(req,trace);
                    if(result!=null)
                    {
                        if(!result.IsFrozen)result.Freeze();
                        image=result;
                    }
                }
                catch(Exception){trace.Note="本机资源暂时不可用";}
                finally
                {
                    lock(versions)
                    {
                        if(Alive(req))
                        {
                            var state=versions[req.Owner];
                            trace.Decoded=image!=null;
                            if(req.Owner!="")traces[req.CacheId]=trace;
                            if(image==null)misses[req.CacheId]=LocalProgram.GetTickCount64();
                            if(req.Owner!="" && req.CacheId==state.Latest)reports[req.Owner]=trace;
                            state.Pending--;
                            Touch(req.Owner);
                            req.Source.TrySetResult(image);
                            RetainCompleted(req.CacheId);
                        }
                        else req.Source.TrySetResult(null);
                    }
                }
            }
        }

        private static ImageSource Find(IconRequest req,ArtworkInfo trace)
        {
            string pinnedFailure="", error="";
            var tried=new HashSet<string>(Info.CI);
            ImageSource Try(IconCandidate item)
            {
                if(item==null || !tried.Add(item.Path+"|"+item.Number))return null;
                if(item.Source=="已核验的本机安装目录" && (ProductArtwork.ForeignArtwork(item.Path) ||
                    req.Owner=="local-app:Codex" || req.Owner.StartsWith("game-mod:",StringComparison.Ordinal) ||
                    ProductArtwork.NotGameClient(req.Title,item.Path) && (ProductCatalog.IsGame(ProductCatalog.Hint(req.Title)) ||
                        req.Owner.StartsWith("wegame:",StringComparison.OrdinalIgnoreCase))))return null;
                if(item.Source!="手动指定" && Steam.Number(req.SteamId) && Kind.Is(Path.GetFileName(item.Path),"steam.exe"))return null;
                trace.Candidates++;
                var image=ReadImage(item,req.Pixels,out string reason,out var stamp);
                if(image!=null)
                {
                    trace.Source=String.IsNullOrWhiteSpace(item.Source)?"本机文件":item.Source;
                    trace.Note=pinnedFailure;
                    trace.Path=item.Path;trace.Entity=stamp.TagKey;trace.Changed=stamp.Changed;
                }
                else
                {
                    if(item.Source=="手动指定")pinnedFailure="手动选择已失效（"+reason+"），已保留偏好";
                    if(error=="")error=reason;
                }
                return image;
            }
            ImageSource result;
            foreach(var item in req.Files.Where(x=>x.Source=="手动指定"))
                if((result=Try(item))!=null)return result;
            if(!string.IsNullOrWhiteSpace(req.Family))
            {
                var manifest=PackageArtwork.LookUp(req.Family,req.Title,req.Version,req.PackageRoots,req.Pixels,Info.CI.Equals(req.Owner,"msix:"+req.Family),req.Dark);
                foreach(var resource in manifest.Files) if((result=Try(resource))!=null)return result;
                if(manifest.Ambiguous){trace.Note=manifest.Reason;return null;}
                if(manifest.Reason!="")error=manifest.Reason;
                result=ShellArtwork.Get(req.Family,req.Title);
                if(result is System.Windows.Media.Imaging.BitmapSource icon && ToolMarks.HasPixels(icon))
                {
                    trace.Candidates++;trace.Source="Windows 应用入口";trace.Note=pinnedFailure;return result;
                }
                foreach(var candidate in req.Files.Where(x=>x.Source=="软件登记图标"))
                foreach(var variant in PackageArtwork.Variants(candidate.Path,44,req.Pixels,req.Dark))
                    if((result=Try(new IconCandidate{Path=variant,Source="商店应用资源"}))!=null)return result;
            }
            foreach(var item in req.Files.Where(x=>x.Rank>=120))
                if((result=Try(item))!=null)return result;
            if(Steam.Number(req.SteamId))
            {
                try
                {
                    foreach(var file in ProductArtwork.SteamIcons(req.SteamId,Steam.InstallRoots()))
                        if((result=Try(new IconCandidate{Path=file,Source="Steam 游戏库"}))!=null)return result;
                }
                catch(Exception ex) when(Discovery.Recoverable(ex)) {error="游戏库不可用";}
            }
            foreach(var item in req.Files.Where(x=>x.Rank>=100 && x.Rank<120))
                if((result=Try(item))!=null)return result;
            var primary=InstalledArtwork.Find(req.Title,req.Publisher,req.InstallRoots,out string reason);
            if(primary!=null && (result=Try(primary))!=null)return result;
            if(reason!="" && error=="")error=reason;
            foreach(var link in ShortcutArtwork.Match(req.Files.Where(x=>x.Source!="手动指定")))
                if((result=Try(link))!=null)return result;
            foreach(var item in req.Files.Where(x=>x.Rank<100))
                if((result=Try(item))!=null)return result;
            var mark=ToolMarks.IsManager(req.Owner,req.Title)?ToolMarks.ManagerLogo():null;
            if(mark!=null)
            {
                trace.Source="本程序标志";
                trace.Note=pinnedFailure!=""?pinnedFailure:"其他数据目录";
                return mark;
            }
            trace.Note=pinnedFailure!=""?pinnedFailure:error!=""?error:"没有匹配的本机图标";
            return null;
        }
        internal static Task<ImageSource> ForApp(Installed app,Snapshot snap)=>
            Resolve(app?.Id,ProductArtwork.Sources(app,snap),app?.SteamId,app?.PackageFamily,app?.Name,app?.Version,
                ProductArtwork.PackageLocations(app),InstalledArtwork.Roots(app,snap),app?.Publisher);

        internal static Task<ImageSource> ForPart(StoragePart part)
        {
            if(part==null)return Task.FromResult<ImageSource>(null);
            string owner=part.Owner??"";
            string family=part.ArtworkFamily??(owner.StartsWith("msix:",StringComparison.OrdinalIgnoreCase)?owner.Substring(5):"");
            string game=part.ArtworkSteamId??(owner.StartsWith("steam:",StringComparison.OrdinalIgnoreCase)?owner.Substring(6):"");
            return Resolve(owner,part.Art,game,family,part.Title,part.ArtworkVersion,part.PackageLocations);
        }
        internal static bool IsCatalogProduct(StoragePart part) =>
            part!=null && part.Kind is Kind.Game or Kind.App &&
            part.Owner?.StartsWith("product:",StringComparison.Ordinal)==true && part.Owner.Length>8;

        internal static Task<ImageSource> ForOwner(string id,Snapshot snapshot)
        {
            if(string.IsNullOrWhiteSpace(id)||snapshot==null)return Task.FromResult<ImageSource>(null);
            var app=snapshot.Get(id);
            if(app!=null)return ForApp(app,snapshot);
            // 非登记产品的本体与附属资料可以分盘。不能用同名、关联启动器或 Mod 的图标代替。
            if(id?.StartsWith("product:",StringComparison.Ordinal)==true && id.Length>8)
            {
                var matches=snapshot.Volumes.Where(v=>v.Online)
                    .SelectMany(v=>v.Breakdown.Where(p=>Info.CI.Equals(p.Owner,id) && IsCatalogProduct(p))
                        .Select(p=>(disk:v,part:p))).ToArray();
                if(matches.Length==0)return Resolve(id,null);
                var display=matches[0].part.Copy();
                display.Art=matches.Where(m=>m.part.Art!=null).SelectMany(m=>m.part.Art.Where(a=>
                    a!=null && !string.IsNullOrEmpty(a.Key) && !string.IsNullOrEmpty(a.Volume)
                    && Info.CI.Equals(a.Volume,m.disk.Id))).ToList();
                return ForPart(display);
            }
            var parts=snapshot.Volumes.Where(v=>v.Online).SelectMany(v=>v.Breakdown).Where(p=>Info.CI.Equals(p.Owner,id) && p.Kind is Kind.App or Kind.Game).ToArray();
            if(parts.Length==0)return Resolve(id,null);
            var first=parts[0].Copy();
            first.Art=parts.Where(p=>p.Art!=null).SelectMany(p=>p.Art).ToList();
            return ForPart(first);
        }

        internal static Task<ImageSource> Get(string path)=>Resolve(null,new[]{new IconCandidate{Path=path}});
        internal static Task<ImageSource> Resolve(string owner,IEnumerable<IconCandidate> files,string steamId=null,
            string family=null,string title=null,string version=null,string[] packageRoots=null,ArtworkRoot[] installRoots=null,string publisher=null)
        {
            try
            {
                owner??="";
                var choices=(files??Enumerable.Empty<IconCandidate>()).Where(x=>x!=null && Ntfs.IsDrivePath(x.Path)).ToList();
                if(owner!="" && manual.TryGetValue(owner,out var pin) && pin!=null)choices.Add(pin);
                var ordered=choices.OrderByDescending(x=>x.Source=="手动指定").ThenByDescending(x=>x.Rank)
                    .GroupBy(x=>x.Path+"|"+x.Number,Info.CI).Select(x=>x.First()).Take(12).ToArray();
                if(ordered.Length==0 && (installRoots==null||installRoots.Length==0) && !Steam.Number(steamId) && string.IsNullOrEmpty(family) &&
                    !ToolMarks.IsManager(owner,title))
                {
                    Missing(owner,"没有可信的本机候选");
                    return Task.FromResult<ImageSource>(null);
                }
                int pixels=Volatile.Read(ref scale);
                bool dark=Desk.Dark;
                string signature="|"+pixels+"|"+dark+"|"+publisher+"|"+string.Join("\n",(installRoots??Array.Empty<ArtworkRoot>()).Select(r=>r.Stamp))+"|"+family+"|"+title+"|"+version+"|"+steamId+"|"+
                    string.Join("\n",packageRoots??Array.Empty<string>())+"|"+string.Join("\n",
                    ordered.Select(x=>x.Path+"|"+x.Number+"|"+x.Volume+"|"+x.Key+"|"+x.Changed+"|"+x.Source+"|"+x.Rank));
                lock(versions)
                {
                    var state=Touch(owner);
                    string key=Prefix(owner)+state.Ticket+signature;
                    if(owner!="")state.Latest=key;
                    if(misses.TryGetValue(key,out long last) && LocalProgram.GetTickCount64()-last>30000)
                    {
                        misses.TryRemove(key,out _);icons.TryRemove(key,out _);traces.TryRemove(key,out _);
                    }
                    if(icons.TryGetValue(key,out var previous))
                    {
                        if(owner!="" && traces.TryGetValue(key,out var trace))reports[owner]=trace;
                        return previous;
                    }
                    var pending=new TaskCompletionSource<ImageSource>(TaskCreationOptions.RunContinuationsAsynchronously);
                    icons[key]=pending.Task;
                    if(state.Pending++==0)recent.Remove(state.Node);
                    queue.Add(new IconRequest{Files=ordered,SteamId=steamId,CacheId=key,Family=family,Title=title,
                        Owner=owner,Ticket=state.Ticket,Version=version,PackageRoots=packageRoots,InstallRoots=installRoots,Publisher=publisher,Pixels=pixels,Dark=dark,Source=pending});
                    return pending.Task;
                }
            }
            catch(Exception ex) when(Discovery.Recoverable(ex))
            {
                Missing(owner,"候选资源不受支持");
                return Task.FromResult<ImageSource>(null);
            }
        }
        private static void Missing(string owner,string note)
        {
            if(string.IsNullOrEmpty(owner))return;
            lock(versions)
            {
                Touch(owner).Latest=null;
                reports[owner]=new ArtworkInfo{Note=note};
            }
        }
    }
}
