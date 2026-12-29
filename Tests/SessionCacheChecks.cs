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
        }
    }
}
