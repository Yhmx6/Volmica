using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SpaceManager
{
    // 共享选中底色只画在内容下方。页面、盘签和键盘焦点仍由原控件管理。
    public sealed class SelectionRail : Grid
    {
        private readonly RectangleGeometry pill = new RectangleGeometry();
        private FrameworkElement target;
        private bool changing;
        private Rect destination = Rect.Empty;
        private AnimationClock slide;
        private double driveTime;

        internal bool Moving => slide != null;
        internal Rect Destination => destination;

        public SelectionRail()
        {
            Unloaded += (s, e) => Finish();
            IsVisibleChanged += (s, e) =>
            {
                if (!IsVisible) Finish();
                else InvalidateArrange();
            };
        }

        internal void Select(FrameworkElement button,double driveDuration=0)
        {
            if (target == button) return;
            driveTime=driveDuration;
            // 换组时 UniformGrid 可以晚于父级完成布局。等目标有实际尺寸再取坐标。
            if (target != null) target.SizeChanged -= TargetResized;
            changing = IsVisible;
            target = button;
            if (target != null) target.SizeChanged += TargetResized;
            InvalidateArrange();
        }

        private void TargetResized(object sender, SizeChangedEventArgs e) => InvalidateArrange();

        internal void Finish()
        {
            var prior = slide;
            slide = null;
            pill.Rect = destination;
            pill.ApplyAnimationClock(RectangleGeometry.RectProperty, null);
            prior?.Controller?.Remove();
        }

        internal void Refresh()
        {
            changing = false;
            Finish();
            InvalidateVisual();
        }

        protected override Size ArrangeOverride(Size size)
        {
            var result = base.ArrangeOverride(size);
            Rect next = Rect.Empty;
            if (target != null && IsVisible && target.IsVisible && IsAncestorOf(target))
            {
                if (target.ActualWidth < 2 || target.ActualHeight < 2) return result;
                var point = target.TranslatePoint(new Point(), this);
                next = new Rect(point, target.RenderSize);
                next.Inflate(-.65, -.55);
            }
            bool move = changing;
            changing = false;
            if (next == destination) return result;

            var start = pill.Rect;
            Finish();
            destination = next;
            if (move && !next.IsEmpty && !start.IsEmpty && Window.GetWindow(this) is MainWindow window && window.SelectorMotion)
            {
                // 从当前插值继续，连按时不跳回第一格。动画只改变绘制几何，不移动文字与命中框。
                pill.Rect = start;
                bool disk = driveTime > 0;
                var animation = new RectAnimation(start, next, TimeSpan.FromMilliseconds(disk ? driveTime : 182))
                {
                    EasingFunction = disk ? DriveSlide.Ease : new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                var clock = slide = animation.CreateClock();
                clock.Completed += (s, e) => { if (slide == clock) Finish(); };
                pill.ApplyAnimationClock(RectangleGeometry.RectProperty, clock);
            }
            else pill.Rect=next;
            return result;
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            pill.RadiusX = pill.RadiusY = ((CornerRadius)FindResource("RailInset")).TopLeft;
            // 画刷和反光边共用可动几何。把 Rect 值传给静态面板会在上一次渲染处留下空壳。
            dc.DrawGeometry((Brush)FindResource("NavSelected"), MapPaint.Outline((Brush)FindResource("NavEdge")), pill);
        }
    }
}
