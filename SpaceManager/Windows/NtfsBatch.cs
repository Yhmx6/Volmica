using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Diagnostics;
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
        internal Action<string,long> Profile {get;set;}
        private static long accepted,overLimit;
        internal static long AcceptedRows=>Interlocked.Read(ref accepted);
        internal static long LimitFallbacks=>Interlocked.Read(ref overLimit);
        private readonly byte[] buffer=new byte[65536];
        private readonly List<DiskItem> entries=new List<DiskItem>(256);
        private volatile bool disabled;
        // 仅限当前枚举器所在线程在批次内借阅，结束或回退后不再可用。
        internal IReadOnlyList<DiskItem> Members=>parent==null?null:entries;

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

        // 仅在当前层的枚举器和并行核验都已退出之后调用。保留临时数组，
        // 不让下一层的读取沿用上一个目录的句柄、成员或名称字节。
        internal void EndRefresh()
        {
            Dispose();
            entries.Clear();
            Array.Clear(buffer);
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
                // 与增量共用目录上限。很长的父路径避免在 8192 项中反复展开。
                int limit=path.Length<=512?RefreshLimit:MaxItems;
                int kind=RestartInfo;
                while(true)
                {
                    stop.ThrowIfCancellationRequested();
                    long started=Profile==null?0:Stopwatch.GetTimestamp();
                    if(!GetFileInformationByHandleEx(handle,kind,buffer,buffer.Length))
                    {
                        int error=Marshal.GetLastWin32Error();
                        if(error is 1 or 50 or 87)disabled=true;
                        if(error!=NoMoreFiles || kind==RestartInfo)return false;
                        parent=handle;
                        Interlocked.Add(ref accepted,entries.Count);
                        items=entries;
                        return true;
                    }
                    Profile?.Invoke("read",Stopwatch.GetTimestamp()-started);
                    started=Profile==null?0:Stopwatch.GetTimestamp();
                    bool ok=Decode(buffer,path,folder.Key.Volume,entries,stop,limit,Profile);
                    Profile?.Invoke("decode",Stopwatch.GetTimestamp()-started);
                    if(!ok)return false;
                    kind=DirectoryInfo;
                }
            }
            catch(Exception e)when(e is Win32Exception or IOException or UnauthorizedAccessException or NotSupportedException)
            {return false;}
            catch(Exception e)when(e is DllNotFoundException or EntryPointNotFoundException)
            {disabled=true;return false;}
            finally { if(handle!=parent)handle?.Dispose(); }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Metadata
        {
            internal int Offset,Size;
            internal uint Flags,Tag;
            internal ulong Low,High;
            internal long Created,Modified,Changed,Length,Allocated;
        }

        private static bool? NativePage(byte[] block,string path,ulong volume,List<DiskItem> rows,CancellationToken stop,int limit,Action<string,long> profile)
        {
            if(block.Length<90 || block.Length>65536)return null;
            var pool=System.Buffers.ArrayPool<Metadata>.Shared;
            var page=pool.Rent(1+block.Length/96);
            try
            {
                long started=profile==null?0:Stopwatch.GetTimestamp();
                int count=RustKernel.Process(RustKernel.DirectoryPage,block,MemoryMarshal.AsBytes(page.AsSpan()),stop);
                profile?.Invoke("interop",Stopwatch.GetTimestamp()-started);
                if(count<0 || count>page.Length)return null;
                if(count>limit-rows.Count){Interlocked.Increment(ref overLimit);return false;}
                // 在加入第一项前校验整页。名称始终从本次 Win32 缓冲区读取。
                int seen=0;
                for(int at=0;;)
                {
                    int next=BitConverter.ToInt32(block,at),size=BitConverter.ToInt32(block,at+60);
                    if(size is <2 or >510 || (size&1)!=0 || at+88+size>block.Length)return null;
                    var name=MemoryMarshal.Cast<byte,char>(block.AsSpan(at+88,size));
                    if(!name.SequenceEqual(".") && !name.SequenceEqual(".."))
                    {
                        if(seen>=count || page[seen].Offset!=at+88 || page[seen].Size!=size ||
                            name.IndexOfAny("\0\\/:\uFFFD")>=0)return null;
                        seen++;
                    }
                    if(next==0)break;
                    if((next&7)!=0 || next<88+size || next>block.Length-at-88)return null;
                    at+=next;
                }
                if(seen!=count)return null;
                for(int i=0;i<count;i++)
                {
                    stop.ThrowIfCancellationRequested();
                    ref var m=ref page[i];
                    var name=System.Text.Encoding.Unicode.GetString(block,m.Offset,m.Size);
                    Add(path,rows,name,m.Tag,new FileFact(new FileKey(volume,m.Low,m.High),m.Length,m.Allocated,
                        m.Created,m.Modified,m.Changed,m.Flags,1));
                }
                return true;
            }
            finally{pool.Return(page);}
        }

        private static void Add(string path,List<DiskItem> rows,string name,uint tag,FileFact fact)
        {
            var eligible=Eligible(fact) && tag==0 && !name.EndsWith(".",StringComparison.Ordinal) &&
                !name.EndsWith(" ",StringComparison.Ordinal);
            rows.Add(new DiskItem(Ntfs.Combine(path,name),fact.Flags,fact.Size,fact.Modified,eligible?fact:(FileFact?)null,name));
        }

        internal static bool Decode(byte[] block,string path,ulong volume,List<DiskItem> rows,CancellationToken stop,int limit=MaxItems,Action<string,long> profile=null)
        {
            if(RustKernel.Enabled(RustKernel.DirectoryPage) &&
                NativePage(block,path,volume,rows,stop,limit,profile) is bool decoded)return decoded;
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
                    if(rows.Count>=limit){Interlocked.Increment(ref overLimit);return false;}
                    uint flags=BitConverter.ToUInt32(block,p+56);
                    long length=BitConverter.ToInt64(block,p+40), modified=BitConverter.ToInt64(block,p+24);
                    var fact=new FileFact(new FileKey(volume,BitConverter.ToUInt64(block,p+72),BitConverter.ToUInt64(block,p+80)),
                        length,BitConverter.ToInt64(block,p+48),BitConverter.ToInt64(block,p+8),modified,
                        BitConverter.ToInt64(block,p+32),flags,1);
                    Add(path,rows,name,BitConverter.ToUInt32(block,p+68),fact);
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

        [StructLayout(LayoutKind.Sequential)]
        private unsafe struct RelativeName
        {
            internal ushort Length,MaximumLength;
            internal char* Buffer;
        }

        internal unsafe bool Confirm(string name,FileFact candidate)
        {
            if(disabled || parent==null || name.Length is 0 or >255)return false;
            // x64 UNICODE_STRING 是两个字节长度、两个字节容量和偏移 8 处的缓冲区指针。
            // 名称由 Decode 检查过，只含一个目录项。并行读取完当前批次才会关闭父目录。
            try
            {
                // 同步调用期间固定原字符串。名称长度不含末尾 NUL，不向原生层转移所有权。
                fixed(char* text=name)
                {
                    ushort bytes=(ushort)(name.Length*sizeof(char));
                    var descriptor=new RelativeName{Length=bytes,MaximumLength=bytes,Buffer=text};
                    var obj=new ObjectAttributes{Size=sizeof(ObjectAttributes),Root=parent.DangerousGetHandle(),
                        Name=(IntPtr)(&descriptor),Attributes=CaseInsensitive|DontReparse};
                    int rc=NtQueryInformationByName(ref obj,out var io,out var stat,StatSize,StatInfo);
                    if(rc==0 && io.Status==IntPtr.Zero && io.Information.ToInt64()==StatSize)return Matches(candidate,stat);
                    if((uint)rc is 0xC0000003u or 0xC0000002u or 0xC00000BBu)disabled=true;
                }
            }
            catch(Exception e)when(e is DllNotFoundException or EntryPointNotFoundException)
            {disabled=true;}
            finally
            {
                GC.KeepAlive(parent);
            }
            return false;
        }
    }
}
