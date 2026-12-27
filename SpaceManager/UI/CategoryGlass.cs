using System.Windows;
using System.Windows.Media;

namespace SpaceManager
{
    // 只用于总览的分类。玻璃色与系统统计色、应用图标取色分开，切换明暗不改原始颜色。
    internal sealed class CategoryGlass
    {
        internal readonly Color Accent,SolidColor;
        internal readonly SolidColorBrush Icon;
        internal readonly DrawingGroup Mark;
        internal readonly bool Dark;
        internal readonly SolidColorBrush Amount;
        internal readonly LinearGradientBrush Body;
        internal readonly RadialGradientBrush Bloom;
        private readonly DrawingGroup light;

        private CategoryGlass(string kind, Color accent, Color solid, Color lit, Color center, Color depth, Color secondary, bool dark)
        {
            Accent=accent;
            SolidColor=solid;
            Color Mix(Color a,Color b,double amount,byte opacity=255)=>Glass.Blend(a,b,amount,opacity);
            SolidColorBrush Solid(Color c)
            {
                var brush=new SolidColorBrush(c);
                brush.Freeze();
                return brush;
            }
            var ink=dark?Colors.White:Color.FromRgb(8,16,32);
            Dark = dark;
            Icon = Solid(Mix(accent, ink, dark ? .78 : .58));
            Mark = CategoryMark.Create(kind, this, dark);
            Amount=Solid(Mix(accent,ink,dark?.86:.83));
            // 分类只在边缘聚色。视线穿过的中段保留底图的明暗变化。
            Body=new LinearGradientBrush{StartPoint=new Point(.24,-.16),EndPoint=new Point(.67,1.08)};
            void Stop(double at,Color c)=>Body.GradientStops.Add(new GradientStop(c,at));
            if(dark)
            {
                Stop(0,Mix(lit,accent,.34,88));
                Stop(.29,Mix(center,accent,.31,64));
                Stop(.62,Mix(depth,center,.28,61));
                Stop(1,Mix(center,accent,.57,94));
            }
            else
            {
                Stop(0,Mix(accent,Colors.White,.62,49));
                Stop(.37,Mix(accent,Colors.White,.39,44));
                Stop(.69,Mix(accent,Colors.White,.27,49));
                Stop(1,Mix(accent,Colors.White,.14,68));
            }
            Body.Freeze();
            var corner=new Point(.91,1.13);
            Bloom=new RadialGradientBrush{Center=corner,GradientOrigin=corner,RadiusX=.84,RadiusY=.55};
            void Tint(double at,byte alpha)=>Bloom.GradientStops.Add(new GradientStop(
                Color.FromArgb(alpha,secondary.R,secondary.G,secondary.B),at));
            Tint(0,dark?(byte)95:(byte)75);
            Tint(.49,dark?(byte)29:(byte)24);
            Tint(1,0);
            Bloom.Freeze();
            light=Lighting(accent,dark);
        }

        private static DrawingGroup Lighting(Color accent,bool dark)
        {
            var pane=new DrawingGroup();
            using(var dc=pane.Open())
            {
                var point=new Point(.12,-.29);
                var c=Glass.Blend(accent,Colors.White,.66,(byte)(dark?26:55));
                var sheen=new RadialGradientBrush(c,Color.FromArgb(0,c.R,c.G,c.B))
                    {Center=point,GradientOrigin=point,RadiusX=.70,RadiusY=.65};
                dc.DrawRectangle(sheen,null,new Rect(0,0,1,1));
            }
            pane.Freeze();
            return pane;
        }

        internal Brush Reflection(Rect region)
        {
            var image=new DrawingBrush(light){Viewbox=region,Stretch=Stretch.Fill};
            image.Freeze();
            return image;
        }

        // 每类分别指定浅色实色、深色实色、玻璃亮部、中间色、暗部和边角反光。
        private sealed class Pair
        {
            internal readonly CategoryGlass Night,Day;
            internal Pair(string kind, string day,string night,string lit,string center,string depth,string secondary)
            {
                var color=MapPaint.Brush(day).Color;
                var a=MapPaint.Brush(lit).Color;
                var b=MapPaint.Brush(center).Color;
                var c=MapPaint.Brush(depth).Color;
                var edge=MapPaint.Brush(secondary).Color;
                Night=new CategoryGlass(kind,color,MapPaint.Brush(night).Color,a,b,c,edge,true);
                Day=new CategoryGlass(kind,color,color,a,b,c,edge,false);
            }
        }
        private static readonly Pair Apps=new Pair(Kind.App,"#45CFB3","#087567","#19AB9C","#126F68","#073931","#63D9B4");
        private static readonly Pair SystemDisk=new Pair(Kind.System,"#A7B6C9","#4D5B75","#788AA3","#414E65","#1D2739","#96BBDD");
        private static readonly Pair Project=new Pair(Kind.Project,"#78A7F6","#2B60AF","#538CDE","#294F95","#132E58","#71AAFF");
        private static readonly Pair Game=new Pair(Kind.Game,"#BAA5FA","#654FB5","#9278DA","#503D90","#2C2158","#9980EE");
        private static readonly Pair Video=new Pair(Kind.Media,"#FF947D","#B84442","#E96857","#993A3D","#571C2A","#FFB072");
        private static readonly Pair Transfer=new Pair(Kind.Downloads,"#56C4E1","#106E8A","#228EAF","#175978","#0B3349","#55D7E0");
        private static readonly Pair Backup=new Pair(Kind.Archive,"#F1B855","#91570C","#D59433","#825122","#482812","#F6C164");
        private static readonly Pair Document=new Pair(Kind.Docs,"#F393BD","#A44876","#C65A8A","#853361","#4B2040","#EC80A0");

        internal static CategoryGlass For(string kind,bool dark)
        {
            var pair=kind switch {
                Kind.App=>Apps, Kind.Project=>Project, Kind.Game=>Game, Kind.Media=>Video,
                Kind.Downloads=>Transfer, Kind.Archive=>Backup, Kind.Docs=>Document,
                _=>SystemDisk
            };
            return dark?pair.Night:pair.Day;
        }
    }
}
