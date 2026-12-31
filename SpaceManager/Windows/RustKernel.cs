using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;

namespace SpaceManager
{
    // 只在现有工作线程中对整批调用，无跨线程回调、句柄转移或跨堆释放。
    internal static unsafe class RustKernel
    {
        internal const uint Probe=1, DirectoryPage=2, Links=3, Totals=4, Search=5, Journal=6, Thumbnail=7, Glass=8;
        private const uint Abi=0x00010003;
        private const int Limit=128*1024*1024;
#if VOLMICA_HYBRID
        private const string DefaultMode="auto";
#else
        private const string DefaultMode="off";
#endif
        private static readonly string mode=Environment.GetEnvironmentVariable("VOLMICA_RUST")??DefaultMode;
        internal static bool AutomaticSearch=>mode=="auto";
        private static readonly Lazy<Run> kernel=new(Load);
        internal static bool LoadAttempted=>kernel.IsValueCreated;
        private static readonly long[] counts=new long[9];
        internal static long Calls(uint operation)=>Interlocked.Read(ref counts[operation]);
        private static int failed;
        private static Attach install;
        private static Match match;
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate long Merge(SearchBuffer first,SearchBuffer second,SearchBuffer folders);
        private static Merge merge;
        internal static bool CanMerge=>merge!=null;
        internal static long MergeHits(SearchBuffer first,SearchBuffer second,SearchBuffer folders)=>
            merge(first,second,folders);
        private static Release release;
        private static IntPtr sqlite;
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate SearchBuffer Attach(SQLitePCL.sqlite3 db,IntPtr module);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Match(SearchBuffer data,byte* output,nuint capacity,long width,long skip,int* stop);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void Release(IntPtr data);

        // SQLite 和托管侧各持有一个引用。封送期间 SafeHandle 保持有效，
        // 即使计时器已经移除了缓存，正在执行的本次查找也能安全结束。
        internal sealed class SearchBuffer:Microsoft.Win32.SafeHandles.SafeHandleZeroOrMinusOneIsInvalid
        {
            internal int Bytes {get;private set;}
            internal int Rows {get;private set;}
            public SearchBuffer():base(true){}
            internal void Account(int bytes,int rows)
            {
                GC.AddMemoryPressure(bytes);
                Bytes=bytes;
                Rows=rows;
            }
            protected override bool ReleaseHandle()
            {
                release(handle);
                if(Bytes!=0)GC.RemoveMemoryPressure(Bytes);
                return true;
            }
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("kernel32.dll",ExactSpelling=true)]
        private static extern bool GetModuleHandleExW(uint flags,byte* address,out IntPtr module);

        // 取已冻结提供程序的实际模块，不另行装载 SQLite 或开启扩展加载。
        // sqlite3_libversion 返回模块的静态字符串。再次核对导出函数和地址。
        internal static SearchBuffer AttachSearch(SQLitePCL.sqlite3 db)
        {
            if(!Enabled(Search) || SQLitePCL.raw.sqlite3_db_readonly(db,"main")!=1)return null;
            var image=Volatile.Read(ref sqlite);
            if(image==IntPtr.Zero)
            {
                const uint FromAddress=4,UnchangedRefCount=2;
                var version=SQLitePCL.raw.sqlite3_libversion();
                fixed(byte* p=version)
                {
                    if(p==null || !GetModuleHandleExW(FromAddress|UnchangedRefCount,p,out image) ||
                        !NativeLibrary.TryGetExport(image,"sqlite3_libversion",out var address) ||
                        ((delegate* unmanaged[Cdecl]<byte*>)address)()!=p)return null;
                }
                Interlocked.CompareExchange(ref sqlite,image,IntPtr.Zero);
            }
            return install(db,image);
        }
        internal static void DisableSearch()=>Interlocked.Or(ref failed,1<<(int)Search);
        internal static bool Enabled(uint operation)=>Selected(operation) &&
            (Volatile.Read(ref failed)&(1<<(int)operation))==0 && kernel.Value!=null &&
            (operation!=Search || install!=null);
        private static bool Selected(uint operation)=>mode=="all" || operation==Search && AutomaticSearch || mode==(operation switch
        {
            Probe=>"probe",DirectoryPage=>"scan",Links or Totals=>"account",Search=>"search",
            Journal=>"journal",Thumbnail or Glass=>"image",_=>"disabled"
        });

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate uint Version();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Run(uint operation,byte* input,nuint length,byte* output,nuint capacity,long a,long b,int* stop);

