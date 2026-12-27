using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    // PART_Indicator 的宽度由原生 ProgressBar 计算。只在未知总量时平移一束光，
    // 确定进度和关闭动效时不挂计时器，折叠、取消或换肤时立即撤销动画。
    public sealed class ProgressBeam : FrameworkElement
    {
        public static readonly DependencyProperty IsIndeterminateProperty =
            DependencyProperty.Register(nameof(IsIndeterminate),typeof(bool),typeof(ProgressBeam),
                new FrameworkPropertyMetadata(false,(d,e)=>((ProgressBeam)d).Refresh()));
        public bool IsIndeterminate
        {
            get => (bool)GetValue(IsIndeterminateProperty);
            set => SetValue(IsIndeterminateProperty,value);
        }

        private readonly TranslateTransform travel = new TranslateTransform();
        internal bool Moving => travel.HasAnimatedProperties;

        public ProgressBeam()
        {
            IsVisibleChanged += (s,e)=>Refresh();
            IsEnabledChanged += (s,e)=>Refresh();
            SizeChanged += (s,e)=>
            {
                if(IsIndeterminate && (e.PreviousSize.Width==0 || e.NewSize.Width==0))Refresh();
            };
            Unloaded += (s,e)=>Stop();
        }
        private double Length => Math.Min(ActualWidth, Math.Max(54,ActualWidth*.32));
        private void Stop()
        {
            if(Moving)travel.BeginAnimation(TranslateTransform.XProperty,null);
        }
        internal void Refresh()
        {
            Stop();
            if(IsIndeterminate && IsEnabled && IsVisible && ActualWidth>0 &&
               Window.GetWindow(this) is MainWindow window && window.GlassMotion)
            {
                travel.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(-1,1,
                    TimeSpan.FromSeconds(1.74)){RepeatBehavior=RepeatBehavior.Forever});
            }
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w=ActualWidth, mid=ActualHeight*.5;
            if(w<=0 || mid<=0)return;
            bool dark=Desk.Dark;
            string blue=dark?"#427FFF":"#1457E4", cyan=dark?"#43DFFF":"#0089C0", green=dark?"#59FFD7":"#007F76";
            double len=IsIndeterminate?Length:w, left=(w-len)*.5;
            var ink=IsIndeterminate?
                Appearance.Gradient(0,(0,dark?"#00427FFF":"#001457E4"),(.26,blue),(.58,cyan),(.76,green),
                    (1,dark?"#0059FFD7":"#00007F76")):
                Appearance.Gradient(0,(0,blue),(.62,cyan),(1,green));
            if(IsIndeterminate)
            {
                // 用相对位移保持同一时钟。数量增加一位、描述换行或窗口缩放都不会把光带送回起点。
                double distance=(w+len*.82)*.5;
                dc.PushTransform(new ScaleTransform(distance,1));
                dc.PushTransform(travel);
                dc.PushTransform(new ScaleTransform(1/distance,1));
            }
            if(!IsEnabled)dc.PushOpacity(.43);
            void Line(double height,double alpha)
            {
                dc.PushOpacity(alpha);
                dc.DrawRoundedRectangle(ink,null,new Rect(left,mid-height*.5,len,height),height*.5,height*.5);
                dc.Pop();
            }
            Line(11,.07);
            Line(7,.18);
            Line(4,1);
            if(IsEnabled && len>6)
            {
                var tip=new Point(IsIndeterminate?left+len*.69:w-2,mid);
                GlassArt.Glow(dc,tip,mid,Brush(green).Color,160);
                dc.DrawEllipse(dark?Brushes.White:Brush("#E5FFFF"),Outline(Brush(green),1),tip,2.1,2.1);
            }
            if(!IsEnabled)dc.Pop();
            if(IsIndeterminate){dc.Pop();dc.Pop();dc.Pop();}
        }
    }
}
