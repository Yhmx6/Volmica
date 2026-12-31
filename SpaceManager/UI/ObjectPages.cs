using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace SpaceManager
{
    public partial class VolumeScreen
    {
        private CancellationTokenSource objectRead;
        private string objectScope="";
        private PrivateSpace objectPrivacy;
        private bool byLocation,waitingForPage;
        private long objectCount;
        internal bool LoadingObjects=>objectRead!=null;
        internal int ObjectOffset=>Map.Expanded?.TopIndex??scrollAnchor;
        private void ToggleLocations(object sender,RoutedEventArgs args)
        {
            byLocation=!byLocation;
            scrollAnchor=0;
            Render(false);
        }
        private void StopObjectPage()
        {
            waitingForPage=false;
            if(objectRead!=null){objectRead.Cancel();objectRead=null;}
            if(Level==""){fitAll=false;objectScope="";objectPrivacy=null;scrollAnchor=0;objectCount=0;}
        }
        private async void ShowObjects(DriveData data,bool motion)
        {
            StopObjectPage();
            tail=false;
            var snapshot=Host.Data;
            var privacy=Host.Privacy;
            string scope=Selected,category=Level;
            // 应用和游戏页完整来自内存。仅文件查询和项目封面需要探测磁盘上的索引。
            bool needsIndex=Kind.ByFile(category) || category==Kind.Project;
            var disks=needsIndex?(IsCombined?DriveData.Online(snapshot):new[]{Drive}):Array.Empty<Volume>();
            bool indexed=needsIndex && Host.Index.Exists && disks.All(v=>v!=null && v.IndexError==null && (v.Generation>0 ||
                !v.Breakdown.Any(b=>b.Kind==category && b.Bytes>0)));
            bool files=indexed && Kind.ByFile(category);
            if(Map.Group?.Name!=category || Map.Data?.Disk.Id!=scope)
            {
                if(Map.Group?.Name!=category)fitAll=false;
                byLocation=false;
            }
            bool direct=files && !byLocation;
            string frame=scope+"|"+category+"|"+direct;
            // 只有隐私视图也相同时才允许保留上次的可操作内容等待查询。切换后先同步撤下旧方块。
            bool same=frame==objectScope && Map.Group?.Name==category && Map.Data?.Disk.Id==scope &&
                (privacy==objectPrivacy || category==Kind.Project && privacy.SameVisibility(objectPrivacy));
            if(!same)scrollAnchor=0;
            else if(Map.Expanded!=null)
            {
                // 首行可能只剩一条边。保留行内进度，切回滚动或缩放窗口时回到原来的阅读位置。
                scrollAnchor=Map.Expanded.TopIndex;
                rowFraction=Map.Expanded.TopFraction;
            }
            objectScope=frame;
            objectPrivacy=privacy;
            bool hadFocus=Map.IsKeyboardFocusWithin;
            var group=data.Group(category);
            if(group==null)
            {
                // 空分类只属于本次导航，不能污染下次概览。
                data.Reusable=false;
                group=SpaceNode.Group("section:"+category,category,Array.Empty<SpaceLeaf>());
                data.Groups.Add(group);
            }
            var viewport=FirstViewport();
            int readable=fitAll?0:ReadableLimit(group,viewport);
            Map.Automatic=true;
            Map.ExpandedLayout=fitAll;
            Map.FitAll=fitAll;
            bool effects=motion && !fitAll && !GlassArt.Active && !Host.IsTest && Host.MotionEnabled;
            void Ready(bool ready=true)
            {
                waitingForPage=!ready;
                UpdateDensityUi();UpdateTrail();
                Focusable=true;
                if(Diffused.Opacity!=1)UpdateGlass();
            }
            void Display(SpaceLeaf[] rows,string note="",bool ready=true)
            {
                bool patch=ready && same && !motion && rows.Length>0 && Map.PageObjects?.Length==rows.Length &&
                    Map.Layer!=null && Map.Tiles.Count==rows.Length && (category==Kind.Project?
                        DiskCanvas.SameProjects(Map.PageObjects,rows):Map.PageObjects.Select(RowKey).SequenceEqual(rows.Select(RowKey),Info.CI));
                Map.ShowPage(data,category,rows,note,effects && ready,patch);
                Ready(ready);
                if(!ready || rows.Length==0 || !hadFocus || patch || Host.Shade.IsVisible)return;
                var next=Map.Tiles[Math.Min(rows.Length-1,scrollAnchor)];
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                    if(privacy==objectPrivacy && next.IsLoaded && Map.Tiles.Contains(next) && !Host.Shade.IsVisible && !Searching &&
                        (System.Windows.Input.Keyboard.FocusedElement==null || Map.IsKeyboardFocusWithin))next.Focus();
                }));
            }
            long previousCount=objectCount;
            objectCount=group.Items.Length;
            Map.ToolTip=null;
            LocationsMode.Visibility=Ui.Show(files && group.Items.Length>0);
            LocationsMode.Content=byLocation?"按文件查看":"按位置查看";
            if(group.Items.Length==0)
            {
                scrollAnchor=0;
                Display(Array.Empty<SpaceLeaf>(),privacy.Active && group.Bytes>0?"当前没有可显示的项目。":!data.Classified?"当前范围尚未扫描，可按 F5 核对":
                    "这里没有已计量的"+Kind.Display(category)+"，可以切换磁盘或返回概览。");
                return;
            }
            if(!direct)
            {
                // 只在当前视图的行副本上补图。隐私项不参与预览，移除封面同样需要通知现有方块。
                async Task<SpaceLeaf[]> Posters(SpaceLeaf[] list,CancellationToken ct)
                {
                    var copies=list.Select(l=>new SpaceLeaf{Id=l.Id,Category=l.Category,Origin=l.Origin,
                        OriginLabel=l.OriginLabel,Name=l.Name,Bytes=l.Bytes,Source=l.Source,Subcategory=l.Subcategory,
                        Partial=l.Partial}).ToArray();
                    await Task.Run(()=>Host.Index.LoadPosters(copies,snapshot,scope,ct),ct);
                    if(Host.Data!=snapshot || Host.Privacy!=privacy || Selected!=scope || Level!=category ||
                        Comparing || Searching || Analysis!=null)return null;
                    foreach(var leaf in copies)
                        if(leaf.Source is StoragePart {Poster:CatalogEntry cover} part && (privacy.Damaged || privacy.Hidden(cover)))
                        {
                            var filtered=part.Copy();filtered.Poster=null;leaf.Source=filtered;
                        }
                    return copies;
                }
                if(!fitAll && group.Items.Length>readable)
                {
                    Map.Expand(data,category,objectCount,scrollAnchor,null,group.Items,rowFraction,viewport,
                        posters:indexed && category==Kind.Project?Posters:null,refreshProjects:same && !motion);
                    Ready();return;
                }
                var rows=OneScreenLayout.Summary(group.Items,objectCount,group.Bytes,category,OneScreenLayout.KnownLimit);
                if(!indexed || category!=Kind.Project){Display(rows);return;}
                // 初次进入立即显示名称。刷新同一个项目页时，等新封面核对完成再一次性交接。
                bool keep=same && !motion && Map.Layer!=null && Map.Tiles.Any(t=>t.HasArtwork) &&
                    DiskCanvas.SameProjects(Map.PageObjects,rows);
                if(!keep)Display(rows);
                using var source=objectRead=new CancellationTokenSource();
                try
                {
                    var originals=await Posters(rows.TakeWhile(x=>x.Source is not OneScreenLayout.Overflow).ToArray(),source.Token);
                    if(source!=objectRead || originals==null)return;
                    for(int i=0;i<originals.Length;i++)
                    {
                        rows[i].Source=originals[i].Source;
                        if(keep)continue;
                        var tile=Map.Tiles.FirstOrDefault(t=>t.Node.Leaf==rows[i]);
                        if(tile!=null)tile.UpdateNode(SpaceNode.One(rows[i]),group.Bytes??0);
                    }
                    if(keep)Display(rows);
                }
                catch(Exception e) when(e is OperationCanceledException or Microsoft.Data.Sqlite.SqliteException ||
                    Discovery.Recoverable(e))
                {
                    if(keep && source==objectRead && Selected==scope && Level==category && privacy==Host.Privacy &&
                        Host.Data==snapshot && !Comparing && !Searching && Analysis==null)Display(rows);
                }
                finally{if(objectRead==source){objectRead=null;UpdateUsage();}}
                return;
            }
            using var request=objectRead=new CancellationTokenSource();
            // 同范围刷新或切换视图时保留旧内容到新数据就绪。查询分批仅是存储层限制。
            if(same && Map.Tiles.Count>0)
            {
                objectCount=previousCount;
                waitingForPage=true;UpdateDensityUi();
            }
            else Display(Array.Empty<SpaceLeaf>(),"正在读取"+Kind.Display(category)+"…",false);
            try
            {
                var window=Map.FileWindow(viewport);
                int limit=fitAll?OneScreenLayout.FileLimit:Math.Max(readable,window.size);
                async Task<CatalogPage> ReadFiles(int from,int size,CancellationToken ct)
                {
                    Task<CatalogPage> Read()=>Task.Run(()=>Host.Index.CategoryFiles(disks,category,from,size,ct,privacy),ct);
                    try{return await Read();}
                    catch(Exception e)when(!ct.IsCancellationRequested &&
                        (e is System.IO.IOException or Microsoft.Data.Sqlite.SqliteException))
                    {
                        // 首屏和后续分带都只为短时冲突重试一次。两次都核验卷和索引版本。
                        await Task.Delay(120,ct);
                        return await Read();
                    }
                }
                var page=await ReadFiles(0,limit,request.Token);
                if(objectRead!=request || Selected!=scope || category!=Level || Analysis!=null || Comparing)return;
                long count=objectCount=page.TotalFiles;
                if(page.TotalBytes!=group.Bytes || count<page.Rows.Count || page.HasMore!=(count>page.Rows.Count))
                    throw new InvalidOperationException("索引已变化");
                SpaceLeaf[] ConvertPage(CatalogPage batch)
                {
                    var entries=batch.Rows.Select(entry=>new SpaceLeaf{Id="entity:"+entry.Identity,Name=entry.Name,
                    Bytes=entry.Bytes,Source=entry.ToPart(),Category=category,Subcategory=entry.Type,
                    Origin=entry.Volume,OriginLabel=snapshot.Drive(entry.Volume)?.Name??""}).ToArray();
                    foreach(var duplicates in entries.GroupBy(r=>r.Name,Info.CI).Where(g=>g.Count()>1))
                        foreach(var item in duplicates)item.Name+="  ·  "+item.OriginLabel;
                    return entries;
                }
                if(!fitAll && count>readable)
                {
                    async Task<SpaceLeaf[]> ReadRows(int from,int size,CancellationToken ct)
                    {
                        var batch=await ReadFiles(from,size,ct);
                        ct.ThrowIfCancellationRequested();
                        if(batch.TotalFiles!=count || batch.TotalBytes!=group.Bytes || batch.Rows.Count!=size ||
                            batch.HasMore!=((long)from+size<count))
                            throw new InvalidOperationException("索引已变化");
                        return ConvertPage(batch);
                    }
                    // 连续滚动从同一个首屏查询接管。深页按整带对齐，靠近末尾时向前补足视口。
                    int anchor=(int)Math.Min(scrollAnchor,count-1);
                    int start=anchor/window.perBand*window.perBand;
                    if(start>0 && (long)start+limit>count)
                        start=Math.Max(0,(int)((count-limit+window.perBand-1)/window.perBand)*window.perBand);
                    var seed=start==0?ConvertPage(page):await ReadRows(start,(int)Math.Min(limit,count-start),request.Token);
                    if(objectRead!=request || Selected!=scope || category!=Level || Analysis!=null || Comparing)return;
                    Map.Expand(data,category,count,anchor,ReadRows,fraction:rowFraction,viewport:viewport,
                        initial:seed,initialOffset:start);
                    Ready();return;
                }
                Display(OneScreenLayout.Summary(ConvertPage(page),count,page.VisibleBytes,category,OneScreenLayout.FileLimit),
                    privacy.Active && count==0?"当前没有可显示的项目。":"没有占用磁盘空间的文件。");
            }
            catch(OperationCanceledException){}
            catch(Exception ex)
            {
                if(objectRead!=request || objectScope!=frame || Analysis!=null || Comparing)return;
                objectCount=0;
                Display(Array.Empty<SpaceLeaf>(),"索引已变化，请按 F5 重新核对。");
                Map.ToolTip=Info.ShortError(ex);
            }
            finally{if(objectRead==request)objectRead=null;}
        }
    }
}
