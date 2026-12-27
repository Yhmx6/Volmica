using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SpaceManager
{
    // 只接收范围和容量一致、整盘读数齐全的记录。横坐标始终代表实际时间。
    internal sealed class SpaceTrend : Grid
    {
        private readonly SpaceSample[] rows;
        private readonly TextBlock caption;
        private readonly long low, high;
        private readonly string range, stampFormat;
        private const double Inset = 8;
        internal int SelectedIndex { get; private set; } = -1;

        internal SpaceTrend(SpaceSample[] points)
        {
            rows = points;
            high = rows.Max(x => x.Used.Value);
            low = rows.Min(x => x.Used.Value);
            range = Info.Bytes(low, 2) + (low == high ? "" : " – " + Info.Bytes(high, 2));
            bool milliseconds = rows.GroupBy(x => x.Time / TimeSpan.TicksPerSecond).Any(g => g.Count() > 1);
            stampFormat = milliseconds ? "MM-dd HH:mm:ss.fff" : "MM-dd HH:mm:ss";
            Height = 109;
            Focusable = true;
            Background = Brushes.Transparent;
            caption = LibraryUi.Trimmed("", 12, "Sub");
            caption.VerticalAlignment = VerticalAlignment.Top;
            caption.TextAlignment = TextAlignment.Center;
            caption.IsHitTestVisible = false;
            caption.Gap(4, 0, 3, 3).AddTo(this);
            AutomationProperties.SetHelpText(this, "按左右方向键查看每次磁盘已用量，Home 和 End 跳到首尾。");
            AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
            Cursor = Cursors.Cross;
            Describe();
        }

        private void Describe()
        {
            string spoken;
            if (SelectedIndex < 0)
            {
                caption.Text = rows.Length + " 次  ·  " + range;
                spoken = "磁盘已用量，" + rows.Length + " 次记录，范围 " + range;
            }
            else
            {
                var sample = rows[SelectedIndex];
                string amount = Info.Bytes(sample.Used, 2);
                string stamp = sample.Local.ToString(stampFormat, Info.Display);
                caption.Text = stamp + "  ·  " + amount;
                spoken = "第 " + (SelectedIndex + 1) + " 次，" + sample.Local.Year + "-" + stamp + "，磁盘已用 " + amount;
            }
            AutomationProperties.SetName(this, spoken);
            if (IsKeyboardFocused && UIElementAutomationPeer.FromElement(this) is AutomationPeer peer)
                peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

        private void Select(int index)
        {
            index = Math.Max(-1, Math.Min(rows.Length - 1, index));
            if (index == SelectedIndex) return;
            SelectedIndex = index;
            Describe();
            InvalidateVisual();
        }

        internal void Track(double x)
        {
            double pixel = double.MaxValue;
            int nearest = 0;
            for (int i = 0; i < rows.Length; i++)
            {
                double distance = Math.Abs(Position(i).X - x);
                if (distance < pixel) { pixel = distance; nearest = i; }
            }
            Select(nearest);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Track(e.GetPosition(this).X);
        }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            Focus();
            Track(e.GetPosition(this).X);
            e.Handled = true;
        }
        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (!IsKeyboardFocused) Select(-1);
        }
        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnGotKeyboardFocus(e);
            if (SelectedIndex < 0) Select(rows.Length - 1);
            InvalidateVisual();
        }
        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnLostKeyboardFocus(e);
            Select(-1);
            InvalidateVisual();
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Left: Select(Math.Max(0, SelectedIndex - 1)); break;
                case Key.Right: Select(SelectedIndex + 1); break;
                case Key.Home: Select(0); break;
                case Key.End: Select(rows.Length - 1); break;
                default: base.OnKeyDown(e); return;
            }
            e.Handled = true;
        }

        internal Point Position(int i)
        {
            double x = (rows[i].Time - rows[0].Time) / (double)(rows[rows.Length - 1].Time - rows[0].Time);
            double y = low == high ? .5 : (high - rows[i].Used.Value) / (double)(high - low);
            return new Point(Inset + (ActualWidth - 2 * Inset) * x, 33 + (ActualHeight - 46) * y);
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (ActualWidth < 40 || ActualHeight < 55) return;
            var ink = Ui.Color("Accent");
            var guide = new Pen(Ui.Color("Edge"), 1) {DashStyle = DashStyles.Dash};
            double bottom = ActualHeight - 8;
            foreach (double y in new[] { 29, (29 + bottom) / 2, bottom })
                dc.DrawLine(guide, new Point(Inset, y), new Point(ActualWidth - Inset, y));

            var trace = new StreamGeometry();
            var fill = new StreamGeometry();
            using (var line = trace.Open())
            using (var area = fill.Open())
            {
                line.BeginFigure(Position(0), false, false);
                area.BeginFigure(new Point(Inset, bottom), true, true);
                for (int i = 0; i < rows.Length; i++)
                {
                    var point = Position(i);
                    if (i > 0) line.LineTo(point, true, false);
                    area.LineTo(point, true, false);
                }
                area.LineTo(new Point(ActualWidth - Inset, bottom), true, false);
            }
            trace.Freeze();
            fill.Freeze();
            if (!SystemParameters.HighContrast && ink is SolidColorBrush color)
            {
                var c = color.Color;
                var wash = new LinearGradientBrush(Color.FromArgb(46, c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B), 90);
                dc.DrawGeometry(wash, null, fill);
            }
            dc.DrawGeometry(null, new Pen(ink, 2.1) { LineJoin = PenLineJoin.Round }, trace);
            if (rows.Length < 20)
                for (int i = 0; i < rows.Length; i++) dc.DrawEllipse(ink, null, Position(i), 2.5, 2.5);
            if (SelectedIndex >= 0)
            {
                var selected = Position(SelectedIndex);
                dc.DrawLine(new Pen(ink, 1), new Point(selected.X, 25), new Point(selected.X, bottom));
                dc.DrawEllipse(Ui.Color("Paper"), new Pen(ink, 2.2), selected, 4.8, 4.8);
            }
            if (IsKeyboardFocused)
                dc.DrawRoundedRectangle(null, new Pen(ink, 1.4), new Rect(1, 1, ActualWidth - 2, ActualHeight - 2), 8, 8);
        }
    }
}
