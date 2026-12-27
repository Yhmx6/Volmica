using System;
using System.Windows;
using System.Windows.Media;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    // 控件是正面透明的薄片。外沿只有一个像素左右，反光不参与布局和命中。
    internal static class GelPane
    {
        internal static bool Active => Appearance.Skin == SkinKind.Gel && !SystemParameters.HighContrast;

        private sealed class Coating
        {
            internal readonly Brush face, edge, trim, slide, line, panel;
            internal Coating(bool dark)
            {
                face = Appearance.Gradient(76, (0, dark ? "#8F405069" : "#B3FFFFFF"),
                    (.56, dark ? "#7928364E" : "#69FFFFFF"), (1, dark ? "#8339455A" : "#95F6FBFF"));
                edge = Appearance.Gradient(61, (0, dark ? "#73CFECFF" : "#DEFFFFFF"),
                    (.22, dark ? "#266F9CCC" : "#5646AACB"), (.54, dark ? "#349C8EDD" : "#307F89C4"),
                    (.82, dark ? "#27CBCCF2" : "#47B29BCC"), (1, dark ? "#7CACE6F7" : "#ECFFFFFF"));
                trim = Appearance.Gradient(34, (0, dark ? "#82FFFFFF" : "#E7FFFFFF"),
                    (.25, "#00C2EDFF"), (.64, "#00DFE3FF"), (.83, dark ? "#34B5CCFA" : "#40CF9EFF"),
                    (1, dark ? "#92C0F7FF" : "#D2FFFFFF"));
                slide = Appearance.Gradient(79, (0, dark ? "#D6476A8E" : "#F9FFFFFF"),
                    (.53, dark ? "#BD30526E" : "#EBFAFDFF"), (1, dark ? "#CE364E6D" : "#D8E4F3FF"));
                line = Appearance.Gradient(81, (0, dark ? "#6196DFFE" : "#FFFFFF"),
                    (.56, dark ? "#396FBCDE" : "#3582BDD5"), (1, dark ? "#4152ACD0" : "#54316C9D"));
                panel = Appearance.Gradient(69, (0, dark ? "#962B3852" : "#CFFFFFFF"),
                    (.61, dark ? "#971F2B46" : "#95FFFFFF"), (1, dark ? "#932B2D51" : "#B4F3FAFF"));
            }
        }

        private static readonly Lazy<Coating> day = new Lazy<Coating>(() => new Coating(false));
        private static readonly Lazy<Coating> night = new Lazy<Coating>(() => new Coating(true));
        private static Coating Finish => Desk.Dark ? night.Value : day.Value;

        internal static void Style(ResourceDictionary colors)
        {
            colors["BarSurface"] = Finish.face;
            colors["RailEdge"] = Finish.edge;
            colors["NavSelected"] = Finish.slide;
            colors["NavEdge"] = Finish.line;
            colors["NavInk"] = Brush(Desk.Dark ? "#F5FDFF" : "#005B81");
        }

        internal static void Draw(DrawingContext dc, Rect rect, double radius, Point origin, bool panel = false, bool surface = true)
        {
            if (rect.Width < 5 || rect.Height < 5) return;
            var paint = Finish;
            if (surface)
                dc.DrawRoundedRectangle(panel ? paint.panel : paint.face, Outline(paint.edge), rect, radius, radius);
            var inner = rect;
            inner.Inflate(-.85, -.85);
            radius = Math.Max(0, radius - .85);
            dc.DrawRoundedRectangle(null, Outline(paint.trim, .94), inner, radius, radius);

            double x = .50 + .32 * Math.Cos((origin.X + rect.Width * .5 + origin.Y * .33) * .0066);
            var center = new Point(x, 0);
            var halo = new RadialGradientBrush(Brush(Desk.Dark ? "#4FD7F6FF" : "#D1FFFFFF").Color, Brush("#00CFF5FF").Color)
            {
                Center = center, GradientOrigin = center,
                RadiusX = Math.Min(.63, 85 / inner.Width), RadiusY = Math.Min(.71, 37 / inner.Height)
            };
            dc.DrawRoundedRectangle(null, Outline(halo, 1.1), inner, radius, radius);
        }
    }
}
