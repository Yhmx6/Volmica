using System;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SpaceManager
{
    // 玻璃和果冻只在轮廓附近逐像素取光，中心由矢量画刷合成。
    internal sealed class EdgeTexture : IDisposable
    {
        // 只租用绘制期间的临时数组。私有池限制每档容量，超大纹理不驻留。
        // 归还时清零，避免下次跳过的透明像素带出上一次的颜色。
        private static readonly ArrayPool<byte> buffers = ArrayPool<byte>.Create(128 * 1024, 4);
        private readonly int w, h, cap, side, middle;
        private readonly bool strips;
        private byte[] topPixels, bottomPixels, leftPixels, rightPixels;
        internal int ByteCount=>strips?8*(w*cap+side*middle):4*w*cap;

        internal EdgeTexture(int width, int height, int inset, int depthCount)
        {
            w = width;
            h = height;
            // 大图块只保存有折射的四边。上下两条含整个圆角，侧边留一列透明像素供插值。
            side = depthCount + 1;
            strips = w * h >= 21000 && h > 3 * inset && w > 3 * side;
            cap = strips ? inset : h;
            middle = h - 2 * cap;
            topPixels = Rent(w * cap * 4);
            if (!strips) return;
            bottomPixels = Rent(w * cap * 4);
            leftPixels = Rent(side * middle * 4);
            rightPixels = Rent(side * middle * 4);
        }

        private static byte[] Rent(int length)
        {
            var data = buffers.Rent(length);
            Array.Clear(data, 0, length);
            return data;
        }

        public void Dispose()
        {
            void Release(ref byte[] data)
            {
                if (data == null) return;
                buffers.Return(data, clearArray:true);
                data = null;
            }
            Release(ref topPixels);
            Release(ref bottomPixels);
            Release(ref leftPixels);
            Release(ref rightPixels);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void Set(int x, int y, byte blue, byte green, byte red, byte alpha)
        {
            byte[] pixels;
            int pos;
            if (y < cap) { pixels = topPixels; pos = y * w + x; }
            else if (y >= h - cap) { pixels = bottomPixels; pos = (y - h + cap) * w + x; }
            else if (x < side) { pixels = leftPixels; pos = (y - cap) * side + x; }
            else { pixels = rightPixels; pos = (y - cap) * side + (x - w + side); }
            pos *= 4;
            pixels[pos] = blue;
            pixels[pos + 1] = green;
            pixels[pos + 2] = red;
            pixels[pos + 3] = alpha;
        }

        internal ImageSource Freeze(bool align = false)
        {
            BitmapSource Texture(byte[] buffer, int width, int height)
            {
                var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, buffer, width * 4);
                bitmap.Freeze();
                return bitmap;
            }
            if (!strips) return Texture(topPixels, w, h);
            var edges = new DrawingGroup();
            if (align)
                edges.GuidelineSet = new GuidelineSet(new double[0], new[] { 0d, cap, h - cap, h });
            using (var dc = edges.Open())
            {
                dc.DrawImage(Texture(topPixels, w, cap), new Rect(0, 0, w, cap));
                dc.DrawImage(Texture(bottomPixels, w, cap), new Rect(0, h - cap, w, cap));
                dc.DrawImage(Texture(leftPixels, side, middle), new Rect(0, cap, side, middle));
                dc.DrawImage(Texture(rightPixels, side, middle), new Rect(w - side, cap, side, middle));
            }
            var rim = new DrawingImage(edges);
            rim.Freeze();
            return rim;
        }
    }
}
