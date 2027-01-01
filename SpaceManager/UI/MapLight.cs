using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SpaceManager
{
    // 单独的绘图层。坐标原点始终在光源处，所有玻璃边缘共用同一组绝对坐标渐变。
    internal sealed class MapLight : FrameworkElement
    {
        internal const double Reach = 94;
        private readonly DiskCanvas map;
        private readonly DrawingVisual light = new DrawingVisual();
        private Window host;
        private bool queued, tracking, lit;
        private Point pointer;
        private TileSpot[] spots;
        private int tileCount;
        private double scroll;
        private bool dark;

        internal MapLight(DiskCanvas map)
        {
            this.map = map;
            IsHitTestVisible = false;
            Focusable = false;
            AddVisualChild(light);
            map.PreviewMouseMove += Move;
            map.MouseLeave += Stop;
            map.PreviewMouseDown += Stop;
            map.PreviewDragEnter += Stop;
            map.IsEnabledChanged += (s, e) => { if (!map.IsEnabled) Stop(); };
            IsVisibleChanged += (s, e) => { if (!IsVisible) Stop(); };
            Unloaded += Stop;
        }

        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) =>
            index == 0 ? light : throw new ArgumentOutOfRangeException(nameof(index));

        private bool Available => Appearance.Skin == SkinKind.Glass && !SystemParameters.HighContrast &&
            map.Lines == null && !map.Sliding && map.DropTarget.Visibility != Visibility.Visible;

        private void Move(object sender, MouseEventArgs e)
        {
            if (!Available || Desk.Dark && Window.GetWindow(map) is MainWindow { GlassMotion:false } || e.LeftButton != MouseButtonState.Released ||
                e.RightButton != MouseButtonState.Released || Mouse.Captured != null)
            {
                Stop();
                return;
            }
            if (!tracking)
            {
                host = Window.GetWindow(map);
                if (host == null || !host.IsActive) return;
                host.Deactivated += Stop;
                host.PreviewKeyDown += Stop;
                LayoutUpdated += CheckLayout;
                tracking = true;
            }
            pointer = e.GetPosition(map);
            Queue();
        }

        private void CheckLayout(object sender, EventArgs e)
        {
            if (!Available || !map.IsMouseOver || !map.IsEnabled) { Stop(); return; }
            // 缩放和跨显示器切换会改变鼠标对应的 DIP。滚动时还会异步替换可见分带。
            var current = Mouse.GetPosition(map);
            if (current != pointer || spots != map.Layer?.Spots || tileCount != map.Tiles.Count ||
                scroll != (map.Expanded?.VerticalOffset ?? 0) || dark != Desk.Dark)
            {
                pointer = current;
                Queue();
            }
        }

        private void Queue()
        {
            if (queued) return;
            queued = true;
            CompositionTarget.Rendering += Frame;
        }

        private void Frame(object sender, EventArgs e)
        {
            if (!tracking || !IsVisible || !map.IsMouseOver || !Available || Mouse.Captured != null)
            {
                Stop();
                return;
            }
            // 入场变换尚未结束时不在目标坐标提前画出边框。
            if (map.Layer?.Playing == true) { Clear(); return; }
            CompositionTarget.Rendering -= Frame;
            queued = false;
            Paint(pointer);
        }

        private void Stop(object sender = null, EventArgs e = null)
        {
            if (queued) CompositionTarget.Rendering -= Frame;
            if (tracking)
            {
                host.Deactivated -= Stop;
                host.PreviewKeyDown -= Stop;
                LayoutUpdated -= CheckLayout;
                host = null;
            }
            tracking = queued = false;
            spots = null;
            Clear();
        }

        private void Clear()
        {
            if (!lit) return;
            using (light.RenderOpen()) { }
            lit = false;
        }

        // 在已排版的地图上同步定位，便于离屏截图与隔离测试。传 null 立即清除。
        internal void SetPointer(Point? position)
        {
            Stop();
            if (position.HasValue && Available) Paint(position.Value);
        }

        private void Paint(Point p)
        {
            spots = map.Layer?.Spots;
            tileCount = map.Tiles.Count;
            scroll = map.Expanded?.VerticalOffset ?? 0;
            dark = Desk.Dark;
            if (tileCount == 0 || !new Rect(map.RenderSize).Contains(p) ||
                map.Expanded != null && map.Region.Contains(p) && p.X >= map.Region.Left+map.Expanded.ViewportWidth)
            {
                Clear();
                return;
            }

            var palette = dark ? Night : Day;
            double shine=(MapFinish.For(map)?.Shine??100)*.01;
            if(shine==0){Clear();return;}
            light.Offset = new Vector(p.X, p.Y);
            using var dc = light.RenderOpen();
            dc.PushClip(palette.Clip);
            if(shine<1)dc.PushOpacity(shine);
            void Edge(Rect rect,double radius) => DrawEdge(dc,rect,radius,p,dark,false);

            void Band(PileLayer layer)
            {
                var origin = layer.TranslatePoint(new Point(), map);
                if (origin.Y > p.Y + Reach || origin.Y + layer.ActualHeight < p.Y - Reach) return;
                for(int i=0;i<layer.Spots.Length;i++)
                {
                    var r=layer.Spots[i].Square;
                    r.Offset(origin.X, origin.Y);
                    Edge(r,GlassArt.Corner(r));
                }
            }

            if (map.Layer != null) Band(map.Layer);
            else if (map.Expanded?.Content is Canvas surface)
            {
                dc.PushClip(new RectangleGeometry(new Rect(map.Region.Left-p.X, map.Region.Top-p.Y, map.Expanded.ViewportWidth, map.Region.Height)));
                foreach (UIElement child in surface.Children)
                    if (child is PileLayer band) Band(band);
                dc.Pop();
            }
            var free = map.Free;
            if (map.OtherUsed.Parent == map && map.OtherUsed.ActualHeight >= 65)
            {
                var other = map.SummaryBox;
                other.Inflate(-4, -4);
                Edge(other, GlassArt.Corner(other));
            }
            free.Inflate(-4, -4);
            Edge(free, GlassArt.Corner(free));
            if(shine<1)dc.Pop();
            dc.Pop();
            lit = true;
        }

        internal static bool DrawEdge(DrawingContext dc, Rect rect, double radius, Point p, bool dark, bool control)
        {
            if (rect.Width < 2 || rect.Height < 2) return false;
            rect.Offset(-p.X, -p.Y);
            double x = Math.Max(rect.Left, -rect.Right);
            double y = Math.Max(rect.Top, -rect.Bottom);
            if (x > Reach || y > Reach) return false;
            var glow=dark?Night:Day;
            // 深色只照亮靠近指针的边框，接缝两侧独立计算。
            if(!dark)dc.DrawRoundedRectangle(glow.Halo,null,rect,radius,radius);
            if (Math.Max(x, y) < -Reach) return false;
            // 圆角的有符号距离，避免指针在切掉的角上出现虚假的亮点。
            radius = Math.Min(radius, Math.Min(rect.Width, rect.Height) * .5);
            double dx = Math.Max(0, x + radius), dy = Math.Max(0, y + radius);
            double norm=Math.Sqrt(dx*dx+dy*dy);
            double signed=norm+Math.Min(Math.Max(x,y)+radius,0)-radius;
            double distance=Math.Abs(signed);
            bool small=control && Math.Min(rect.Height,rect.Width)<74;
            double range=small?29:dark?72:39;
            if(distance>=(small?range:Reach))return false;
            if(small)dc.PushOpacity(.72*(1-distance/range));
            dc.DrawRoundedRectangle(null, glow.Bloom, rect, radius, radius);
            dc.DrawRoundedRectangle(null, glow.Rim, rect, radius, radius);
            dc.DrawRoundedRectangle(null,glow.Glint,rect,radius,radius);
            if(small)dc.Pop();
            if(distance>=range || rect.Width<32 || rect.Height<26 || small)return true;
            // 光斑沿最近的玻璃边缘移动。切线由同一个圆角距离场给出，光不会悬在接缝中。
            double nx=(rect.Left>-rect.Right?-1:1)*(norm>.001?dx/norm:x>y?1:0);
            double ny=(rect.Top>-rect.Bottom?-1:1)*(norm>.001?dy/norm:x>y?0:1);
            double k=1-distance/range;
            double length=Math.Min(dark?52:28,Math.Min(rect.Width,rect.Height)*(dark?.39:.28))*(1-.74*Math.Abs(nx*ny));
            dc.PushOpacity(k*k*(3-2*k));
            dc.PushClip(new RectangleGeometry(rect,radius,radius));
            dc.PushTransform(new MatrixTransform(ny,-nx,nx,ny,-nx*(signed+.55),-ny*(signed+.55)));
            dc.DrawEllipse(glow.Core,null,new Point(0,-1.2),length,dark?9:7.2);
            dc.DrawEllipse(glow.Filament,null,new Point(),length*.8,dark?1.8:1.45);
            dc.Pop();dc.Pop();dc.Pop();
            return true;
        }

        internal static Geometry EdgeClip=>Night.Clip;
        private static readonly Palette Night = new Palette(true), Day = new Palette(false);

        // 所有方块共享珍珠白反射，跨越分类边缘时保持同一色温。
        private sealed class Palette
        {
            internal readonly RectangleGeometry Clip = new RectangleGeometry(new Rect(-Reach, -Reach, Reach * 2, Reach * 2));
            internal readonly Pen Bloom, Rim, Glint;
            internal readonly Brush Halo,Core,Filament;

            internal Palette(bool dark)
            {
                Clip.Freeze();
                Color tint = dark ? Color.FromRgb(249,250,252) : Color.FromRgb(249,251,255);
                Color peak = Colors.White;
                Brush Glow(double size, int alpha, Color center)
                {
                    var b = new RadialGradientBrush
                    {
                        MappingMode = BrushMappingMode.Absolute,
                        Center = new Point(), GradientOrigin = new Point(), RadiusX = size, RadiusY = size
                    };
                    void Add(double offset, double strength, Color color) =>
                        b.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(alpha * strength), color.R, color.G, color.B), offset));
                    Add(0, 1, center);
                    Add(.13, .76, tint);
                    Add(.37, .38, tint);
                    Add(.72, .074, tint);
                    Add(1, 0, tint);
                    b.Freeze();
                    return b;
                }
                Brush Spark(int alpha)
                {
                    var brush=new RadialGradientBrush(Color.FromArgb((byte)alpha,255,255,255),Color.FromArgb(0,225,240,255));
                    brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(alpha*.38),235,249,255),.52));
                    brush.Freeze();
                    return brush;
                }
                Halo=Glow(Reach,dark?10:17,tint);
                Core=Spark(dark?99:69);
                Filament=Spark(dark?255:254);
                Bloom=new Pen(Glow(Reach,dark?29:12,tint),dark?7.6:6.4);
                Rim=new Pen(Glow(Reach,dark?104:62,tint),dark?3.1:2.6);
                Glint=new Pen(Glow(Reach,dark?252:217,peak),dark?1.25:1.08);
                Bloom.Freeze();
                Rim.Freeze();
                Glint.Freeze();
            }
        }
    }
}
