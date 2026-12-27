using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace SpaceManager
{
    // 一次滚轮脉冲。相同方向保留速度，反向从当前可见行起步，终点速度为零。
    internal readonly struct WheelStep
    {
        internal readonly double Start, Target, Duration;
        private readonly double slope;
        internal WheelStep(double start,double target,double velocity,bool continuing)
        {
            Start=start;
            Target=target;
            double d=target-start;
            Duration=Math.Min(186,105+Math.Sqrt(Math.Abs(d))*4);
            slope=continuing && Math.Abs(d)>.001 ? Math.Max(.6,Math.Min(2.7,velocity*Duration/d)) : 2.25;
        }
        internal double At(double ms)
        {
            if(ms<=0)return Start;
            if(ms>=Duration)return Target;
            double t=ms/Duration;
            return Start+(Target-Start)*t*(slope+t*(3-2*slope+t*(slope-2)));
        }
        internal double Velocity(double ms)
        {
            if(ms>=Duration)return 0;
            double t=Math.Max(0,ms/Duration);
            return (Target-Start)/Duration*(slope+t*(6-4*slope+t*(3*slope-6)));
        }
        internal static double Delta(int ticks,int lines,double viewport) =>
            -ticks/120d*(lines<0 ? Math.Max(1,viewport*.9) : 16d*lines);
    }

    // 每个主窗口只有一条正在运行的滚动曲线。滚动偏移仍由原来的像素视口管理，
    // 所以预取、虚拟列表和滚动条看到的始终是实际位置。
    internal sealed class WheelMotion
    {
        private readonly MainWindow owner;
        private readonly Stopwatch timer=new Stopwatch();
        private ScrollViewer target;
        private WheelStep step;
        private double sent,scale;
        internal bool Playing=>target!=null;
        internal double Destination=>step.Target;

        internal WheelMotion(MainWindow host)
        {
            owner=host;
            host.PreviewKeyDown+=(s,e)=>Stop();
            host.PreviewMouseDown+=(s,e)=>Stop();
            host.PreviewTouchDown+=(s,e)=>Stop();
            host.Deactivated+=(s,e)=>Stop();
            host.Closed+=(s,e)=>Stop();
        }

        internal static void Attach(Control scope)=>scope.PreviewMouseWheel+=OnWheel;
        private static void OnWheel(object sender,MouseWheelEventArgs e)
        {
            if(e.Handled || e.Delta==0 || Keyboard.Modifiers!=ModifierKeys.None || Mouse.Captured!=null)return;
            var source=e.OriginalSource as DependencyObject;
            var scroll=Ui.Parent<ScrollViewer>(source);
            if(scroll==null || Ui.Parent<Slider>(source)!=null || Ui.Parent<TextBoxBase>(source)!=null ||
                Ui.Parent<ComboBox>(source)!=null)return;
            if(sender is ListBox list)
            {
                if(scroll.TemplatedParent!=list || VirtualizingPanel.GetScrollUnit(list)!=ScrollUnit.Pixel)return;
            }
            else if(sender!=scroll)return;
            if(Window.GetWindow(scroll) is MainWindow win && win.Wheel.Move(scroll,e.Delta,SystemParameters.WheelScrollLines))
                e.Handled=true;
        }

        internal bool Move(ScrollViewer scroll,int ticks,int lines)
        {
            if(ticks==0 || lines==0 || scroll==null || !scroll.IsVisible || scroll.ScrollableHeight<=0 ||
                scroll.ViewportHeight<1 || !owner.MotionEnabled || Window.GetWindow(scroll)!=owner)return false;
            double current=scroll.VerticalOffset;
            double change=WheelStep.Delta(ticks,lines,scroll.ViewportHeight);
            bool keep=target==scroll && (step.Target-current)*change>0;
            double goal=Math.Max(0,Math.Min(scroll.ScrollableHeight,(keep?step.Target:current)+change));
            if(Math.Abs(current-goal)<.01){Stop();return false;}
            if(keep && goal==step.Target)return true;
            double speed=keep ? step.Velocity(timer.Elapsed.TotalMilliseconds) : 0;
            if(target!=scroll)
            {
                Stop();
                target=scroll;
                target.Unloaded+=Leave;
                target.IsVisibleChanged+=Visibility;
                target.ScrollChanged+=Changed;
                target.SizeChanged+=Resized;
                CompositionTarget.Rendering+=Frame;
            }
            scale=VisualTreeHelper.GetDpi(scroll).DpiScaleY;
            sent=current;
            step=new WheelStep(current,goal,speed,keep);
            timer.Restart();
            return true;
        }

        private void Leave(object sender,RoutedEventArgs e)=>Stop();
        private void Resized(object sender,SizeChangedEventArgs e)=>Stop();
        private void Visibility(object sender,DependencyPropertyChangedEventArgs e){if(!(bool)e.NewValue)Stop();}
        private void Changed(object sender,ScrollChangedEventArgs e)
        {
            if(e.OriginalSource!=target)return;
            // 外部定位、查找或重排优先，绝不让未结束的滚动把内容带回去。
            if(e.ViewportHeightChange!=0 || e.VerticalChange!=0 && Math.Abs(e.VerticalOffset-sent)>1.1)Stop();
        }
        private void Frame(object sender,EventArgs e)
        {
            if(target==null || !target.IsVisible){Stop();return;}
            double ms=timer.Elapsed.TotalMilliseconds;
            bool finish=ms>=step.Duration;
            double next=finish?step.Target:Math.Round(step.At(ms)*scale)/scale;
            next=Math.Max(0,Math.Min(target.ScrollableHeight,next));
            if(next!=sent)target.ScrollToVerticalOffset(sent=next);
            if(finish)Stop();
        }
        internal void Cancel(ScrollViewer scroll)
        {
            if(target==scroll)Stop();
        }
        internal void Stop()
        {
            if(target==null)return;
            CompositionTarget.Rendering-=Frame;
            target.Unloaded-=Leave;
            target.IsVisibleChanged-=Visibility;
            target.ScrollChanged-=Changed;
            target.SizeChanged-=Resized;
            target=null;
            timer.Stop();
        }
    }
}
