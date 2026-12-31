using System;
using System.Windows;
using System.Windows.Media;

namespace SpaceManager
{
    internal sealed class GelSurface
    {
        private DrawingGroup surface;
        private (Size size, Point origin, double radius, Color color, double scale, bool dark) cache;
        internal Color Pigment => cache.color;
        internal static SolidColorBrush Ink => Desk.Dark ? Brushes.White : MapPaint.Brush("#111D37");

        internal void Draw(DrawingContext dc, Rect r, double radius, Color tint, bool pressed, double ppd, Point origin)
        {
            if (r.Width < 1 || r.Height < 1) return;
            var key = (r.Size, origin, radius, tint, ppd, Desk.Dark);
            if (surface == null || cache != key)
            {
                var layer = new DrawingGroup();
                using (var g = layer.Open())
                    Paint(g, new Rect(r.Size), radius, tint, ppd, origin, Desk.Dark);
                layer.Freeze();
                surface = layer;
                cache = key;
            }
            dc.PushTransform(new TranslateTransform(r.Left, r.Top));
            dc.DrawDrawing(surface);
            if (pressed)
                dc.DrawRoundedRectangle(MapPaint.Brush(Desk.Dark ? "#1500062B" : "#17FFFFFF"), null,
                    new Rect(r.Size), radius, radius);
            dc.Pop();
        }

        private static double Unit(double n) => Math.Min(1, Math.Max(0, n));
        private static double Peak(double n) => 1 / (1 + n * n);
        private static byte Channel(double x) => (byte)Math.Max(0, Math.Min(255, x + .5));
        private static Color Alpha(Color c, double alpha) => Color.FromArgb(Channel(alpha), c.R, c.G, c.B);
        private static Color Light(Color c, double gain, double fill) => Color.FromRgb(
            Channel(c.R * gain + fill), Channel(c.G * gain + fill), Channel(c.B * gain + fill));

        // 色相来自分类或应用。亮面托深字，暗面约束高明度的黄色、青绿色。
        private static Color Body(Color c, bool dark)
        {
            double light = Math.Sqrt(.213 * c.R * c.R + .715 * c.G * c.G + .072 * c.B * c.B);
            if (!dark)
            {
                double lift = Math.Max(.452, (158 - light) / Math.Max(1, 247 - light));
                return Glass.Blend(c, Color.FromRgb(245, 250, 255), lift, 255);
            }
            var deep = Glass.Blend(c, Color.FromRgb(4, 12, 75), .115, 255);
            return Light(deep, Math.Min(1.05, 69 / Math.Max(1, light)), 7);
        }

        internal static void Preview(DrawingContext dc, Rect rect, Color tint, bool dark)
        {
            const double scale = 3.5;
            var box = new Rect(0, 0, rect.Width * scale, rect.Height * scale);
            double radius = Math.Min(38, Math.Min(box.Width, box.Height) * .196);
            dc.PushTransform(new MatrixTransform(1 / scale, 0, 0, 1 / scale, rect.Left, rect.Top));
            Paint(dc, box, radius, tint, .8, new Point(rect.X * 6, rect.Y * 6), dark);
            dc.Pop();
        }

        private static void Paint(DrawingContext dc, Rect box, double a, Color pigment, double scale, Point origin, bool dark)
        {
            double w = box.Width, h = box.Height, side = Math.Min(w, h);
            Color body = Body(pigment, dark);
            if (side < 20 || a < 3)
            {
                dc.DrawRoundedRectangle(new SolidColorBrush(body), null, box, a, a);
                return;
            }

            a = Math.Min(a, side * .5);
            var light = new Vector(115 - origin.X - w / 2, -280 - origin.Y - h / 2);
            light.X *= .00105;
            light.Y *= .00122;
            light /= Math.Sqrt(.42 + light.LengthSquared);
            double strength = Unit(.51 + side / 434);
            double focus = .4 + .6 * Peak((origin.X + w * .5 + (origin.Y + h * .5) * .15 - 279) * .0034);

            var shadow = Glass.Blend(pigment, Color.FromRgb(10, 13, 55), .5, 255);
            double spread = Math.Min(4, side * .026);
            for (int i = 4; i > 0; i--)
            {
                double extent = spread * i * .24;
                var cast = box;
                cast.Inflate(extent, extent);
                cast.Offset(spread * .18, spread * .65);
                dc.DrawRoundedRectangle(new SolidColorBrush(Alpha(shadow, (5 - i) * 4)), null, cast, a + extent, a + extent);
            }

            var sky = Light(body, 1.045, dark ? 3 : 9);
            var floor = Light(body, .947, dark ? 4 : 6);
            var wash = new LinearGradientBrush(sky, floor, new Point(.21, .01), new Point(.61, .88));
            wash.GradientStops.Add(new GradientStop(body, .54));
            dc.DrawRoundedRectangle(wash, null, box, a, a);
            dc.PushClip(new RectangleGeometry(box, a, a));
            void Pool(Color color, double power, double x, double y, double rx, double ry)
            {
                var p = new Point(x, y);
                var glow = new RadialGradientBrush { Center = p, GradientOrigin = p, RadiusX = rx, RadiusY = ry };
                glow.GradientStops.Add(new GradientStop(Alpha(color, power), 0));
                glow.GradientStops.Add(new GradientStop(Alpha(color, power * .74), .26));
                glow.GradientStops.Add(new GradientStop(Alpha(color, power * .25), .57));
                glow.GradientStops.Add(new GradientStop(Alpha(color, 0), 1));
                dc.DrawRectangle(glow, null, box);
            }
            double center = .3 + .26 * light.X;
            var lit = Light(pigment, dark ? 1.72 : 1.05, dark ? 49 : 102);
            Pool(lit, (dark ? 54 : 77) * strength, center, .16, .74, .48);
            Pool(Colors.White, 92 * focus * strength, center + .05, .064, .43, .13);
            Pool(lit, (dark ? 78 : 133) * strength, .94 + .18 * light.X, .92, .57, .31);
            Pool(Colors.White, (dark ? 52 : 72) * strength, .74 - .16 * light.X, .982, .36, .148);
            if (side > 148) Bubbles(dc, w, h, a, pigment);
            dc.Pop();

            var edge = dark ? Light(pigment, 1.33, 21) : Glass.Blend(pigment, body, .39, 255);
            dc.DrawImage(Rim(box, a, scale, origin, light, focus, body, edge, lit, dark), box);
        }

