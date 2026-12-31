using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SpaceManager
{
    // 切盘只平移内容。盘签、命令栏和背景始终固定，所有方块仍按最终尺寸排版。
    internal sealed partial class DriveSlide
    {
        private readonly VolumeScreen screen;
        // MapFrame 已把透明边距和裁切固定在整页大小。Image.Source 会在离场方块
        // 每次修改矩阵时使测量失效。这里由父 Grid 决定尺寸，保留同一条绘图命令，
        // 让 WPF 直接更新内部变换，只有换图、清空或尺寸变化才需要重新绘制。
        private sealed class DepartureLayer : FrameworkElement
        {
            private ImageSource source;

            internal void SetFrame(ImageSource frame)
            {
                source = frame;
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext dc)
            {
                if (source != null) dc.DrawImage(source, new Rect(RenderSize));
            }
        }

        private readonly DepartureLayer previous=new DepartureLayer { IsHitTestVisible=false, Focusable=false };
        private readonly TranslateTransform incoming=new TranslateTransform(), outgoing=new TranslateTransform();
        private TimeSpan? startFrame,lastFrame;
        private long requested;
        private double firstDelay;
        private readonly DispatcherTimer expiry;
        private int direction;
        private string origin;
        private int frameDepth;
        private double distance=1;
        internal double TravelTime { get; private set; }=Travel;
        private bool active;
        private readonly List<MovingTile> arriving=new List<MovingTile>();
        private List<MovingTile> leaving;
        private Dictionary<(string key,Rect slot),Matrix> returning;
        internal bool Playing=>active;

        internal DriveSlide(VolumeScreen owner)
        {
            screen=owner;
            // 视图被遮挡或合成时钟停走时，不能无限持有离场图层。仅切换期间计时。
            expiry=new DispatcherTimer(DispatcherPriority.Background,owner.Dispatcher);
            expiry.Tick+=(s,e)=>Stop();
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
                // 重新转向第三页时保留完整的合成帧，避免把已在动的旧方块再变换一次。
                var prior=new List<MovingTile>();
                ImageSource frame=depth>4?null:active && !reverse?MapFrame.Record(layer):
                    MapFrame.Depart(layer, tile=>CaptureTile(tile,prior));
                if(frame==null){prior.Clear();frame=Rasterize(layer,size,reverse);depth=0;}
                var poses=reverse ? SavePositions(leaving) : null;
                Stop();
                leaving=prior;
                returning=poses;
                frameDepth=depth;
                distance=left;
                origin=source;
                TravelTime=ForDistance(distance);
                direction=step;
                previous.SetFrame(frame);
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
            requested=Stopwatch.GetTimestamp();
            expiry.Stop();
            expiry.Interval=TimeSpan.FromMilliseconds(Duration*TravelTime/Travel+128);
            expiry.Start();
            startFrame=lastFrame=null;
            CompositionTarget.Rendering-=Frame;
            CompositionTarget.Rendering+=Frame;
        }

        // 盘签和页面共用主行程，页面到位后只让方块继续回弹。
        internal const double Travel=312;
        private sealed class SlideEase : IEasingFunction
        {
            public double Ease(double normalizedTime) => Progress(normalizedTime * Travel);
        }
        internal static readonly IEasingFunction Ease = new SlideEase();
        // 提前 10 ms 开始挤压，给更大幅度的回程留出时间，保持切盘与收尾节奏。
        private const double FirstImpact=232, Spread=48;
        private const double Compress=34, Recoil=110, Relax=80;
        private const double Settle=Compress+Recoil+Relax;
        internal const double Duration=FirstImpact+Spread+Settle;
        internal static double ForDistance(double fraction) =>
            Math.Max(112, Travel*Math.Sqrt(Math.Max(0,Math.Min(1,fraction))));
        internal static double Progress(double ms)
        {
            double t=Math.Max(0,Math.Min(1,ms/Travel));
            return t*t*(3-2*t);
        }
        private static (double press, double rebound) ContactWeights(double elapsed)
        {
            if(elapsed<Compress)
            {
                double t=elapsed/Compress;
                return (t*t*(3-2*t),0);
            }
            if(elapsed<Compress+Recoil)
            {
                // 两端速度为零。中间有更长的匀速区，峰值为平均速度的 1.25 倍。
                double x=2*(elapsed-Compress)/Recoil-1;
                double t=.5+x*(5-x*x*x*x)/8;
                return (1-t,t);
            }
            double u=(elapsed-Compress-Recoil)/Relax;
            return (0,(1-u)*(1-u)*(1+2*u-6*u*u));
        }

        internal static Matrix Contact(double ms,int sign,double position,double width,double height,
            double strength=1,double edgeSpace=double.PositiveInfinity,
            double returnSpace=double.PositiveInfinity,double gap=0)
        {
            double elapsed=ms-FirstImpact-Spread*(sign>0?position:1-position);
            if(elapsed<=0 || elapsed>=Settle || width<1 || height<1)return Matrix.Identity;
            var (press,rebound)=ContactWeights(elapsed);

            // 前冲时挤压腾出空间，回弹时先保证位移，再用剩余边距拉伸。
            // 在时间曲线之前限制两端的振幅，避免撞到边界后停在峰值上。
            double squeeze=Math.Min(3.8,width*.019);
            double inset=squeeze*Math.Max(0,1-gap/width);
            double forward=Math.Min(Math.Min(7.45,width*.078),Math.Max(0,edgeSpace-.3)+inset);
            double room=Math.Max(0,returnSpace-.3);
            double back=Math.Min(Math.Min(3.85,width*.048),room);
            double stretch=Math.Min(Math.Min(.75,width*.008),room-back);
            double dx=(back*rebound-forward*press)*strength;
            double sx=1+2*(stretch*rebound-squeeze*press)*strength/width;
            double sy=1+(press-.48*rebound)*strength*Math.Min(.016,1.6/height);
            var pose=Matrix.Identity;
            pose.ScaleAt(sx,sy,width*.5,height*.5);
            pose.Translate(sign*dx,0);
            return pose;
        }
        // 正常渲染沿用原始合成时钟。首帧迟到超过两帧（按 30 Hz）时，
        // 从原位起步并按剩余时间缩短整段，避免在卡顿之后再完整播放一次。
        internal static double AnimationTime(double frameMs,double waitMs,double travel)
        {
            if(waitMs<=64)return frameMs*Travel/travel;
            double remaining=Duration*travel/Travel+64-waitMs;
            return remaining<=0?Duration:frameMs*Duration/remaining;
        }
        private void Frame(object sender,EventArgs e)
        {
            // 与盘签一样从首个合成帧计时。布局慢时不跳过起步，同一帧只提交一次矩阵。
            var now=((RenderingEventArgs)e).RenderingTime;
            if(now==lastFrame)return;
            lastFrame=now;
            if(startFrame==null)
            {
                startFrame=now;
                firstDelay=Stopwatch.GetElapsedTime(requested).TotalMilliseconds;
            }
            double ms=AnimationTime((now-startFrame.Value).TotalMilliseconds,firstDelay,TravelTime);
            if(!active || ms>=Duration || !screen.Space.IsVisible){Stop();return;}
            Pose(ms);
        }
        internal void Pose(double ms)
        {
            if(!active)return;
            double span=direction*screen.Space.ActualWidth;
            incoming.X=span*distance*(1-Progress(ms));
            outgoing.X=incoming.X-span;
            if(arriving.Count==0)CollectArrivals();
            double strength=Math.Sqrt(distance);
            foreach(var tile in leaving)tile.Pose(ms,direction,strength,false);
            foreach(var tile in arriving)tile.Pose(ms,direction,strength,true);
        }
        internal void Stop()
        {
            expiry.Stop();
            if(!active)return;
            active=false;
            CompositionTarget.Rendering-=Frame;
            startFrame=lastFrame=null;
            origin=null;
            distance=1;
            TravelTime=Travel;
            incoming.X=outgoing.X=0;
            screen.Map.Sliding=false;
            previous.SetFrame(null);
            frameDepth=0;
            leaving=null;
            returning=null;
            foreach(var tile in arriving)tile.Reset();
            arriving.Clear();
        }
    }
}
