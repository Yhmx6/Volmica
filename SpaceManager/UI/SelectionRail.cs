using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Linq;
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
        internal Rect Current => pill.Rect;
        internal Func<Point, MapButton> DiskAt;
        private Point? press;
        private bool tracking;
        private double grab;

        public bool Options { get; set; }
        internal static SelectionRail Group(Panel strip) => new SelectionRail { Options = true, Children = { strip } };
        private MainWindow owner;

        public SelectionRail()
        {
            Loaded += (s, e) =>
            {
                if (!Options || Children.Count != 1 || Children[0] is not Panel strip) return;
                // 单选按钮仍负责选中、焦点与命令。首次显示直接落位，之后只移动共用的玻璃。
                Select(strip.Children.OfType<RadioButton>().FirstOrDefault(b => b.IsChecked == true));
                changing = false;
                owner = Window.GetWindow(this) as MainWindow;
                if (owner != null) owner.ResetToolbar += Refresh;
            };
            AddHandler(RadioButton.CheckedEvent, new RoutedEventHandler((s, e) =>
            {
                if (Options && e.OriginalSource is RadioButton option) Select(option);
            }), true);
            Unloaded += (s, e) =>
            {
                if (owner != null) owner.ResetToolbar -= Refresh;
                owner = null;
                Finish();
            };
            IsEnabledChanged += (s, e) => { if (!IsEnabled) Finish(); };
            LostMouseCapture += (s, e) =>
            {
                if (e.OriginalSource == this && tracking) EndTrack(null);
            };
            PreviewKeyDown += (s, e) =>
            {
                if (tracking && e.Key == Key.Escape) { EndTrack(null); e.Handled = true; }
            };
            IsVisibleChanged += (s, e) =>
            {
                if (!IsVisible) Finish();
                else
                {
                    InvalidateArrange();
                    // 切页后尺寸不一定变化。重新绘制缓存页的选中底色，避免只剩字色。
                    if(Options)InvalidateVisual();
                }
            };
        }

        // 只允许从选中的磁盘按下后横拖。单击、右键、键盘和拖入文件仍交给原按钮。
        protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnPreviewMouseLeftButtonDown(e);
            press = null;
            if (DiskAt == null || destination.IsEmpty || e.Handled || e.ClickCount != 1 ||
                Window.GetWindow(this) is not MainWindow host || !host.GlassMotion) return;
            var p = e.GetPosition(this);
            if (target != null && DiskAt(p) == target) press = p;
        }

        protected override void OnPreviewMouseMove(MouseEventArgs e)
        {
            base.OnPreviewMouseMove(e);
            if (!press.HasValue) return;
            if (e.LeftButton != MouseButtonState.Pressed) { EndTrack(null); return; }
            var p = e.GetPosition(this);
            if (!tracking)
            {
                if (Math.Abs(p.X - press.Value.X) < SystemParameters.MinimumHorizontalDragDistance) return;
                if (target?.IsMouseCaptured != true || !CaptureMouse()) { press = null; return; }
                var down = press.Value;
                var start = pill.Rect;
                StopSlide();
                tracking = true;
                grab = down.X - (start.Left + start.Width / 2);
            }
            Follow(p.X - grab);
            e.Handled = true;
        }

        internal void Follow(double center)
        {
            double w = Math.Min(ActualWidth, destination.Width + 5);
            double left = Math.Max(0, Math.Min(ActualWidth - w, center - w / 2));
            pill.Rect = new Rect(left, destination.Y, w, destination.Height);
        }

        protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnPreviewMouseLeftButtonUp(e);
            if (tracking) { EndTrack(DiskAt(e.GetPosition(this))); e.Handled = true; }
            press = null;
        }

        private void EndTrack(MapButton selected)
        {
            press = null;
            if (!tracking) return;
            tracking = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
            if (selected != null && selected != target && selected.IsVisible && selected.IsEnabled)
                selected.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            // 原地释放、移出和取消都从当前位置收回，目标变更由下一次布局接手。
            if (!changing) SlideFrom(pill.Rect, 185);
        }

        internal void Select(FrameworkElement button,double driveDuration=0)
        {
            if (target == button) return;
            if (tracking) Finish();
            driveTime=driveDuration;
            // 换组时 UniformGrid 可以晚于父级完成布局。等目标有实际尺寸再取坐标。
            if (target != null) target.SizeChanged -= TargetResized;
            changing = IsVisible;
            target = button;
            if (target != null) target.SizeChanged += TargetResized;
            // 目标改变时重新提交一次几何。等尺寸切换只触发布局时，离屏绘制可能沿用上一项。
            InvalidateVisual();
        }

        private void TargetResized(object sender, SizeChangedEventArgs e) => InvalidateVisual();

        internal void Finish()
        {
            tracking = false;
            press = null;
            if (IsMouseCaptured) ReleaseMouseCapture();
            StopSlide();
            pill.Rect = destination;
        }

        private void StopSlide()
        {
            var prior = slide;
            slide = null;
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
                SlideFrom(start, driveTime > 0 ? driveTime : 232);
            }
            else pill.Rect=next;
            return result;
        }

        private void SlideFrom(Rect start, double duration)
        {
            StopSlide();
            if (start.IsEmpty || destination.IsEmpty || start == destination ||
                Window.GetWindow(this) is not MainWindow host || !host.SelectorMotion)
            {
                pill.Rect = destination;
                return;
            }
            pill.Rect = start;
            var travel = new RectAnimationUsingKeyFrames();
            const int frames = 21;
            for (int i = 0; i <= frames; i++)
            {
                double t = (double)i / frames;
                var pose = Lens(start, destination, t, ActualWidth, host.GlassMotion, ActualHeight);
                travel.KeyFrames.Add(new LinearRectKeyFrame(pose, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(t * duration))));
            }
            var clock = slide = travel.CreateClock();
            clock.Completed += (s, e) =>
            {
                if (slide != clock) return;
                Finish();
                InvalidateVisual();
            };
            pill.ApplyAnimationClock(RectangleGeometry.RectProperty, clock);
        }

        // 先拉长迎向目标的一侧，尾部稍晚归位。中途反向以当前可见几何为起点。
        internal static Rect Lens(Rect from, Rect to, double t, double width, bool glass, double height = double.PositiveInfinity)
        {
            if (t <= 0) return from;
            if (t >= 1) return to;
            double k = t * t * (3 - 2 * t);
            double w = from.Width + (to.Width - from.Width) * k;
            double h = from.Height + (to.Height - from.Height) * k;
            double x = from.Left + (to.Left - from.Left) * k + w / 2;
            double y = from.Top + (to.Top - from.Top) * k + h / 2;
            if (glass)
            {
                double dx = to.Left - from.Left + (to.Width - from.Width) / 2;
                double dy = to.Top - from.Top + (to.Height - from.Height) / 2;
                bool vertical = Math.Abs(dy) > Math.Abs(dx);
                double distance = vertical ? dy : dx;
                double stretch = Math.Min(Math.Min(15, (vertical ? h : w) * .23), Math.Abs(distance) * .22);
                double swell = Math.Sin(Math.PI * t);
                double pulse = stretch * (swell * swell - .20 * Math.Sin(Math.PI * Math.Pow(t, 5)));
                w += vertical ? -pulse * .10 : pulse;
                h += vertical ? pulse : -pulse * .10;
                if (vertical) y += Math.Sign(distance) * pulse * .47;
                else x += Math.Sign(distance) * pulse * .47;
            }
            w = Math.Min(width, w);
            h = Math.Min(height, h);
            return new Rect(Math.Max(0, Math.Min(width - w, x - w / 2)), Math.Max(0, Math.Min(height - h, y - h / 2)), w, h);
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (Options && !GlassArt.Active) return;
            pill.RadiusX = pill.RadiusY = ((CornerRadius)FindResource("RailInset")).TopLeft;
            // 移动的选中色独立于键盘焦点。玻璃工具栏内不再重复包一圈银边。
            dc.DrawGeometry((Brush)FindResource(Options?"OptionPill":"NavSelected"), GlassArt.Active ? null :
                MapPaint.Outline((Brush)FindResource("NavEdge")), pill);
        }
    }
}
