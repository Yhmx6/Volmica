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

        // 在共享的、不透明底片上做一次饱和度处理，保留灰轴。极端壁纸先保护文字所需的亮度，
        // 再把色差沿原色相放大到 140%，遇到色域边界一起收回三个通道，避免高光变色。
        internal static void Develop(byte[] pixels, bool dark, bool protect)
        {
            int pivot = dark ? 0 : 255;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                int y = (b * 19 + g * 183 + r * 54 + 128) >> 8;
                double luminance = protect ? pivot + (y - pivot) * Exposure(y, dark) : y;
                double gain = 1.4;
                int top = Math.Max(r, Math.Max(g, b)) - y, bottom = y - Math.Min(r, Math.Min(g, b));
                if (gain * top > 255 - luminance) gain = (255 - luminance) / top;
                if (gain * bottom > luminance) gain = luminance / bottom;
                pixels[i] = (byte)(luminance + (b - y) * gain + .5);
                pixels[i + 1] = (byte)(luminance + (g - y) * gain + .5);
                pixels[i + 2] = (byte)(luminance + (r - y) * gain + .5);
            }
        }
    }
}

