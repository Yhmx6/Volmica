using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SpaceManager
{
    public partial class MainWindow
    {
        // 测试夹具按需打开真实时间线，普通离屏截图和无动效模式均直接呈现最终布局。
        internal bool TestTimeline {get;set;}
        internal static bool CanAnimate(bool enabled,bool clientAnimation,bool highContrast)=>
            enabled && clientAnimation && !highContrast;
        internal bool MotionEnabled => CanAnimate(!Db.MotionDisabled,
            IsTest ? TestTimeline : SystemParameters.ClientAreaAnimation,SystemParameters.HighContrast);
        internal bool SelectorMotion => (GlassArt.Active || GelPane.Active) && MotionEnabled;
        internal bool GlassMotion => GlassArt.Active && MotionEnabled;

        internal event Action ResetToolbar;
        internal void MotionPreferenceChanged()
        {
            FitNavigation(false);
            if(!MotionEnabled){StopTransitions();Wheel.Stop();}
            else ResetToolbar?.Invoke();
            if (!GlassMotion)
            {
                EndFade();
                notice.Stop();
                PageSelection.Refresh();
                if (views.TryGetValue(PageId.Stats, out var stats)) ((StatsView)stats).Summary.Refresh();
                if (views.TryGetValue(PageId.Jobs, out var jobs)) ((JobsView)jobs).FilterRail.Refresh();
                if (views.TryGetValue(PageId.Home, out var home))
                {
                    var screen = ((HomeView)home).Surface;
                    screen.Map.Layer?.Stop();
                    screen.Reveal.Stop();
                    screen.Slide.Stop();
                    screen.Zoom.Stop();
                    screen.EndCarry(screen.Carry);
                    screen.DiskContainer.Refresh();
                }
            }
            UpdateProgressMotion();
        }

        private readonly Arrival pageArrival=new Arrival(), notice=new Arrival();
        internal void EndFade()
        {
            pageArrival.Stop();
            railArrival.Stop();
            actionArrival.Stop();
            titleArrival.Stop();
        }
        internal void FadeView(UIElement target)
        {
            EndFade();
            if(!MotionEnabled || target==null)return;
            if(target==Drawer)
            {
                bool side=Drawer.HorizontalAlignment==HorizontalAlignment.Right;
                pageArrival.Begin(target,side?23:0,side?0:6,side?236:194,side?.73:.80,
                    side?null:SheetShadow,side?1:.97);
            }
            else pageArrival.Begin(target,0,6,166,.84);
        }
    }

    internal sealed class Arrival
    {
        private static readonly CubicEase easeOut=CreateEase();
        private static CubicEase CreateEase()
        {
            var ease=new CubicEase{EasingMode=EasingMode.EaseOut};
            ease.Freeze();
            return ease;
        }
        private ClockGroup timeline;
        private UIElement content,shadow;
        private Transform transform;
        private TranslateTransform shift;
        private Action completed;
        private double restingOpacity;
        private bool initialValue;
        internal bool Playing => timeline!=null;
        internal Vector Offset=>shift==null?new Vector():new Vector(shift.X,shift.Y);

        internal void Begin(UIElement target,double x,double y,int duration,double initial,UIElement mirror=null,double scale=1,
            bool outgoing=false,Action done=null)
        {
            Stop();
            if(target.ReadLocalValue(UIElement.RenderTransformProperty)!=DependencyProperty.UnsetValue ||
               target.RenderTransform?.Value.IsIdentity==false)return;
            completed=done;
            content=target;
            shadow=mirror;
            restingOpacity=content.Opacity;
            initialValue=content.ReadLocalValue(UIElement.OpacityProperty)==DependencyProperty.UnsetValue;
            if(!initialValue)initial=1;
            double alpha=outgoing?0:restingOpacity;
            if(initialValue)content.Opacity=initial*restingOpacity;
            shift=new TranslateTransform(outgoing?0:x,outgoing?0:y);
            var zoom=scale==1?null:new ScaleTransform(scale,scale);
            transform=zoom==null?(Transform)shift:new TransformGroup{Children={zoom,shift}};
            content.RenderTransform=transform;
            content.IsVisibleChanged+=VisibilityChanged;
            if(shadow!=null)shadow.RenderTransform=transform;
            var time=TimeSpan.FromMilliseconds(duration);
            DoubleAnimation Ease(double from,double to,double portion=1)=>new DoubleAnimation(
                from,to,TimeSpan.FromMilliseconds(duration*portion)){
                      EasingFunction=easeOut};
            // 先写入场值，再让 WPF 从下一次合成开始计时。静止很久时上一次合成可能已经过去数秒。
            var group=new ParallelTimeline{Duration=time,Children={
                Ease(initial*restingOpacity,alpha,outgoing?1:.76)}};
            // 水平或垂直的切页只为有位移的轴创建时钟。打断时仍读取两轴的实时值。
            if(x!=0)group.Children.Add(Ease(shift.X,outgoing?x:0));
            if(y!=0)group.Children.Add(Ease(shift.Y,outgoing?y:0));
            if(zoom!=null)group.Children.Add(Ease(scale,1));
            group.Freeze();
            var clock=timeline=group.CreateClock();
            clock.Completed+=(s,e)=>{if(clock==timeline)Stop();};
            content.ApplyAnimationClock(UIElement.OpacityProperty,(AnimationClock)clock.Children[0]);
            int axis=1;
            if(x!=0)shift.ApplyAnimationClock(TranslateTransform.XProperty,(AnimationClock)clock.Children[axis++]);
            if(y!=0)shift.ApplyAnimationClock(TranslateTransform.YProperty,(AnimationClock)clock.Children[axis++]);
            if(zoom!=null)
            {
                zoom.ApplyAnimationClock(ScaleTransform.ScaleXProperty,(AnimationClock)clock.Children[axis]);
                zoom.ApplyAnimationClock(ScaleTransform.ScaleYProperty,(AnimationClock)clock.Children[axis]);
            }
        }

        private void VisibilityChanged(object sender,DependencyPropertyChangedEventArgs e)
        {
            if(content?.IsVisible!=true)Stop();
        }

        internal void Stop()
        {
            if(timeline==null)return;
            var prior=timeline;
            timeline=null;
            content.IsVisibleChanged-=VisibilityChanged;
            if(initialValue)content.ClearValue(UIElement.OpacityProperty);
            content.ApplyAnimationClock(UIElement.OpacityProperty,null);
            if(content.RenderTransform==transform)content.ClearValue(UIElement.RenderTransformProperty);
            if(shadow?.RenderTransform==transform)shadow.ClearValue(UIElement.RenderTransformProperty);
            content=shadow=null;
            shift=null;transform=null;
            prior.Controller?.Remove();
            var callback=completed;completed=null;
            callback?.Invoke();
        }
    }

    // 只在离开时离屏绘制一次地图，不保留活控件的绘制树。
    internal sealed class GlassTransition : FrameworkElement
    {
        private readonly VolumeScreen view;
        private readonly DispatcherTimer timeout=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(440)};
        private long capturedAt;
        private ImageSource departing;
        private DrawingGroup plane, edge, shade, header, overview;
        private CapacityMotion.Frame prior;
        private CapacityMotion capacity;
        private Rect stage;
        private static readonly DependencyProperty TravelProperty=DependencyProperty.Register(
            "Travel",typeof(double),typeof(GlassTransition),new PropertyMetadata(0d,
                (d,e)=>((GlassTransition)d).capacity?.Pose((double)e.NewValue)));
        private Rect BackgroundBounds => new Rect(view.Host.Frame.TranslatePoint(new Point(),view.Board),view.Host.Frame.RenderSize);
        private RectangleGeometry mask;
        private ClockGroup timeline;
        private string category;
        private int version;
        private bool queued;
        internal bool Closing {get;private set;}
        internal Rect Origin {get;private set;}
        internal bool Playing=>departing!=null;
        internal Rect Aperture=>mask?.Rect??Rect.Empty;
        internal Rect CapacityBox=>capacity?.Box??Rect.Empty;

        internal GlassTransition(VolumeScreen owner)
        {
            view=owner;
            MapFrame.Smooth(this);
            IsHitTestVisible=false;
            Focusable=false;
            ClipToBounds=true;
            Grid.SetRowSpan(this,2);
            Panel.SetZIndex(this,2);
            owner.Board.Children.Add(this);
            owner.PreviewMouseWheel+=(s,e)=>Stop();
            timeout.Tick+=(s,e)=>Stop();
            Unloaded+=(s,e)=>Stop();
            IsVisibleChanged+=(s,e)=>{if(!IsVisible)Stop();};
        }

        private Rect Locate()
        {
            var tile=view.Map.Tiles.FirstOrDefault(t=>t.Node.Name==category && t.Node.IsGroup);
            if(tile==null || !tile.IsVisible || tile.ActualWidth<1 || view.Map.Layer==null)return Rect.Empty;
            var r=tile.Spot.Square;
            var offset=view.Map.Layer.TranslatePoint(new Point(),view.Board);
            r.Offset(offset.X,offset.Y);
            return r;
        }

        private void TransitionStep(Action action)
        {
            try{action();}
            catch(Exception error) when(error is InvalidOperationException or ArgumentException or NotSupportedException or System.Runtime.InteropServices.COMException)
            {
                Stop();
                System.Diagnostics.Trace.TraceWarning("跳过地图转场 {0}",error.GetType().Name);
            }
        }

        internal void Prepare(string name,bool closing)
        {
            view.Zoom.Stop();
            view.Slide.Stop();
            Stop();
            TransitionStep(()=>Capture(name,closing));
        }

        private void PaintPaper(DrawingContext dc)
        {
            var background=view.Host.Wallpaper;
            if(background.IsVisible)dc.DrawRectangle(new VisualBrush(background){AutoLayoutContent=false},null,BackgroundBounds);
            else dc.DrawRectangle((Brush)FindResource("WindowLight"),null,BackgroundBounds);
        }
        // 路径、透明环境色和内容使用同一坐标系。绝对 Viewbox 包括元素在父级中的偏移。
        private void PaintPage(DrawingContext dc)
        {
            PaintPaper(dc);
            void Paint(FrameworkElement source)
            {
                if(!source.IsVisible || source.ActualWidth<1 || source.ActualHeight<1)return;
                var brush=new VisualBrush(source){
                    AutoLayoutContent=false, ViewboxUnits=BrushMappingMode.Absolute,
                    Viewbox=new Rect((Point)VisualTreeHelper.GetOffset(source),source.RenderSize)
                };
                dc.DrawRectangle(brush,null,new Rect(source.TranslatePoint(new Point(),view.Board),source.RenderSize));
            }
            Paint(view.Diffused);
            Paint(view.AddressLine);
            Paint(view.Space);
        }

        private void Capture(string name,bool closing)
        {
            if(!view.Host.GlassMotion || !IsVisible || ActualWidth<10 || ActualHeight<10 || view.Map.Tiles.Count==0)return;
            capturedAt=System.Diagnostics.Stopwatch.GetTimestamp();
            view.Host.EndFade();
            Closing=closing;
            category=name;
            Origin=closing?Rect.Empty:Locate();
            if(!closing && Origin.IsEmpty)return;
            prior=CapacityMotion.Capture(view);
            departing=MapFrame.Record(view.Board,view.Diffused,view.AddressLine,view.Space)??(ImageSource)Rasterize();
            InvalidateVisual();
            timeout.Start();
        }

        private BitmapSource Rasterize()
        {
            var size=RenderSize;
            double scale=Math.Min(VisualTreeHelper.GetDpi(this).PixelsPerDip,
                Math.Min(4096/Math.Max(size.Width,size.Height),Math.Sqrt(2400000/(size.Width*size.Height))));
            var visual=new DrawingVisual();
            using(var dc=visual.RenderOpen())PaintPage(dc);
            var frame=new RenderTargetBitmap((int)Math.Ceiling(size.Width*scale),(int)Math.Ceiling(size.Height*scale),
                96*scale,96*scale,PixelFormats.Pbgra32);
            frame.Render(visual);
            frame.Freeze();
            return frame;
        }

        private void PaintPrevious(DrawingContext dc)
        {
            if(departing is DrawingImage)PaintPaper(dc);
            dc.DrawImage(departing,new Rect(RenderSize));
        }

        internal void Ready()
        {
            if(!Playing || queued || mask!=null)return;
            int token=version;
            queued=true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>StartQueued(token)));
        }

        // 全部磁盘的应用首屏不依赖文件查询，布局落定即可创建整组动画时钟。
        // 未满足条件时保留 Loaded 入口。两条路径共用版本号和 queued，避免重复启动。
        internal void AppLayoutReady()
        {
            if(queued && !Closing && view.Map.Expanded is { OpeningApps:true, IsArrangeValid:true, ActualHeight:>0 })
                StartQueued(version);
        }
        private void StartQueued(int token)
        {
            if(token!=version || !queued)return;
            queued=false;
            TransitionStep(()=>{
                if(!IsVisible || !view.Host.GlassMotion){Stop();return;}
                if(Closing)Origin=Locate();
                if(Origin.IsEmpty || Origin.Width<=1 || Origin.Height<=1){Stop();view.Host.FadeView(view.Space);return;}
                BeginPass(token);
            });
        }

        internal const int OpenDuration=304, CloseDuration=264;
        // 长名称的第一次布局有时会占用数帧。只补偿超出 120 ms 的等待，
        // 让缩放、遮罩、标题和容量环保持同一进度，保留至少四分之三的完整动效时长。
        internal static double OpeningRate(double waitedMs) =>
            OpenDuration/Math.Clamp(OpenDuration+120-waitedMs,OpenDuration*.75,OpenDuration);
        // 滚动应用首屏已就绪才启动时钟。给合成留一帧，迟到时仍保留 3/4 的完整时长。
        internal static double AppOpeningRate(double waitedMs)=>
            OpenDuration/Math.Clamp(283-waitedMs,OpenDuration*.75,OpenDuration);
        // 同一比例用于投影和裁剪边界。首尾都能容纳完整的方块区域。
        internal static Rect FitWithin(Rect target,Size viewport)
        {
            if(target.IsEmpty || viewport.Width<=0 || viewport.Height<=0)return Rect.Empty;
            double scale=Math.Min(target.Width/viewport.Width,target.Height/viewport.Height);
            double w=viewport.Width*scale,h=viewport.Height*scale;
            return new Rect(target.X+(target.Width-w)*.5,target.Y+(target.Height-h)*.5,w,h);
        }

        private void BeginPass(int token)
        {
            var full=new Rect(RenderSize);
            stage=full;
            var next=CapacityMotion.Capture(view);
            if(CapacityMotion.Match(prior,next))
            {
                var detail=Closing?prior:next;
                if(detail.Content.Left>=detail.Box.Right-.5 && detail.Content.Width>=32 && detail.Content.Height>=32)
                {
                    capacity=new CapacityMotion(view.Map,Closing?next:prior,detail);
                    capacity.Pose(Closing?1:0);
                    stage=detail.Content;
                    header=new DrawingGroup{Opacity=Closing?1:0};
                    using(var dc=header.Open())
                    {
                        dc.PushClip(new RectangleGeometry(new Rect(0,0,ActualWidth,stage.Top)));
                        if(Closing)PaintPrevious(dc);else PaintPage(dc);
                        dc.Pop();
                    }
                    // 原总览先在背景里退隐。路径栏与展开内容之间不应露出格子的彩色细边。
                    overview=new DrawingGroup{Opacity=Closing?0:1};
                    using(var dc=overview.Open())
                    {
                        dc.PushClip(new RectangleGeometry(new Rect(stage.Left,0,ActualWidth-stage.Left,ActualHeight)));
                        if(Closing)PaintPage(dc);else PaintPrevious(dc);
                        dc.Pop();
                    }
                }
            }
            var center=new Point(stage.Left+stage.Width*.5,stage.Top+stage.Height*.5);
            var offset=new Point(Origin.X+Origin.Width*.5,Origin.Y+Origin.Height*.5)-center;
            Rect compact=FitWithin(Origin,stage.Size);
            double cover=compact.Width/stage.Width;
            double r=Math.Min(17,compact.Height*.11);
            var time=TimeSpan.FromMilliseconds(Closing ? CloseDuration : OpenDuration);
            IEasingFunction curve=Closing
                ? new SineEase{EasingMode=EasingMode.EaseInOut}
                : new PowerEase{Power=2.45,EasingMode=EasingMode.EaseOut};
            DoubleAnimation Move(double start,double end)=>new DoubleAnimation(
                Closing?end:start, Closing?start:end, time){EasingFunction=curve};
            DoubleAnimation Fade(double start,double end,int begin,int length)=>new DoubleAnimation(
                start,end,TimeSpan.FromMilliseconds(length)){
                    BeginTime=TimeSpan.FromMilliseconds(begin),EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut}};

            // 展开时仅绘制一份实时投影，收回时沿原路径缩放离场帧。原控件保持最终命中几何，
            // 标签、图标与方块始终等比例运动，不在中途用大块不透明颜色覆盖信息。
            mask=new RectangleGeometry(Closing?stage:compact,r,r);
            var zoom=new ScaleTransform(1,1,center.X,center.Y);
            var move=new TranslateTransform();
            plane=new DrawingGroup{
                Transform=new TransformGroup{Children={zoom,move}}, Opacity=Closing?1:0
            };
            using(var dc=plane.Open())
            {
                if(Closing)PaintPrevious(dc);
                else PaintPage(dc);
            }
            shade=new DrawingGroup{Opacity=0};
            using(var dc=shade.Open())
                dc.DrawRectangle(MapPaint.Brush(Desk.Dark?"#52031123":"#2A192A46"),null,full);
            edge=new DrawingGroup{Opacity=0};
            using(var dc=edge.Open())
            {
                var rim=Appearance.Gradient(68,(0,"#E9FFFFFF"),(.47,"#3AF4FAFF"),(1,"#99CCE4FF"));
                dc.DrawGeometry(null,new Pen(MapPaint.Brush(Desk.Dark?"#39010510":"#20213D75"),3.5),mask);
                dc.DrawGeometry(null,new Pen(rim,1.25),mask);
            }
            var aperture=new RectAnimation(Closing?stage:compact,Closing?compact:stage,time){EasingFunction=curve};
            var reveal=Closing?Fade(1,0,207,52):Fade(0,1,0,37);
            DoubleAnimationUsingKeyFrames Pulse(int rise,int hold,int end)
            {
                var a=new DoubleAnimationUsingKeyFrames();
                a.KeyFrames.Add(new LinearDoubleKeyFrame(0,TimeSpan.Zero));
                a.KeyFrames.Add(new LinearDoubleKeyFrame(1,TimeSpan.FromMilliseconds(rise)));
                a.KeyFrames.Add(new LinearDoubleKeyFrame(1,TimeSpan.FromMilliseconds(hold)));
                a.KeyFrames.Add(new LinearDoubleKeyFrame(0,TimeSpan.FromMilliseconds(end)));
                return a;
            }
            var shine=Closing?Pulse(72,193,245):Pulse(45,109,219);
            var fade=Closing?Fade(1,0,229,35):Fade(1,0,282,22);
            var ambient=Closing?Pulse(81,146,242):Pulse(59,144,268);
            var corners=new DoubleAnimationUsingKeyFrames();
            void Bend(double value,int t)=>corners.KeyFrames.Add(new EasingDoubleKeyFrame(
                value,TimeSpan.FromMilliseconds(t),new SineEase{EasingMode=EasingMode.EaseInOut}));
            Bend(Closing?0:r,0);
            Bend(21,Closing?91:86);
            Bend(19,Closing?143:176);
            Bend(Closing?r:0,(int)time.TotalMilliseconds);
            var sequence=new ParallelTimeline{Children={
                aperture,corners,Move(cover,1),Move(offset.X,0),Move(offset.Y,0),reveal,shine,fade,ambient
            }};
            if(capacity!=null)
            {
                sequence.Children.Add(new DoubleAnimation(Closing?1:0,Closing?0:1,time){
                    EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut}});
                sequence.Children.Add(Closing?Fade(1,0,0,89):Fade(0,1,155,106));
                sequence.Children.Add(Closing?Fade(0,1,56,154):Fade(1,0,32,157));
            }
            if(!Closing)
            {
                double waited=System.Diagnostics.Stopwatch.GetElapsedTime(capturedAt).TotalMilliseconds;
                sequence.SpeedRatio=view.Map.Expanded?.OpeningApps==true?AppOpeningRate(waited):OpeningRate(waited);
            }
            timeline=sequence.CreateClock();
            timeline.Completed+=(s,e)=>{if(token==version)Stop();};
            AnimationClock Clock(int index)=>(AnimationClock)timeline.Children[index];
            mask.ApplyAnimationClock(RectangleGeometry.RectProperty,Clock(0));
            mask.ApplyAnimationClock(RectangleGeometry.RadiusXProperty,Clock(1));
            mask.ApplyAnimationClock(RectangleGeometry.RadiusYProperty,Clock(1));
            zoom.ApplyAnimationClock(ScaleTransform.ScaleXProperty,Clock(2));
            zoom.ApplyAnimationClock(ScaleTransform.ScaleYProperty,Clock(2));
            move.ApplyAnimationClock(TranslateTransform.XProperty,Clock(3));
            move.ApplyAnimationClock(TranslateTransform.YProperty,Clock(4));
            plane.ApplyAnimationClock(DrawingGroup.OpacityProperty,Clock(5));
            edge.ApplyAnimationClock(DrawingGroup.OpacityProperty,Clock(6));
            ApplyAnimationClock(OpacityProperty,Clock(7));
            shade.ApplyAnimationClock(DrawingGroup.OpacityProperty,Clock(8));
            if(capacity!=null)
            {
                ApplyAnimationClock(TravelProperty,Clock(9));
                header.ApplyAnimationClock(DrawingGroup.OpacityProperty,Clock(10));
                overview.ApplyAnimationClock(DrawingGroup.OpacityProperty,Clock(11));
            }
            timeout.Stop();
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if(departing==null)return;
            if(mask==null){PaintPrevious(dc);return;}
            if(capacity!=null)
            {
                PaintPaper(dc);
                dc.DrawDrawing(overview);
                dc.DrawDrawing(capacity.Layer);
                dc.DrawDrawing(header);
            }
            else
            {
                if(!Closing)PaintPrevious(dc);
                dc.DrawDrawing(shade);
            }
            dc.PushClip(mask);
            dc.DrawDrawing(plane);
            dc.Pop();
            dc.DrawDrawing(edge);
        }

        internal void Stop()
        {
            if(!Playing && !queued && timeline==null)return;
            version++;
            timeout.Stop();
            timeline?.Controller?.Remove();
            timeline=null;
            mask?.BeginAnimation(RectangleGeometry.RectProperty,null);
            BeginAnimation(OpacityProperty,null);
            capacity=null;prior=null;
            BeginAnimation(TravelProperty,null);
            header?.Children.Clear();
            overview?.Children.Clear();
            plane?.Children.Clear();
            departing=null;plane=edge=shade=header=overview=null;mask=null;queued=false;
            InvalidateVisual();
        }
    }
}
