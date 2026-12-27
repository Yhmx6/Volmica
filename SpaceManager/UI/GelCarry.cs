using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    internal sealed partial class SpaceTile
    {
        private MatrixTransform shell;
        internal Matrix Deformation => shell?.Matrix ?? Matrix.Identity;
        internal void Flex(Matrix value)
        {
            if (shell == null || shell.IsFrozen)
            {
                shell = new MatrixTransform(value);
                InvalidateVisual();
            }
            else shell.Matrix = value;
        }

        internal Color LiftColor => gel?.Pigment ?? (Overview ? GelColor(Node.Name) : GlowColor);

        internal void CarryLabel(DrawingContext dc, Rect area, double ppd, double round)
        {
            var ink = GelSurface.Ink;
            if (Overview && Kind.OnHome(Node.Name) && area.Width >= 44 && area.Height >= 54)
                DrawCategory(dc, area, ppd, ink, ink, ink);
            else if (area.Width >= 64 && area.Height >= 52)
                DrawApplication(dc, area, ppd, ink, ink, round);
            else
                DrawMark(dc, area.X + area.Width / 2, area.Y + area.Height / 2,
                    System.Math.Min(area.Width, area.Height) * .5, ink, ppd);
        }
    }

    // 浮起图只保存符号、名称和容量。拖动直接改变变换，回落由可中断的 WPF 时间线控制。
    internal sealed class GelCarry : FrameworkElement
    {
        internal const int DurationMs = 540;
        private const double Side = 132;
        private readonly VolumeScreen view;
        private readonly MatrixTransform position = new MatrixTransform();
        private readonly GelSurface skin = new GelSurface();
        private readonly Color pigment;
        private double progress;
        private readonly double ppd;
        private Point center, start, home;
        private string cue;
        private bool disposed;
        private readonly bool animate;
        private static readonly DependencyProperty TimeProperty = DependencyProperty.Register("Time", typeof(double),
            typeof(GelCarry), new PropertyMetadata(0d, (d, e) => ((GelCarry)d).Pose((double)e.NewValue)));

        internal SpaceTile Source { get; }
        internal bool Local { get; }
        internal GelContact Contact { get; private set; }
        internal AnimationClock ReturnClock { get; private set; }
        internal bool Returning => ReturnClock != null;
        internal Point Center => center;

        internal GelCarry(VolumeScreen owner, SpaceTile tile, bool local)
        {
            view = owner;
            Local = local;
            Source = tile;
            ppd = VisualTreeHelper.GetDpi(tile).PixelsPerDip;
            animate = view.Host.SelectorMotion;
            pigment = tile.LiftColor;
            IsHitTestVisible = Focusable = false;
            Width = Height = Side;
            RenderTransform = position;
            tile.Unloaded += LostSource;
            tile.SizeChanged += LostSource;
            tile.Lifted = true;
            tile.InvalidateVisual();
        }

        private void LostSource(object sender, RoutedEventArgs e) => view.EndCarry(this);

        internal void Move(Point pointer)
        {
            if (disposed || Returning) return;
            double margin = string.IsNullOrEmpty(cue) ? Side * .5 + 7 : 128;
            double x = Math.Max(margin, Math.Min(view.ActualWidth - margin, pointer.X));
            double y = Math.Max(Side * .5 + 7, Math.Min(view.ActualHeight - Side * .5 - 42, pointer.Y - 12));
            Place(new Point(x, y));
        }

        internal void SetCue(string text)
        {
            if (Local || cue == text || disposed) return;
            cue = text;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            var end = Source.Spot.Square;
            double w = Side + progress * (end.Width - Side), h = Side + progress * (end.Height - Side);
            var rect = new Rect((Side - w) / 2, (Side - h) / 2, w, h);
            double radius = Side / 2 + (Math.Min(46, .196 * Math.Min(end.Width, end.Height)) - Side / 2) * progress;
            skin.Draw(dc, rect, radius, pigment, false, ppd, end.TopLeft);
            Source.CarryLabel(dc, rect, ppd, 1 - progress);
            if (string.IsNullOrEmpty(cue)) return;
            var label = new FormattedText(cue, Info.Display, FlowDirection.LeftToRight, Strong, 12, Desk.Ink, ppd)
                { MaxTextWidth = 230, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            var badge = new Rect((Side - label.Width) * .5 - 11, Side + 7, label.Width + 22, label.Height + 10);
            dc.DrawRoundedRectangle(Desk.Paper, Outline(Desk.Line), badge, 14, 14);
            dc.DrawText(label, new Point(badge.Left + 11, badge.Top + 5));
        }

        internal bool Return()
        {
            if (disposed || Returning || !animate || !view.Host.SelectorMotion ||
                !Source.IsVisible || !view.Map.IsAncestorOf(Source) || !view.IsVisible) return false;
            SetCue(null);
            start = center;
            home = Source.TranslatePoint(new Point(Source.ActualWidth * .5, Source.ActualHeight * .5), view.DragLayer);
            Contact = new GelContact(Source, view.Map);
            var bounce = new DoubleAnimation(0, DurationMs, TimeSpan.FromMilliseconds(DurationMs));
            var clock = ReturnClock = bounce.CreateClock();
            clock.Completed += Landed;
            ApplyAnimationClock(TimeProperty, clock);
            return true;
        }

        private void Landed(object sender, EventArgs e) => view.EndCarry(this);

        private void Place(Point next)
        {
            center = next;
            position.Matrix = new Matrix(1, 0, 0, 1, next.X - Side / 2, next.Y - Side / 2);
        }

        private void Pose(double time)
        {
            if (disposed || !Returning) return;
            double t = Math.Min(1, time / 145);
            double remaining = (1 - t) * (1 - t);
            var next = home + (start - home) * remaining;
            double arc = Math.Min(22, (home - start).Length * .052);
            next.Y -= Math.Min(next.Y - Side * .25, arc * 4 * t * (1 - t));
            Place(next);
            if (time >= 94 && progress < 1)
            {
                double u = Math.Min(1, (time - 94) / 91);
                progress = u * u * (3 - 2 * u);
                InvalidateVisual();
            }
            if (time >= 185 && Source.Lifted)
            {
                Opacity = 0;
                Source.Lifted = false;
                Source.InvalidateVisual();
            }
            Contact.Pose(time);
        }

        internal void Finish()
        {
            if (disposed) return;
            disposed = true;
            Source.Unloaded -= LostSource;
            Source.SizeChanged -= LostSource;
            if (ReturnClock != null)
            {
                ReturnClock.Completed -= Landed;
                ApplyAnimationClock(TimeProperty, null);
                ReturnClock.Controller?.Remove();
                ReturnClock = null;
            }
            Contact?.Reset();
            Source.Lifted = false;
            Source.InvalidateVisual();
        }
    }
}
