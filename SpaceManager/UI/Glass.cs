using System;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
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
        internal static void Develop(byte[] pixels,bool dark,bool protect)=>Develop(pixels,dark,protect,null);

        internal static void Develop(byte[] pixels,bool dark,bool protect,System.Windows.Media.Imaging.BitmapSource source)
        {
            // 底片仍冻结在 WIC 中时，传入数组本身就是未发布的暂存。失败从原图恢复整帧。
            if(source!=null && pixels.Length>=4096 && pixels.Length==4L*source.PixelWidth*source.PixelHeight &&
                RustKernel.Enabled(RustKernel.Glass))
            {
                var curve=System.Runtime.InteropServices.MemoryMarshal.AsBytes((dark?Night:Day).AsSpan());
                if(RustKernel.Process(RustKernel.Glass,curve,pixels,default,dark?1:0,protect?1:0)==pixels.Length/4)return;
                source.CopyPixels(pixels,source.PixelWidth*4,0);
                DevelopManaged(pixels,dark,protect);
                return;
            }
            if(pixels.Length>=4096 && pixels.Length<=64*1024*1024 && RustKernel.Enabled(RustKernel.Glass))
            {
                var pool=System.Buffers.ArrayPool<byte>.Shared;
                var scratch=pool.Rent(pixels.Length);
                try
                {
                    var span=scratch.AsSpan(0,pixels.Length);
                    pixels.CopyTo(span);
                    var table=System.Runtime.InteropServices.MemoryMarshal.AsBytes((dark?Night:Day).AsSpan());
                    if(RustKernel.Process(RustKernel.Glass,table,span,default,dark?1:0,protect?1:0)==pixels.Length/4)
                    {
                        span.CopyTo(pixels);
                        return;
                    }
                }
                finally{pool.Return(scratch,clearArray:true);}
            }
            if(pixels.Length>=512*1024 && Environment.ProcessorCount>=4)
            {
                int half=pixels.Length/8*4;
                System.Threading.Tasks.Parallel.Invoke(
                    ()=>DevelopRange(pixels,dark,protect,0,half),
                    ()=>DevelopRange(pixels,dark,protect,half,pixels.Length));
                return;
            }
            DevelopRange(pixels,dark,protect,0,pixels.Length);
        }

        // 保留独立的逐像素算法作为回退和全色域校验基准。
        internal static void DevelopManaged(byte[] pixels,bool dark,bool protect)=>
            DevelopScalar(pixels,dark,protect,0,pixels.Length);
        private static void DevelopRange(byte[] pixels,bool dark,bool protect,int first,int end)
        {
            if(Avx2.IsSupported && end-first>=1024)
            {
                var block=MemoryMarshal.Cast<byte,Vector128<int>>(pixels.AsSpan(first,end-first));
                DevelopBlocks(block,dark,protect);
                first+=block.Length*16;
            }
            DevelopScalar(pixels,dark,protect,first,end);
        }
        // 每组四个完整的 BGRA 像素，亮度、两步限幅与舍入沿用同样的双精度计算顺序。
        private static void DevelopBlocks(Span<Vector128<int>> blocks,bool dark,bool protect)
        {
            var mask=Vector128.Create(255);
            var pivot=Vector256.Create(dark?0d:255d);
            var table=dark?Night:Day;
            var one=Vector256.Create(1d);
            static Vector128<int> Channel(Vector128<int> difference,Vector256<double> light,Vector256<double> gain)=>
                Avx.ConvertToVector128Int32WithTruncation(light+Avx.ConvertToVector256Double(difference)*gain+Vector256.Create(.5));
            foreach(ref var pixel in blocks)
            {
                var b=pixel&mask;
                var g=(pixel>>>8)&mask;
                var r=(pixel>>>16)&mask;
                var y=(b*19+g*183+r*54+Vector128.Create(128))>>>8;
                var light=Avx.ConvertToVector256Double(y);
                if(protect)light=pivot+(light-pivot)*Vector256.Create(table[y[0]],table[y[1]],table[y[2]],table[y[3]]);
                var top=Avx.ConvertToVector256Double(Vector128.Max(r,Vector128.Max(g,b))-y);
                var bottom=Avx.ConvertToVector256Double(y-Vector128.Min(r,Vector128.Min(g,b)));
                var gain=Vector256.Create(1.4);
                var room=Vector256.Create(255d)-light;
                gain=Vector256.ConditionalSelect(Vector256.GreaterThan(gain*top,room),room/Vector256.Max(top,one),gain);
                gain=Vector256.ConditionalSelect(Vector256.GreaterThan(gain*bottom,light),light/Vector256.Max(bottom,one),gain);
                pixel=(pixel&(mask<<24))|Channel(b-y,light,gain)|(Channel(g-y,light,gain)<<8)|(Channel(r-y,light,gain)<<16);
            }
        }
        private static void DevelopScalar(byte[] pixels,bool dark,bool protect,int first,int end)
        {
            int pivot = dark ? 0 : 255;
            for (int i = first; i < end; i += 4)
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

