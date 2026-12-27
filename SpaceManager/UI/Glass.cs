using System;
using System.Windows;
using System.Windows.Media;

namespace SpaceManager
{
    internal static class Glass
    {
        internal static Color Blend(Color a, Color b, double v, byte alpha)
        {
            byte Mix(byte x,byte y) => (byte)Math.Round(x * (1-v) + y*v);
            return Color.FromArgb(alpha,Mix(a.R,b.R),Mix(a.G,b.G),Mix(a.B,b.B));
        }

        internal static Rect Project(Rect tile,Point origin,Size paper,double scale) =>
            new Rect(origin.X*scale-(scale-1)*(tile.X+tile.Width*.5),
                origin.Y*scale-(scale-1)*(tile.Y+tile.Height*.5),paper.Width*scale,paper.Height*scale);

        // 曝光响应只依赖亮度与明暗模式，整张图片以及编辑器的小样共用同一条曲线。
        private static readonly double[] Day=RollOff(false),Night=RollOff(true);
        private static double[] RollOff(bool dark)
        {
            var table=new double[256];
            double limit=dark?66:63,range=dark?39:38;
            for(int level=0;level<table.Length;level++)
            {
                double y=dark?level:255-level;
                table[level]=y<=limit?1:(limit+range*(1-Math.Exp((limit-y)/(range*1.4))))/y;
            }
            return table;
        }
        internal static double Exposure(int light,bool dark)=>(dark?Night:Day)[light];
    }
}

