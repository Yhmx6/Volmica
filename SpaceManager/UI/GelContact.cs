using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace SpaceManager
{
    // 接触只看相邻矩形的公共边。相对排列和操作对象始终由原有磁盘布局管理。
    internal sealed class GelContact
    {
        private readonly List<(SpaceTile tile, Rect slot, int ring, Vector toward)> pieces =
            new List<(SpaceTile, Rect, int, Vector)>();

        internal static Rect Position(SpaceTile tile, FrameworkElement board) =>
            new Rect(tile.TranslatePoint(new Point(), board), tile.RenderSize);

        internal GelContact(SpaceTile source, DiskCanvas board)
        {
            var bounds = new Rect(board.RenderSize);
            var visible = board.Tiles.Where(t => t != source && !t.Line && t.IsVisible &&
                t.ActualWidth > 16 && t.ActualHeight > 16 && board.IsAncestorOf(t))
                .Select(t => (tile: t, slot: Position(t, board)))
                .Where(p => bounds.IntersectsWith(p.slot)).ToList();
            pieces.Add((source, Position(source, board), 0, new Vector()));
            int start = 0;
            for (int ring = 1; ring <= 2 && visible.Count != 0; ring++)
            {
                int end = pieces.Count;
                for (int i = start; i < end; i++)
                {
                    var hit = pieces[i].slot;
                    for (int j = visible.Count - 1; j >= 0; j--)
                    {
                        var peer = visible[j];
                        if (!Touch(hit, peer.slot, out var direction)) continue;
                        pieces.Add((peer.tile, peer.slot, ring, direction));
                        visible.RemoveAt(j);
                    }
                }
                start = end;
            }
        }

        internal int Count(int ring) => pieces.Count(p => p.ring == ring);

        private static bool Touch(Rect a, Rect b, out Vector toward)
        {
            double x = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
            double y = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
            if (y > 4 && Math.Abs(x) < 2.5)
            {
                toward = new Vector(b.Left < a.Left ? 1 : -1, 0);
                return true;
            }
            if (x > 4 && Math.Abs(y) < 2.5)
            {
                toward = new Vector(0, b.Top < a.Top ? 1 : -1);
                return true;
            }
            toward = default;
            return false;
        }

        // 释放后约 190 ms 接触，外圈依次滞后。弹簧只带动外壳，命中与字形不移动。
        internal void Pose(double ms)
        {
            foreach (var piece in pieces)
            {
                double elapsed = ms - (piece.ring == 0 ? 185 : piece.ring == 1 ? 209 : 246);
                if (elapsed < 0) continue;
                double t = elapsed / 1000;
                double phase = 1.66 * Math.Exp(-12.8 * t) * Math.Sin(t * 36.5);
                double w = piece.slot.Width, h = piece.slot.Height;
                var m = Matrix.Identity;
                if (piece.ring == 0)
                {
                    double sx = 1 + Math.Min(.052, 5.5 / w) * phase;
                    double sy = 1 - Math.Min(.066, 8.5 / h) * phase;
                    m.ScaleAt(sx, sy, w * .5, h * .5);
                }
                else
                {
                    double k = piece.ring == 1 ? 1 : .5;
                    double dx = piece.toward.X, dy = piece.toward.Y;
                    double squeeze = k * phase * Math.Min(.052, 3.45 / (dx != 0 ? w : h));
                    double cross = k * phase * Math.Min(.022, 1.85 / (dx != 0 ? h : w));
                    m.ScaleAt(dx != 0 ? 1 - squeeze : 1 + cross, dy != 0 ? 1 - squeeze : 1 + cross,
                        w * (.5 - .41 * dx), h * (.5 - .41 * dy));
                }
                piece.tile.Flex(m);
            }
        }

        internal void Reset()
        {
            foreach (var piece in pieces) piece.tile.Flex(Matrix.Identity);
        }
    }
}
