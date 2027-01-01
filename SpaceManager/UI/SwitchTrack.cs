using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SpaceManager
{
    // 外层保留 CheckBox 的焦点、键盘和自动化行为，轨道只负责绘制。
    public sealed class SwitchTrack : FrameworkElement
    {
        public static readonly DependencyProperty OnProperty = DependencyProperty.Register(
            nameof(On), typeof(bool?), typeof(SwitchTrack), new FrameworkPropertyMetadata(false, Changed));
        public static readonly DependencyProperty PressedProperty = DependencyProperty.Register(
            nameof(Pressed), typeof(bool), typeof(SwitchTrack),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
        private static readonly DependencyProperty PositionProperty = DependencyProperty.Register(
            "Position", typeof(double), typeof(SwitchTrack),
            new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
        private static readonly DependencyProperty TintProperty = DependencyProperty.Register(
            "Tint", typeof(Brush), typeof(SwitchTrack),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public bool? On { get => (bool?)GetValue(OnProperty); set => SetValue(OnProperty, value); }
        public bool Pressed { get => (bool)GetValue(PressedProperty); set => SetValue(PressedProperty, value); }

        public SwitchTrack()
        {
            IsHitTestVisible = false;
            Width = 43;
            Height = 25;
            SetResourceReference(TintProperty, "SwitchOn");
            Unloaded += (s, e) => Settle();
            IsVisibleChanged+=(s,e)=>{if(!IsVisible)Settle();};
        }

        private AnimationClock motion;
        private MainWindow owner;
        internal void Settle()
        {
            if(owner!=null)owner.ResetToolbar-=Settle;
            owner=null;
            var previous=motion;
            motion=null;
            SetValue(PositionProperty,On==true ? 1d : 0d);
            ApplyAnimationClock(PositionProperty,null);
            previous?.Controller?.Remove();
        }
        internal double Position => (double)GetValue(PositionProperty);

        private static void Changed(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var view = (SwitchTrack)d;
            double from = view.Position, to = view.On == true ? 1 : 0;
            if (Math.Abs(from - to) < .01 || !view.IsVisible || !view.IsLoaded ||
                Window.GetWindow(view) is not MainWindow host || !host.MotionEnabled)
            {
                view.Settle();
                return;
            }
            // 第一帧合成之前也保持当前位置。中途反向时不先提交旧终点或新终点。
            if(view.owner==null){view.owner=host;host.ResetToolbar+=view.Settle;}
            var previous=view.motion;
            view.SetValue(PositionProperty,from);
            var move = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(86+83*Math.Abs(to-from)))
            {
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            var next=view.motion=host.GlassMotion
                ? LiquidMotion.Spring(from,to,130+100*Math.Abs(to-from),.052)
                : move.CreateClock();
            next.Completed+=(s,args)=>{if(view.motion==next)view.Settle();};
            view.ApplyAnimationClock(PositionProperty,next,HandoffBehavior.SnapshotAndReplace);
            previous?.Controller?.Remove();
        }

        protected override void OnRender(DrawingContext dc)
        {
            bool contrast = SystemParameters.HighContrast;
            double t = Math.Max(0,Math.Min(1,Position));
            var track = new Rect(0, 0, ActualWidth, ActualHeight);
            double r = track.Height * .5;
            var off = contrast ? SystemColors.WindowBrush : MapPaint.Brush(Desk.Dark ? "#606062" : "#BABDC5");
            var on = contrast ? SystemColors.HighlightBrush : (Brush)GetValue(TintProperty) ?? Desk.Focus;
            var knob = contrast ? On == true ? SystemColors.HighlightTextBrush : SystemColors.WindowTextBrush : Brushes.White;
            var border = contrast ? MapPaint.Outline(SystemColors.WindowTextBrush, 1) : null;
            dc.DrawRoundedRectangle(off, border, track, r, r);
            if (t > 0)
            {
                dc.PushOpacity(t);
                dc.DrawRoundedRectangle(on, border, track, r, r);
                dc.Pop();
            }
            double opening=GlassArt.Active?Math.Max(Pressed?1:0,Math.Sin(Math.PI*t)):0;
            double height = track.Height - 5 + 2.8*opening, width = height + (GlassArt.Active?4.5*opening:Pressed?4:0);
            var cap = new Rect(2.5 + Position * (track.Width - width - 5), (track.Height-height)/2, width, height);
            if(GlassArt.Active)
            {
                if(!Desk.Dark || Pressed)
                    LiquidFace.Draw(dc,new Rect(.5,.5,track.Width-1,track.Height-1),r,false,Pressed);
                GlassKnob.Draw(dc,cap,opening>.16,false);
                return;
            }
            if (!contrast)
            {
                var shadow = cap;
                shadow.Offset(0, 1.1);
                dc.DrawRoundedRectangle(MapPaint.Brush("#26000000"), null, shadow, r, r);
            }
            dc.DrawRoundedRectangle(knob, null, cap, r, r);
        }
    }
}
