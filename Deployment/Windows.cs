using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using static Volmica.Deployment.Files;

namespace Volmica.Deployment
{
    // 只有安装包内的帮助程序编入这个适配器。测试程序集只链接 Files/Plan/Entries/Transaction。
    internal sealed class WindowsEntries : IEntries
    {
        private const string Key=@"Software\Microsoft\Windows\CurrentVersion\Uninstall\YHMX.SpaceManager";
        private static RegistryKey User()=>RegistryKey.OpenBaseKey(RegistryHive.CurrentUser,RegistryView.Registry64);
        private static bool Numeric(string key)=>key=="NoModify" || key=="NoRepair";
        public Dictionary<string,string> Registration()
        {
            var map=new Dictionary<string,string>();
            using var user=User();
            using var k=user.OpenSubKey(Key,false);
            if(k!=null)
            {
                Check(k.SubKeyCount==0,"安装登记含其他子键");
                foreach(string n in k.GetValueNames())
                {
                    Check(k.GetValueKind(n)==(Numeric(n)?RegistryValueKind.DWord:RegistryValueKind.String),"登记类型不符");
                    map.Add(n,k.GetValue(n,null,RegistryValueOptions.DoNotExpandEnvironmentNames).ToString());
                }
            }
            return map;
        }
        public void ChangeValue(string name,string value)
        {
            using var user=User();
            using var k=user.CreateSubKey(Key,true);
            if(value==null)k.DeleteValue(name,false);
            else if(Numeric(name))k.SetValue(name,int.Parse(value),RegistryValueKind.DWord);
            else k.SetValue(name,value,RegistryValueKind.String);
            k.Flush();
        }
        public void FinishRegistration(bool empty)
        {
            if(!empty)return;
            using var user=User();
            using(var k=user.OpenSubKey(Key,false))
            {
                if(k==null)return;
                Check(k.ValueCount==0 && k.SubKeyCount==0,"卸载项已被修改");
            }
            user.DeleteSubKey(Key,false);
            using var check=user.OpenSubKey(Key,false);
            Check(check==null,"卸载项未移除");
        }

        private static string PathOf(int slot)
        {
            Check(slot==1 || slot==2 || slot==Entries.Desktop,"未知入口");
            var location=slot==Entries.Desktop?Environment.SpecialFolder.DesktopDirectory:Environment.SpecialFolder.Programs;
            string folder=Environment.GetFolderPath(location);
            Check(folder.Length>3 && folder[1]==':' && folder[2]=='\\' && Directory.Exists(folder),"入口位置不可用");
            Parents(folder);
            return Path.Combine(folder,slot==1?"Windows 空间管理器.lnk":"Volmica.lnk");
        }
        public byte[] ReadLink(int slot)
        {
            string file=PathOf(slot);
            if(!Exists(file))return null;
            Check(new FileInfo(file).Length<=262144,"入口内容异常");
            var hash=Hash(file);
            byte[] bytes=File.ReadAllBytes(file);
            Check(hash==Digest(bytes),"入口内容已变化");
            return bytes;
        }
        public void RemoveLink(int slot,string expected)=>Drop(PathOf(slot),expected);
        public void AddLink(int slot,byte[] data)
        {
            string file=PathOf(slot);
            string temp=Path.Combine(Path.GetDirectoryName(file),".Volmica-"+Guid.NewGuid().ToString("N")+".tmp");
            Write(temp,data);
            try{File.Move(temp,file);}
            catch{Drop(temp,Digest(data));throw;}
        }