        // 将沿着轮廓的入射光和垂直于轮廓的截面分开。直边上的同一列复用光源，行复用截面。
        private readonly struct Lamp
        {
            internal readonly double front, glint, fill, back, shine, caustic;
            internal Lamp(double u, double v, double nx, double ny, Vector light, double focus)
            {
                double key = nx * light.X + ny * light.Y;
                double side = nx * light.Y - ny * light.X;
                double corner = 2 * Math.Abs(nx * ny);
                double top = Unit(.15 + key), bottom = Unit(.05 - key);
                double spot = Peak((side + .13) * 3.4) * top;
                double rear = Peak((side - .06) * 2.4) * bottom;
                double reflected = Peak((u + v * .46 - 280) * .011)
                    + .85 * Peak((u - v * .23 - 646) * .015)
                    + .9 * Peak((u + v * .29 - 1340) * .016);
                front = Unit(.035 + top * .19 + reflected * .6 + .19 * spot + .43 * corner * spot);
                back = Unit(.13 + .33 * bottom + .24 * reflected + .46 * corner * rear);
                fill = Unit(.4 * rear + .11 + .22 * reflected);
                glint = (.18 + focus * .56 + .58 * corner) * spot + .25 * reflected;
                caustic = corner * spot * .57;
                shine = .54 * back + .28 * rear;
            }
        }

        private readonly struct CrossSection
        {
            internal readonly double body, edge, light, opacity, prism, lip, spot, arc, pool, inside, core;
            internal CrossSection(double depth, double band, double scale)
            {
                double t = Unit(depth / band);
                double outer = (1 - t) * (1 - t);
                lip = Peak((depth - .68) * Math.Min(2.64, 2.18 * scale));
                inside = Peak((t - .145) * 11);
                pool = Peak((t - .61) * 4.4);
                spot = Peak((t - .29) * Math.Min(20, band * scale * 1.2));
                arc = Peak((t - .18) * 18);
                core = Peak((t - .52) * 7.8);
                double dye = Unit(.64 * outer + .36 * inside + .29 * pool);
                double shade = 1 - .34 * Unit(.61 * inside + .27 * outer + .17 * pool);
                body = (1 - dye) * shade;
                edge = dye * shade;
                light = Unit(.69 + .34 * dye);
                opacity = Unit(depth * scale + .5) * Unit(2.58 * (1 - t));
                prism = (spot - lip) * 11;
            }
        }

