using System;
using System.Diagnostics;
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
            if (value.IsIdentity && Deformation.IsIdentity) return;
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
        private readonly GelSurface skin;
        private readonly bool glass;
        private readonly TranslateTransform body = new TranslateTransform(), edge = new TranslateTransform();
        private readonly Stopwatch elapsed = Stopwatch.StartNew();
        private readonly Vector grab;
        private readonly Flick flick;
        private readonly TileImpulse impulse;
        private bool watching;
        private double released, lastFrame;
        private Vector velocity;
        private readonly string hint;
        private readonly TranslateTransform cueOffset = new TranslateTransform();
        private Rect badge;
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

        internal GelCarry(VolumeScreen owner, SpaceTile tile, bool local, Point? press)
        {
            view = owner;
            Local = local;
            Source = tile;
            ppd = VisualTreeHelper.GetDpi(tile).PixelsPerDip;
            animate = view.Host.SelectorMotion;
            pigment = tile.LiftColor;
            IsHitTestVisible = Focusable = false;
            glass = GlassArt.Active;
            if (!glass) skin = new GelSurface();
            Width = glass ? tile.ActualWidth : Side;
            Height = glass ? tile.ActualHeight : Side;
            RenderTransform = position;
            home = tile.TranslatePoint(new Point(tile.ActualWidth / 2, tile.ActualHeight / 2), view.DragLayer);
            if (press.HasValue && glass) grab = home - press.Value;
            if (glass && !local) cue = hint = owner.MovingSelection != null ? "拖至其他盘符，先预览" :
                tile.Node.IsGroup ? "松开查看分区" : "松开查看处理方式";
            if (animate)
            {
                impulse = new TileImpulse(tile, view.Map, view.DragLayer);
                flick = new Flick(home, -view.PressAge(press));
            }
            Place(home);
            tile.Unloaded += LostSource;
            tile.SizeChanged += LostSource;
            tile.Lifted = true;
            tile.InvalidateVisual();
        }

        private void LostSource(object sender, RoutedEventArgs e) => view.EndCarry(this);

        internal void Move(Point pointer) => Move(pointer, elapsed.Elapsed.TotalMilliseconds);

        private Rect Face(Point p)
        {
            var size = glass ? Source.Spot.Square.Size : new Size(Side, Side);
            return new Rect(p.X - size.Width / 2, p.Y - size.Height / 2, size.Width, size.Height);
        }

        internal void Move(Point pointer, double ms)
        {
            if (disposed || Returning) return;
            double xMargin = Width / 2, yMargin = Height / 2;
            var next = pointer + grab;
            // 提示跟随浮层另行避让，不能把靠上、靠右的方块在拿起时强行推向中间。
            next.X = Math.Max(xMargin, Math.Min(view.DragLayer.ActualWidth - xMargin, next.X));
            next.Y = Math.Max(yMargin, Math.Min(view.DragLayer.ActualHeight - yMargin, next.Y - (glass ? 0 : 12)));
            if (animate)
            {
                flick.Track(next, ms);
                impulse.Sweep(Face(center), Face(next), flick.Velocity(ms), ms);
                impulse.Advance(ms);
                Watch(impulse.Active);
            }
            Place(next);
        }

        private void Watch(bool on)
        {
            if (watching == on) return;
            watching = on;
            if (on) CompositionTarget.Rendering += ContactFrame;
            else CompositionTarget.Rendering -= ContactFrame;
        }

        private void ContactFrame(object sender, EventArgs args)
        {
            impulse.Advance(elapsed.Elapsed.TotalMilliseconds);
            if (!impulse.Active) Watch(false);
        }

        internal void SetCue(string text)
        {
            text ??= hint;
            if (Local || cue == text || disposed) return;
            cue = text;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            var end = Source.Spot.Square;
            if (glass)
            {
                var r = new Rect((Width - end.Width) / 2, (Height - end.Height) / 2, end.Width, end.Height);
                var radius = GlassArt.Corner(r);
                var shade = r;
                shade.Offset(0, 2.5);
                dc.DrawRoundedRectangle(null, Outline(Brush("#20102240"), 4), shade, radius, radius);
                if (!view.Host.MapStyle.Opaque)
                {
                    // 固定取光图，用两道反向偏移让底图在移动的玻璃下保持原位。
                    var origin = view.Host.Wallpaper.TranslatePoint(new Point(), view.DragLayer);
                    view.Host.Wallpaper.Lighting?.Project(dc, r, origin, body, edge, view.Host.MapStyle.Shine * .01, true);
                }
                Source.DrawStorage(dc, Width, Height, ppd, false, true);
                dc.DrawRoundedRectangle(null, Outline(Brush("#BEFFFFFF"), 1.1), r, radius, radius);
            }
            else
            {
                double w = Side + progress * (end.Width - Side), h = Side + progress * (end.Height - Side);
                var rect = new Rect((Side - w) / 2, (Side - h) / 2, w, h);
                double radius = Side / 2 + (Math.Min(46, .196 * Math.Min(end.Width, end.Height)) - Side / 2) * progress;
                skin.Draw(dc, rect, radius, pigment, false, ppd, end.TopLeft);
                Source.CarryLabel(dc, rect, ppd, 1 - progress);
            }
            if (string.IsNullOrEmpty(cue)) return;
            var label = new FormattedText(cue, Info.Display, FlowDirection.LeftToRight, Strong, 12, Desk.Ink, ppd)
                { MaxTextWidth = 230, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            badge = new Rect((Width - label.Width) * .5 - 11, Height + 7, label.Width + 22, label.Height + 10);
            PositionCue();
            dc.PushTransform(cueOffset);
            dc.DrawRoundedRectangle(Desk.Paper, Outline(Desk.Line), badge, 14, 14);
            dc.DrawText(label, new Point(badge.Left + 11, badge.Top + 5));
            dc.Pop();
        }

        private void PositionCue()
        {
            double inset = badge.Width / 2 + 4;
            cueOffset.X = Math.Max(inset, Math.Min(view.DragLayer.ActualWidth - inset, center.X)) - center.X;
            double below = center.Y + Height / 2 + 7, above = center.Y - Height / 2 - badge.Height - 7;
            cueOffset.Y = below + badge.Height <= view.DragLayer.ActualHeight - 4 ? 0 : Math.Max(4, above) - below;
        }

        internal bool Return() => Return(elapsed.Elapsed.TotalMilliseconds);

        internal bool Return(double ms)
        {
            if (disposed || Returning || !animate || !view.Host.SelectorMotion ||
                !Source.IsVisible || !view.Map.IsAncestorOf(Source) || !view.IsVisible) return false;
            Watch(false);
            cue = null;
            InvalidateVisual();
            released = ms;
            velocity = flick.Velocity(ms);
            start = center;
            home = Source.TranslatePoint(new Point(Source.ActualWidth * .5, Source.ActualHeight * .5), view.DragLayer);
            if (!glass)
            {
                impulse.Reset();
                Contact = new GelContact(Source, view.Map);
            }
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
            double x = next.X - Width / 2, y = next.Y - Height / 2;
            position.Matrix = new Matrix(1, 0, 0, 1, x, y);
            if (!string.IsNullOrEmpty(cue)) PositionCue();
            if (glass)
            {
                body.X = -x * GlassField.Magnification;
                body.Y = -y * GlassField.Magnification;
                edge.X = -x * GlassField.Shoulder;
                edge.Y = -y * GlassField.Shoulder;
            }
        }

        private void Pose(double time)
        {
            if (disposed || !Returning) return;
            if (glass)
            {
                var p = home + Flick.Return(start - home, velocity, time);
                var step = p - center;
                double dt = time - lastFrame;
                if (dt > 0 && time < 230 && step.LengthSquared > .001)
                    impulse.Sweep(Face(center), Face(p), step * (1000 / dt), released + time);
                lastFrame = time;
                impulse.Advance(released + time);
                Place(p);
                return;
            }
            double blend = Math.Min(1, Math.Max(0, (time - 100) / 85));
            Place(home + Flick.Return(start - home, velocity, time) * (1 - blend * blend * (3 - 2 * blend)));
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
            Watch(false);
            impulse?.Reset();
            Contact?.Reset();
            Source.Lifted = false;
            Source.InvalidateVisual();
        }
    }
}
