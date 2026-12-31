using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static int ImageCheck()
        {
            bool native=Environment.GetEnvironmentVariable("VOLMICA_RUST") is "all" or "image";
            using var process=Process.GetCurrentProcess();
            Console.WriteLine($"HOST avx2={System.Runtime.Intrinsics.X86.Avx2.IsSupported} processors={Environment.ProcessorCount}");
            var random=new Random(19);
            BitmapSource Sample(int w,int h,PixelFormat format)
            {
                int width=w*format.BitsPerPixel/8;
                var data=new byte[width*h];
                random.NextBytes(data);
                var image=BitmapSource.Create(w,h,96,96,format,null,data,width);
                image.Freeze();
                return image;
            }
            byte[] Pixels(BitmapSource image)
            {
                byte[] bytes=new byte[image.PixelWidth*image.PixelHeight*4];
                image.CopyPixels(bytes,4*image.PixelWidth,0);
                return bytes;
            }
            foreach(var format in new[]{PixelFormats.Bgr24,PixelFormats.Bgr32,PixelFormats.Bgra32,PixelFormats.Gray8})
            foreach(var width in new[]{1,3,63,256,513})
            {
                var source=Sample(width,39,format);
                var actual=LocalDecoder.Freeze(source,1024);
                var expected=new FormatConvertedBitmap(source,PixelFormats.Pbgra32,null,0);
                Require(actual.IsFrozen && actual.DpiX==96 && actual.DpiY==96 && actual.Format==PixelFormats.Pbgra32);
                Require(Pixels(actual).SequenceEqual(Pixels(expected)));
                var small=LocalDecoder.Freeze(source,32);
                Require(small.IsFrozen && Math.Max(small.PixelWidth,small.PixelHeight)<=32);
                double ratio=32d/Math.Max(width,39);
                var scaled=new TransformedBitmap(source,new ScaleTransform(ratio,ratio));
                Require(Pixels(small).SequenceEqual(Pixels(new FormatConvertedBitmap(scaled,PixelFormats.Pbgra32,null,0))));
            }
            using var file=new MemoryStream();
            var encoder=new BmpBitmapEncoder();
            var original=Sample(511,157,PixelFormats.Bgr24);
            encoder.Frames.Add(BitmapFrame.Create(original));
            encoder.Save(file);file.Position=0;
            var frame=LocalDecoder.Picture(file,512);
            Require(Pixels(frame).SequenceEqual(Pixels(new FormatConvertedBitmap(original,PixelFormats.Pbgra32,null,0))));
            using var broken=new MemoryStream(new byte[16]);
            Require(LocalDecoder.Picture(broken,256)==null);
            long thumb=RustKernel.Calls(RustKernel.Thumbnail);
            Require(native?thumb>=10:thumb==0);
            Console.WriteLine("QUALITY pixel formats=4 widths=5 bmp=ok invalid=ok calls="+thumb);
            var held=LocalDecoder.Freeze(original,512);
            var preserved=Pixels(held);
            var plate=Sample(511,157,PixelFormats.Pbgra32);
            var before=Pixels(plate);
            var input=Sample(512,512,PixelFormats.Bgr24);
            var cpu=process.TotalProcessorTime;
            var timer=Stopwatch.StartNew();
            for(int i=0;i<128;i++)Require(LocalDecoder.Freeze(input,512).IsFrozen);
            timer.Stop();
            process.Refresh();
            Console.WriteLine($"THUMB ms={timer.Elapsed.TotalMilliseconds:F3} cpu={(process.TotalProcessorTime-cpu).TotalMilliseconds:F3} peak={process.PeakWorkingSet64} work={process.WorkingSet64}");
            // 按红色分段遍历全部 RGB 组合，四套参数，透明度使用变化值。
            var sourcePixels=new byte[1024*1024*4];
            var expectedPixels=new byte[sourcePixels.Length];
            var actualPixels=new byte[sourcePixels.Length];
            var elapsed=TimeSpan.Zero;
            cpu=process.TotalProcessorTime;
            foreach(bool dark in new[]{false,true})
            foreach(bool protect in new[]{false,true})
            for(int step=0;step<16;step++)
            {
                for(int i=0;i<sourcePixels.Length/4;i++)
                {
                    sourcePixels[4*i]=(byte)i;
                    sourcePixels[4*i+1]=(byte)(i>>8);
                    sourcePixels[4*i+2]=(byte)((step<<4)+(i>>16));
                    sourcePixels[4*i+3]=(byte)(i%251);
                }
                sourcePixels.CopyTo(actualPixels,0);
                sourcePixels.CopyTo(expectedPixels,0);
                Glass.DevelopManaged(expectedPixels,dark,protect);
                timer.Restart();
                Glass.Develop(actualPixels,dark,protect);
                timer.Stop();
                elapsed+=timer.Elapsed;
                Require(actualPixels.AsSpan().SequenceEqual(expectedPixels));
            }
            Require(Pixels(held).SequenceEqual(preserved));
            long glass=RustKernel.Calls(RustKernel.Glass);
            Eq(glass,native?64L:0L);
            process.Refresh();
            Console.WriteLine($"GLASS pixels={64*1024*1024} calls={glass} ms={elapsed.TotalMilliseconds:F3} cpuWithReference={(process.TotalProcessorTime-cpu).TotalMilliseconds:F3} peak={process.PeakWorkingSet64} work={process.WorkingSet64}");
            // 与地图使用同一个冻结的恢复源，覆盖非二次幂尺寸和重复租用。
            var fromSource=(byte[])before.Clone();
            var method=typeof(Glass).GetMethod("Develop",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic,
                null,new[]{typeof(byte[]),typeof(bool),typeof(bool),typeof(BitmapSource)},null);
            if(method!=null)
            {
                method.Invoke(null,new object[]{fromSource,true,true,plate});
                Glass.DevelopManaged(before,true,true);
                Require(fromSource.AsSpan().SequenceEqual(before));
                Console.WriteLine("SOURCE frozen=ok buffer=ok");
            }
            GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
            process.Refresh();
            Console.WriteLine($"PASS image afterGcWork={process.WorkingSet64} afterGcPrivate={process.PrivateMemorySize64} managed={GC.GetTotalMemory(false)}");
            return 0;
        }
    }
}
