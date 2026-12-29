using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Input;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    internal sealed partial class SpaceTile : MapButton
    {
        public SpaceNode Node { get; private set; }
        internal string BaseHint { get; private set; }
        private int iconTicket;
        public TileSpot Spot { get; private set; }
        public bool Linked, Muted, Matched, Selected;
        private ImageSource logo;
        internal Action ArtChanged;
        private readonly Brush accent;
        private bool unknown;
        public SpaceTile(SpaceNode node, Brush drive, bool filtered, bool gray)
        {
            Node = node;
            accent = drive;
            unknown = gray || !node.Bytes.HasValue;
            Muted = filtered && node.Matches == 0;
            Matched = filtered && !Muted;
            Draw = DrawTile;
            BindContent(node);
            SizeChanged+=(s,e)=>{if(visualEntry!=null)RequestContent(visualEntry);};
        }
        internal void UpdateNode(SpaceNode node, long basis)
        {
            var previous = Node;
            bool redraw = previous.Bytes != node.Bytes || previous.Name != node.Name || previous.Partial != node.Partial ||
                previous.Items.Length != node.Items.Length || Basis != basis;
            Node = node;
            Basis = basis;
            unknown = !node.Bytes.HasValue;
            if (redraw || !node.IsGroup)
            {
                BindContent(node);
                if (redraw) InvalidateVisual();
            }
        }
        private void BindContent(SpaceNode node)
        {
            bool filtered = Matched || Muted;
            var full = node.Name + (node.IsGroup ? "  ·  " + node.Items.Length + " 项" : "") + "  ·  " + (node.Leaf?.File?.Size ?? node.Amount);
            string summary;
            if (node.IsGroup)
            {
                string sample = string.Join("\n", node.Items.Take(4).Select(i => i.Name + "   " + (i.Partial && i.Bytes.HasValue ? "≥ " : "") + Info.Bytes(i.Bytes, 2)));
                summary = full + (filtered ? $"，匹配 {node.Matches} 项" : "") + "\n" + sample
                    + (node.Items.Length > 4 ? "\n还有 " + (node.Items.Length - 4) + " 项" : "") + "\n点击展开此组";
            }
            else if(node.Leaf.Source is VolumeReserve)
                summary=full+"\nWindows 已核实的预留空间，仅查看，无文件路径。";
            else if (node.Leaf.App is AppRow row)
            {
                var purpose = row.Purpose;
                summary = row.Hint + "\n" + (string.IsNullOrEmpty(purpose.Subtitle) ? "" : purpose.Subtitle + "  ·  ") + purpose.Reason
                    + "\n" + (row.Bytes.HasValue ? Info.Bytes(row.Bytes, 2) + "  ·  " : "") + row.SizeHint;
                RequestIcon(row.RequestImage());
            }
            else if(node.Leaf.Source is StoragePart part)
            {
                summary=full+"\n"+part.Reason+"\n"+part.Path;
                if(part.Kind is Kind.Game or Kind.App)
                    RequestIcon(node.Leaf.ArtworkCatalog is Snapshot catalog
                        ? Icons.ForOwner(part.Owner,catalog) : Icons.ForPart(part));
                else
                {
                    var entry=part.Poster??part.Entry;
                    if(entry!=null)summary+="\n"+(part.Poster!=null?"工程封面 · "+entry.Name:entry.Type+" 文件");
                    RequestContent(entry);
                }
            }
            else
                summary = node.Leaf.File?.Tip + "\n" + node.Leaf.File?.Size;
            BaseHint = summary;
            Describe(full, summary);
        }
        internal bool HasArtwork=>logo!=null;
        internal void RefreshOwner(Snapshot snapshot,System.Collections.Generic.HashSet<string> owners)
        {
            var leaf=Node.Leaf;
            string id=leaf?.App?.OwnerId??(leaf?.Source as StoragePart)?.Owner;
            if(leaf?.Category is not (Kind.App or Kind.Game) || string.IsNullOrEmpty(id) ||
                owners!=null && !owners.Contains(id))return;
            RequestIcon(Icons.ForOwner(id,snapshot));
        }
        internal void RefreshProductImage(Snapshot latest, System.Collections.Generic.IEnumerable<string> drives)
        {
            if(Node.Leaf?.ArtworkCatalog is not Snapshot previous || ReferenceEquals(previous,latest))return;
            string id=Node.Leaf.Id;
            bool HasProduct(Snapshot snapshot,string drive)=>snapshot.Drive(drive)?.Breakdown
                .Any(p=>p.Owner==id && Icons.IsCatalogProduct(p))==true;
            Node.Leaf.ArtworkCatalog=latest;
            if(drives.Any(d=>HasProduct(previous,d) || HasProduct(latest,d)))
                RequestIcon(Icons.ForOwner(id,latest));
        }
        private async void RequestIcon(System.Threading.Tasks.Task<ImageSource> request)
        {
            int mine = ++iconTicket;
            var image = await request;
            void ApplyIcon()
            {
                if (mine != iconTicket || ReferenceEquals(image, logo)) return;
                logo = image;
                InvalidateVisual();
                if (IsLoaded) ArtChanged?.Invoke();
            }
            if (Dispatcher.CheckAccess()) ApplyIcon();
            else if (!Dispatcher.HasShutdownStarted) await Dispatcher.InvokeAsync(ApplyIcon);
        }
        public void Place(TileSpot spot)
        {
            if(Spot.Slot==spot.Slot && Spot.Square==spot.Square)return;
            Spot = spot;
            InvalidateVisual();
        }
        public void Link(bool on)
        {
            if (Linked == on)
                return;
            Linked = on;
            InvalidateVisual();
        }
        public bool Line;
        private string FileLabel => Node.Leaf?.File is FileRow item ?
            item.Link ? "链接或占位" : !item.Measured && item.Folder ? "待核算" : item.Size : Node.Amount;
        private bool OriginalAppArt => GlassArt.Active && !Line && !Overview && !Tail &&
            visualEntry == null && logo != null && Node.Category != Kind.Game &&
            (Node.Leaf?.Source is AppRow or StoragePart { Kind: Kind.App });

        // 视图缩放途中用同一枚原图连接宽、窄两种标题布局。这里只画中间帧，不更改图标来源。
        internal Brush MovingMark()
        {
            var art=new DrawingGroup();
            var tint=new SolidColorBrush(GlowColor);
            bool gilt=Appearance.Skin==SkinKind.Gilt;
            bool night=gilt ? Paper()%2==0 : Desk.Dark;
            var baseColor=night?"#11213D":"#F5FAFF";
            var high=Mix(tint,gilt?.07:night?.33:.18,baseColor);
            var low=Mix(tint,gilt?.12:night?.58:.44,baseColor);
            var ink=night ? Brushes.White : Brush("#111D32");
            using(var dc=art.Open())
            {
                double r=gilt?2:14;
                var rect=new Rect(.8,.8,54.4,54.4);
                dc.DrawRoundedRectangle(Fade(high,low,67),Outline(Brush(night?"#708DB2CE":"#9DFBFFFF"),1.4),rect,r,r);
                if(visualEntry!=null || logo==null && string.IsNullOrEmpty(Node.Leaf?.Mark))
                    CategoryMark.Draw(dc,Node.Category,new Point(28,28),31,ink);
                else PaintMark(dc,28,28,35,ink,VisualTreeHelper.GetDpi(this).PixelsPerDip);
            }
            return new DrawingBrush(art);
        }
        internal Rect MarkBounds { get; private set; }=Rect.Empty;
        private void DrawMark(DrawingContext dc,double x,double y,double size,Brush ink,double ppd)
        {
            double side=Math.Max(0,Math.Min(size,60));
            MarkBounds=new Rect(x-side*.5,y-side*.5,side,side);
            PaintMark(dc,x,y,size,ink,ppd);
        }
        private void PaintMark(DrawingContext dc,double x,double y,double size,Brush ink,double ppd)
        {
            var file = Node.Leaf?.File;
            if (Node.IsGroup)
            {
                string icon = Node.Key.StartsWith("size:",StringComparison.Ordinal) || Node.Key.StartsWith("range:",StringComparison.Ordinal) ? null : Node.Category;
                Icon(dc, IconFor(icon),x,y,size,ink,1.85);
            }
            else if (logo != null && visualEntry == null && logo.Width > 0 && logo.Height > 0)
            {
                double side=Math.Min(size,60);
                // 图标与实色方块同色时，在原有图标范围内留一圈中性底，避免轮廓融入底色。
                if(OriginalAppArt && iconPlate>0 && frost?.IconColor is Color tone)
                {
                    double radius=side*.24;
                    var plate=new Rect(x-side*.5,y-side*.5,side,side);
                    dc.PushOpacity(iconPlate);
                    dc.DrawRoundedRectangle(Frost.Luminance(tone)>.70?Brush("#172030"):Brushes.White,null,plate,radius,radius);
                    dc.Pop();
                    side*=1-.22*iconPlate;
                }
                else
                {
                    bool darkPaper=Appearance.Skin==SkinKind.Gilt ? Paper()%2==0 : Desk.Dark;
                    var backing=OriginalAppArt ? frost?.IconLight(darkPaper) : null;
                    if(backing==null && !Overview && !Tail && !SystemParameters.HighContrast)
                        backing=IconContrast.Support(logo,darkPaper);
                    if(backing!=null)
                    {
                        double reach=Math.Min(side*.82,Math.Min(x,y));
                        if(reach>0)dc.DrawEllipse(backing,null,new Point(x,y),reach,reach);
                    }
                }
                double scale=side/Math.Max(logo.Width,logo.Height);
                double width=logo.Width*scale,height=logo.Height*scale;
                dc.DrawImage(logo, new Rect(Math.Round((x - width * .5) * ppd) / ppd,
                    Math.Round((y - height * .5) * ppd) / ppd, width, height));
            }
            else if (file != null)
                Icon(dc,IconFor(file.Folder ? "文件夹" : Node.Category),x,y,size,ink,1.8);
            else
            {
                string mark = Node.Leaf?.Mark ?? "?";
                if (size < 19 && mark.Length>1)
                    mark = System.Globalization.StringInfo.GetNextTextElement(mark);
                Write(dc,mark,x-size*.8,y-.4,size*1.6,size * (mark.Length>1 ? .59 : .72),ink,ppd,Strong,TextAlignment.Center);
            }
        }
        private void DrawLineItem(DrawingContext dc,double w,double h,double px,bool hot, SolidColorBrush tint)
        {
            if (w < 50 || h<14) return;
            if (hot)
                dc.DrawRoundedRectangle(Desk.Dark?Brush("#23384A"):Mix(tint,.12), IsKeyboardFocused || Selected ? Outline(tint) : null,new Rect(1,1,w-2,h-2),6,6);
            var file = Node.Leaf.File;
            double iconSide = Math.Min(32,h-10);
            if (iconSide>0)
            {
                dc.DrawRoundedRectangle(Mix(tint,.12),null,new Rect(6,(h-iconSide)/2,iconSide,iconSide),6,6);
                DrawMark(dc,6+iconSide/2,h/2,iconSide*.74,tint,px);
            }
            bool wide = w>530;
            double amount = w>=300 ? 99 : 83;
            double rightEdge = wide ? w*.49-8 : w-amount;
            bool sub = h>=43 && file==null && !wide;
            double left = iconSide+14;
            Write(dc,Node.Name,left,sub?h/2-8:h/2,rightEdge-left, w>=300?13.4:12.5,Desk.Ink,px,Strong);
            if (sub)
            {
                var app = Node.Leaf.App;
                string hint = app?.TagText.Length>0 ? app.TagText : app?.Purpose.Subtitle;
                if (string.IsNullOrWhiteSpace(hint)) hint = app?.App.Kind;
                Write(dc,hint,left,h/2+10,rightEdge-left,11.6,Desk.Dim,px);
            }
            if (wide)
            {
                var purpose = Node.Leaf.App?.Purpose;
                Write(dc,file?.Chip ?? (purpose?.Name),w*.49,h/2,w*.16,12.5,Desk.Dim,px);
                Write(dc,file?.Day ?? Node.Leaf.App?.App.Kind,w*.667,h/2,w*.16,12.3,Desk.Dim,px);
            }
            Write(dc,FileLabel,w-amount,h/2,amount-8,w>=300?13:11.7,Desk.Ink,px,Strong,TextAlignment.Right);
            dc.DrawLine(Outline(Desk.Line,.8),new Point(5,h-.5),new Point(w-4,h-.5));
        }
        // 受力时轮廓可能越过布局边界，仍由原槽位接收点击。
        protected override HitTestResult HitTestCore(PointHitTestParameters parameters) =>
            new Rect(RenderSize).Contains(parameters.HitPoint) ? base.HitTestCore(parameters) : null;

        private void DrawTile(DrawingContext dc, double width, double height, double ppd)
        {
            MarkBounds=Rect.Empty;
            bool hover = IsKeyboardFocused || IsMouseOver;
            bool active = hover || Linked || Selected || Matched;
            var value = Node.Leaf;
            SolidColorBrush baseColor = unknown ? Brush("#78888E") :
                Node.Category == null || Node.Key.StartsWith("size:",StringComparison.Ordinal) ? (SolidColorBrush)accent : Tone(Node.Category);
            if (Muted && !hover && !Linked) dc.PushOpacity(.30);
            if (Line)
            {
                DrawLineItem(dc,width,height,ppd,active,baseColor);
                if (Muted && !hover && !Linked) dc.Pop();
                return;
            }
            if(contact!=null)dc.PushTransform(contact.Scale);
            DrawStorage(dc,width,height,ppd,active);
            if(contact!=null)dc.Pop();
            if (Muted && !hover && !Linked) dc.Pop();
        }
    }
}

