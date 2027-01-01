using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SpaceManager
{
    // 原生滑块处理键盘、辅助功能和把手拖放。从轨道按下时也可直接继续拖动。
    internal sealed class FinishSlider : Slider
    {
        private Track track;
        private GlassKnob lens;
        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            track = GetTemplateChild("PART_Track") as Track;
            lens = null;
        }

        protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            bool follow = GlassArt.Active && IsMoveToPointEnabled && !e.Handled && track != null &&
                Ui.Parent<Thumb>(e.OriginalSource as DependencyObject) == null;
            base.OnPreviewMouseLeftButtonDown(e);
            if (follow && e.Handled && IsEnabled && IsVisible) CaptureMouse();
        }

        protected override void OnPreviewMouseMove(MouseEventArgs e)
        {
            base.OnPreviewMouseMove(e);
            if (!IsMouseCaptured) return;
            if (e.LeftButton != MouseButtonState.Pressed) { ReleaseMouseCapture(); return; }
            if (track == null) return;
            Follow(e.GetPosition(track));
            e.Handled = true;
        }

        internal void Follow(Point pointer)
        {
            double v = track.ValueFromPoint(pointer);
            if (double.IsNaN(v) || double.IsInfinity(v)) return;
            if (IsSnapToTickEnabled && TickFrequency > 0)
                v = Minimum + Math.Round((v - Minimum) / TickFrequency, MidpointRounding.AwayFromZero) * TickFrequency;
            SetCurrentValue(ValueProperty, Math.Max(Minimum, Math.Min(Maximum, v)));
        }

        protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (IsMouseCaptured) { ReleaseMouseCapture(); e.Handled = true; }
            base.OnPreviewMouseLeftButtonUp(e);
        }

        protected override void OnValueChanged(double oldValue, double newValue)
        {
            base.OnValueChanged(oldValue,newValue);
            if (!IsLoaded || !IsVisible || Maximum <= Minimum || track?.Thumb == null) return;
            lens ??= Ui.FindChild<GlassKnob>(track.Thumb);
            if (lens?.Held == true) lens.Moved((newValue-oldValue) * (track.ActualWidth-track.Thumb.ActualWidth) / (Maximum-Minimum));
        }
    }

    // 滑块与开关复用同一颗透镜。局部折光、上缘亮点、接触阴影只作用于把手。
    public sealed class GlassKnob : FrameworkElement
    {
        public static readonly DependencyProperty HeldProperty=DependencyProperty.Register(
            nameof(Held),typeof(bool),typeof(GlassKnob),new FrameworkPropertyMetadata(false,FrameworkPropertyMetadataOptions.AffectsRender,
                (obj,e)=>((GlassKnob)obj).OpenLens()));
        public static readonly DependencyProperty RingProperty=DependencyProperty.Register(
            nameof(Ring),typeof(Brush),typeof(GlassKnob),new FrameworkPropertyMetadata(null,FrameworkPropertyMetadataOptions.AffectsRender));
        public bool Held { get=>(bool)GetValue(HeldProperty); set=>SetValue(HeldProperty,value); }
        public Brush Ring { get=>(Brush)GetValue(RingProperty); set=>SetValue(RingProperty,value); }

        private static readonly DependencyProperty ApertureProperty=DependencyProperty.Register(
            "Aperture",typeof(double),typeof(GlassKnob),new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
        private static readonly DependencyProperty SpeedProperty=DependencyProperty.Register(
            "Speed",typeof(double),typeof(GlassKnob),new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
        private AnimationClock motion;
        private long previous;
        private MainWindow owner;
        internal double Aperture => (double)GetValue(ApertureProperty);

        public GlassKnob()
        {
            Unloaded+=(s,e)=>Settle();
            IsVisibleChanged+=(s,e)=>{if(!IsVisible)Settle();};
            IsEnabledChanged+=(s,e)=>{if(!IsEnabled)Settle();};
        }

        internal void Moved(double distance)
        {
            if(Window.GetWindow(this) is not MainWindow window || !window.GlassMotion)return;
            long now=System.Diagnostics.Stopwatch.GetTimestamp();
            double ms=Math.Max(6,(now-previous)*1000d/System.Diagnostics.Stopwatch.Frequency);
            previous=now;
            double stretch=Math.Tanh(distance/ms*.77);
            var movement=new DoubleAnimationUsingKeyFrames{FillBehavior=FillBehavior.Stop};
            movement.KeyFrames.Add(new LinearDoubleKeyFrame((double)GetValue(SpeedProperty),KeyTime.FromTimeSpan(TimeSpan.Zero)));
            movement.KeyFrames.Add(new LinearDoubleKeyFrame(stretch,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(24))));
            movement.KeyFrames.Add(new EasingDoubleKeyFrame(0,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(166)),
                new SineEase{EasingMode=EasingMode.EaseInOut}));
            BeginAnimation(SpeedProperty,movement,HandoffBehavior.SnapshotAndReplace);
        }

        private void Settle()
        {
            if(!Held || !IsVisible || !IsEnabled || owner?.GlassMotion!=true)BeginAnimation(SpeedProperty,null);
            if(owner!=null)owner.ResetToolbar-=Settle;
            owner=null;
            var old=motion;
            motion=null;
            SetValue(ApertureProperty,Held && IsVisible && IsEnabled ? 1d : 0d);
            ApplyAnimationClock(ApertureProperty,null);
            old?.Controller?.Remove();
        }

        private void OpenLens()
        {
            if(!IsVisible || !IsEnabled || Window.GetWindow(this) is not MainWindow window || !window.GlassMotion)
            { Settle(); return; }
            if(Held)previous=System.Diagnostics.Stopwatch.GetTimestamp();
            if(owner==null){owner=window;owner.ResetToolbar+=Settle;}
            var old=motion;
            double from=Aperture;
            SetValue(ApertureProperty,from);
            var next=motion=LiquidMotion.Spring(from,Held?1:0,Held?172:246,Held?.07:.085);
            next.Completed+=(s,e)=>{if(motion==next)Settle();};
            ApplyAnimationClock(ApertureProperty,next,HandoffBehavior.SnapshotAndReplace);
            old?.Controller?.Remove();
        }

        private static readonly Brush nightCap=Appearance.Gradient(90,(0,"#FFFFFF"),(.6,"#F5F5F5"),(1,"#E3E3E4"));
        private static readonly Pen nightShadow=MapPaint.Outline(MapPaint.Brush("#44000000"),1.1);
        private static readonly Brush shell=Appearance.Gradient(85,(0,"#F0FFFFFF"),(.15,"#A4FFFFFF"),
            (.42,"#82F3F9FF"),(.66,"#50C1E2FF"),(.89,"#9EDCF1FF"),(1,"#F4FFFFFF"));
        private static readonly Brush drop=Appearance.Gradient(90,(0,"#000F2449"),(.65,"#1D15385B"),(1,"#48122B4C"));
        private static readonly Pen bevel=MakeBevel();
        private static Pen MakeBevel()
        {
            var ramp=new LinearGradientBrush{StartPoint=new Point(0,0),EndPoint=new Point(1,1)};
            void Line(double t,string color)=>ramp.GradientStops.Add(new GradientStop(MapPaint.Brush(color).Color,t));
            Line(0,"#FFFFFFFF");Line(.19,"#FEFFFFFF");Line(.36,"#897FA3C3");Line(.5,"#3AA6BED6");
            Line(.73,"#4D5D799A");Line(.845,"#A3DAFAFF");Line(1,"#FFFFFFFF");
            var pen=new Pen(ramp,1.01);
            pen.Freeze();
            return pen;
        }
        private static readonly Brush shine=MakeLight(),reflection=Reflection();
        private static Brush Reflection()
        {
            var brush=new RadialGradientBrush(MapPaint.Brush("#B4FFFFFF").Color,Color.FromArgb(0,227,248,255));
            brush.Freeze();
            return brush;
        }
        private static Brush MakeLight()
        {
            var spot=new Point(.30,.09);
            var light=new RadialGradientBrush(Colors.White,Color.FromArgb(0,255,255,255)){
                Center=spot,GradientOrigin=spot,RadiusX=.51,RadiusY=.30};
            light.GradientStops.Add(new GradientStop(Color.FromArgb(156,252,255,255),.41));
            light.Freeze();
            return light;
        }

        internal static void Draw(DrawingContext dc,Rect r,bool pressed,bool slider,Brush ring=null)
        {
            double radius=Math.Min(r.Height,r.Width)*.5;
            if(radius<1)return;
            var shadow=r;
            shadow.Offset(0,pressed?.52:1.06);
            shadow.Inflate(.43,.43);
            if(Desk.Dark && !pressed)
            {
                // 待机时用清晰的浅色手柄，拖动或切换时再显出透镜的折射。
                dc.DrawRoundedRectangle(null,nightShadow,shadow,radius+.43,radius+.43);
                dc.DrawRoundedRectangle(nightCap,null,r,radius,radius);
                if(slider && ring==Desk.FocusEdge)
                {
                    var cue=r;cue.Inflate(2,2);
                    dc.DrawRoundedRectangle(null,MapPaint.Outline(ring,1.35),cue,radius+2,radius+2);
                }
                return;
            }
            dc.DrawRoundedRectangle(null,MapPaint.Outline(drop,1.3),shadow,radius+.43,radius+.43);
            if(slider)
            {
                // 透镜内的蓝色轨道从左端逐渐变宽，焦点接近把手底部。
                var c=new Point(r.Left+.37*r.Width,r.Top+r.Height*.52);
                dc.PushClip(new RectangleGeometry(r,radius,radius));
                dc.DrawRoundedRectangle(Desk.Focus,null,new Rect(r.Left-.6,c.Y-r.Height*.16,
                    r.Width*.55,r.Height*.32),r.Height*.15,r.Height*.15);
                GlassArt.Glow(dc,c,radius*.78,Desk.Focus.Color,185);
                dc.Pop();
            }
            else dc.DrawRoundedRectangle(MapPaint.Brush(pressed?"#57FFFFFF":"#AFFFFFFF"),null,r,radius,radius);
            if(ring!=null)dc.DrawRoundedRectangle(null,MapPaint.Outline(ring,pressed?1.7:.8),r,radius,radius);
            dc.PushOpacity(pressed?.66:.92);
            dc.DrawRoundedRectangle(shell,null,r,radius,radius);
            dc.Pop();
            dc.DrawRoundedRectangle(shine,bevel,r,radius,radius);
            var glint=new Rect(r.Left+r.Width*.54,r.Top+r.Height*.78,r.Width*.28,r.Height*.10);
            var point=new Point(glint.X+glint.Width*.5,glint.Y);
            dc.DrawEllipse(reflection,
                null,point,glint.Width*.64,glint.Height*.76);
        }

        protected override void OnRender(DrawingContext dc)
        {
            double r=Math.Min(ActualHeight,ActualWidth)*.5;
            if(r<5)return;
            var box=new Rect(new Point(),RenderSize);
            if(GlassArt.Active)
            {
                // 放大的是绘制边界。原生 Thumb 仍按轨道的实际位置取值，反向时不用等待动画。
                double flow=(double)GetValue(SpeedProperty)*Aperture;
                box.Inflate(-2.3+9.4*Aperture+3.6*Math.Abs(flow),-2.3+3.2*Aperture-1.3*Math.Abs(flow));
                box.Offset(-flow*1.7,0);
                Draw(dc,box,Held || Aperture>.3,true,Ring);
            }
            else
            {
                box.Inflate(Held?-1.4:-2.6,Held?-2:-2.6);
                var color=SystemParameters.HighContrast?SystemColors.WindowTextBrush:Brushes.White;
                dc.DrawRoundedRectangle(color,MapPaint.Outline(Ring??Desk.Line,Held?2:1),box,r,r);
            }
        }
    }
}
