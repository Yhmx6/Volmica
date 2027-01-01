using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SpaceManager
{
    // 横向分带，纵向连续滚动。每一带仍使用原来的占用方块、点击、详情和权限检查。
    // 滚动范围取全部记录数，只挂载可见区和邻带。滚轮不会逐条遍历整份索引。
    internal sealed class ExpandedMap : ScrollViewer
    {
        private readonly long total;
        private Func<int,int,CancellationToken,Task<SpaceLeaf[]>> load;
        private SpaceLeaf[] items;
        private readonly SpaceLeaf[] initial;
        private readonly int initialOffset;
        private Func<SpaceLeaf[],CancellationToken,Task<SpaceLeaf[]>> posters;
        private readonly Action<SpaceTile,SpaceLeaf> updatePoster;
        private readonly Dictionary<int,CancellationTokenSource> covers=new();
        private Dictionary<int,PileLayer> saved;
        // 局部折返只复用当前滚动器已完成的应用或游戏分带。它们不在可视树和活动集合中，
        // 不跨数据、主题或窗口尺寸使用，也不会随返回总览的顶部缓存一起停放。
        // 游戏共享折返和投影缓存，但不参与应用专用的首开占位及延迟图标流程。
        private bool reusableGame;
        private bool ReuseBands=>IsAppViewport || reusableGame;
        private const int RecentBandLimit=4,RecentTileLimit=96;
        private readonly List<(int number,PileLayer layer)> recent=new();
        private int recentCount;
        internal void DropRecent()
        {
            recent.Clear();
            recentCount=0;
            DropProjections();
        }
        private PileLayer TakeRecent(int number)
        {
            int at=recent.FindIndex(x=>x.number==number);
            if(at<0)return null;
            if(Ui.Parent<DiskCanvas>(this) is not { Data.Reusable:true } canvas || canvas.Expanded!=this ||
                canvas.Group?.Items!=items || canvas.Resizing || !GlassArt.Active)
            {
                DropRecent();
                return null;
            }
            var layer=recent[at].layer;
            recent.RemoveAt(at);
            recentCount-=layer.Children.Count;
            return layer;
        }
        private void KeepRecent(int number,PileLayer layer)
        {
            if(!ReuseBands || !IsLoaded || !IsVisible || items==null || layer.Children.Count is 0 or >RecentTileLimit ||
                firstApps!=null || arrivals!=null || layer.IsKeyboardFocusWithin || layer.IsMouseCaptureWithin ||
                layer.Children[0] is not SpaceTile first || first.CanvasOwner is not { Data.Reusable:true } canvas ||
                canvas.Expanded!=this || canvas.Group?.Items!=items || canvas.Resizing || !GlassArt.Active)return;
            foreach(SpaceTile tile in layer.Children)
                if(!tile.CanParkInScroll)return;
            recent.Add((number,layer));
            recentCount+=layer.Children.Count;
            while(recentCount>RecentTileLimit || recent.Count>RecentBandLimit)
            {
                recentCount-=recent[0].layer.Children.Count;
                recent.RemoveAt(0);
            }
        }
        private readonly Func<SpaceLeaf,SpaceTile> create;
        private readonly IList<SpaceTile> active;
        // 投影使用滚动视口坐标。显式贴齐原点，避免 WPF 将略窄的画布居中，
        // 使底图与按钮分别出现一条圆角边缘。
        private readonly Canvas surface=new Canvas{HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top};
        private readonly TranslateTransform maskOffset=new TranslateTransform();
        private readonly TranslateTransform focus=new TranslateTransform(),edge=new TranslateTransform();
        internal bool Projected {get;private set;}
        private Point projectedFrom;
        private bool projectionAligned;
        internal void VerifyProjection(MapBackdrop paper)
        {
            projectionAligned=true;
            if(Projected && IsArrangeValid && (paper.TranslatePoint(new Point(),this)-projectedFrom).LengthSquared>1e-12)
                InvalidateVisual();
        }
        internal bool OpeningApps {get;private set;}
        internal bool IsAppViewport {get;private set;}
        private Queue<(SpaceTile tile,double top)> belowFold;
        private double initialHeight;
        // 只推迟首屏下方完全被视口裁掉的方块。所有按钮已经放入其最终槽位。
        // 滚动、放大视口或重新分带时，先恢复它们的正常绘制，不等待计时器。
        private void PrepareBelowFold(double height)
        {
            initialHeight=height;
            List<SpaceTile> unpainted=null;
            bool stageFirstIcons=saved==null && Window.GetWindow(this) is MainWindow { GlassMotion:true };
            foreach(var layer in bands.Values.OfType<PileLayer>())
            {
                double top=Canvas.GetTop(layer);
                for(int i=0;i<layer.Children.Count;i++)
                {
                    var tile=(SpaceTile)layer.Children[i];
                    if(ExpandedLayout.InFirstView(top,layer.BandSpots[i],height))
                    {
                        if(stageFirstIcons && tile.UnpaintedIcon)(unpainted??=new()).Add(tile);
                        continue;
                    }
                    if(!tile.CanDeferFace)continue;
                    tile.DeferredFace=true;
                    (belowFold??=new()).Enqueue((tile,top+layer.BandSpots[i].Slot.Top));
                }
            }
            // 提前点击会恰好遇到图标已解码、文字和玻璃尚未绘制的阶段。
            // 大批未画完时也沿用首图分批路径，少量则直接随首屏完成。
            if(unpainted?.Count>=6)
                foreach(var tile in unpainted)tile.StageFirstIcon(this);
        }
        // 首屏下方只补齐下一小段。先让刚进入视口的行完成，其余仍在裁切外。
        // 重新分带、停用或撤回时解除所有延迟标记，避免把它带到下一次布局。
        private bool ResumeFaces(double through=double.PositiveInfinity,int limit=int.MaxValue)
        {
            if(belowFold==null)return false;
            while(belowFold.TryPeek(out var next) && next.top<through)
            {
                if(limit--<=0)return true;
                belowFold.Dequeue();
                next.tile.DeferredFace=false;
                next.tile.InvalidateVisual();
            }
            if(belowFold.Count==0)belowFold=null;
            return false;
        }
        private readonly Dictionary<int,UIElement> bands=new Dictionary<int,UIElement>();
        // 投影按当前滚动器的各带拆开。增减相邻带时，其余带继续使用同一对
        // 滚动变换。仅保留已挂载的分带，换壁纸、尺寸、取景原点时全部失效。
        private Dictionary<int,DrawingGroup> projections;
        private (GlassField source,Point origin,double shine,bool dark) projectionKey;
        private void DropProjections()
        {
            projections?.Clear();
            projectionKey=default;
        }
        private readonly DispatcherTimer settle=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(45)};
        private CancellationTokenSource pending;
        private ExpandedLayout layout;
        private readonly int startIndex;
        private readonly double startFraction;
        private bool stopped;
        private DispatcherOperation resize;
        internal bool Reading=>resize!=null || pending!=null || settle.IsEnabled || covers.Count!=0;
        internal int TopIndex=>layout==null?startIndex:layout.FirstAt(VerticalOffset);
        internal double TopFraction
        {
            get
            {
                if(layout==null)return startFraction;
                int index=TopIndex;
                return Math.Max(0,Math.Min(1,(VerticalOffset-layout.RowTop(index))/Math.Max(1,layout.RowHeight(index))));
            }
        }
        internal long Total=>total;
        internal IEnumerable<SpaceLeaf> Rendered=>bands.OrderBy(pair=>pair.Key).Select(pair=>pair.Value)
            .OfType<PileLayer>().SelectMany(p=>p.Children.OfType<SpaceTile>().Select(t=>t.Node.Leaf));
        internal ExpandedMap(long count,int anchor,Func<int,int,CancellationToken,Task<SpaceLeaf[]>> loader,
            IList<SpaceTile> current,Func<SpaceLeaf,SpaceTile> factory,SpaceLeaf[] known,double fraction,
            SpaceLeaf[] seed,int seedOffset,Func<SpaceLeaf[],CancellationToken,Task<SpaceLeaf[]>> loadPosters,
            Action<SpaceTile,SpaceLeaf> applyPoster,Dictionary<int,PileLayer> retained)
        {
            initial=seed;initialOffset=seedOffset;posters=loadPosters;updatePoster=applyPoster;saved=retained;
            total=count;startIndex=(int)Math.Max(0,Math.Min(count-1,anchor));
            startFraction=Math.Min(.999999,Math.Max(0,fraction));
            load=loader;active=current;create=factory;items=known;
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            CanContentScroll=false;Focusable=true;Background=System.Windows.Media.Brushes.Transparent;
            AutomationProperties.SetName(this,"全部项目，可上下滚动查看");
            Content=surface;
            WheelMotion.Attach(this);
            settle.Tick+=(s,e)=>{settle.Stop();Refresh();};
            Loaded+=(s,e)=>MeasureBands();
            SizeChanged+=(s,e)=>QueueResize();
            ScrollChanged+=(s,e)=>{
                if(e.OriginalSource!=this)return;
                if(VerticalOffset>.1)OpeningApps=false;
                if(belowFold!=null && (VerticalOffset>.1 || ViewportHeight>initialHeight))
                    ResumeFaces(VerticalOffset+ViewportHeight+1);
                maskOffset.Y=-VerticalOffset;
                focus.Y=GlassField.Magnification*VerticalOffset;
                edge.Y=GlassField.Shoulder*VerticalOffset;
                if(e.VerticalChange!=0 || e.ViewportHeightChange>0)CoverViewport();
                Queue();
            };
            IsVisibleChanged+=(s,e)=>{
                if(!IsVisible){DropRecent();FlushIcons(true);}
                else if(deferredIcons)Queue();
            };
            Unloaded+=(s,e)=>CancelReads();
        }
        // 应用和游戏的首批图标可能在同一轮调度全部到齐。逐帧补上底纹，不影响
        // 已有的名称、读数、点击或换图响应。已显示的图标替换与清除始终直接生效。
        private const int IconBatch=14,IconLimit=96;
        // 大库连续跨页时，先补齐按钮和名称。解码队列忙时只在按钮上记一个标志，
        // 已离开视口并被释放的分带不再发起读图。首开和普通规模的应用库沿用原路径。
        private bool deferredIcons;
        internal bool DelayScrollIcon()
        {
            if(!IsAppViewport || OpeningApps || items==null || items.Length<=Icons.RetainedIcons ||
                stopped || !IsLoaded || !Icons.DecodeBusy)return false;
            deferredIcons=true;
            Queue();
            return true;
        }
        private void ResumeScrollIcons(int first,int last)
        {
            if(!deferredIcons || !IsVisible)return;
            deferredIcons=false;
            for(int i=first;i<=last;i++)if(!Resume(i))return;
            if(Resume(first-1))Resume(last+1);
            bool Resume(int index)
            {
                if(!bands.TryGetValue(index,out var band) || band is not PileLayer layer)return true;
                foreach(SpaceTile tile in layer.Children)
                {
                    if(!tile.IconDeferred)continue;
                    if(Icons.DecodeBusy){deferredIcons=true;Queue();return false;}
                    tile.ResumeScrollIcon(this);
                }
                return true;
            }
        }
        // 同一轮布局的首图请求共用一次派发。未完成的任务仍分别续接，
        // 不等最慢的一枚，不跨页保存控件。换图或隐私刷新会使旧序号失效。
        private List<(SpaceTile tile,int ticket,Task<ImageSource> image)> firstApps;
        private DispatcherOperation dispatchApps;
        internal void WaitForIcon(SpaceTile tile,int ticket,Task<ImageSource> image)
        {
            if(stopped || Dispatcher.HasShutdownStarted)return;
            (firstApps??=new()).Add((tile,ticket,image));
            // 应用展开先让 Loaded 启动转场，再发布首批图标。反过来会使每次重绘
            // 都排在转场之前，等到图标几乎到齐才开始移动。
            dispatchApps??=Dispatcher.InvokeAsync(DispatchFirstApps,
                OpeningApps?DispatcherPriority.Background:DispatcherPriority.Loaded);
        }
        private void DispatchFirstApps()
        {
            dispatchApps=null;
            var batch=firstApps;
            firstApps=null;
            if(stopped || batch==null)return;
            foreach(var (tile,ticket,image) in batch)
                tile.CompleteIcon(ticket,image);
        }
        private Queue<(SpaceTile tile,int ticket,ImageSource image)> arrivals;
        private TimeSpan lastIcons;
        internal bool QueueFirstIcon(SpaceTile tile,int ticket,ImageSource image)
        {
            // 屏外首图只更新按钮数据，其材质尚未启用，不占用可见区的发布批次。
            if(stopped || tile.DeferredFace || !IsVisible || !IsLoaded || !GlassArt.Active || arrivals?.Count>=IconLimit)return false;
            if(arrivals==null)
            {
                arrivals=new();
                lastIcons=TimeSpan.MinValue;
                CompositionTarget.Rendering+=RenderIcons;
            }
            arrivals.Enqueue((tile,ticket,image));
            return true;
        }
        private void RenderIcons(object sender,EventArgs args)
        {
            if(arrivals==null || args is not RenderingEventArgs frame || frame.RenderingTime==lastIcons)return;
            lastIcons=frame.RenderingTime;
            FlushIcons(!IsVisible || !IsLoaded);
        }
        private void FlushIcons(bool all)
        {
            if(arrivals==null)return;
            var pending=arrivals;
            int count=all?pending.Count:Math.Min(OpeningApps?12:IconBatch,pending.Count);
            if(count==pending.Count)
            {
                CompositionTarget.Rendering-=RenderIcons;
                arrivals=null;
            }
            var batch=all?null:new List<SpaceTile>(count);
            for(int i=0;i<count;i++)
            {
                var (tile,ticket,image)=pending.Dequeue();
                if(tile.CanvasOwner?.Expanded!=this || !active.Contains(tile))continue;
                if(tile.PublishIcon(ticket,image) && tile.IsVisible && tile.IsLoaded)batch?.Add(tile);
            }
            if(batch?.Count>=6 && GlassArt.Active && Environment.ProcessorCount>=4)
                GlassLens.PrepareBand(batch,null,VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }
        private void CancelReads()
        {
            FlushIcons(true);
            resize?.Abort();
            resize=null;
            settle.Stop();
            pending?.Cancel();
            foreach(var read in covers.Values.ToArray())read.Cancel();
            covers.Clear();
        }
        internal Dictionary<int,PileLayer> FirstBands()
        {
            if(dispatchApps!=null)
            {
                dispatchApps.Abort();
                DispatchFirstApps();
            }
            FlushIcons(true);
            var result=new Dictionary<int,PileLayer>();
            int count=0;
            for(int i=0;bands.TryGetValue(i,out var band) && band is PileLayer layer;i++)
            {
                if(Canvas.GetTop(layer)>=ViewportHeight || (count+=layer.Children.Count)>96 ||
                    deferredIcons && layer.Children.Cast<SpaceTile>().Any(tile=>tile.IconDeferred))break;
                result.Add(i,layer);
            }
            return result;
        }
        internal void Stop()
        {
            (Window.GetWindow(this) as MainWindow)?.Wheel.Cancel(this);
            dispatchApps?.Abort();
            dispatchApps=null;
            firstApps=null;
            stopped=true;CancelReads();
            DropRecent();
            ResumeFaces();
            foreach(var layer in bands.Values.OfType<PileLayer>())layer.Stop();
            bands.Clear();surface.Children.Clear();
        }
        internal bool TryRefresh(SpaceLeaf[] next,Func<int,int,CancellationToken,Task<SpaceLeaf[]>> loader)
        {
            if(stopped || items==null || next==null || next.LongLength!=total || pending!=null)return false;
            DropRecent();
            bool changed=false;
            for(int i=0;i<next.Length;i++)
                if(items[i].Bytes!=next[i].Bytes){changed=true;break;}
            items=next;load=loader;
            if(changed && layout!=null)Reflow(surface.Width);
            return true;
        }
        internal void UpdateTiles(Action<SpaceTile,SpaceLeaf> update)
        {
            foreach(var band in bands)
            {
                if(band.Value is not PileLayer layer)continue;
                int index=band.Key*layout.PerBand;
                foreach(SpaceTile tile in layer.Children)update(tile,items[index++]);
                layer.SyncNodes();
            }
        }
        internal void RefreshProjects(Func<SpaceLeaf[],CancellationToken,Task<SpaceLeaf[]>> next)
        {
            posters=next;
            foreach(var pair in bands)
            {
                if(pair.Value is not PileLayer layer)continue;
                if(covers.Remove(pair.Key,out var previous))previous.Cancel();
                int offset=pair.Key*layout.PerBand;
                var tiles=layer.Children.Cast<SpaceTile>().ToList();
                LoadCovers(pair.Key,layer,items.AsSpan(offset,tiles.Count).ToArray(),tiles,true);
            }
        }
        private void QueueResize()
        {
            if(stopped || !IsLoaded || resize!=null)return;
            if(layout==null){MeasureBands();return;}
            // ScrollViewer 按布局轮次处理滚动命令。先让本轮的 Home / End 或拖动落定，
            // 再按最终尺寸定位，避免用旧的 VerticalOffset 覆盖尚未执行的滚动。
            resize=Dispatcher.InvokeAsync(()=>
            {
                resize=null;
                MeasureBands();
            },DispatcherPriority.Loaded);
        }
        private void MeasureBands()
        {
            if(stopped || !IsLoaded || ActualWidth<=40 || ActualHeight<=30)return;
            double width=InnerWidth(ActualWidth);
            if(layout==null || Math.Abs(surface.Width-width)>.1)Reflow(width,ActualHeight);
            else Queue();
        }
        internal static double InnerWidth(double width)=>Math.Max(16,Math.Floor(width-SystemParameters.VerticalScrollBarWidth-4));
        // 仅为总览预备已过滤的应用首屏。分带未挂入可视树，不注册点击和拖动。
        private List<PileLayer> stagedBands;
        internal bool PrepareBand(ExpandedLayout plan,int count,Dictionary<SpaceLeaf,SpaceTile> ready)
        {
            stagedBands??=new();
            int first=stagedBands.Count*plan.PerBand;
            if(first>=count)return false;
            int size=Math.Min(count-first,plan.PerBand);
            var tiles=new List<SpaceTile>(size);
            for(int i=0;i<size;i++)tiles.Add(ready[items[first+i]]);
            stagedBands.Add(new PileLayer(tiles,false){Dense=true,Automatic=true,Gap=5});
            return true;
        }
        internal void PrepareViewport(Size size,ExpandedLayout plan)
        {
            surface.Width=InnerWidth(size.Width);
            surface.Height=plan.Top(plan.Count);
            Measure(size);
        }
        internal void Prime(Size size,ExpandedLayout plan=null)
        {
            reusableGame=items!=null && posters==null && GlassArt.Active && !SystemParameters.HighContrast &&
                Ui.Parent<DiskCanvas>(this) is { Group.Name:Kind.Game, Data.Disk.Id:VolumeScreen.EveryDisk };
            if(startIndex==0 && Ui.Parent<DiskCanvas>(this) is { Group.Name:Kind.App, Data.Disk.Id:VolumeScreen.EveryDisk } map &&
                GlassArt.Active && !SystemParameters.HighContrast)
            {
                IsAppViewport=OpeningApps=true;
                Projected=map.Field!=null;
            }
            if(size.Width>40 && size.Height>30)
            {
                Reflow(InnerWidth(size.Width),size.Height,plan);
                if(OpeningApps && startFraction==0)PrepareBelowFold(size.Height);
            }
            saved=null;
            stagedBands=null;
        }
        private void Reflow(double width,double height=0,ExpandedLayout plan=null)
        {
            ResumeFaces();
            DropRecent();
            (Window.GetWindow(this) as MainWindow)?.Wheel.Cancel(this);
            bool followEnd=layout!=null && height>0 && VerticalOffset>0 && VerticalOffset>=ScrollableHeight-.01;
            int anchor=TopIndex;
            double inside=TopFraction;
            var next=plan??new ExpandedLayout(width,total,items);
            if(layout?.PerBand!=next.PerBand || pending!=null)
            {
                pending?.Cancel();
                foreach(int key in bands.Keys.ToArray())Forget(key,false);
            }
            layout=next;
            surface.Width=width;
            surface.Height=layout.Top(layout.Count);
            foreach(var band in bands)Position(band.Key,(FrameworkElement)band.Value);
            InvalidateVisual();
            double offset=followEnd?surface.Height:layout.RowTop(anchor)+inside*layout.RowHeight(anchor);
            ScrollToVerticalOffset(offset);
            double viewport=height>0?height:ActualHeight;
            double start=Math.Max(0,Math.Min(offset,surface.Height-viewport));
            for(int number=layout.At(start);number<=layout.At(start+viewport);number++)
                if(!bands.ContainsKey(number))FillLocal(number);
            Queue();
        }
        private bool FillLocal(int number)
        {
            int offset=checked(number*layout.PerBand);
            int size=(int)Math.Min(layout.PerBand,total-offset);
            var rows=items??initial;
            int first=items!=null?offset:offset-initialOffset;
            if(rows==null || first<0 || first+size>rows.Length)return false;
            var old=saved?.GetValueOrDefault(number)??(recent.Count==0?null:TakeRecent(number));
            if(old!=null && old.Parent==null && old.Children.Count==size &&
                old.Children.Cast<SpaceTile>().Select((t,i)=>t.Node.Leaf==rows[first+i]).All(x=>x))
            {
                Show(number,old);
                foreach(SpaceTile tile in old.Children)active.Add(tile);
                return true;
            }
            Install(number,rows.AsSpan(first,size).ToArray());
            return true;
        }
        private void Install(int number,SpaceLeaf[] rows)
        {
            var tiles=rows.Select(create).ToList();
            // create 在这里仍逐项安装交互。仅匹配原模型与视口的预备滚动器会走这条路径。
            var layer=stagedBands!=null && number<stagedBands.Count ? stagedBands[number] :
                new PileLayer(tiles,false){Dense=true,Automatic=true,Gap=5};
            Show(number,layer);
            foreach(var tile in tiles)active.Add(tile);
            if(posters!=null)LoadCovers(number,layer,rows,tiles);
        }
        // 封面是可选内容。原方块先显示目录名和容量，缺图或索引更新都不能撤掉这一带。
        private async void LoadCovers(int number,PileLayer layer,SpaceLeaf[] rows,List<SpaceTile> tiles,bool refresh=false)
        {
            using var query=covers[number]=new CancellationTokenSource();
            try
            {
                SpaceLeaf[] result;
                try{result=await posters(rows,query.Token);}
                catch(Exception ex)when(ex is Microsoft.Data.Sqlite.SqliteException || Discovery.Recoverable(ex))
                {
                    // 无法核验时只展示本次快照中的类型图标。
                    if(!refresh)return;
                    result=rows;
                }
                if(stopped || query.IsCancellationRequested || result==null || result.Length!=rows.Length ||
                    !bands.TryGetValue(number,out var current) || current!=layer)return;
                for(int i=0;i<rows.Length;i++)
                {
                    var leaf=result[i];
                    if(leaf.Id!=rows[i].Id || leaf.Origin!=rows[i].Origin)return;
                    if(refresh || leaf.Source is StoragePart {Poster:not null} && tiles[i].Node.Leaf==rows[i])
                        updatePoster(tiles[i],leaf);
                }
                layer.SyncNodes();
            }
            catch(OperationCanceledException)when(query.IsCancellationRequested){ }
            finally{if(covers.TryGetValue(number,out var task) && task==query)covers.Remove(number);}
        }
        // 滚轮平移通常已有邻带。翻页、Home/End 和拖动滑块可能直接越过它，
        // 此时只同步补齐内存行的当前视口。索引查询和相邻带仍由原有调度处理。
        private void CoverViewport()
        {
            // SizeChanged 先于 ScrollChanged。即便宽度重排还在队列中，也先按当前的
            // 带宽覆盖增长的视口，否则只拉高窗口时会一直等到下一次定时刷新。
            if(stopped || !IsLoaded || items==null || layout==null || ViewportHeight<=0)return;
            int first=layout.At(VerticalOffset),last=layout.At(VerticalOffset+ViewportHeight);
            bool added=false;
            for(int n=first;n<=last;n++)
            {
                if(bands.ContainsKey(n))continue;
                added|=FillLocal(n);
            }
            if(!added)return;
            foreach(int n in bands.Keys.Where(k=>k<first-1 || k>last+1).ToArray())Forget(n);
        }
        private void Queue()
        {
            if(stopped || !IsLoaded || layout==null)return;
            if(!settle.IsEnabled)settle.Start();
        }
        private void Forget(int number,bool remember=true)
        {
            if(!bands.TryGetValue(number,out var view))return;
            if(covers.Remove(number,out var cover))cover.Cancel();
            if(view is PileLayer layer)
            {
                layer.Stop();
                if(remember)KeepRecent(number,layer);
                foreach(SpaceTile tile in layer.Children)active.Remove(tile);
            }
            surface.Children.Remove(view);bands.Remove(number);
            projections?.Remove(number);
            InvalidateVisual();
        }
        private void Position(int number,FrameworkElement view)
        {
            view.Width=surface.Width;view.Height=layout.Height(number);
            Canvas.SetTop(view,layout.Top(number));
            if(view is PileLayer layer)
            {
                layer.BandSpots=layout.Spots(number);
                layer.InvalidateArrange();
            }
        }
        private void Show(int number,FrameworkElement view)
        {
            Forget(number,false);
            Position(number,view);surface.Children.Add(view);bands.Add(number,view);
            InvalidateVisual();
        }
        private void SetProjection(bool ready)
        {
            if(Projected==ready)return;
            Projected=ready;
            // 底片可用性改变时，只有浅色图片的保护层浓度会改变。
            // 画布平移和同状态的取景更新不重绘文字、图标。
            if(!Desk.Dark && Window.GetWindow(this) is MainWindow { MapStyle.HasPicture:true })
            {
                foreach(var tile in active)tile.InvalidateVisual();
                foreach(var pair in recent)
                    foreach(SpaceTile tile in pair.layer.Children)tile.InvalidateVisual();
            }
        }
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if(projections!=null && (!GlassArt.Active || stopped))DropProjections();
            if(stopped || !GlassArt.Active || Window.GetWindow(this) is not MainWindow window ||
                !window.Wallpaper.IsVisible || window.MapStyle.Opaque ||
                window.MapStyle.Transparency==100 && !window.MapStyle.HasPicture){SetProjection(false);return;}
            var canvas=Ui.Parent<DiskCanvas>(this);
            var paper=window.Wallpaper;
            var source=paper.GetLighting(canvas?.Resizing==true);
            SetProjection(source!=null);
            if(source==null)return;
            var origin=OpeningApps && !projectionAligned && canvas is { Sliding:false, Resizing:false } && source.SamePhoto(canvas.Field)
                ? canvas.Field.OriginAt(canvas.Region.TopLeft) : paper.TranslatePoint(new Point(),this);
            if(canvas?.Sliding==true)origin.Offset(canvas.RenderTransform.Value.OffsetX,0);
            projectedFrom=origin;
            dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
            bool transparent=window.MapStyle.Transparency>0 && !window.MapStyle.HasPicture;
            if(transparent)dc.PushOpacity(window.MapStyle.Coating);
            dc.PushTransform(maskOffset);
            double shine=window.MapStyle.Shine*.01;
            bool reuse=ReuseBands && !OpeningApps && canvas?.Resizing==false;
            if(reuse)
            {
                var key=(source,origin,shine,Desk.Dark);
                projections??=new();
                if(key!=projectionKey){projections.Clear();projectionKey=key;}
            }
            foreach(var pair in bands)
            {
                if(pair.Value is not PileLayer layer)continue;
                // ScrollViewer 可能早于刚挂上的子带重画。Position 已确定本轮位置，
                // 使用本轮排版，避免滚到中段或底部后等下一次重画才出现折射。
                var spots=layer.BandSpots??layer.Spots;
                if(!reuse || layer.BandSpots==null)
                {
                    DrawBand(dc,spots,Canvas.GetTop(layer));
                    continue;
                }
                if(!projections.TryGetValue(pair.Key,out var group))
                {
                    group=new DrawingGroup();
                    using(var draw=group.Open())DrawBand(draw,spots,Canvas.GetTop(layer));
                    projections.Add(pair.Key,group);
                }
                dc.DrawDrawing(group);
            }
            void DrawBand(DrawingContext target,TileSpot[] spots,double y)
            {
                foreach(var spot in spots)
                {
                    var r=spot.Square;
                    r.Offset(0,y);
                    source.Project(target,r,origin,focus,edge,shine);
                }
            }
            dc.Pop();
            if(transparent)dc.Pop();
            dc.Pop();
        }
        private async void Refresh()
        {
            if(stopped || !IsLoaded || layout==null)return;
            int visible=layout.At(VerticalOffset);
            int from=Math.Max(0,visible-1);
            int end=layout.At(VerticalOffset+ViewportHeight);
            int last=Math.Min(layout.Count-1,end+1);
            bool revealing=Ui.Parent<VolumeScreen>(this)?.Reveal.Playing==true;
            if(IsAppViewport)
            {
                if(!revealing)OpeningApps=false;
                // 一带的尾部可能已经覆盖下次滚动所需的距离，避免无条件再加整带。
                if(layout.Top(end+1)>=VerticalOffset+ViewportHeight+Math.Min(200,ViewportHeight*.25))last=end;
                if(!revealing && belowFold!=null &&
                    ResumeFaces(VerticalOffset+ViewportHeight+Math.Min(112,ViewportHeight*.2),3))Queue();
            }
            foreach(int number in bands.Keys.Where(k=>k<from || k>last).ToArray())Forget(number);
            if(deferredIcons)ResumeScrollIcons(visible,end);
            var missing=Enumerable.Range(from,Math.Max(0,last-from+1)).Where(k=>!bands.ContainsKey(k)).ToArray();
            if(missing.Length==0)
            {
                if(OpeningApps)Queue();
                return;
            }
            // 展开动效期间只补视口内的缺口，避免在中途创建整带屏外控件、重画玻璃。
            if(revealing)
            {
                Queue();
                missing=missing.Where(k=>k>=visible && k<=end).ToArray();
                if(missing.Length==0)return;
            }
            // 小幅滚动时先让仍在屏幕内的查询完成。只有移出范围的查询才取消。
            if(pending!=null && !pending.IsCancellationRequested && bands.Values.Any(v=>v is TextBlock))
            {Queue();return;}
            pending?.Cancel();
            using var query=pending=new CancellationTokenSource();
            try
            {
                foreach(int number in missing.OrderBy(k=>k<visible?int.MaxValue:k))
                {
                    int offset=checked(number*layout.PerBand),size=(int)Math.Min(layout.PerBand,total-offset);
                    if(size<=0)continue;
                    TextBlock loading=null;
                    try
                    {
                        if(FillLocal(number))continue;
                        var read=load(offset,size,query.Token);
                        if(!read.IsCompleted)
                        {
                            loading=Ui.Text("正在读取…","Hint").Gap(10);
                            Show(number,loading);
                        }
                        var rows=await read;
                        if(stopped || query!=pending || query.IsCancellationRequested)return;
                        if(rows.Length!=size)throw new InvalidOperationException("索引已变化");
                        Install(number,rows);
                    }
                    catch(OperationCanceledException)when(query.IsCancellationRequested){return;}
                    catch(Exception ex)when(Discovery.Recoverable(ex)||ex is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
                    {
                        if(stopped || pending!=query || query.IsCancellationRequested)return;
                        var retry=Ui.Btn("读取未完成，点击重试",()=>{Forget(number);Queue();},"Quiet");
                        retry.ToolTip=Info.ShortError(ex);Show(number,retry);
                    }
                    finally
                    {
                        if((query.IsCancellationRequested || query!=pending) && bands.TryGetValue(number,out var old) && ReferenceEquals(old,loading))
                        {Forget(number);Queue();}
                    }
                }
            }
            finally {if(pending==query)pending=null;}
        }
        internal bool OnNavigation(Key key)
        {
            switch(key)
            {
                case Key.PageDown:PageDown();return true;
                case Key.PageUp:PageUp();return true;
                case Key.Home:ScrollToTop();return true;
                case Key.End:ScrollToBottom();return true;
                default:return false;
            }
        }
    }
}
