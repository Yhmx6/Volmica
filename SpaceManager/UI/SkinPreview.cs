using System.Windows;
using System.Windows.Media;
using static SpaceManager.Appearance;

namespace SpaceManager
{
    internal static class SkinPreview
    {
        private static readonly DrawingImage[,] cache = new DrawingImage[3, 2];

        internal static ImageSource Draw(SkinKind skin, bool dark,MapFinish wallpaper=null)
        {
            int slot = dark ? 1 : 0;
            bool standard=wallpaper==null || SystemParameters.HighContrast || wallpaper.Mode=="default" &&
                (skin!=SkinKind.Glass || wallpaper.Transparency==0 && wallpaper.Tint==100 && wallpaper.Solid==0 && wallpaper.Vibrance==0);
            if (standard && cache[(int)skin, slot] is DrawingImage prior) return prior;
            var drawing = new DrawingGroup();
            using (var dc = drawing.Open())
            {
                Header(dc, skin, dark,standard?null:wallpaper);
                // 三套样式共用相同位置与比例，便于比较。面积与容量环只是示意。
                void Tile(string name, Rect r, double size)
                {
                    r.Offset(27,0);
                    var center = new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
                    if (skin == SkinKind.Gel)
                    {
                        GelSurface.Preview(dc, r, SpaceTile.GelColor(name), dark);
                        CategoryMark.Draw(dc, name, center, size, dark ? Brushes.White : Raw("#111D37"));
                        return;
                    }
                    if (skin == SkinKind.Gilt)
                    {
                        int panel = GiltPaper.Page(name, dark);
                        dc.PushTransform(new MatrixTransform(.16, 0, 0, .16, r.Left, r.Top));
                        GiltPaper.Paint(dc, new Rect(0, 0, r.Width / .16, r.Height / .16), panel, true, name);
                        dc.Pop();
                        var ink = Raw(name == Kind.Project ? "#996D16" : panel % 2 == 0 ? "#FFF9EB" : "#122345");
                        CategoryMark.Draw(dc, name, center, size, ink);
                        return;
                    }

                    var surface = CategoryGlass.For(name, dark);
                    var region = new Rect((r.X - 4) / 204, (r.Y - 16) / 74, r.Width / 204, r.Height / 74);
                    double radius = System.Math.Min(5, r.Height * .2);
                    var rim = dark ? GlassLens.DarkEdge :
                        new Pen(Gradient(63,(0,"#BA8AB9DE"),(.42,"#536490BA"),(1,"#709DCAE4")),.7);
                    var finish=standard?null:wallpaper;
                    double strength=finish==null?1:finish.Coating*finish.Tint*.01;
                    if(finish?.Opaque!=true)
                    {
                        if(dark && finish?.Custom==true)
                            dc.DrawRoundedRectangle(GlassLens.DarkProtection(finish),null,r,radius,radius);
                        if(strength<1)dc.PushOpacity(strength);
                        if(dark)
                            dc.DrawRoundedRectangle(new SolidColorBrush(GlassLens.DarkTint(surface.Accent,true,true)),null,r,radius,radius);
                        else
                        {
                            dc.DrawRoundedRectangle(surface.Body, null, r, radius, radius);
                            dc.DrawRoundedRectangle(surface.Bloom, null, r, radius, radius);
                            dc.DrawRoundedRectangle(surface.Reflection(region), null, r, radius, radius);
                        }
                        if(strength<1)dc.Pop();
                    }
                    if(finish!=null && (finish.Solid>0 || finish.Vibrance>0))
                    {
                        var fill=new SolidColorBrush(Frost.TileFill(surface.SolidColor,dark,finish)){Opacity=finish.Coating};
                        dc.DrawRoundedRectangle(fill,null,r,radius,radius);
                    }
                    if(finish?.Shine!=0)dc.DrawRoundedRectangle(null,rim,r,radius,radius);
                    CategoryMark.Draw(dc, surface, center, size);
                }
                Tile(Kind.Game, new Rect(4, 16, 111, 43), 23);
                Tile(Kind.Media, new Rect(117, 16, 64, 43), 20);
                Tile(Kind.Project, new Rect(4, 61, 47, 29), 17);
                Tile(Kind.App, new Rect(53, 61, 46, 29), 17);
                Tile(Kind.Archive, new Rect(101, 61, 51, 17), 12);
                Tile(Kind.Downloads, new Rect(101, 80, 51, 10), 9);
                Tile(Kind.System, new Rect(154, 61, 27, 16), 12);
                Tile(Kind.Docs, new Rect(154, 79, 27, 11), 10);
                Meter(dc, skin, dark);
            }
            var image = new DrawingImage(drawing);
            image.Freeze();
            if(standard)cache[(int)skin,slot]=image;
            return image;
        }