        private static ImageSource Rim(Rect box, double radius, double scale, Point origin, Vector light,
            double focus, Color body, Color edge, Color lit, bool dark)
        {
            // 曲面半径越大，相同的渐变可以用更稀疏的采样表示。
            double limit = Math.Min(1.35, Math.Max(.78, 28 / radius));
            scale = Math.Min(Math.Min(scale, limit), 3072 / Math.Max(box.Width, box.Height));
            int w = Math.Max(1, (int)Math.Round(box.Width * scale));
            int h = Math.Max(1, (int)Math.Round(box.Height * scale));
            double pixel = 1 / scale;
            double small = Unit((Math.Min(box.Width, box.Height) - 52) / 171);
            double band = Math.Min(Math.Min(box.Width, box.Height) * .154, radius * (dark ? .42 + small * .155 : .45 + small * .235));
            double strength = dark ? .52 + .42 * small : .69 + .31 * small;
            double curvature = Math.Min(radius * scale, Math.Min(w, h) * .5);
            int count = Math.Min(Math.Min(w, h) / 2, (int)Math.Ceiling(band * scale));
            int inset = Math.Max(count, (int)Math.Ceiling(curvature));
            using var texture = new EdgeTexture(w, h, inset, count);

            void Pixel(int x, int y, in Lamp source, in CrossSection p)
            {
                double white = Unit(.82 * source.front * p.lip + source.glint * p.spot + source.caustic * p.core
                    + source.fill * p.arc + .29 * source.back * p.pool);
                double glow = Unit(source.shine * p.pool + .63 * source.back * p.inside);
                double level = (1 - glow) * (1 - white);
                double a = p.body * level, b = p.edge * level, c = glow * (1 - white);
                double shine = white * 255;
                double alpha = p.opacity * Unit(p.light + white) * strength;
                texture.Set(x, y, Channel(body.B * a + edge.B * b + lit.B * c + shine - p.prism),
                    Channel(body.G * a + edge.G * b + lit.G * c + shine),
                    Channel(body.R * a + edge.R * b + lit.R * c + shine + p.prism), Channel(alpha * 255));
            }
            var profile = new CrossSection[count];
            for (int i = 0; i < count; i++)
                profile[i] = new CrossSection((i + .5) * pixel, band, scale);
            for (int x = inset; x < w - inset; x++)
            {
                double u = origin.X + (x + .5) * pixel;
                var upper = new Lamp(u, origin.Y, 0, -1, light, focus);
                var lower = new Lamp(u, origin.Y + box.Height, 0, 1, light, focus);
                for (int i = 0; i < count; i++)
                {
                    Pixel(x, i, upper, profile[i]);
                    Pixel(x, h - 1 - i, lower, profile[i]);
                }
            }
            for (int y = inset; y < h - inset; y++)
            {
                double v = origin.Y + (y + .5) * pixel;
                var left = new Lamp(origin.X, v, -1, 0, light, focus);
                var right = new Lamp(origin.X + box.Width, v, 1, 0, light, focus);
                for (int i = 0; i < count; i++)
                {
                    Pixel(i, y, left, profile[i]);
                    Pixel(w - 1 - i, y, right, profile[i]);
                }
            }
            for (int y = 0; y < h; y++)
            {
                if (y == inset && h > 2 * inset) y = h - inset;
                double qy = Math.Abs(y + .5 - h * .5) - h * .5 + curvature, dy = Math.Max(0, qy);
                for (int x = 0; x < w; x++)
                {
                    if (x == inset && w > 2 * inset) x = w - inset;
                    double qx = Math.Abs(x + .5 - w * .5) - w * .5 + curvature, dx = Math.Max(0, qx);
                    double norm = Math.Sqrt(dx * dx + dy * dy);
                    double dist = curvature - norm - Math.Min(0, Math.Max(qx, qy));
                    if (dist < -.5 || dist * pixel > band) continue;
                    double nx = (x < w * .5 ? -1 : 1) * (norm > .001 ? dx / norm : qx > qy ? 1 : 0);
                    double ny = (y < h * .5 ? -1 : 1) * (norm > .001 ? dy / norm : qx > qy ? 0 : 1);
                    var lamp = new Lamp(origin.X + (x + .5) * pixel, origin.Y + (y + .5) * pixel, nx, ny, light, focus);
                    var p = new CrossSection(dist * pixel, band, scale);
                    Pixel(x, y, lamp, p);
                }
            }
            return texture.Freeze(true);
        }

        private static void Bubbles(DrawingContext dc, double w, double h, double a, Color c)
        {
            // 按高度分散气泡。中段仅沿两侧排布，顶部和底部可以向里漂移。
            var random = new Random((c.R << 16) | (c.G << 8) | c.B);
            int count = Math.Min(4, (int)(w * h / 48000));
            if (count == 0) return;
            double size = Math.Min(3.55, .84 + Math.Sqrt(w * h) * .0055);
            var dark = Light(c, .22, 3);
            var lens = new LinearGradientBrush(Alpha(dark, 108), Alpha(Colors.White, 166), 68);
            lens.GradientStops.Add(new GradientStop(Alpha(c, 23), .51));
            var edge = new RadialGradientBrush
            {
                Center = new Point(.5, .5), GradientOrigin = new Point(.61, .65)
            };
            edge.GradientStops.Add(new GradientStop(Alpha(c, 0), .44));
            edge.GradientStops.Add(new GradientStop(Alpha(dark, 55), .78));
            edge.GradientStops.Add(new GradientStop(Alpha(Colors.White, 128), 1));
            for (int i = 0; i < count; i++)
            {
                double t = (i + random.NextDouble()) / count;
                double y = a + (h - 2 * a) * (t < .5 ? t * .55 : .45 + t * .55);
                double span = w < 190 || h < 175 ? .13 : y < h * .22 || y > h * .83 ? .40 : .19;
                double x = a * .81 + (w * span - a * .81) * random.NextDouble();
                if (i % 2 == 0) x = w - x;
                double r = size * (i % 5 == 0 ? .94 : .26 + .55 * random.NextDouble());
                double ry = r * (.93 + .13 * random.NextDouble());
                var center = new Point(x, y);
                dc.DrawEllipse(lens, null, center, r, ry);
                if (r > 2.2) dc.DrawEllipse(edge, null, center, r, ry);
                dc.DrawEllipse(Brushes.White, null, new Point(x - .36 * r, y - .45 * ry),
                    .27 * r, .19 * ry);
            }
        }
    }
}