        [ComImport,Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLink {}
        [ComImport,Guid("000214F9-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ILink
        {
            void GetPath([Out,MarshalAs(UnmanagedType.LPWStr)]StringBuilder name,int capacity,IntPtr findData,int flags);
            void GetIDList(out IntPtr list);
            void SetIDList(IntPtr list);
            void GetDescription([Out,MarshalAs(UnmanagedType.LPWStr)]StringBuilder name,int capacity);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)]string desc);
            void GetWorkingDirectory([Out,MarshalAs(UnmanagedType.LPWStr)]StringBuilder path,int capacity);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)]string path);
            void GetArguments([Out,MarshalAs(UnmanagedType.LPWStr)]StringBuilder args,int capacity);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)]string args);
            void GetHotkey(out short key);
            void SetHotkey(short key);
            void GetShowCmd(out int cmd);
            void SetShowCmd(int cmd);
            void GetIconLocation([Out,MarshalAs(UnmanagedType.LPWStr)]StringBuilder path,int capacity,out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)]string path,int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)]string path,int flags);
            void Resolve(IntPtr hwnd,int flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)]string path);
        }
        private static string Scratch()=>Path.Combine(AppDomain.CurrentDomain.BaseDirectory,Guid.NewGuid().ToString("N")+".lnk");
        public bool PointsTo(byte[] data,string target)
        {
            string file=Scratch();
            var l=(ILink)new ShellLink();
            try
            {
                Write(file,data);
                ((IPersistFile)l).Load(file,0);
                var name=new StringBuilder(32768);
                var args=new StringBuilder(32768);
                l.GetPath(name,name.Capacity,IntPtr.Zero,4); // SLGP_RAWPATH，不调用 Resolve 或启动目标。
                l.GetArguments(args,args.Capacity);
                return args.Length==0 && CI.Equals(name.ToString(),target);
            }
            catch(COMException){return false;}
            finally{Marshal.FinalReleaseComObject(l);Drop(file,Digest(data));}
        }
        public byte[] MakeLink(string target)
        {
            var l=(ILink)new ShellLink();
            string file=Scratch();
            try
            {
                l.SetPath(target);
                l.SetWorkingDirectory(Path.GetDirectoryName(target));
                l.SetIconLocation(target,0);
                l.SetDescription("Volmica");
                ((IPersistFile)l).Save(file,true);
                byte[] data=File.ReadAllBytes(file);
                Drop(file,Digest(data));
                return data;
            }
            finally{Marshal.FinalReleaseComObject(l);}
        }
    }

    internal static class Program
    {
        private static string Resource(string name)
        {
            using var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
            using var reader=new StreamReader(stream,Encoding.UTF8);
            return reader.ReadToEnd();
        }
        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                if(args.Length!=4 || args[0]!="install" && args[0]!="remove" ||
                   args[2]!="silent" && args[2]!="normal" || !Environment.Is64BitProcess)return 4;
                DesktopChoice desktop;
                switch(args[3])
                {
                    case "auto":desktop=DesktopChoice.Auto;break;
                    case "on":desktop=DesktopChoice.On;break;
                    case "off":desktop=DesktopChoice.Off;break;
                    default:return 4;
                }
                if(args[0]=="remove" && desktop!=DesktopChoice.Auto)return 4;
                using var mutex=new Mutex(false,@"Local\YHMX.Volmica.Installation");
                try{if(!mutex.WaitOne(0))return 5;}catch(AbandonedMutexException){}
                try
                {
                    string source=args[0]=="install"?Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"content"):null;
                    string local=Assembly.GetExecutingAssembly().GetManifestResourceInfo("local-predecessor")==null?
                        null:Resource("local-predecessor").Trim();
                    var package=new Package(Resource("version").Trim(),ReadMap(Resource("payload")),ReadMap(Resource("legacy")),local);
                    var action=new Transaction(args[1],package,new WindowsEntries());
                    int code=action.Run(source,args[2]=="silent",desktop);
                    if(code==0 || code==6 && action.Result!=Feedback.Normal)return (int)action.Result;
                    return code;
                }
                finally{mutex.ReleaseMutex();}
            }
            catch(Exception ex)
            {
                var feedback=Transaction.Explain(ex);
                return feedback==Feedback.Normal?4:(int)feedback;
            }
        }
    }
}
