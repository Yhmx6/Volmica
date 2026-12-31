using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    internal sealed partial class DiskCanvas : Panel
    {
        internal DriveData Data;
        internal SpaceNode Group;
        internal SpaceLeaf[] PageObjects;
        internal string PageNote="";
        internal SpaceNode Remainder;
        internal List<SpaceLeaf> Results;
        internal bool Overview=>Group==null && Results==null;
        internal bool Compact,CategoryOnly;
        internal readonly List<SpaceTile> Tiles=new List<SpaceTile>();
        internal PileLayer Layer;
        internal ExpandedMap Expanded;
        internal int ExpandedLimit()
        {
            var r=Plot(RenderSize);
            int x=Math.Max(1,(int)(r.Width/95)),y=Math.Max(1,(int)(r.Height/77));
            return Math.Min(180,Math.Max(1,x*y));
        }
        internal (int perBand,int size) FileWindow(Size? viewport)
        {
            var area=Plot(viewport??RenderSize);
            int perBand=3*SpaceManager.ExpandedLayout.Columns(ExpandedMap.InnerWidth(area.Width));
            // 首尾各有可能只露出部分行。只读一段视口，不突破存储层的单次上限。
            int bands=1+(int)Math.Ceiling(area.Height/SpaceManager.ExpandedLayout.FileBandHeight);
            return (perBand,Math.Min(512,perBand*bands));
        }
        internal static bool SameProjects(SpaceLeaf[] before,SpaceLeaf[] after)
        {
            if(before==null || after==null || before.Length!=after.Length)return false;
            for(int i=0;i<before.Length;i++)
            {
                var a=before[i];var b=after[i];
                // 合并视图的 Id 含跨分类序号，其他分类增减不改变当前目录的身份。
                if(a.Origin!=b.Origin)return false;
                if(a.Source is OneScreenLayout.Overflow left && b.Source is OneScreenLayout.Overflow right &&
                    left.First==right.First && left.Count==right.Count)continue;
                if(a.Source is not StoragePart p || b.Source is not StoragePart q || p.Kind!=Kind.Project ||
                    q.Kind!=Kind.Project || p.Owner!=q.Owner || string.IsNullOrEmpty(p.Owner) ||
                    p.Path!=q.Path || string.IsNullOrEmpty(p.Path))return false;
            }
            return true;
        }
        internal void Expand(DriveData data,string level,long count,int anchor,
            Func<int,int,System.Threading.CancellationToken,System.Threading.Tasks.Task<SpaceLeaf[]>> load,
            SpaceLeaf[] items=null,double fraction=0,Size? viewport=null,
            SpaceLeaf[] initial=null,int initialOffset=0,
            Func<SpaceLeaf[],System.Threading.CancellationToken,System.Threading.Tasks.Task<SpaceLeaf[]>> posters=null,
            bool refreshProjects=false)
        {
            PageObjects=Array.Empty<SpaceLeaf>();PageNote="";FitAll=false;
            // 项目不能按显示名或序号复用。只要卷、归属、目录或顺序变化，就重新建立交互控件。
            if(refreshProjects && level==Kind.Project && posters!=null && Expanded!=null && Group?.Name==level &&
                Data?.Disk.Id==data.Disk.Id && SameProjects(Group.Items,items) && Expanded.TryRefresh(items,load))
            {
                Data=data;Group=data.Group(level);
                Expanded.RefreshProjects(posters);
                RefreshValues();
                return;
            }
            if(Expanded!=null && items!=null && (level is Kind.App or Kind.Game) &&
                Data?.Disk.Id==data.Disk.Id && Group?.Name==level && Group.Items.Length==items.Length &&
                Group.Items.Zip(items,(a,b)=>Info.CI.Equals(a.Id,b.Id) && Info.CI.Equals(a.Origin,b.Origin) &&
                    a.SourceType==b.SourceType).All(same=>same) &&
                Expanded.TryRefresh(items,load))
            {
                Data=data;Group=data.Group(level);
                Expanded.UpdateTiles((tile,leaf)=>{
                    var node=SpaceNode.One(leaf);
                    tile.UpdateNode(node,Group?.Bytes??0);
                    DescribeTile(tile,node);
                });
                RefreshValues();
                return;
            }
            Bind(data,level,false,null,"",false);
            if(Layer!=null){Children.Remove(Layer);Layer=null;}
            var reuse=TakeFirstBands(data,level,items,anchor);
            var area=Plot(viewport??RenderSize).Size;
            var prepared=TakePreview(Group,area,anchor);
            if(reuse!=null || items!=Group?.Items || count!=items?.Length || load!=null || posters!=null ||
                initial!=null || fraction!=0)prepared=null;
            Expanded=prepared?.Viewer??new ExpandedMap(count,anchor,load,Tiles,CreateExpandedTile,
                items,fraction,initial,initialOffset,posters,UpdateExpandedTile,reuse);
            if(viewport is Size next && level==Kind.App && data.Disk.Id==VolumeScreen.EveryDisk &&
                Field!=null && !Sliding && !Resizing && GlassArt.Active && next.Width==RenderSize.Width)
                SetField(Field.ShiftDown(RenderSize.Height-next.Height,PreviousField));
            Children.Insert(0,Expanded);
            TrackFirstBands(data,level,items);
            // 可见数据与旧视图在同一帧交接。项目封面和邻带不阻塞正文。
            preparedTiles=prepared?.Tiles;
            try{Expanded.Prime(area,prepared?.Layout);}
            finally{preparedTiles=null;}
            InvalidateMeasure();
        }
        private Dictionary<SpaceLeaf,SpaceTile> preparedTiles;
        private SpaceTile CreateExpandedTile(SpaceLeaf leaf)
        {
            if(preparedTiles==null || !preparedTiles.TryGetValue(leaf,out var tile))
            {
                tile=new SpaceTile(SpaceNode.One(leaf),Desk.Focus,false,false,Expanded){Basis=Group?.Bytes??0};
                DescribeTile(tile,tile.Node);
            }
            Attach(tile);
            return tile;
        }
        private void UpdateExpandedTile(SpaceTile tile,SpaceLeaf leaf)
        {
            var node=SpaceNode.One(leaf);
            tile.UpdateNode(node,Group?.Bytes??0);
            DescribeTile(tile,node);
        }
        internal DetailLines Lines;
        internal Rect Region,Free,SummaryBox;
        private CapacityReading reading;
        internal Action CompareGroup;
        internal bool CategorySummary=>!Overview && Group!=null && CompareGroup!=null;
        internal Action<SpaceNode> Open;
        internal Action Reconcile;
        internal Action BrowseOther;
        internal bool Automatic,ExpandedLayout,FitAll;
        internal readonly MapButton OtherUsed=new MapButton();
        internal readonly MapLight Light;
        internal bool Sliding;
        internal bool Resizing;
        internal void SettleSurface()
        {
            if(!Resizing)return;
            Resizing=false;
            foreach(var tile in Tiles)tile.InvalidateVisual();
            OtherUsed.InvalidateVisual();
            freeInfo.InvalidateVisual();
            Expanded?.InvalidateVisual();
        }
        internal Action<SpaceTile> Connect;
        internal Action ArtChanged;
        internal readonly MapButton DropTarget=new MapButton();
        internal bool HighlightDrop;
        internal readonly MapButton freeInfo = new MapButton();
        private readonly GlassLens freeLens = new GlassLens(), otherLens = new GlassLens();
        internal GlassField Field { get; private set; }
        // 总览和展开的侧栏只差一行路径高度。保留上一次取景，用于同一底片的往返。
        internal GlassField PreviousField { get; private set; }
        internal void SetField(GlassField field)
        {
            if (field==Field) return;
            PreviousField=!Resizing && Data?.Disk.Id==VolumeScreen.EveryDisk && field?.SamePhoto(Field)==true ? Field:null;
            Field = field;
            // 滚动地图的底片只由视口投影。重采样时无需让每块文字和图标再绘制一遍。
            if(Expanded!=null && GlassArt.Active)Expanded.InvalidateVisual();
            else foreach(var tile in Tiles)tile.InvalidateVisual();
            freeInfo.InvalidateVisual();
            OtherUsed.InvalidateVisual();
        }
        private int shown;
        private bool motion;
        private string query="";
        public DiskCanvas()
        {
            Light=new MapLight(this);
            ClipToBounds=true;
            UseLayoutRounding=false;
            SnapsToDevicePixels=false;
            KeyboardNavigation.SetDirectionalNavigation(this,KeyboardNavigationMode.Contained);
            DropTarget.Describe("查看管理方式","只显示管理或浏览入口，不移动或删除内容。");
            DropTarget.Draw=PaintTrash;
            DropTarget.Visibility=Visibility.Collapsed;
            DropTarget.AllowDrop=true;
            freeInfo.Focusable=true;
            freeInfo.Describe("磁盘用量","查看用量与核对状态",showTip:false);
            freeInfo.Click+=(s,e)=>Reconcile?.Invoke();
            freeInfo.Draw=PaintFree;
            OtherUsed.Draw=PaintOther;
            OtherUsed.Click+=(s,e)=>{if(CategorySummary)CompareGroup();else (BrowseOther??Reconcile)?.Invoke();};
        }
        internal void Bind(DriveData data,string level,bool tail,IEnumerable<SpaceLeaf> hits,string search,bool animate)
        {
            if(Data!=data || level!="" && level!=Kind.App || hits!=null)DiscardPreview();
            Data=data;
            Group=Data?.Group(level);
            query=search??"";
            Results=hits?.ToList();
            Remainder=null;
            if(tail && Group!=null)
                Remainder=DriveData.Visible(Group,Limit(RenderSize)).LastOrDefault(x=>x.Key=="tail");
            motion=animate;
            if(!motion && attached?.Matches(this)==true && CanKeepLayer() && Layer==attached.Panel)return;
            Recompose(RenderSize);
        }
        internal void ShowPage(DriveData data,string level,SpaceLeaf[] rows,string note,bool animate,bool patch)
        {
            PageObjects=rows;
            PageNote=note;
            if(!patch){Bind(data,level,false,null,"",animate);return;}
            if(attached?.Matches(this)==true && data==Data && Group==data.Group(level))return;
            attached=null;
            Data=data;Group=data.Group(level);
            for(int i=0;i<rows.Length;i++)
            {
                var node=SpaceNode.One(rows[i]);
                Tiles[i].UpdateNode(node,Group?.Bytes??0);DescribeTile(Tiles[i],node);
            }
            Layer.SyncNodes();Layer.InvalidateArrange();RefreshValues();
        }
        private int Limit(Size view)
        {
            var bounds=Plot(view);
            return OrderedLayout.Capacity(bounds.Width,bounds.Height);
        }
        // 使用 WPF 逻辑尺寸，已经扣除侧栏、磁盘标签、工具栏和容量卡片。
        internal int BasePage(double width,double height)
        {
            var chart=Plot(RenderSize);
            double w=chart.Width>160?chart.Width:Math.Max(1,(width-24)*.86);
            double h=chart.Height>100?chart.Height:Math.Max(1,height-165);
            return Math.Max(9,Math.Min(60,(int)Math.Round(5+Math.Min(w,h*3)*Math.Min(h,w*2)/66000d)));
        }
        internal int AutoPage(double availableWidth,double availableHeight,bool files,bool preview,double label,int count,double textScale,Size? viewport=null)
        {
            var plot=Plot(viewport??RenderSize);
            double width=plot.Width>160?plot.Width:Math.Max(1,(availableWidth-24)*.86);
            double height=plot.Height>100?plot.Height:Math.Max(1,availableHeight-170);
            return ReadableCount(width,height,files,preview,label,count,textScale);
        }
        internal static int ReadableCount(double width,double height,bool files,bool preview,double label,int count,double textScale)
        {
            // WPF 已按显示器 DPI 换算。每屏按文字、预览图与点击区预算，窗口极宽时限制形状。
            double w=Math.Min(width,height*3.6),h=Math.Min(height,width*2.4);
            double unitWidth=(files?171:155)+Math.Min(40,Math.Max(0,label-5)*4);
            double unitHeight=preview?155:files?139:128;
            double target=unitWidth*unitHeight*textScale*textScale;
            int fit=Math.Max(1,(int)(width/(110*textScale)))*Math.Max(1,(int)(height/(85*textScale)));
            int n=Math.Min(180,Math.Min(fit,Math.Max(4,(int)Math.Floor(w*h/target))));
            if(count>n && count<=180 && count<=fit && count<=n+Math.Max(1,n/12) && w*h/count>=target*.86)return count;
            return Math.Max(1,n);
        }
        private double GapFor(double width)=>PageObjects!=null && ExpandedLayout?(width<940?4:5):(width<940?5:8);
        private Rect Plot(Size view)
        {
            double w=view.Width,h=view.Height;
            if(w<90 || h<50)return new Rect(0,0,Math.Max(0,w),Math.Max(0,h));
            bool active=!CategoryOnly && Data?.Disk!=null && Data.Disk.Online && Data.Disk.Total>0;
            if(!active)return new Rect(0,0,w,h);
            // 固定锚点不参与面积计算。窄列比较时下方并排摆放两张读数卡。
            if(Compact)
            {
                double row=Math.Min(h*.36,Math.Min(w*.46,Math.Max(94,Math.Min(130,h*.22))));
                return new Rect(0,0,w,Math.Max(0,h-row));
            }
            double side=Math.Min(w*.215,Math.Max(126,Math.Min(216,w*.151)));
            // 不让路径栏的显隐改变容量卡宽度。横排比较的矮行让圆环独占左侧。
            side=h<170?Math.Min(side,h):Math.Min(side,h-70);
            return new Rect(side,0,Math.Max(0,w-side),h);
        }
        // 身份集合不变时保留现有 Button、焦点、顺序和材质。结构变化不播放入场动效。
        internal void Patch(DriveData next, string level)
        {
            DiscardPreview();
            var group = next.Group(level);
            var nodes = group == null ? next.Primary : DriveData.Visible(group, shown);
            if (Lines == null && Layer != null && Tiles.Count == nodes.Count &&
                nodes.Select(x => x.Key).Distinct(Info.CI).Count() == nodes.Count)
            {
                var byKey = nodes.ToDictionary(x => x.Key, Info.CI);
                if (Tiles.All(t => byKey.ContainsKey(t.Node.Key)))
                {
                    Data = next;
                    Group = group;
                    attached=null;
                    var split=Overview?next.Split:null;
                    foreach (var tile in Tiles)
                    {
                        var updated = byKey[tile.Node.Key];
                        tile.UpdateNode(updated, Group?.Bytes ?? (split?.Used??0));
                        DescribeTile(tile, updated,split);
                    }
                    Layer.SyncNodes();
                    DescribeFree();
                    DescribeOther();
                    if (!IsMouseOver && !IsKeyboardFocusWithin) RefreshValues();
                    return;
                }
            }
            int page = Lines?.Page ?? 0;
            Bind(next, level, Remainder != null, null, "", false);
            if (Lines != null) Lines.Move(page - Lines.Page);
        }
        private void DescribeTile(SpaceTile tile, SpaceNode n,UsageSplit split=null,SpaceNode openingGroup=null)
        {
            var group=openingGroup??Group;
            string hint = tile.BaseHint;
            if(n.Leaf?.Source is OneScreenLayout.Overflow)hint="点击从剩余项目开始滚动浏览";
            if(CategoryOnly && n.Key=="tail")hint="点击打开本盘完整的"+Kind.Display(Group.Name)+"分类";
            if (openingGroup==null && Overview)
            {
                string action = n.Name == Kind.Residual && !Data.Classified ? "建立文件索引，核对本盘" : "点击查看明细";
                split??=Data.Split;
                if(n.Name==Kind.System)action="只读查看系统文件与已核实的预留空间"+(split.MissingReserve>0?"。部分预留量暂未取得。":"");
                string percent=split.Used.HasValue?Desk.Percent(n.Bytes,split.Used)+"（占已用空间）":"整卷用量待核实";
                hint = Kind.Display(n.Name) + "   " + tile.CardValue + "   " + percent + "\n" + action;
            }
            else
                hint = n.Name + "   " + tile.CardValue + "   " + Desk.Percent(n.Bytes, group.Bytes) + "（占当前" + Kind.Display(group.Name) + "）\n" + hint;
            if(n.Leaf?.OriginLabel?.Length>0)hint+="\n所在磁盘  "+n.Leaf.OriginLabel;
            if(!CategoryOnly && MapSelection.FromTile(Data?.Disk,n)!=null)
                hint+="\n拖到顶部其他磁盘，选择目标目录并预览。混合目录需先选择具体内容。";
            tile.Describe(Kind.Display(n.Name) + " " + tile.CardValue,hint);
        }
        internal void RefreshValues()
        {
            if(Overview && Data!=null)
            {
                var split=Data.Split;
                long basis=split.Used??0;
                foreach(var t in Tiles)
                {
                    if(t.Basis==basis)continue;
                    t.UpdateNode(t.Node,basis);DescribeTile(t,t.Node,split);
                }
            }
            DescribeFree();
            DescribeOther();
            InvalidateArrange();
            InvalidateVisual();
        }
        private void Recompose(Size view)
        {
            ParkFirstBands();
            Expanded?.Stop();Expanded=null;
            Layer?.Stop();
            ParkLayer();
            Children.Clear();
            Tiles.Clear();
            Layer=null;
            Lines=null;
            shown=Limit(view);
            if(Results!=null || Remainder!=null)
            {
                var list=Results?.ToArray()??Remainder.Items;
                Lines=new DetailLines(list,Tiles,Desk.Focus,(t,index)=>Attach(t),0,null,null);
                Children.Add(Lines);
                Lines.Fit(Math.Max(2,view.Height));
            }
            else if (Data!=null && !RestoreLayer())
            {
                var split=Overview?Data.Split:null;
                var nodes=Group==null?Data.Primary:PageObjects!=null?
                    PageObjects.Select(SpaceNode.One).ToList():DriveData.Visible(Group,shown);
                foreach(var n in nodes)
                {
                    var tile=new SpaceTile(n,Desk.Focus,false,false){Overview=Overview,Basis=Group?.Bytes??(split?.Used??0)};
                    DescribeTile(tile,n,split);
                    Tiles.Add(tile);
                    Attach(tile);
                }
                if(Overview && !Data.Classified)
                {
                    foreach(var t in Tiles.Where(v=>v.Node.Name==Kind.Residual)) t.Inspectable = Data.Disk.Supported;
                }
                Layer=CreateLayer();
                Layer.Overview=Overview;Layer.Comparison=CategoryOnly;Layer.Automatic=PageObjects!=null && Automatic;
                Layer.Dense=PageObjects!=null && (Automatic||ExpandedLayout);Layer.Gap=GapFor(view.Width);
                Children.Add(Layer);
            }
            motion=false;
            if(Data!=null && !CategoryOnly)
            {
                DescribeFree();
                if(Reconcile!=null)
                {
                    DescribeOther();
                    Children.Add(OtherUsed);
                }
                Children.Add(freeInfo);
            }
            Children.Add(DropTarget);
            Children.Add(Light);
            InvalidateMeasure();
            InvalidateVisual();
        }
        private void Attach(SpaceTile tile)
        {
            tile.CanvasOwner=this;
            tile.ArtChanged=()=>ArtChanged?.Invoke();
            tile.Click+=(s,e)=>Open?.Invoke(tile.Node);
            if(tile.Node.Leaf?.Source is not OneScreenLayout.Overflow)Connect?.Invoke(tile);
        }
        protected override Size MeasureOverride(Size available)
        {
            if(!double.IsInfinity(available.Height) && !double.IsInfinity(available.Width))
            {
                if(Lines!=null) Lines.Fit(available.Height);
                else if(Group!=null && PageObjects==null && shown!=Limit(available))Recompose(available);
            }
            foreach(UIElement child in InternalChildren)child.Measure(child==Expanded?Plot(available).Size:available);
            return new Size();
        }
        protected override Size ArrangeOverride(Size s)
        {
            if(s.Width<2||s.Height<2)return s;
            Region=Plot(s);
            Rect previousSummary=SummaryBox,previousFree=Free;
            double side=Compact?Math.Max(0,s.Height-Region.Bottom):Region.Left;
            if(Compact)
            {
                Free=new Rect(0,Region.Bottom,side,side);
                SummaryBox=new Rect(side,Region.Bottom,Math.Max(0,s.Width-side),side);
            }
            else
            {
                double top=Math.Max(0,s.Height-side);
                Free=new Rect(0,top,side,side);
                SummaryBox=new Rect(0,0,side,top);
            }
            if(Lines!=null)
            {
                Region=new Rect(0,0,s.Width,s.Height);
                Free=SummaryBox=new Rect(0,0,0,0);
                Lines.Fit(s.Height);
                Lines.Arrange(Region);
            }
            else if(Expanded!=null)Expanded.Arrange(Region);
            else if(Layer!=null)
            {
                Layer.Gap=GapFor(s.Width);
                Layer.FitAll=FitAll && !Overview && PageObjects!=null;
                Layer.Automatic=PageObjects!=null && Automatic;
                Layer.Dense=PageObjects!=null && (Automatic||ExpandedLayout);
                Layer.Arrange(Region);
            }
            if(OtherUsed.Parent==this)
            {
                bool show=SummaryBox.Width>=65 && SummaryBox.Height>=65;
                OtherUsed.Focusable=show;
                OtherUsed.Arrange(show?SummaryBox:new Rect(0,0,0,0));
                if(previousSummary!=SummaryBox)OtherUsed.InvalidateVisual();
            }
            if(freeInfo.Parent==this)
            {
                freeInfo.Focusable=Free.Width>=24 && Free.Height>=24;
                freeInfo.Arrange(Free);
                if(previousFree!=Free)freeInfo.InvalidateVisual();
            }
            double tw=Math.Min(Math.Max(105,Free.Width-18),180);
            DropTarget.Arrange(new Rect(Math.Max(0,s.Width-tw-10),Math.Max(0,s.Height-51),tw,41));
            Light.Arrange(new Rect(s));
            InvalidateVisual();
            return s;
        }
        internal bool EmptyOverview=>Overview && (Data==null || !Data.Groups.Any(x=>Kind.OnHome(x.Name)));
        internal (string title, string hint, EmptySubject subject) EmptyMessage()
        {
            if (Results?.Count == 0)
                return ("没有匹配的应用", "试试其他名称或路径。", EmptySubject.Search);
            var disk = Data?.Disk;
            bool all = disk?.Id == VolumeScreen.EveryDisk;
            if (disk == null || all && !disk.Online)
                return ("暂无在线磁盘", "接入磁盘后，选择要查看的盘。", EmptySubject.Disk);
            if (!disk.Online) return (disk.Name + " 已离线", "重新连接后即可查看磁盘内容。", EmptySubject.Offline);
            if (all ? !Data.SourceDisks.Any(v => v.Supported) : !disk.Supported)
                return ("暂不支持扫描", "请选择在线的 NTFS 磁盘。", EmptySubject.Unsupported);
            if (!Data.Classified)
                return (all ? "尚未扫描磁盘" : disk.Name + " 尚未扫描", "点按盘符旁的扫描按钮，或按 F5 查看分类占用。", EmptySubject.Scan);
            return ("暂无已分类内容", Compact ? "打开此盘核对占用。" : "选择“其他已用”查看明细。", EmptySubject.Disk);
        }
        protected override void OnRender(DrawingContext dc)
        {
            if(ActualWidth<2 || ActualHeight<2)return;
            double px=VisualTreeHelper.GetDpi(this).PixelsPerDip;
            if(!string.IsNullOrEmpty(PageNote) && Group!=null && Results==null && Tiles.Count==0)
            {
                Write(dc,PageNote,Region.Left+10,Region.Top+Region.Height*.5,Math.Max(1,Region.Width-20),15,Desk.Dim,px,Body,TextAlignment.Center);
                return;
            }
            if(EmptyOverview || Results?.Count==0)
            {
                var (title, _, subject) = EmptyMessage();
                double width = Math.Max(1, Region.Width - 20), center = Region.Top + Region.Height * .5;
                bool roomy = !Compact && width >= 292 && Region.Height >= 180;
                double size = roomy ? 46 : Region.Height > 94 && width > 110 ? 32 : 0;
                if (size > 0)
                    EmptyArt.Draw(dc, subject, Region.Left + Region.Width * .5, center - (roomy ? 16 : 12), size);
                Write(dc, title, Region.Left + 10, center + size * .55, width, roomy ? 17 : 14, Desk.Ink, px, Strong, TextAlignment.Center);
            }
        }
        private void DescribeFree()
        {
            var disk = Data?.Disk;
            bool active = disk != null && disk.Online && disk.Total > 0;
            reading=active?new CapacityReading(Data.SourceDisks):default;
            freeInfo.Describe(active?reading.Title+"，"+reading.Account:"磁盘用量",active?
                (reading.Known?"彩色表示已用，底轨表示剩余。":"整盘用量未知，仅显示账户可用量。")+
                "\n"+reading.Account+"，总容量 "+Desk.Amount(reading.Total)+"。\n点击查看用量与核对状态。":"查看用量与核对状态",showTip:false);
            freeInfo.InvalidateVisual();
        }

        private void DescribeOther()
        {
            if(Data==null || Reconcile==null)return;
            UpdateDistribution();
            if(CategorySummary)
            {
                OtherUsed.Describe(Kind.Display(Group.Name)+" "+Desk.Amount(Group.Bytes)+"，分盘比较",
                    "只比较各盘的"+Kind.Display(Group.Name)+"占用。");
                OtherUsed.InvalidateVisual();return;
            }
            var s=Data.Split;
            OtherUsed.Describe("其他已用 "+Info.Bytes(s.Other,2)+"，查看文件和构成",
                s.Inconsistent?"文件与整卷读数不一致，点击查看核对方式。":
                !s.Other.HasValue?"整卷读数或文件索引不完整，点击查看各盘状态。":
                $"磁盘已用 {Info.Bytes(s.Used,2)} 减去主页分类合计 {Info.Bytes(s.Visible,2)}\n"+
                $"已计量的其他文件 {Info.Bytes(s.OutsideFiles,2)}\n文件统计以外的占用 {Info.Bytes(s.Gap,2)}\n点击查看共享文件、未分类文件和还没查明来源的空间。");
            OtherUsed.InvalidateVisual();
        }
        private GelSurface otherGel;
        private void PaintOther(DrawingContext dc,double w,double h,double px)
        {
            if(Data==null || w<24 || h<65)return;
            var s=Data.Split;
            bool active=OtherUsed.IsMouseOver||OtherUsed.IsKeyboardFocused;
            bool gel=Appearance.Skin==SkinKind.Gel,gilt=Appearance.Skin==SkinKind.Gilt;
            bool contrast=SystemParameters.HighContrast;
            var box=new Rect(4,4,w-8,h-8);
            double radius=gilt?1:gel?Math.Min(46,Math.Min(w-8,h-8)*.196):12;
            var ink=Desk.Ink;
            var tint=Desk.Focus;
            if(contrast)
            {
                ink=tint=SystemColors.WindowTextBrush;
                dc.DrawRectangle(SystemColors.WindowBrush,Outline(ink),box);
            }
            else if(gilt)
            {
                GiltPaper.Paint(dc,box,Desk.Dark?2:1,true,"其他已用");
                tint=Brush(Desk.Dark?"#F6CD78":"#A87921");
            }
            else if(gel)
            {
                otherGel??=new GelSurface();
                otherGel.Draw(dc,box,radius,Brush("#7557B5").Color,OtherUsed.IsPressed,px,SummaryBox.TopLeft);
                ink=tint=GelSurface.Ink;
            }
            else
            {
                var bounds=box;
                bounds.Offset(SummaryBox.X,SummaryBox.Y);
                radius=GlassArt.Corner(box);
                var summaryTone=CategorySummary?CategoryGlass.For(Group.Name,Desk.Dark).SolidColor:
                    Brush(Desk.Dark?"#384B65":"#B3C6DB").Color;
                otherLens.Draw(dc,box,radius,px,summaryTone,bounds,Field,true,OtherUsed.IsPressed,finish:MapFinish.For(this),resizing:Resizing);
                tint=ink;
            }
            if(active)dc.DrawRoundedRectangle(null,Outline(contrast?ink:Desk.Focus,2),box,radius,radius);
            if(CategorySummary){PaintCategorySummary(dc,w,h,px,ink);return;}
            double fs=Math.Min(18,Math.Max(12,Math.Min(w*.106,h*.16)));
            string value=s.Inconsistent || !s.Other.HasValue?"待核对":UsageSplit.Comparable(s.Other,s.Used);
            double digits=Math.Min(22,Math.Max(11,(w-24)/Math.Max(6,value.Length)/.6));
            double icon=h<112?0:Math.Min(Math.Min(w*.29,56),h*.26);
            int count=BarCount(h,distribution.Length);
            double mid=(h-count*37)/2+(icon>0?icon*.56+4:0);
            if (icon > 0)
            {
                double scale = icon / 24;
                dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, (w-icon)/2, mid-fs*1.55-icon));
                dc.DrawGeometry(GlassArt.Active && !contrast ? Brush(Desk.Dark?"#DAE3F3":"#344058") : ink, null, Shape("M10.55,2.25 A9.8,9.8 0 1 0 21.75,13.45 H12 Q10.55,13.45 10.55,12 Z"));
                dc.DrawGeometry(GlassArt.Active && !contrast ? Brush(Desk.Dark?"#8A9AB6":"#6B88B2") : tint, null, Shape("M12.6,1.2 V11.4 H22.8 A10.6,10.6 0 0 0 12.6,1.2 Z"));
                dc.Pop();
            }
            Write(dc,"其他已用",6,mid-fs*.75,w-12,fs,ink,px,Strong,TextAlignment.Center);
            WriteQuantity(dc,value,w*.5,mid+digits*.63,w-14,digits,ink,px,Strong);
            PaintBars(dc,count,w,mid+digits*.63+35,px,ink,distribution);
        }
        private void PaintFree(DrawingContext dc,double w,double h,double px)
        {
            if(Data?.Disk==null || w<24 || h<24)return;
            PaintFreeSurface(dc,w,h,px);
            PaintFreeReading(dc,w,h,px);
        }
        private static Color FreeTint=>Brush(Desk.Dark?"#275264":"#A4CCD2").Color;
        internal void PaintFreeSurface(DrawingContext dc,double w,double h,double px)
        {
            var r=new Rect(4,4,w-8,h-8);
            bool gel=Appearance.Skin==SkinKind.Gel,gilt=Appearance.Skin==SkinKind.Gilt;
            bool dark=Desk.Dark,contrast=SystemParameters.HighContrast;
            var ink=contrast?SystemColors.WindowTextBrush:Desk.Ink;
            if(contrast)dc.DrawRectangle(SystemColors.WindowBrush,Outline(ink),r);
            else if(gilt)
            {
                dc.DrawRectangle(Desk.Paper,Outline(Brush(dark?"#ADA06F":"#C0A264")),r);
                var inner=r;inner.Inflate(-4,-4);
                dc.DrawRectangle(null,Outline(Brush("#60BB9239"),.75),inner);
            }
            else if(!gel)
            {
                var bounds=r;
                bounds.Offset(Free.X,Free.Bottom-h);
                double curve=GlassArt.Corner(r);
                freeLens.Draw(dc,r,curve,px,FreeTint,bounds,Field,true,freeInfo.IsPressed,finish:MapFinish.For(this),resizing:Resizing);
            }
            else
            {
                double corner = Math.Min(36, Math.Min(r.Width, r.Height) * .174);
                GelPane.Draw(dc, r, corner, new Point(Free.Left, Free.Bottom - h), panel: true);
                if (freeInfo.IsPressed)
                    dc.DrawRoundedRectangle(Brush(dark ? "#1B00000C" : "#48FFFFFF"), null, r, corner, corner);
            }
            if (freeInfo.IsKeyboardFocused)
            {
                double curve = contrast || gilt ? 0 : gel ? Math.Min(36, Math.Min(r.Width, r.Height) * .174) : GlassArt.Corner(r);
                dc.DrawRoundedRectangle(null, Outline(contrast ? ink : Desk.Focus, 2), r, curve, curve);
            }
        }
        internal static double RingDiameter(double w,double h)=>Math.Min(188,Math.Min(w,h)*.79);
        internal void PaintFreeReading(DrawingContext dc,double w,double h,double px)
        {
            if(Data?.Disk==null || w<24 || h<24)return;
            var ink=SystemParameters.HighContrast?SystemColors.WindowTextBrush:Desk.Ink;
            bool detailed=GlassArt.Active && MapFinish.For(this)?.Mode is "color" or "picture";
            var dim=SystemParameters.HighContrast?ink:detailed?Brush(Desk.Dark?"#F2F7FF":"#243249"):Desk.Dim;
            if(!GlassArt.Active || Resizing || SystemParameters.HighContrast)
            {
                reading.Paint(dc,w,h,px,ink,dim);
                return;
            }
            var key=(w,h,px,Desk.Dark,(Brush)ink,(Brush)dim,reading.Total,reading.Used,reading.Available);
            if(capacityText==null || capacityKey!=key)
            {
                var drawing=new DrawingGroup();
                using(var copy=drawing.Open())reading.Paint(copy,w,h,px,ink,dim);
                capacityText=drawing;
                capacityKey=key;
            }
            dc.DrawDrawing(capacityText);
        }
        private void PaintTrash(DrawingContext dc,double w,double h,double px)
        {
            dc.DrawRoundedRectangle(HighlightDrop?Desk.Focus:Desk.Subtle,Outline(Desk.Focus),new Rect(1,1,w-2,h-2),10,10);
            Brush ink=HighlightDrop?Desk.Paper:Desk.Focus;
            Icon(dc,Desk.Drive,16,h*.5,15,ink);
            Write(dc,"查看管理方式",25,h*.5,w-28,Math.Min(13,(w-30)/6.3),ink,px,Strong,TextAlignment.Center);
        }
    }
}

