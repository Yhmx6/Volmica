using System;
using System.IO;
using System.Linq;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void SessionCacheChecks()
        {
            Case("LC01 • 内置底片可跨窗口复用，亮暗、尺寸、壁纸与参数隔离",()=>
            {
                string folder=Dir("光照");
                var cache=new LightingCache(folder);
                var data=Enumerable.Range(0,256).Select(i=>(byte)i).ToArray();
                string Key(string name="default",bool night=false,int frost=58,int w=8)=>
                    LightingCache.Key(name,night,frost,0,w,8,.58);
                Require(Key("picture")==null && Key("color")==null);
                Require(!cache.TryGet(Key(),data.Length,out _));
                cache.Remember(Key(),data);
                cache.Saved.GetAwaiter().GetResult();
                var next=new LightingCache(folder);
                next.Loaded.GetAwaiter().GetResult();
                Require(next.TryGet(Key(),data.Length,out var pixels) && pixels.SequenceEqual(data));
                foreach(string key in new[]{Key(night:true),Key("sky"),Key(frost:59),Key(w:7)})
                    Require(!next.TryGet(key,data.Length,out _));
                Require(!next.TryGet(Key(),data.Length-1,out _));
                next.Remember(Key("sky"),data);
                next.Remember(Key("forest"),data);
                next.Saved.GetAwaiter().GetResult();
                var final=new LightingCache(folder);
                final.Loaded.GetAwaiter().GetResult();
                Require(final.TryGet(Key("forest"),data.Length,out _) && !final.TryGet(Key(),data.Length,out _));
                Require(Directory.GetFiles(folder).Length==1);
            });
            Case("LC02 • 损坏底片自动失效，保留未知同名文件",()=>
            {
                string folder=Dir("光照异常");
                string path=Path.Combine(folder,LightingCache.FileName);
                var key=LightingCache.Key("dawn",false,55,15,8,8,.58);
                var cache=new LightingCache(folder);
                cache.Remember(key,new byte[256]);
                cache.Saved.GetAwaiter().GetResult();
                var file=File.ReadAllBytes(path);
                file[file.Length-1]^=1;
                File.WriteAllBytes(path,file);
                var broken=new LightingCache(folder);
                broken.Loaded.GetAwaiter().GetResult();
                Require(!broken.TryGet(key,256,out _));
                File.WriteAllText(path,"foreign data");
                broken.Remember(key,new byte[256]);
                broken.Saved.GetAwaiter().GetResult();
                Eq(File.ReadAllText(path),"foreign data");
            });
            Case("LC03 • 光照底片替换后释放旧尺寸，后台读取不能覆盖新底片",()=>
            {
                string folder=Dir("光照替换");
                var day=LightingCache.Key("default",false,58,0,8,8,.58);
                var night=LightingCache.Key("default",true,58,0,8,8,.58);
                var seed=new LightingCache(folder);
                seed.Remember(day,new byte[256]);
                seed.Saved.GetAwaiter().GetResult();
                var cache=new LightingCache(folder);
                cache.Loaded.GetAwaiter().GetResult();
                Require(cache.TryGet(day,256,out _));
                var pixels=new byte[256];
                cache.Remember(night,pixels);
                cache.Saved.GetAwaiter().GetResult();
                Require(!cache.TryGet(day,256,out _) && cache.TryGet(night,256,out var found) && found==pixels);
                var racing=new LightingCache(folder);
                racing.Remember(day,pixels);
                racing.Loaded.GetAwaiter().GetResult();
                racing.Saved.GetAwaiter().GetResult();
                Require(racing.TryGet(day,256,out found) && found==pixels && !racing.TryGet(night,256,out _));
            });
            Case("LC04 • 复用边缘像素缓冲不污染空白区或已冻结图像",()=>
            {
                const int w=113,h=85;
                System.Windows.Media.Imaging.BitmapSource Render(bool mark)
                {
                    using var scratch=new EdgeTexture(w,h,4,3);
                    Require(scratch.ByteCount==w*h*4);
                    if(mark)scratch.Set(1,0,14,32,128,255);
                    return (System.Windows.Media.Imaging.BitmapSource)scratch.Freeze();
                }
                var image=Render(true);
                var blank=Render(false);
                var pixels=new byte[w*h*4];
                blank.CopyPixels(pixels,w*4,0);
                Require(blank.IsFrozen && pixels.All(b=>b==0));
                image.CopyPixels(pixels,w*4,0);
                Require(image.IsFrozen && pixels[4]==14 && pixels[5]==32 && pixels[6]==128 && pixels[7]==255);
                long begin=GC.GetAllocatedBytesForCurrentThread();
                for(int i=0;i<16;i++)Render(i%2==0);
                long bytes=GC.GetAllocatedBytesForCurrentThread()-begin;
                Console.WriteLine("16 次边缘纹理分配 "+bytes+" B");
                Require(bytes<16L*w*h*4);
            });
        }
    }
}
