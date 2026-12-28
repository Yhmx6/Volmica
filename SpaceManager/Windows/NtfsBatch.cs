using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace SpaceManager
{
    internal sealed class NtfsBatch : IDisposable
    {
        // 预读有上限，大目录及不支持批读的系统尽早回到流式枚举。
        private const int DirectoryInfo=19, RestartInfo=20, NoMoreFiles=18, NameOffset=88, MaxItems=4096;
        private const uint ListDirectory=1;
        internal const int RefreshLimit=8192;
        internal bool Refresh {get;set;}
        private readonly byte[] buffer=new byte[65536];
        private readonly List<DiskItem> entries=new List<DiskItem>(256);
        private volatile bool disabled;

        [StructLayout(LayoutKind.Sequential)]
        internal struct Stat
        {
            internal ulong Id;
            internal long Created,Accessed,Modified,Changed,Allocated,Length;
            internal uint Flags,ReparseTag,Links,EffectiveAccess;
        }

        [DllImport("kernel32.dll",SetLastError=true,ExactSpelling=true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int kind,
            [Out] byte[] data,int size);

        // 相对已验证目录查询，禁止跟随重解析。Win10 1709 起有 FileStatInformation。
        private SafeFileHandle parent;
        private const int StatInfo=68, StatSize=72;
        private const uint CaseInsensitive=0x40, DontReparse=0x1000;

        [StructLayout(LayoutKind.Sequential)]
        private struct ObjectAttributes
        {
            internal int Size;
            internal IntPtr Root,Name;
            internal uint Attributes;
            internal IntPtr Security,QualityOfService;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoStatus
        {
            internal IntPtr Status,Information;
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("ntdll.dll",ExactSpelling=true)]
        private static extern int NtQueryInformationByName(ref ObjectAttributes attributes,out IoStatus io,
            out Stat stat,int size,int kind);

        public void Dispose()
        {
            parent?.Dispose();
            parent=null;
        }

        internal bool TryRead(string path,string key,CancellationToken stop,out IEnumerable<DiskItem> items)
        {
            Dispose();
            items=null;
            entries.Clear();
            if(disabled || IntPtr.Size!=8)return false;
            SafeFileHandle handle=null;
            stop.ThrowIfCancellationRequested();
            try
            {
                handle=Ntfs.Open(path,Ntfs.ReadAttributes|ListDirectory);
                var folder=Ntfs.Fact(handle,path);
                if(!folder.Folder || folder.TagKey!=key || folder.Key.High!=0)return false;
                int kind=RestartInfo;
                while(true)
                {
                    stop.ThrowIfCancellationRequested();
                    if(!GetFileInformationByHandleEx(handle,kind,buffer,buffer.Length))
                    {
                        int error=Marshal.GetLastWin32Error();
                        if(error is 1 or 50 or 87)disabled=true;
                        if(error!=NoMoreFiles || kind==RestartInfo)return false;
                        parent=handle;
                        items=entries;
                        return true;
                    }
                    if(!Decode(buffer,path,folder.Key.Volume,entries,stop,Refresh?RefreshLimit:MaxItems))return false;
                    kind=DirectoryInfo;
                }
            }
            catch(Exception e)when(e is Win32Exception or IOException or UnauthorizedAccessException or NotSupportedException)
            {return false;}
            catch(Exception e)when(e is DllNotFoundException or EntryPointNotFoundException)
            {disabled=true;return false;}
            finally { if(handle!=parent)handle?.Dispose(); }
        }

        internal static bool Decode(byte[] block,string path,ulong volume,List<DiskItem> rows,CancellationToken stop,int limit=MaxItems)
        {
            for(int p=0;;)
            {
                stop.ThrowIfCancellationRequested();
                int rest=block.Length-p;
                if(rest<NameOffset)return false;
                int next=BitConverter.ToInt32(block,p);
                int size=BitConverter.ToInt32(block,p+60);
                if(size<2 || size>510 || (size&1)!=0 || size>rest-NameOffset ||
                   (next!=0 && ((next&7)!=0 || next<NameOffset+size || next>rest-NameOffset)))return false;
                var name=System.Text.Encoding.Unicode.GetString(block,p+NameOffset,size);
                if(name.IndexOf('\0')>=0 || name.IndexOf('\\')>=0 || name.IndexOf('/')>=0 ||
                   name.IndexOf(':')>=0 || name.IndexOf('\uFFFD')>=0)return false;
                if(name!="." && name!="..")
                {
                    if(rows.Count>=limit)return false;
                    uint flags=BitConverter.ToUInt32(block,p+56);
                    long length=BitConverter.ToInt64(block,p+40), modified=BitConverter.ToInt64(block,p+24);
                    var fact=new FileFact(new FileKey(volume,BitConverter.ToUInt64(block,p+72),BitConverter.ToUInt64(block,p+80)),
                        length,BitConverter.ToInt64(block,p+48),BitConverter.ToInt64(block,p+8),modified,
                        BitConverter.ToInt64(block,p+32),flags,1);
                    var eligible=Eligible(fact) && BitConverter.ToUInt32(block,p+68)==0 &&
                        !name.EndsWith(".",StringComparison.Ordinal) && !name.EndsWith(" ",StringComparison.Ordinal);
                    rows.Add(new DiskItem(Ntfs.Combine(path,name),flags,length,modified,eligible?fact:(FileFact?)null,name));
                }
                if(next==0)return true;
                p+=next;
            }
        }

        private static bool Eligible(FileFact f)=>f.Key.Low!=0 && f.Key.High==0 && f.Key.Volume!=0 &&
            f.Size>=0 && f.Allocated>=0 && f.Created>0 && f.Changed>0 && f.Modified>0 &&
            f.Links==1 && (f.Flags&~(Ntfs.ReadOnly|Ntfs.Hidden|0x20u|0x80u|0x2000u))==0;

        internal static bool Matches(FileFact f,Stat s)=>Eligible(f) && s.ReparseTag==0 && s.Links==1 &&
            (s.EffectiveAccess&Ntfs.ReadAttributes)!=0 && s.Id==f.Key.Low && s.Flags==f.Flags &&
            s.Created==f.Created && s.Modified==f.Modified && s.Changed==f.Changed &&
            s.Length==f.Size && s.Allocated==f.Allocated;

        internal bool Confirm(string name,FileFact candidate)
        {
            if(disabled || parent==null || name.Length is 0 or >255)return false;
            // x64 UNICODE_STRING 是两个字节长度、两个字节容量和偏移 8 处的缓冲区指针。
            // 名称由 Decode 检查过，只含一个目录项。并行读取完当前批次才会关闭父目录。
            IntPtr text=IntPtr.Zero, descriptor=IntPtr.Zero;
            try
            {
                text=Marshal.StringToHGlobalUni(name);
                descriptor=Marshal.AllocHGlobal(16);
                short bytes=(short)(name.Length*2);
                Marshal.WriteInt16(descriptor,bytes);
                Marshal.WriteInt16(descriptor,2,bytes);
                Marshal.WriteIntPtr(descriptor,8,text);
                var obj=new ObjectAttributes{Size=48,Root=parent.DangerousGetHandle(),Name=descriptor,
                    Attributes=CaseInsensitive|DontReparse};
                int rc=NtQueryInformationByName(ref obj,out var io,out var stat,StatSize,StatInfo);
                if(rc==0 && io.Status==IntPtr.Zero && io.Information.ToInt64()==StatSize)return Matches(candidate,stat);
                // 此系统缺少该类查询。当前项与后续项继续通过完整文件句柄核实。
                if((uint)rc is 0xC0000003u or 0xC0000002u or 0xC00000BBu)disabled=true;
            }
            catch(Exception e)when(e is DllNotFoundException or EntryPointNotFoundException)
            {disabled=true;}
            finally
            {
                GC.KeepAlive(parent);
                Marshal.FreeHGlobal(descriptor);
                Marshal.FreeHGlobal(text);
            }
            return false;
        }
    }
}
