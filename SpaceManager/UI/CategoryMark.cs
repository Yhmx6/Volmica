using System.Windows;
using System.Windows.Media;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    // 48 单位母版。总览、预览、换肤与展开动效只换墨色和尺寸。
    internal static class CategoryMark
    {
        internal static DrawingGroup Create(string kind, CategoryGlass surface, bool dark)
        {
            var drawing = new DrawingGroup();
            using (var dc = drawing.Open())
                Symbol(dc, kind, dark ? Brush("#F2F6FF") : surface.Icon);
            drawing.Freeze();
            return drawing;
        }

        private static void Symbol(DrawingContext dc, string kind, Brush ink)
        {
            void Line(string path, double thickness) => dc.DrawGeometry(null, Outline(ink, thickness), Shape(path));
            void Fill(string path) => dc.DrawGeometry(ink, null, Shape(path));
            void Dot(double x, double y, double radius) => dc.DrawEllipse(ink, null, new Point(x, y), radius, radius);
            void Block(double x, double y) =>
                dc.DrawRoundedRectangle(ink, null, new Rect(x - 7.4, y - 7.4, 14.8, 14.8), 4.4, 4.4);
            switch (kind)
            {
                case Kind.App:
                    Block(14.5, 14.5); Dot(33.5, 14.5, 7.4);
                    Block(14.5, 33.5); Block(33.5, 33.5);
                    break;
                case Kind.Project:
                    Fill("M5 17 L24 7 L43 17 L24 27 Z");
                    Line("M6 26 L24 35 L42 26 M6 34 L24 43 L42 34", 3.5);
                    break;
                case Kind.Game:
                    Line("M6.8 24 H22.8 M14.8 16 V32", 5.5);
                    Dot(31, 27.8, 3.5);
                    Dot(39, 19.8, 3.5);
                    break;
                case Kind.Media:
                    Fill("M14 10 Q14 6 18 8 L40 22 Q43 24 40 26 L18 40 Q14 42 14 38 Z");
                    break;
                case Kind.Downloads:
                    Line("M24 7 V31 M13 20 L24 31 L35 20", 5.2);
                    Line("M10 40 H38", 4.35);
                    break;
                case Kind.Archive:
                    Line("M14 9 H34 M10 16 H38", 3.25);
                    Fill("F0 M6 26 Q6 21 11 21 H37 Q42 21 42 26 V35 Q42 40 37 40 H11 Q6 40 6 35 Z M18 26 H30 V29 H18 Z");
                    break;
                case Kind.Docs:
                    Line("M10 12 H38 M10 24 H38 M10 36 H28", 5.3);
                    break;
                case Kind.System:
                    Dot(24, 24, 7);
                    Line("M24 6 A18 18 0 1 0 42 24", 5.6);
                    break;
                default:
                    Icon(dc, SpaceTile.CategoryIcon(kind), 24, 24, 39, ink, 2);
                    break;
            }
        }

        internal static void Draw(DrawingContext dc, CategoryGlass surface, Point center, double size)
        {
            if (size <= 0) return;
            if (size >= 24)
                GlassArt.Glow(dc, center, size * .81, surface.Accent, surface.Dark ? (byte)47 : (byte)28);
            Paint(dc, center, size, surface.Mark, null, null);
        }

        internal static void Draw(DrawingContext dc, string kind, Point center, double size, Brush ink) =>
            Paint(dc, center, size, null, kind, ink);

        private static void Paint(DrawingContext dc, Point center, double size, DrawingGroup mark, string kind, Brush ink)
        {
            if (size <= 0) return;
            double scale = size * .91 / 48;
            dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, center.X - 24 * scale, center.Y - 24 * scale));
            if (mark != null) dc.DrawDrawing(mark);
            else Symbol(dc, kind, ink);
            dc.Pop();
        }
    }
}
