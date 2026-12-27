using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace SpaceManager
{
    // 切盘只平移内容。盘签、命令栏和背景始终固定，所有方块仍按最终尺寸排版。
    internal sealed class DriveSlide
    {
        private readonly VolumeScreen screen;
        private readonly Image previous=new Image { Stretch=Stretch.Fill, IsHitTestVisible=false, Focusable=false };
        private readonly TranslateTransform incoming=new TranslateTransform(), outgoing=new TranslateTransform();
        private readonly Stopwatch elapsed=new Stopwatch();
        private int direction;
        private string origin;
        private int frameDepth;
        private double distance=1;
        internal double TravelTime { get; private set; }=Travel;
        private bool active;
        private readonly List<(MatrixTransform transform,double x,Size size)> contacts=new List<(MatrixTransform,double,Size)>();
        internal bool Playing=>active;

        internal DriveSlide(VolumeScreen owner)
        {
            screen=owner;
            MapFrame.Smooth(previous);
            previous.RenderTransform=outgoing;
            screen.Space.ClipToBounds=true;
            screen.Space.Children.Add(previous);
            screen.Map.RenderTransform=incoming;
            screen.Space.IsVisibleChanged+=(s,e)=>{if(!screen.Space.IsVisible)Stop();};
            screen.Space.Unloaded+=(s,e)=>Stop();
            screen.Map.PreviewMouseDown+=(s,e)=>{
                if(!active)return;
                bool leaving=Math.Abs(incoming.X)>2;
                Stop();
                if(leaving)e.Handled=true;
            };
            screen.Map.PreviewMouseWheel+=(s,e)=>Stop();
            screen.Map.IsVisibleChanged+=(s,e)=>{if(!screen.Map.IsVisible)Stop();};
            screen.Map.PreviewKeyDown+=(s,e)=>Stop();
        }

        internal bool Prepare(string target)
        {
            var map=screen.Map;
            var host=screen.Host;
            int Index(string id)=>id==VolumeScreen.EveryDisk?0:host.Data.Volumes.FindIndex(v=>v.Id==id)+1;
            int step=Math.Sign(Index(target)-Index(screen.Selected));
            var size=screen.Space.RenderSize;
            if(step==0 || !host.MotionEnabled ||
                !map.IsVisible || screen.Comparing || screen.Searching ||
                screen.Analysis!=null || map.Tiles.Count==0 || size.Width<40 || size.Height<30)
            {Stop();return false;}
            host.EndFade();
            return Capture(step,active && step==-direction && origin==target);
        }
        internal bool Capture(int step)=>Capture(step,false);
        private bool Capture(int step,bool reverse)
        {
            var map=screen.Map;
            var size=screen.Space.RenderSize;
            try
            {
                map.Light.SetPointer(null);
                // A → B → A 时把画面原地对调，B 从当前位置退出，A 只走余下的路。
                // 把 A+B 合成为一张再滑入 A 会让两个 A 同时出现。转到第三个盘时保留合成帧。
                double left=reverse?Math.Min(1,Math.Abs(outgoing.X)/size.Width):1;
                if(left<.001){Stop();return false;}
                string source=active && !reverse && Math.Abs(incoming.X)>1 ? null : screen.Selected;
                FrameworkElement layer=reverse ? map : screen.Space;
                int depth=active && !reverse ? frameDepth+1 : 1;
                ImageSource frame=depth<=4 ? MapFrame.Record(layer) : null;
                if(frame==null){frame=Rasterize(layer,size,reverse);depth=0;}
                Stop();
                frameDepth=depth;
                distance=left;
                origin=source;
                TravelTime=ForDistance(distance);
                direction=step;
                previous.Source=frame;
                active=true;
                incoming.X=direction*size.Width*distance;
                outgoing.X=incoming.X-direction*size.Width;
                map.Sliding=true;
                return true;
            }
            catch(Exception ex) when(ex is ArgumentException or InvalidOperationException or NotSupportedException or System.Runtime.InteropServices.COMException)
            {
                Stop();
                Trace.TraceWarning("跳过切盘动效 {0}",ex.GetType().Name);
                return false;
            }
        }

        private BitmapSource Rasterize(FrameworkElement layer,Size size,bool reverse)
        {
            var map=screen.Map;
            double scale=Math.Min(VisualTreeHelper.GetDpi(map).PixelsPerDip,
                Math.Min(4096/Math.Max(size.Width,size.Height),Math.Sqrt(2100000/(size.Width*size.Height))));
            var frame=new RenderTargetBitmap((int)Math.Ceiling(size.Width*scale),(int)Math.Ceiling(size.Height*scale),
                96*scale,96*scale,PixelFormats.Pbgra32);
            var snapshot=new DrawingVisual();
            using(var dc=snapshot.RenderOpen())
            {
                var bounds=new Rect(size);
                // VisualBrush 的绝对取样坐标包括 Grid 在父级的偏移。绘制目标位于
                // Grid 内部，必须扣回这段边距，否则首帧会向右下跳动并裁掉右沿。
                var viewbox=new Rect((Point)VisualTreeHelper.GetOffset(layer),size);
                var brush=new VisualBrush(layer){AutoLayoutContent=false,ViewboxUnits=BrushMappingMode.Absolute,Viewbox=viewbox};
                dc.DrawRectangle(brush,null,bounds);
            }
            // 在同步取样范围内去掉旧位移，不提交中间布局或更改命中尺寸。
            double prior=incoming.X;
            try
            {
                if(reverse)incoming.X=0;
                frame.Render(snapshot);
            }
            finally{if(reverse)incoming.X=prior;}
            frame.Freeze();
            return frame;
        }

        internal void Start()
        {
            if(!active)return;
            elapsed.Reset();
            CompositionTarget.Rendering-=Frame;
            CompositionTarget.Rendering+=Frame;
        }

        // 新旧画面始终相接。前程平滑加速，抵达时留出一段短促的回弹时间。
        internal const double Travel=350;
        private sealed class SlideEase : IEasingFunction
        {
            public double Ease(double normalizedTime) => Progress(normalizedTime * Travel);
        }
        internal static readonly IEasingFunction Ease = new SlideEase();
        private const double FirstImpact=268, Spread=48, Settle=184;
        internal const double Duration=FirstImpact+Spread+Settle;
        internal static double ForDistance(double fraction) =>
            Math.Max(112, Travel*Math.Sqrt(Math.Max(0,Math.Min(1,fraction))));
        internal static double Progress(double ms)
        {
            double t=Math.Max(0,Math.Min(1,ms/Travel));
            return t*t*(3-2*t);
        }
        internal static Matrix Contact(double ms,int sign,double position,double width,double height,double strength=1)
        {
            double p=(ms-FirstImpact-Spread*(sign>0?position:1-position))/Settle;
            if(p<=0 || p>=1 || width<1 || height<1)return Matrix.Identity;
            // 靠前一列先受力，后一列再跟上。横向的压缩量受可见缝隙限制。
            double wave=Math.Sin(2*Math.PI*p)*(1-p)*(1-p)*strength;
            double push=wave*Math.Min(5,width*.049);
            var pose=Matrix.Identity;
            pose.ScaleAt(1-push/width,1+wave*Math.Min(.021,2/height),width*.5,height*.5);
            pose.Translate(-sign*push*.55,0);
            return pose;
        }
        private void Frame(object sender,EventArgs e)
        {
            // 第一次排版和纹理准备不占用行程时间。位置以首个合成帧为起点。
            if(!elapsed.IsRunning)elapsed.Start();
            double ms=elapsed.Elapsed.TotalMilliseconds*Travel/TravelTime;
            if(!active || ms>=Duration || !screen.Space.IsVisible){Stop();return;}
            Pose(ms);
        }
        internal void Pose(double ms)
        {
            if(!active)return;
            double span=direction*screen.Space.ActualWidth;
            incoming.X=span*distance*(1-Progress(ms));
            outgoing.X=incoming.X-span;
            if(ms<FirstImpact && contacts.Count==0)return;
            // 滚动浏览由不同分带承载，只对已排在视口里的方块施加回弹。
            if(contacts.Count==0)
            {
                var map=screen.Map;
                foreach(var tile in map.Tiles)
                {
                    if(tile.Parent is not PileLayer panel || panel.Playing || panel.ActualWidth<=0 ||
                       tile.RenderTransform is not MatrixTransform transform || transform.IsFrozen || !transform.Matrix.IsIdentity)continue;
                    var slot=tile.Spot.Slot;
                    if(slot.Width<1 || slot.Height<1)continue;
                    if(map.Expanded!=null)
                    {
                        double y=Canvas.GetTop(panel)+slot.Top-map.Expanded.VerticalOffset;
                        if(y>=map.Region.Height || y+slot.Height<=0)continue;
                    }
                    double x=(slot.Left+slot.Width*.5)/panel.ActualWidth;
                    contacts.Add((transform,Math.Max(0,Math.Min(1,x)),slot.Size));
                }
            }
            foreach(var (transform,x,size) in contacts)
                if(!transform.IsFrozen)transform.Matrix=Contact(ms,direction,x,size.Width,size.Height,Math.Sqrt(distance));
        }
        internal void Stop()
        {
            if(!active)return;
            active=false;
            CompositionTarget.Rendering-=Frame;
            elapsed.Stop();
            origin=null;
            distance=1;
            TravelTime=Travel;
            incoming.X=outgoing.X=0;
            screen.Map.Sliding=false;
            previous.Source=null;
            frameDepth=0;
            foreach(var entry in contacts)
                if(!entry.transform.IsFrozen)entry.transform.Matrix=Matrix.Identity;
            contacts.Clear();
        }
    }
}
