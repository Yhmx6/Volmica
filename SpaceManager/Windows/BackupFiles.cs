using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace SpaceManager
{
    internal static partial class Ntfs
    {
        private const uint DeleteAccess=0x10000;
        [DllImport("kernel32.dll",EntryPoint="SetFileInformationByHandle",SetLastError=true)]
        private static extern bool SetBackupFileInfo(SafeFileHandle handle,int kind,byte[] data,uint size);

        internal static string NewBackupStage(string directory)=>Path.Combine(directory,".WSM-"+Guid.NewGuid().ToString("N")+".part");

        internal static void CheckNewBackup(string file)
        {
            foreach(string path in new[]{file,file+"-wal",file+"-shm",file+"-journal"})
                if(TryFlags(path,out _) || Marshal.GetLastWin32Error()!=2)
                    throw new IOException("备份或同名数据库日志已存在，或目录无法访问。请选择其他名称。");
        }

        // SQLite 打开时可能恢复日志。主文件和已有伴随文件都不能指向另一份资料。
        internal static bool CheckDatabasePath(string file)
        {
            if(!SafeParents(file,out string reason,false))throw new IOException("无法核实数据库位置。"+reason);
            bool Ordinary(string path)
            {
                if(!TryFlags(path,out uint flags))
                {
                    if(Marshal.GetLastWin32Error()==2)return false;
                    throw new IOException("无法核实数据库或日志文件。");
                }
                if(!Indirect(flags) && (flags&DirectoryFlag)==0)
                {
                    try{if(Fact(path).Links==1)return true;}
                    // 其他连接在两次检查之间关闭，SQLite 已回收临时日志。
                    catch(Win32Exception e) when(path!=file && e.NativeErrorCode==2){return false;}
                }
                throw new IOException("数据库或日志存在链接、占位文件或同名目录，已停止打开。");
            }
            bool exists=Ordinary(file);
            foreach(string suffix in new[]{"-wal","-shm","-journal"})
                if(Ordinary(file+suffix) && !exists)
                    throw new IOException("只找到数据库日志。请保留原目录，使用完整副本恢复。");
            return exists;
        }

        internal static SafeFileHandle HoldBackupDirectory(string path)
        {
            if(!SafeParents(path,out var reason))throw new IOException(reason);
            var dir=Open(path,ReadAttributes|2,ShareRead|ShareWrite);
            try
            {
                if(!Fact(dir,path).Folder || !Same(FinalName(dir),path))
                    throw new IOException("备份目录身份不符，已停止。");
                return dir;
            }
            catch{dir.Dispose();throw;}
        }

        private static void DiscardStage(SafeFileHandle handle,string path,string expected)
        {
            var current=Fact(handle,path);
            if(current.Folder || current.Links!=1 || current.TagKey!=expected || !Same(FinalName(handle),path))
                throw new IOException("暂存文件身份发生变化，请核对 "+path);
            byte[] mark=BitConverter.GetBytes(1);
            if(!SetBackupFileInfo(handle,4,mark,(uint)mark.Length))
                throw new IOException("无法移除本次备份的暂存文件，请核对 "+path,new Win32Exception(Marshal.GetLastWin32Error()));
        }

        // 仅用于本程序刚创建、具有独立随机名和已知身份的私有 SQLite 暂存文件。
        internal static void RemoveBackupStage(string path,string identity)
        {
            string name=Path.GetFileName(path);
            if(string.IsNullOrEmpty(identity) || name==null || name.Length!=42 ||
                !name.StartsWith(".WSM-",StringComparison.Ordinal) || !name.EndsWith(".part",StringComparison.Ordinal) ||
                !Guid.TryParseExact(name.AsSpan(5,32),"N",out _))
                throw new IOException("无法核实备份暂存，请核对 "+path);
            // SQLite 和源流退出后仍可能有短时共享冲突。只重试独占打开，最多等约半秒。
            // 每次都复核父路径，取得句柄后再检查身份、链接数和最终路径，绝不按名称兜底删除。
            for(int delay=8;;delay*=2)
            {
                if(!SafeParents(path,out _))throw new IOException("无法核实备份暂存，请核对 "+path);
                SafeFileHandle handle;
                try{handle=Open(path,ReadAttributes|DeleteAccess,0);}
                catch(Win32Exception ex)when(ex.NativeErrorCode==32 && delay<=256)
                {
                    Thread.Sleep(delay);
                    continue;
                }
                using(handle)DiscardStage(handle,path,identity);
                return;
            }
        }

        internal static void PublishBackup(string file,SafeFileHandle parent,FileStream source,
            CancellationToken token,Action<long,long> report,Action finishSource)=>
            PublishNewFile(file,parent,source,token,report,CheckNewBackup,finishSource);

        // 备份与手动诊断导出共用同目录独占暂存、回读和不覆盖改名。各自检查目标冲突。
        internal static void PublishNewFile(string file,SafeFileHandle parent,Stream source,
            CancellationToken token,Action<long,long> report,Action<string> checkTarget,Action finishSource=null)
        {
            string directory=Path.GetDirectoryName(file);
            var parentKey=Fact(parent,directory).TagKey;
            void CheckFolder()
            {
                if(!SafeParents(directory,out _) || !Same(FinalName(parent),directory) ||
                   TryTag(directory)!=parentKey)throw new IOException("备份目录发生变化，已停止。");
                checkTarget(file);
            }
            CheckFolder();
            token.ThrowIfCancellationRequested();
            string stage=NewBackupStage(directory);
            // CREATE_NEW，独占无共享；写入、复读、改名始终持有同一文件句柄。
            using var handle=CreateFileW(Extended(stage),ReadData|0x40000000|DeleteAccess,0,IntPtr.Zero,1,OpenReparse,IntPtr.Zero);
            if(handle.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error());
            var id=Fact(handle,stage).TagKey;
            using var stream=new FileStream(handle,FileAccess.ReadWrite,131072);
            bool published=false;
            try
            {
                long length=source.Length;
                if(length<=0)throw new IOException("备份未写入。");
                var buffer=new byte[131072];
                source.Position=0;
                for(long n=0;n<length;)
                {
                    token.ThrowIfCancellationRequested();
                    int read=source.Read(buffer,0,(int)Math.Min(buffer.Length,length-n));
                    if(read==0)throw new EndOfStreamException();
                    stream.Write(buffer,0,read);
                    n+=read;
                    report(n,length*2);
                }
                stream.Flush(true);
                var check=new byte[buffer.Length];
                stream.Position=source.Position=0;
                for(long n=0;n<length;)
                {
                    token.ThrowIfCancellationRequested();
                    int read=source.Read(buffer,0,(int)Math.Min(buffer.Length,length-n));
                    if(read==0 || stream.Read(check,0,read)!=read || !buffer.AsSpan(0,read).SequenceEqual(check.AsSpan(0,read)))
                        throw new IOException("备份复读不一致，未生成最终文件。");
                    n+=read;
                    report(length+n,length*2);
                }
                var fact=Fact(handle,stage);
                if(fact.TagKey!=id || fact.Size!=length || source.Length!=length ||
                   fact.Links!=1 || !Same(FinalName(handle),stage))throw new IOException("备份暂存身份变化。");
                // 复读后不再使用源流。正式改名前先结束本机暂存，再核对目标目录与同名冲突。
                finishSource?.Invoke();
                CheckFolder();
                byte[] name=Encoding.Unicode.GetBytes(file);
                int offset=IntPtr.Size*2;
                var info=new byte[offset+4+name.Length+2+IntPtr.Size];
                Buffer.BlockCopy(BitConverter.GetBytes(name.Length),0,info,offset,4);
                Buffer.BlockCopy(name,0,info,offset+4,name.Length);
                token.ThrowIfCancellationRequested();
                // FILE_RENAME_INFO 的 ReplaceIfExists 始终为 false。成功后不再接受取消。
                if(!SetBackupFileInfo(handle,3,info,(uint)info.Length))
                    throw new IOException("备份未保存，位置被占用或已有同名文件。",new Win32Exception(Marshal.GetLastWin32Error()));
                published=true;
                if(!Same(FinalName(handle),file) || Fact(handle,file).TagKey!=id)
                    throw new IOException("副本已写入，最终位置需核对。");
            }
            finally{if(!published)DiscardStage(handle,stage,id);}
        }
    }
}
