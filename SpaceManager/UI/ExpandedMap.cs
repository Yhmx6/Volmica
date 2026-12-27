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
    // 滚动范围取全部记录数，只为可见区和相邻两带创建控件。滚轮不会逐条遍历整份索引。
    internal sealed class ExpandedMap : ScrollViewer
    {
        private readonly long total;
        private Func<int,int,CancellationToken,Task<SpaceLeaf[]>> load;
        private SpaceLeaf[] items;
        private readonly Func<SpaceLeaf,SpaceTile> create;
        private readonly IList<SpaceTile> active;
        private readonly Canvas surface=new Canvas();
        private readonly TranslateTransform maskOffset=new TranslateTransform();
        private readonly TranslateTransform focus=new TranslateTransform(),edge=new TranslateTransform();
        internal bool Projected {get;private set;}
        private readonly Dictionary<int,UIElement> bands=new Dictionary<int,UIElement>();
        private readonly DispatcherTimer settle=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(45)};
        private CancellationTokenSource pending;
        private ExpandedLayout layout;
        private readonly int startIndex;
        private readonly double startFraction;
        private bool stopped;
        private bool immediate;
        internal bool Reading=>pending!=null || settle.IsEnabled;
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
            IList<SpaceTile> current,Func<SpaceLeaf,SpaceTile> factory,SpaceLeaf[] known=null,double fraction=0)
        {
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
            SizeChanged+=(s,e)=>MeasureBands();
            ScrollChanged+=(s,e)=>{
                if(e.OriginalSource!=this)return;
                maskOffset.Y=-VerticalOffset;
                focus.Y=GlassField.Magnification*VerticalOffset;
                edge.Y=GlassField.Shoulder*VerticalOffset;
                Queue();
            };
            Unloaded+=(s,e)=>{settle.Stop();pending?.Cancel();};
        }
        internal void Stop()
        {
            (Window.GetWindow(this) as MainWindow)?.Wheel.Cancel(this);
            stopped=true;settle.Stop();pending?.Cancel();
            foreach(var layer in bands.Values.OfType<PileLayer>())layer.Stop();
            bands.Clear();surface.Children.Clear();
        }
        internal bool TryRefresh(SpaceLeaf[] next,Func<int,int,CancellationToken,Task<SpaceLeaf[]>> loader)
        {
            if(stopped || items==null || next==null || next.LongLength!=total || pending!=null)return false;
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
        private void MeasureBands()
        {
            if(stopped || !IsLoaded || ActualWidth<=40 || ActualHeight<=30)return;
            double width=InnerWidth(ActualWidth);
            if(layout==null || Math.Abs(surface.Width-width)>.1)Reflow(width,ActualHeight);
            else Queue();
        }
        internal static double InnerWidth(double width)=>Math.Max(16,Math.Floor(width-SystemParameters.VerticalScrollBarWidth-4));
        internal void Prime(Size size)
        {
            immediate=true;
            if(size.Width>40 && size.Height>30)Reflow(InnerWidth(size.Width),size.Height);
        }
        private void Reflow(double width,double height=0)
        {
            (Window.GetWindow(this) as MainWindow)?.Wheel.Cancel(this);
            int anchor=TopIndex;
            double inside=TopFraction;
            var next=new ExpandedLayout(width,total,items);
            if(layout?.PerBand!=next.PerBand || pending!=null)
            {
                pending?.Cancel();
                foreach(int key in bands.Keys.ToArray())Forget(key);
            }
            layout=next;
            surface.Width=width;
            surface.Height=layout.Top(layout.Count);
            foreach(var band in bands)Position(band.Key,(FrameworkElement)band.Value);
            InvalidateVisual();
            double offset=layout.RowTop(anchor)+inside*layout.RowHeight(anchor);
            ScrollToVerticalOffset(offset);
            if(immediate && bands.Count==0)
            {
                double viewport=height>0?height:ActualHeight;
                double start=Math.Max(0,Math.Min(offset,surface.Height-viewport));
                for(int number=layout.At(start);number<=layout.At(start+viewport);number++)
                {
                    var tiles=items.Skip(number*layout.PerBand).Take(layout.PerBand).Select(create).ToList();
                    Show(number,new PileLayer(tiles,false){Dense=true,Automatic=true,Gap=5});
                    foreach(var tile in tiles)active.Add(tile);
                }
            }
            Queue();
        }
        private void Queue()
        {
            if(stopped || !IsLoaded || layout==null)return;
            if(!settle.IsEnabled)settle.Start();
        }
        private void Forget(int number)
        {
            if(!bands.TryGetValue(number,out var view))return;
            if(view is PileLayer layer)
            {
                layer.Stop();
                foreach(SpaceTile tile in layer.Children)active.Remove(tile);
            }
            surface.Children.Remove(view);bands.Remove(number);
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
            Forget(number);
            Position(number,view);surface.Children.Add(view);bands.Add(number,view);
            InvalidateVisual();
        }
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            Projected=false;
            if(stopped || !GlassArt.Active || Window.GetWindow(this) is not MainWindow window ||
                !window.Wallpaper.IsVisible || window.MapStyle.Opaque ||
                window.MapStyle.Transparency==100 && !window.MapStyle.HasPicture)return;
            var canvas=Ui.Parent<DiskCanvas>(this);
            var paper=window.Wallpaper;
            var source=paper.GetLighting(canvas?.Resizing==true);
            if(source==null)return;
            Projected=true;
            var origin=paper.TranslatePoint(new Point(),this);
            if(canvas?.Sliding==true)origin.Offset(canvas.RenderTransform.Value.OffsetX,0);
            dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
            bool transparent=window.MapStyle.Transparency>0 && !window.MapStyle.HasPicture;
            if(transparent)dc.PushOpacity(window.MapStyle.Coating);
            dc.PushTransform(maskOffset);
            foreach(var pair in bands)
            {
                if(pair.Value is not PileLayer layer)continue;
                foreach(var spot in layer.Spots)
                {
                    var r=spot.Square;
                    r.Offset(0,Canvas.GetTop(layer));
                    source.Project(dc,r,origin,focus,edge,window.MapStyle.Shine*.01);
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
            int last=Math.Min(layout.Count-1,layout.At(VerticalOffset+ViewportHeight)+1);
            foreach(int number in bands.Keys.Where(k=>k<from || k>last).ToArray())Forget(number);
            var missing=Enumerable.Range(from,Math.Max(0,last-from+1)).Where(k=>!bands.ContainsKey(k)).ToArray();
            if(missing.Length==0)return;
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
                        var read=load(offset,size,query.Token);
                        if(!read.IsCompleted)
                        {
                            loading=Ui.Text("正在读取…","Hint").Gap(10);
                            Show(number,loading);
                        }
                        var rows=await read;
                        if(stopped || query!=pending || query.IsCancellationRequested)return;
                        if(rows.Length!=size)throw new InvalidOperationException("索引已变化");
                        var tiles=rows.Select(create).ToList();
                        var layer=new PileLayer(tiles,false){Dense=true,Automatic=true,Gap=5};
                        Show(number,layer);
                        foreach(var tile in tiles)active.Add(tile);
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
