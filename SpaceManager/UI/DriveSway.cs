using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SpaceManager
{
    internal sealed partial class DriveSlide
    {
        // 切盘时两页共享同一条主行程，方块只相对各自页面运动。
        // 按列稍微错开起步，沿运动的反方向滞后。抵达时由前排向后排传递短促的挤压。
        internal static Matrix Sway(double ms, int sign, double position, Size size, double strength, bool landing,
            double returnSpace = double.PositiveInfinity, double gap = double.PositiveInfinity,
            double edgeSpace = double.PositiveInfinity)
        {
            if (ms <= 0 || ms >= Duration || strength <= 0 || size.Width < 1 || size.Height < 1)
                return Matrix.Identity;
            double column = sign > 0 ? position : 1 - position;
            // 每一列的滞后恰好在该列开始受力时归零，避免先停住再弹。
            double begin = 22 * column;
            double impact = FirstImpact + Spread * column;
            double t = (ms - begin) / (impact - begin);
            if (t <= 0 || t >= 1)
                return landing ? Contact(ms, sign, position, size.Width, size.Height,
                    strength * Math.Min(1, gap / 5), edgeSpace, returnSpace, gap) : Matrix.Identity;

            double sine = Math.Sin(Math.PI * t);
            double weight = sign * strength * sine * sine;
            double side = Math.Min(size.Width, size.Height);
            // 先限制总振幅再乘时间曲线，贴边的方块也能连续摆动，不会在极值处突然停住。
            double clearance = Math.Min(Math.Max(0, returnSpace - .9), gap);
            double lag = Math.Min(Math.Min(10.5, clearance), Math.Min(side * .112, 4.75 + .019 * side));
            // 增加轻甩幅度时保留边缘余量，长边越长，允许的倾角越小。
            double angle = Math.Min(.96, 174 / Math.Max(size.Width, size.Height)) * Math.Min(1, gap / 3);
            var pose = Matrix.Identity;
            pose.RotateAt(angle * weight, size.Width / 2, size.Height / 2);
            pose.Translate(lag * weight, 0);
            return pose;
        }

        // 只存变换与几何数据，不持有已退出页面的按钮。快速折返时，按同一对象和槽位续接。
        private sealed class MovingTile
        {
            internal readonly (string key, Rect slot) Id;
            internal readonly MatrixTransform Transform;
            private readonly Matrix start;
            private readonly double x, gap, left, right;

            internal MovingTile(SpaceTile tile, MatrixTransform transform, Matrix initial, double width)
            {
                var slot = tile.Spot.Slot;
                Id = (tile.Node.Key, slot);
                Transform = transform;
                start = initial;
                x = Math.Max(0, Math.Min(1, (slot.Left + slot.Width * .5) / width));
                gap = Math.Max(0, slot.Width - tile.Spot.Square.Width);
                left = Math.Max(0, tile.Spot.Square.Left);
                right = Math.Max(0, width - tile.Spot.Square.Right);
            }

            internal void Pose(double ms, int direction, double strength, bool landing)
            {
                double returnSpace = direction > 0 ? right : left;
                double edgeSpace = direction > 0 ? left : right;
                var m = Sway(ms, direction, x, Id.slot.Size, strength, landing, returnSpace, gap, edgeSpace);
                if (!start.IsIdentity && ms < 126)
                {
                    double k = 1 - Progress(ms * Travel / 126);
                    m.M11 += (start.M11 - 1) * k;
                    m.M12 += start.M12 * k;
                    m.M21 += start.M21 * k;
                    m.M22 += (start.M22 - 1) * k;
                    m.OffsetX += start.OffsetX * k;
                    m.OffsetY += start.OffsetY * k;
                }
                if (!Transform.IsFrozen && Transform.Matrix != m) Transform.Matrix = m;
            }

            internal void Reset()
            {
                if (!Transform.IsFrozen && !Transform.Matrix.IsIdentity) Transform.Matrix = Matrix.Identity;
            }
        }

        private bool VisibleTile(SpaceTile tile, out double width)
        {
            width = 0;
            if (tile.Line || tile.Parent is not PileLayer panel || panel.Playing || panel.ActualWidth <= 0 ||
                !tile.IsVisible || tile.Spot.Slot.Width < 1 || tile.Spot.Slot.Height < 1) return false;
            var map = screen.Map;
            if (map.Expanded != null)
            {
                double y = Canvas.GetTop(panel) + tile.Spot.Slot.Top - map.Expanded.VerticalOffset;
                if (y >= map.Region.Height || y + tile.Spot.Slot.Height <= 0) return false;
            }
            width = panel.ActualWidth;
            return true;
        }

        private MatrixTransform CaptureTile(SpaceTile tile, List<MovingTile> copy)
        {
            if (!VisibleTile(tile, out var width)) return null;
            var pose = VisualTreeHelper.GetTransform(tile)?.Value ?? Matrix.Identity;
            var transform = new MatrixTransform(pose);
            copy.Add(new MovingTile(tile, transform, pose, width));
            return transform;
        }

        private static Dictionary<(string key, Rect slot), Matrix> SavePositions(List<MovingTile> tiles)
        {
            var states = new Dictionary<(string, Rect), Matrix>();
            foreach (var tile in tiles) states[tile.Id] = tile.Transform.Matrix;
            return states;
        }

        private void CollectArrivals()
        {
            foreach (var tile in screen.Map.Tiles)
            {
                if (!VisibleTile(tile, out var width) || tile.RenderTransform is not MatrixTransform transform ||
                    transform.IsFrozen || !transform.Matrix.IsIdentity) continue;
                var start = returning != null && returning.TryGetValue((tile.Node.Key, tile.Spot.Slot), out var previousPose)
                    ? previousPose : Matrix.Identity;
                arriving.Add(new MovingTile(tile, transform, start, width));
            }
            if (arriving.Count != 0) returning = null;
        }
    }
}