        // 常规内核一次完整读取，避免首次构造流式散列管线。较大文件仍使用原有有界缓冲。
        private static byte[] Digest(FileStream file)
        {
            if(file.Length is <=0 or >2*1024*1024)return SHA256.HashData(file);
            var bytes=GC.AllocateUninitializedArray<byte>((int)file.Length);
            file.ReadExactly(bytes.AsSpan());
            return SHA256.HashData(bytes);
        }
        // 只从程序本身目录加载固定文件，依赖项限系统目录。成功时模块与进程同寿命。
        private static Run Load()
        {
            if(RuntimeInformation.ProcessArchitecture!=Architecture.X64 || !OperatingSystem.IsWindows())return null;
            IntPtr handle=IntPtr.Zero;
            try
            {
                string path=Path.Combine(AppContext.BaseDirectory,"volmica_kernel.dll");
                // 保持只读文件句柄直到装载完成。混装、缺失或未绑定的库都走托管实现。
                string expected=null;
                foreach(var item in typeof(RustKernel).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
                    if(item.Key=="Volmica.KernelSha256")expected=item.Value;
                if(expected?.Length!=64)return null;
                using var file=File.OpenRead(path);
                if(!Convert.ToHexString(Digest(file)).Equals(expected,StringComparison.OrdinalIgnoreCase))
                    return null;
                handle=NativeLibrary.Load(path,typeof(RustKernel).Assembly,DllImportSearchPath.System32);
                if(Marshal.GetDelegateForFunctionPointer<Version>(NativeLibrary.GetExport(handle,"volmica_abi"))()!=Abi)return null;
                var run=Marshal.GetDelegateForFunctionPointer<Run>(NativeLibrary.GetExport(handle,"volmica_run"));
                Span<byte> probe=stackalloc byte[8];
                probe.Clear();
                int stop=0;
                fixed(byte* p=probe)
                {
                    byte input=123;
                    if(run(Probe,&input,1,p,8,0,0,&stop)!=1 || BitConverter.ToInt64(probe)!=123)return null;
                }
                if(NativeLibrary.TryGetExport(handle,"volmica_cache_open",out var attach) &&
                   NativeLibrary.TryGetExport(handle,"volmica_cache_close",out var close) &&
                   NativeLibrary.TryGetExport(handle,"volmica_cache_find",out var find))
                {
                    release=Marshal.GetDelegateForFunctionPointer<Release>(close);
                    match=Marshal.GetDelegateForFunctionPointer<Match>(find);
                    if(NativeLibrary.TryGetExport(handle,"volmica_cache_merge",out var join))
                        merge=Marshal.GetDelegateForFunctionPointer<Merge>(join);
                    install=Marshal.GetDelegateForFunctionPointer<Attach>(attach);
                }
                handle=IntPtr.Zero;
                return run;
            }
            catch(Exception e)when(e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or IOException or UnauthorizedAccessException or CryptographicException)
            {return null;}
            finally{if(handle!=IntPtr.Zero)NativeLibrary.Free(handle);}
        }

        // 输出仅供暂存，调用者在核对返回数量和范围后才能发布。取消不可降级为重算。
        internal static int Process(uint op,ReadOnlySpan<byte> src,Span<byte> dst,CancellationToken token,long a=0,long b=0)
        {
            token.ThrowIfCancellationRequested();
            if(op is <Probe or >Glass or Search || src.IsEmpty || dst.IsEmpty || src.Length>Limit || dst.Length>Limit ||
                src.Overlaps(dst) || !Enabled(op))return -1;
            return Invoke(op,src,dst,token,a,b,null);
        }

        internal static int Find(SearchBuffer buffer,Span<byte> output,CancellationToken token,int width,long skip)
        {
            token.ThrowIfCancellationRequested();
            if(buffer==null || buffer.IsClosed || !Enabled(Search))return -1;
            try{return Invoke(Search,default,output,token,width,skip,buffer);}
            catch(ObjectDisposedException){return -1;}
        }

        private static int Invoke(uint op,ReadOnlySpan<byte> src,Span<byte> dst,CancellationToken token,long a,long b,SearchBuffer cache)
        {
            int flag=0;
            int* ptr=&flag;
            int rc;
            // Dispose 等待正在执行的回调退出，再释放栈上的取消字。
            using(var registration=token.CanBeCanceled?token.UnsafeRegister(
                static state=>Volatile.Write(ref *(int*)(IntPtr)state,1),(IntPtr)ptr):default)
            fixed(byte* data=src)
            fixed(byte* output=dst)
                rc=op==Search?match(cache,output,(nuint)dst.Length,a,b,ptr):
                    kernel.Value(op,data,(nuint)src.Length,output,(nuint)dst.Length,a,b,ptr);
            token.ThrowIfCancellationRequested();
            // 记录不支持只影响本批。内部错误则隔离当前操作，避免每次按键都重建失败的名称块。
            if(rc<=-3)Interlocked.Or(ref failed,1<<(int)op);
            if(rc>=0)Interlocked.Increment(ref counts[op]);
            return rc;
        }
    }
}
