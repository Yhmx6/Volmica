using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace SpaceManager
{
    // 每份资料只留最近一张内置光照底片。读取、校验和更新全在后台进行。
    // 仅保存固定长度的 Pbgra32 像素，不反序列化控件、图像文件或任意对象。
    internal sealed class LightingCache
    {
        internal const string FileName="Volmica-light.cache";
        private const int Limit=768*576*4;
        private const long Header=0x31544550414D4C56;
        private readonly string directory,path;
        private readonly Task reading;
        private bool fromDisk;
        private (string key,byte[] pixels) latest;
        private readonly object gate=new object();
        private bool writing;
        private Task writer=Task.CompletedTask;
        internal Task Loaded=>reading;
        internal bool Restored {get;private set;}
        internal Task Saved {get {lock(gate)return writer;}}

        internal LightingCache(string folder)
        {
            directory=folder;
            path=Path.Combine(folder,FileName);
            // 不让已完成的 Task 长期引用启动底片。窗口先生成新图时，慢读不能把它覆盖掉。
            reading=Task.Run(()=>
            {
                var old=Read();
                if(old.Item1==null)return;
                lock(gate)
                {
                    if(latest.pixels!=null)return;
                    latest=old;
                    fromDisk=true;
                }
            });
        }
        internal static string Key(string mode,bool night,int frost,int transmission,int width,int height,double scale)
        {
            if(mode is not ("default" or "sky" or "dawn" or "forest"))return null;
            return FormattableString.Invariant($"{typeof(LightingCache).Module.ModuleVersionId:N}/{mode}/{night}/{frost}/{transmission}/{width}/{height}/{scale:R}");
        }
        // 预判是否需要计算时，不能把尚未真正使用的缓存计为恢复成功。
        internal bool Contains(string key,int length)=>TryGet(key,length,out _,false);
        internal bool TryGet(string key,int length,out byte[] pixels)=>TryGet(key,length,out pixels,true);
        private bool TryGet(string key,int length,out byte[] pixels,bool use)
        {
            pixels=null;
            if(key==null || length<1 || length>Limit)return false;
            lock(gate)
            {
                if(latest.key!=key || latest.pixels.Length!=length)return false;
                pixels=latest.pixels;
                if(use && fromDisk)Restored=true;
                return true;
            }
        }
        internal void Remember(string key,byte[] pixels)
        {
            if(key==null || pixels==null || pixels.Length<1 || pixels.Length>Limit)return;
            lock(gate)
            {
                latest=(key,pixels);
                fromDisk=false;
                if(writing)return;
                writing=true;
                writer=Task.Run(WriteLatest);
            }
        }
        private static bool Recoverable(Exception ex)=>ex is IOException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or System.Security.SecurityException or NotSupportedException or
            InvalidOperationException or ArgumentException or CryptographicException;
        private (string,byte[]) Read()
        {
            try
            {
                if(!File.Exists(path) || !Ntfs.CheckDatabasePath(path))return default;
                using var handle=Ntfs.Open(path,0x80000000,1);
                var info=Ntfs.Fact(handle,path);
                if(info.Folder || info.Links!=1 || !Ntfs.Same(Ntfs.FinalName(handle),path))return default;
                using var stream=new FileStream(handle,FileAccess.Read);
                using var reader=new BinaryReader(stream);
                if(stream.Length>Limit+256 || reader.ReadInt64()!=Header)return default;
                int n=reader.ReadByte();
                if(n<1 || n>160)return default;
                var key=Encoding.ASCII.GetString(reader.ReadBytes(n));
                var digest=reader.ReadBytes(32);
                long length=stream.Length-stream.Position;
                if(length<1 || length>Limit)return default;
                byte[] bytes=reader.ReadBytes((int)length);
                if(bytes.Length==length && Checksum(key,bytes).SequenceEqual(digest))return (key,bytes);
            }
            catch(Exception ex) when(Recoverable(ex)) { }
            return default;
        }
        private static byte[] Checksum(string key,byte[] data)
        {
            using var sha=SHA256.Create();
            sha.TransformBlock(data,0,data.Length,null,0);
            var label=Encoding.ASCII.GetBytes(key);
            sha.TransformFinalBlock(label,0,label.Length);
            return sha.Hash;
        }
        private async Task WriteLatest()
        {
            while(true)
            {
                // 连续调整窗口或滑杆时合并写入。
                await Task.Delay(300).ConfigureAwait(false);
                (string key,byte[] pixels) next;
                lock(gate)next=latest;
                try { Publish(next.key,next.pixels); }
                catch(Exception ex) when(Recoverable(ex)) { }
                lock(gate)
                {
                    if(latest.pixels!=next.pixels || latest.key!=next.key)continue;
                    writing=false;
                    return;
                }
            }
        }
        private void Publish(string key,byte[] pixels)
        {
            var label=Encoding.ASCII.GetBytes(key);
            if(label.Length<1 || label.Length>160)return;
            using var hold=Ntfs.HoldBackupDirectory(directory);
            bool exists=Ntfs.CheckDatabasePath(path);
            // 只改独占句柄已核实的本程序缓存。中断或磁盘写满时，校验失败会直接重算。
            using var stream=exists
                ? new FileStream(Ntfs.Open(path,0xC0000000,0),FileAccess.ReadWrite)
                : new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
            var info=Ntfs.Fact(stream.SafeFileHandle,path);
            if(info.Folder || info.Links!=1 || !Ntfs.Same(Ntfs.FinalName(stream.SafeFileHandle),path))return;
            if(exists)
            {
                using var check=new BinaryReader(stream,Encoding.ASCII,true);
                if(check.ReadInt64()!=Header || stream.Length>Limit+256)return;
                stream.Position=0;
            }
            using var output=new BinaryWriter(stream,Encoding.ASCII,true);
            output.Write(Header);
            output.Write((byte)label.Length);
            output.Write(label);
            output.Write(Checksum(key,pixels));
            output.Write(pixels);
            stream.SetLength(stream.Position);
        }
    }
}
