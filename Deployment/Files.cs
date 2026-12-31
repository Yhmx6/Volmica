using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Runtime.InteropServices;
using System.ComponentModel;
using Microsoft.Win32.SafeHandles;

namespace Volmica.Deployment
{
    // 帮助程序向向导返回具体结果。向导仍对外使用原有静默退出码。
    internal enum Feedback
    {
        Normal=0, DesktopReady=10, DesktopConflict=11, DesktopUnavailable=12, DesktopRemoved=13, Resumed=14,
        Folder=20, Changed=21, Space=22, Access=23, InUse=24, Payload=25, DesktopBusy=26, Version=27
    }
    internal class Blocked : IOException
    {
        internal readonly Feedback Reason;
        internal Blocked(Feedback reason,string message):base(message){Reason=reason;}
    }

    // 产品目录中只允许改动清单内的普通文件。绝不递归清理目录。
    internal static class Files
    {
        internal static readonly StringComparer CI=StringComparer.OrdinalIgnoreCase;
        internal const string App="Volmica.exe",OldApp="SpaceManager.exe",Remove="卸载Volmica.exe",
            OldRemove="卸载空间管理器.exe",Marker="SpaceManager.install.ini",Product="YHMX.Volmica.3",
            PreviousProduct="YHMX.Volmica.2",Legacy="YHMX.SpaceManager",ModernProduct="YHMX.Volmica.4";
        internal static readonly string[] Shared={
            "Microsoft.Data.Sqlite.dll","SQLitePCLRaw.core.dll","SQLitePCLRaw.provider.e_sqlite3.dll",
            "e_sqlite3.dll","System.Buffers.dll","System.Memory.dll","System.Numerics.Vectors.dll",
            "System.Runtime.CompilerServices.Unsafe.dll","VirtualizingWrapPanel.dll","使用说明.html",
            @"ThirdParty\关于第三方组件.txt",@"ThirdParty\Apache-2.0.txt",@"ThirdParty\MIT-dotnet.txt",
            @"ThirdParty\NSIS.txt",@"ThirdParty\SQLite.txt",@"ThirdParty\VirtualizingWrapPanel-MIT.txt"
        };
        internal static readonly string[] Payload=Shared.Concat(new[]{App,App+".config","LICENSE.txt"}).ToArray();
        internal static readonly string[] Previous=Shared.Concat(new[]{OldApp,OldApp+".config"}).ToArray();
        internal static readonly HashSet<string> Allowed=new HashSet<string>(Payload.Concat(Previous).Concat(new[]{Remove,OldRemove,Marker}),StringComparer.Ordinal);
        // 现代包的清单随安装组件嵌入。只承认固定格式的相对路径，绝不从待安装目录补充名单。
        internal static bool ImageName(string name)
        {
            if(string.IsNullOrEmpty(name) || name.Length>120 || name.Contains(".."))return false;
            if(name=="使用说明.html" || name==@"ThirdParty\关于第三方组件.txt")return true;
            if(name.Any(c=>!(c>='a' && c<='z' || c>='A' && c<='Z' || c>='0' && c<='9' ||
                c=='.' || c=='-' || c=='_' || c=='\\')))return false;
            var parts=name.Split('\\');
            if(parts.Any(x=>x.Length==0 || x.EndsWith(".",StringComparison.Ordinal)))return false;
            if(parts.Length==1)
                return name==App || name=="createdump.exe" || name=="LICENSE.txt" ||
                    name=="Volmica.deps.json" || name=="Volmica.runtimeconfig.json" ||
                    name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase);
            if(parts[0]=="ThirdParty")
                return parts.Length==2 && (parts[1].EndsWith(".txt",StringComparison.OrdinalIgnoreCase) ||
                    parts[1]=="microsoft.windowsdesktop.app.runtime.win-x64-LICENSE") ||
                    name==@"ThirdParty\Rust\COPYRIGHT-library.html" ||
                    parts.Length==4 && parts[1]=="Rust" && parts[2]=="licenses" && parts[3].EndsWith(".txt",StringComparison.Ordinal);
            return parts.Length==2 && parts[1].EndsWith(".resources.dll",StringComparison.Ordinal) &&
                new[]{"cs","de","es","fr","it","ja","ko","pl","pt-BR","ru","tr","zh-Hans","zh-Hant"}.Contains(parts[0]);
        }
        internal static string[] Folders(IEnumerable<string> names)
        {
            var dirs=new HashSet<string>(StringComparer.Ordinal);
            foreach(string name in names)
                for(string d=Path.GetDirectoryName(name);!string.IsNullOrEmpty(d);d=Path.GetDirectoryName(d))dirs.Add(d);
            return dirs.OrderBy(x=>x.Length).ThenBy(x=>x,CI).ToArray();
        }
        internal static void Check(bool ok,string reason){if(!ok)throw new InvalidDataException(reason);}
        internal static void Require(bool ok,Feedback reason,string message)
        {
            if(!ok)throw new Blocked(reason,message);
        }
        internal static bool Exists(string path)
        {
            try{
                var flags=File.GetAttributes(path);
                Check((flags & FileAttributes.ReparsePoint)==0,"不处理重解析点");
                return true;
            }
            catch(FileNotFoundException){return false;}
            catch(DirectoryNotFoundException){return false;}
        }
        internal static void Parents(string dir)
        {
            for(var d=new DirectoryInfo(dir);d!=null;d=d.Parent)
                if(Exists(d.FullName))Check(Directory.Exists(d.FullName),"目录被文件占用");
        }
        internal static string Target(string path)
        {
            Require(!string.IsNullOrWhiteSpace(path) && path.Length>=4 && path.Length<=175 &&
                path[1]==':' && path[2]=='\\' && path.IndexOf(':',2)<0 && !path.Contains("\"") &&
                CI.Equals(Path.GetFullPath(path),path) &&
                path.Substring(3).Split('\\').All(x=>x.Length>0 && !x.EndsWith(".") && !x.EndsWith(" ")),Feedback.Folder,"需要独立的本机目录");
            var disk=new DriveInfo(Path.GetPathRoot(path));
            Require(disk.DriveType==DriveType.Fixed && CI.Equals(disk.DriveFormat,"NTFS"),Feedback.Folder,"需要本机 NTFS 固定卷");
            try{Parents(path);}
            catch(InvalidDataException){throw new Blocked(Feedback.Folder,"安装路径包含不安全的目录或文件");}
            return path;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Identity
        {
            public uint Flags;
            public System.Runtime.InteropServices.ComTypes.FILETIME Created,Accessed,Written;
            public uint Serial,SizeHigh,SizeLow,Links,High,Low;
        }
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle h,out Identity result);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint create,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle handle,int kind,byte[] data,uint length);
        internal static string Hex(byte[] bytes)=>BitConverter.ToString(bytes).Replace("-","");
        internal static string Digest(byte[] data){using var hash=SHA256.Create();return Hex(hash.ComputeHash(data));}
        private static string ReadHash(FileStream s)
        {
            Check(GetFileInformationByHandle(s.SafeFileHandle,out var id) && id.Links==1 &&
                (id.Flags & (uint)(FileAttributes.Directory|FileAttributes.ReparsePoint))==0,"文件身份异常");
            using var hash=SHA256.Create();
            return Hex(hash.ComputeHash(s));
        }
        internal static string Hash(string file,bool exclusive=false)
        {
            Parents(Path.GetDirectoryName(file));
            if(!Exists(file))return null;
            using var s=new FileStream(file,FileMode.Open,FileAccess.Read,exclusive?FileShare.None:FileShare.Read);
            return ReadHash(s);
        }
        // 解包后短暂的共享冲突只能在获取独占句柄前重试。持久占用仍保留事务现场。
        private static Microsoft.Win32.SafeHandles.SafeFileHandle OpenForDrop(string file)
        {
            for(int attempt=0;;attempt++)
            {
                var h=CreateFileW(file,0x80010000,0,IntPtr.Zero,3,0x200000,IntPtr.Zero);
                if(!h.IsInvalid)return h;
                int error=Marshal.GetLastWin32Error();
                h.Dispose();
                if(error!=32 || attempt>=5)throw new Win32Exception(error);
                System.Threading.Thread.Sleep(20<<attempt);
                Parents(Path.GetDirectoryName(file));
            }
        }
        internal static void Drop(string file,string expected)
        {
            Parents(Path.GetDirectoryName(file));
            if(!Exists(file))return;
            using var h=OpenForDrop(file);
            using(var stream=new FileStream(h,FileAccess.Read))
            {
                Check(ReadHash(stream)==expected,"文件已更改，保留现场");
                if(!SetFileInformationByHandle(h,4,BitConverter.GetBytes(1),4))throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            Check(!Exists(file),"文件尚未移除");
        }
        internal static void Write(string file,byte[] data)
        {
            Parents(Path.GetDirectoryName(file));
            using var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            output.Write(data,0,data.Length);
            output.Flush(true);
        }
        internal static void Move(string from,string to,string sha)
        {
            Parents(Path.GetDirectoryName(to));
            Check(sha!=null && Hash(from,true)==sha && !Exists(to),"切换前文件被修改或位置已占用");
            File.Move(from,to);
            Check(!Exists(from) && Hash(to)==sha,"切换结果不符");
        }
        internal static Dictionary<string,string> ReadMap(string text)
        {
            return text.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)
                .Select(x=>x.Split(new[]{' '},2)).ToDictionary(x=>x[0],x=>x[1],StringComparer.Ordinal);
        }
        internal static bool Same(Dictionary<string,string> a,Dictionary<string,string> b)=>
            a.Count==b.Count && a.All(x=>b.TryGetValue(x.Key,out var v) && x.Value==v);
    }
}