        private static void Header(DrawingContext dc, SkinKind skin, bool dark,MapFinish wallpaper)
        {
            bool gel = skin == SkinKind.Gel, gilt = skin == SkinKind.Gilt;
            Brush paper = gilt ? Raw(dark ? "#101932" : "#F4EFE3") : gel ? Raw(dark ? "#101929" : "#EAF1FA")
                : FrostedPaper.Get(dark);
            var ink = Raw(dark ? "#E1EDFF" : "#203356");
            var trim = Raw(gilt ? (dark ? "#F7DA8D" : "#A78336") : gel ? (dark ? "#64DAFF" : "#087EA6")
                : dark ? "#84B8FF" : "#0959B9");
            var edge = new Pen(Raw(gilt ? "#B89C65" : gel ? "#7779AACB" : "#747D879E"), .6);
            var canvas=new Rect(0,0,212,94);
            dc.DrawRoundedRectangle(wallpaper?.Paper(dark)??paper,edge,canvas,5,5);
            if(wallpaper?.Custom==true)
                dc.DrawRoundedRectangle(Raw(dark?"#48203A51":"#49FFFFFF"),null,canvas,5,5);
            double radius = gilt ? 0 : 5;
            var tint = Raw(dark ? "#303B51" : gilt ? "#FFFCF6" : gel ? "#F9FDFF" : "#ECEFF4");
            dc.DrawRoundedRectangle(tint, edge, new Rect(4, 2.5, 53, 10), radius, radius);
            dc.DrawRoundedRectangle(tint, edge, new Rect(82, 2.5, 47, 10), radius, radius);
            dc.DrawRoundedRectangle(tint, edge, new Rect(176, 2.5, 15, 10), radius, radius);
            dc.DrawRoundedRectangle(trim, null, new Rect(5.5, 4, 15, 7), radius, radius);
            foreach (int x in new[] { 8, 23, 35, 86, 98, 108, 118, 179, 185, 195, 201, 206 })
                dc.DrawRoundedRectangle(x == 8 ? paper : ink, null, new Rect(x, 6.7, x < 90 ? 9 : 3, 1.8), .8, .8);
            for (int i=0;i<3;i++) dc.DrawEllipse(ink,null,new Point(48+i*2.45,7.5),.82,.82);
            for (int i = 0; i < 3; i++) dc.DrawRectangle(trim, null, new Rect(98 + i * 10, 9.5, 4, 1));
        }

        private static void Meter(DrawingContext dc, SkinKind skin, bool dark)
        {
            bool gilt = skin == SkinKind.Gilt;
            var color = Raw(gilt ? "#CB9E39" : skin == SkinKind.Gel ? (dark ? "#CA86FF" : "#8944D3") :
                dark ? "#5FFFF2" : "#008189");
            var track = Raw(gilt ? "#887D632F" : dark ? "#425471" : "#B4CDDE");
            double radius = gilt ? 0 : 5;
            var card=Raw(dark ? "#B91B2230" : "#C0F9FBFF");
            dc.DrawRoundedRectangle(card,new Pen(track,.65),new Rect(4,16,25,47),radius,radius);
            dc.DrawEllipse(track,null,new Point(16.5,33),5,5);
            foreach(int y in new[]{44,48,52})dc.DrawRoundedRectangle(track,null,new Rect(10,y,13,1.4),.7,.7);
            dc.DrawRoundedRectangle(card,new Pen(track,.65),new Rect(4,65,25,25),radius,radius);
            dc.DrawEllipse(null,new Pen(track,1.25),new Point(16.5,77.5),8.5,8.5);
            var arc=Geometry.Parse("M16.5,69 A8.5,8.5 0 1 1 8,77.5");
            dc.DrawGeometry(null, MapPaint.Outline(color, 1.55), arc);
        }
    }
}
