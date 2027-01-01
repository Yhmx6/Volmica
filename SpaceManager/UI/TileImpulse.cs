using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace SpaceManager
{
    // 时间都用毫秒，位置用 DIP。拖动和 OLE DragOver 共用采样器，停住后再松手不会沿用旧速度。
    internal sealed class Flick
    {
        private Point last;
        private Vector speed;
        private double moved;
        internal Flick(Point point, double now)
        {
            last = point;
            moved = now;
        }

        internal void Track(Point point, double now)
        {
            var step = point - last;
            if (step.LengthSquared < .04) return;
            double elapsed = Math.Max(4, now - moved);
            var latest = step * (1000 / elapsed);
            if (latest.Length > 2300) latest *= 2300 / latest.Length;
            double weight = Vector.Multiply(latest, speed) <= 0 || elapsed > 75 ? 1 : 1 - Math.Exp(-elapsed / 18);
            speed += (latest - speed) * weight;
            last = point;
            moved = now;
        }

        internal Vector Velocity(double now) => speed * Math.Max(0, Math.Min(1, (96 - (now - moved)) / 70));

        // 与参考弹簧相同的阻尼比，按桌面距离调整时间和远距离制动。速度项保留方向。
        internal static Vector Return(Vector displacement, Vector velocity, double ms)
        {
            if (ms <= 0) return displacement;
            if (ms >= TileCarry.DurationMs) return default;
            double distance = displacement.Length;
            double damping = Math.Max(15 / (2 * Math.Sqrt(150)), Math.Min(.93, .60 + distance / 610));
            double frequency = 22;
            double drag = frequency * damping, omega = frequency * Math.Sqrt(1 - damping * damping);
            double t = ms / 1000, decay = Math.Exp(-drag * t);
            double impulse = decay * Math.Sin(omega * t) / omega;
            double travel = decay * Math.Cos(omega * t) + drag * impulse;
            // 大图块甩过整屏时也只允许轻微越过原位。
            var offset = displacement * travel + velocity * impulse;
            if (distance > .01)
            {
                var axis = displacement / distance;
                double beyond = -Vector.Multiply(offset, axis);
                if (beyond > 4) offset += axis * (beyond - 4 - 3 * Math.Tanh((beyond - 4) / 3));
            }
            return offset;
        }
    }

    // 只在拿起时读取一次可见布局。外壳接受冲量，逻辑布局、文字和输入命中框始终不动。
    internal sealed class TileImpulse
    {
        private sealed class Cell
        {
            internal SpaceTile Tile;
            internal Rect Slot, Face;
            internal double Began, Strength;
            internal Vector Direction;
            internal bool Active;
        }

        private readonly List<Cell> cells = new List<Cell>();
        private readonly List<Cell> live = new List<Cell>();
        internal bool Active => live.Count > 0;

        internal TileImpulse(SpaceTile source, DiskCanvas map, FrameworkElement layer)
        {
            var visible = new Rect(map.TranslatePoint(new Point(), layer), map.RenderSize);
            if (map.Expanded != null)
                visible.Intersect(new Rect(map.Expanded.TranslatePoint(new Point(), layer), map.Expanded.RenderSize));
            foreach (var tile in map.Tiles)
            {
                if (tile == source || !tile.IsVisible || tile.Line || !map.IsAncestorOf(tile)) continue;
                var size = tile.Spot.Square.Size;
                if (size.Width < 16 || size.Height < 16) continue;
                var slot = new Rect(tile.TranslatePoint(new Point(),layer),tile.RenderSize);
                var face = new Rect(slot.X + (slot.Width - size.Width) / 2, slot.Y + (slot.Height - size.Height) / 2, size.Width, size.Height);
                if (visible.IntersectsWith(face)) cells.Add(new Cell { Tile = tile, Slot = slot, Face = face });
            }
        }

        // 检查前缘扫过的区间，避免快速滑动跳过窄块。仅角点擦过、沿边滑动、远离时不传力。
        internal static double Crossing(Rect from, Rect to, Rect peer, Vector direction)
        {
            bool horizontal = direction.X != 0;
            double edge = horizontal ? direction.X > 0 ? from.Right : -from.Left : direction.Y > 0 ? from.Bottom : -from.Top;
            double next = horizontal ? direction.X > 0 ? to.Right : -to.Left : direction.Y > 0 ? to.Bottom : -to.Top;
            double hit = horizontal ? direction.X > 0 ? peer.Left : -peer.Right : direction.Y > 0 ? peer.Top : -peer.Bottom;
            if (next <= edge || hit < edge || hit >= next) return 0;
            double t = (hit - edge) / (next - edge);
            double start = horizontal ? from.Top + t * (to.Top - from.Top) : from.Left + t * (to.Left - from.Left);
            double length = horizontal ? from.Height : from.Width;
            double shared = horizontal ? Math.Min(start + length, peer.Bottom) - Math.Max(start, peer.Top)
                                       : Math.Min(start + length, peer.Right) - Math.Max(start, peer.Left);
            double span = Math.Min(length, horizontal ? peer.Height : peer.Width);
            return shared < Math.Max(4, .08 * span) ? 0 : Math.Min(1, shared / (.55 * span));
        }

        internal void Sweep(Rect from, Rect to, Vector velocity, double now)
        {
            var delta = to.TopLeft - from.TopLeft;
            if (delta.LengthSquared < .001) return;
            if (Math.Abs(delta.X) > Math.Abs(delta.Y) * .34) Push(new Vector(Math.Sign(delta.X), 0));
            if (Math.Abs(delta.Y) > Math.Abs(delta.X) * .34) Push(new Vector(0, Math.Sign(delta.Y)));

            void Push(Vector direction)
            {
                double speed = Math.Abs(Vector.Multiply(velocity, direction));
                double force = .37 + .63 * Math.Min(1, speed / 1250);
                foreach (var cell in cells)
                {
                    double overlap = Crossing(from, to, cell.Face, direction);
                    if (overlap <= 0) continue;
                    double amplitude = force * Math.Sqrt(overlap);
                    if (!Hit(cell, direction, now, amplitude)) continue;
                    foreach (var peer in cells)
                    {
                        if (peer == cell) continue;
                        var a = cell.Slot;
                        var b = peer.Slot;
                        double gap = direction.X > 0 ? b.Left - a.Right : direction.X < 0 ? a.Left - b.Right :
                                     direction.Y > 0 ? b.Top - a.Bottom : a.Top - b.Bottom;
                        if (Math.Abs(gap) > 1.5) continue;
                        double shared = direction.X != 0 ? Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top)
                                                        : Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
                        if (shared > 5) Hit(peer, direction, now + 29, amplitude * .44);
                    }
                }
            }
        }

        private bool Hit(Cell cell, Vector direction, double now, double strength)
        {
            if (cell.Active && now - cell.Began < 78 && cell.Direction == direction && strength <= cell.Strength) return false;
            if (!cell.Active) live.Add(cell);
            cell.Active = true;
            cell.Began = now;
            cell.Strength = strength;
            cell.Direction = direction;
            return true;
        }

        internal static Matrix Deform(Size size, Vector direction, double amount, double ms)
        {
            if (ms <= 0 || ms >= 305) return Matrix.Identity;
            double phase = 1.69 * Math.Exp(-.015 * ms) * Math.Sin(.038 * ms) * amount;
            bool x = direction.X != 0;
            double length = x ? size.Width : size.Height;
            double inset = phase * Math.Min(3.15, length * .045);
            double squeeze = 1 - inset * .48 / length;
            var result = Matrix.Identity;
            result.ScaleAt(x ? squeeze : 1, x ? 1 : squeeze, direction.X > 0 ? size.Width : 0, direction.Y > 0 ? size.Height : 0);
            result.Translate(direction.X * inset * .76, direction.Y * inset * .76);
            return result;
        }

        internal void Advance(double now)
        {
            for (int i = live.Count - 1; i >= 0; i--)
            {
                var cell = live[i];
                double age = now - cell.Began;
                if (age < 0) continue;
                if (cell.Tile.IsVisible && age < 305)
                    cell.Tile.Flex(Deform(cell.Slot.Size, cell.Direction, cell.Strength, age));
                else
                {
                    cell.Tile.Flex(Matrix.Identity);
                    cell.Active = false;
                    live.RemoveAt(i);
                }
            }
        }

        internal void Reset()
        {
            foreach (var cell in live)
            {
                cell.Tile.Flex(Matrix.Identity);
                cell.Active = false;
            }
            live.Clear();
        }
    }
}
