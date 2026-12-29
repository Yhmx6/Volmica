using System;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SpaceManager
{
    internal static class LiquidMotion
    {
        // 从当前画面接续，一次过冲、一次收束。时钟可被后续按压、反向和无动效模式取代。
        internal static AnimationClock Spring(double from,double to,double duration,double bounce=.12)
        {
            var motion=new DoubleAnimationUsingKeyFrames();
            double delta=to-from;
            void Stop(double t,double amount) => motion.KeyFrames.Add(new LinearDoubleKeyFrame(from+delta*amount,
                KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(duration*t))));
            Stop(0,0); Stop(.08,.17); Stop(.19,.54); Stop(.31,.88);
            Stop(.43,1+bounce*.82); Stop(.49,1+bounce); Stop(.57,1+bounce*.79);
            Stop(.72,1); Stop(.83,1-bounce*.16); Stop(1,1);
            return motion.CreateClock();
        }
    }

    // 单个变换只作用于按钮内容，不占用方块跨行、切盘和拖动使用的 RenderTransform。
    internal sealed class PressFeedback
    {
        private readonly FrameworkElement face;
        private readonly bool tile;
        private MainWindow host;
        private AnimationClock clock;
        internal readonly ScaleTransform Scale=new ScaleTransform();
        private ButtonBase button;
        private Point origin;
        private TranslateTransform shift;
        private TransformGroup surface;
        private MatrixTransform stretch;
        internal PressFeedback(FrameworkElement element,bool square)
        {
            face=element;
            tile=square;
            face.IsVisibleChanged+=(s,e)=>{if(!face.IsVisible)Reset();};
            face.Unloaded+=(s,e)=>Reset();
            face.IsEnabledChanged+=(s,e)=>{if(!face.IsEnabled)Reset();};
        }
        private void Stop()
        {
            var old=clock;clock=null;
            if(old==null)return;
            Scale.ApplyAnimationClock(ScaleTransform.ScaleXProperty,null);
            Scale.ApplyAnimationClock(ScaleTransform.ScaleYProperty,null);
            old.Controller?.Remove();
        }
        private void Drag(object sender, MouseEventArgs args)
        {
            if(button?.IsPressed==true && args.LeftButton==MouseButtonState.Pressed)
                Pull(args.GetPosition(button)-origin);
        }

        // 指针按下的原点属于外层按钮，变形只发生在内层。拉伸有上限，移出仍按原命中框取消。
        internal void Pull(Vector delta)
        {
            if(tile || host?.GlassMotion!=true || delta.LengthSquared<.01 && shift==null)return;
            if(surface==null)
            {
                shift=new TranslateTransform();
                stretch=new MatrixTransform();
                surface=new TransformGroup();
                surface.Children.Add(Scale);
                surface.Children.Add(stretch);
                surface.Children.Add(shift);
                shift.Changed+=(s,e)=>
                {
                    double x=shift.X, y=shift.Y;
                    var m=Matrix.Identity;
                    m.ScaleAt(1+.011*Math.Abs(x)-.004*Math.Abs(y),1+.012*Math.Abs(y)-.004*Math.Abs(x),
                        face.ActualWidth*.5,face.ActualHeight*.5);
                    stretch.Matrix=m;
                };
            }
            face.RenderTransform=surface;
            shift.X=4.2*Math.Tanh(delta.X/32);
            shift.Y=2.8*Math.Tanh(delta.Y/21);
        }

        private void EndPull(bool animate)
        {
            if(button!=null)button.PreviewMouseMove-=Drag;
            button=null;
            if(shift==null)return;
            void Return(DependencyProperty axis,double value)
            {
                shift.BeginAnimation(axis,animate && Math.Abs(value)>.01
                    ? new DoubleAnimation(value,0,TimeSpan.FromMilliseconds(197))
                        {EasingFunction=new BackEase{Amplitude=.55,EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop}
                    : null);
                shift.SetValue(axis,0d);
            }
            Return(TranslateTransform.XProperty,shift.X);
            Return(TranslateTransform.YProperty,shift.Y);
        }

        private void Reset()
        {
            EndPull(false);
            Stop();
            Scale.ScaleX=Scale.ScaleY=1;
            if(host!=null)host.ResetToolbar-=Reset;
            host=null;
            if(!tile && (face.RenderTransform==Scale || face.RenderTransform==surface))face.ClearValue(UIElement.RenderTransformProperty);
        }
        internal void Aim(bool over,bool pressed)
        {
            if(!face.IsVisible || !face.IsEnabled || Window.GetWindow(face) is not MainWindow win || !win.MotionEnabled)
            {Reset();return;}
            if(!tile && face.RenderTransform!=Scale && face.RenderTransform!=surface &&
                face.ReadLocalValue(UIElement.RenderTransformProperty)!=DependencyProperty.UnsetValue)return;
            if(host==null){host=win;host.ResetToolbar+=Reset;}
            double from=Scale.ScaleX;
            double swell=Math.Min(.056,7/Math.Max(1,face.ActualWidth));
            double to=pressed?(tile?.985:win.GlassMotion?1+swell:.975):over && tile?1.005:1;
            Stop();
            Scale.CenterX=face.ActualWidth*.5;
            Scale.CenterY=face.ActualHeight*.5;
            Scale.ScaleX=Scale.ScaleY=from;
            if(tile)face.InvalidateVisual();
            else
            {
                face.RenderTransform=(Transform)surface??Scale;
                EndPull(!pressed);
                if(pressed && win.GlassMotion && !win.IsTest && Ui.Parent<ButtonBase>(face) is ButtonBase parent)
                {
                    button=parent;
                    origin=Mouse.GetPosition(parent);
                    button.PreviewMouseMove+=Drag;
                }
            }
            var next=clock=win.GlassMotion
                ? LiquidMotion.Spring(from,to,pressed?138:225,pressed?.055:.17)
                : new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(pressed?74:138))
                    {EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}}.CreateClock();
            next.Completed+=(s,e)=>
            {
                if(clock!=next)return;
                if(to==1){Reset();return;}
                Scale.ScaleX=Scale.ScaleY=to;
                Stop();
            };
            Scale.ApplyAnimationClock(ScaleTransform.ScaleXProperty,next);
            Scale.ApplyAnimationClock(ScaleTransform.ScaleYProperty,next);
        }
    }
}
