using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SpaceManager
{
    // PART_Indicator 的宽度由原生 ProgressBar 计算。只在未知总量时平移一段色条，
    // 确定进度和关闭动效时不挂计时器，折叠、取消或换肤时立即撤销动画。
    public sealed class ProgressBeam : FrameworkElement
    {
        public static readonly DependencyProperty FillProperty=System.Windows.Shapes.Shape.FillProperty.AddOwner(
            typeof(ProgressBeam),new FrameworkPropertyMetadata(Brushes.Transparent,FrameworkPropertyMetadataOptions.AffectsRender));
        public Brush Fill
        {
            get => (Brush)GetValue(FillProperty);
            set => SetValue(FillProperty,value);
        }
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
        private double Length => Math.Min(ActualWidth*.55, Math.Max(32,ActualWidth*.32));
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
                    TimeSpan.FromSeconds(1.45)){RepeatBehavior=RepeatBehavior.Forever,AutoReverse=true,
                    EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut}});
            }
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w=ActualWidth, mid=ActualHeight*.5;
            if(w<=0 || mid<=0)return;
            double len=IsIndeterminate?Length:w, left=(w-len)*.5;
            if(IsIndeterminate)
            {
                // 保持整段在轨道内。数值增加一位或窗口缩放时仍沿用原来的时钟。
                double distance=left;
                dc.PushTransform(new ScaleTransform(distance,1));
                dc.PushTransform(travel);
                dc.PushTransform(new ScaleTransform(1/distance,1));
            }
            if(!IsEnabled)dc.PushOpacity(.48);
            dc.DrawRoundedRectangle(Fill,null,new Rect(left,mid-2,len,4),2,2);
            if(!IsEnabled)dc.Pop();
            if(IsIndeterminate){dc.Pop();dc.Pop();dc.Pop();}
        }
    }
}
