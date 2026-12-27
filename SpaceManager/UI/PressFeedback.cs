using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SpaceManager
{
    // 单个变换只作用于按钮内容，不占用方块跨行、切盘和拖动使用的 RenderTransform。
    internal sealed class PressFeedback
    {
        private readonly FrameworkElement face;
        private readonly bool tile;
        private MainWindow host;
        private AnimationClock clock;
        internal readonly ScaleTransform Scale=new ScaleTransform();
        internal PressFeedback(FrameworkElement element,bool square)
        {
            face=element;
            tile=square;
            face.IsVisibleChanged+=(s,e)=>{if(!face.IsVisible)Reset();};
            face.Unloaded+=(s,e)=>Reset();
        }
        private void Stop()
        {
            var old=clock;clock=null;
            if(old==null)return;
            Scale.ApplyAnimationClock(ScaleTransform.ScaleXProperty,null);
            Scale.ApplyAnimationClock(ScaleTransform.ScaleYProperty,null);
            old.Controller?.Remove();
        }
        private void Reset()
        {
            Stop();
            Scale.ScaleX=Scale.ScaleY=1;
            if(host!=null)host.ResetToolbar-=Reset;
            host=null;
            if(!tile && face.RenderTransform==Scale)face.ClearValue(UIElement.RenderTransformProperty);
        }
        internal void Aim(bool over,bool pressed)
        {
            if(!face.IsVisible || !face.IsEnabled || Window.GetWindow(face) is not MainWindow win || !win.MotionEnabled)
            {Reset();return;}
            if(!tile && face.RenderTransform!=Scale && face.ReadLocalValue(UIElement.RenderTransformProperty)!=DependencyProperty.UnsetValue)return;
            if(host==null){host=win;host.ResetToolbar+=Reset;}
            double from=Scale.ScaleX;
            double to=pressed?(tile?.985:.975):over && tile?1.005:1;
            Stop();
            Scale.CenterX=face.ActualWidth*.5;
            Scale.CenterY=face.ActualHeight*.5;
            Scale.ScaleX=Scale.ScaleY=from;
            if(!tile)face.RenderTransform=Scale;
            else face.InvalidateVisual();
            var move=new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(pressed?74:138))
                {EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}};
            var next=clock=move.CreateClock();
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
