using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace SpaceManager
{
    internal static partial class ChangeJournal
    {
        // 多层新目录在旧索引里还没有文件号。从 MFT 核实父链后，只重读已知父目录。
        // 从不把卷级枚举得到的名字或计量直接写入索引。实际可见性和硬链接仍由 TreeReader 核对。
        private static bool ConfirmNewBranches(SafeFileHandle volume,HashSet<ulong> missing,
            HashSet<ulong> known,long start,long end,CancellationToken stop)
        {
            const uint enumUsnData=0x000900B3;
            if(known.Count==0 || start>=end || volume.IsInvalid)return false;
            var input=new byte[24];
            var buffer=new byte[128*1024];
            var links=new Dictionary<ulong,ulong>();
            BitConverter.GetBytes(start).CopyTo(input,8);
            BitConverter.GetBytes(end-1).CopyTo(input,16);
            ulong next=0;
            for(int page=0;page<256;page++)
            {
                stop.ThrowIfCancellationRequested();
                BitConverter.GetBytes(next).CopyTo(input,0);
                if(!DeviceIoControl(volume,enumUsnData,input,input.Length,buffer,buffer.Length,out int size,IntPtr.Zero) ||
                    !DecodeParents(buffer,size,missing,links,start,end,stop))return false;
                ulong cursor=BitConverter.ToUInt64(buffer,0);
                if(cursor<=next)return false;
                next=cursor;
                if(links.Count==missing.Count)return LinkedToKnown(links,known);
            }
            return false;
        }

        internal static bool DecodeParents(byte[] bytes,int length,HashSet<ulong> wanted,
            Dictionary<ulong,ulong> links,long start,long end,CancellationToken stop)
        {
            if(length<8 || length>bytes.Length)return false;
            for(int at=8;at<length;)
            {
                stop.ThrowIfCancellationRequested();
                if(length-at<60 || BitConverter.ToUInt16(bytes,at+4)!=2)return false;
                int count=BitConverter.ToInt32(bytes,at);
                if(count<60 || (count&7)!=0 || count>length-at)return false;
                ulong file=BitConverter.ToUInt64(bytes,at+8);
                if(wanted.Contains(file))
                {
                    uint flags=BitConverter.ToUInt32(bytes,at+52);
                    long usn=BitConverter.ToInt64(bytes,at+24);
                    ulong parent=BitConverter.ToUInt64(bytes,at+16);
                    if((flags&Ntfs.DirectoryFlag)==0 || Ntfs.Indirect(flags) || usn<start || usn>=end ||
                        parent==file || parent==0 || links.ContainsKey(file))return false;
                    links.Add(file,parent);
                }
                at+=count;
            }
            return true;
        }

        internal static bool LinkedToKnown(Dictionary<ulong,ulong> links,HashSet<ulong> known)
        {
            foreach(ulong folder in links.Keys)
            {
                ulong current=folder;
                for(int depth=0;!known.Contains(current);depth++)
                    if(depth>=256 || !links.TryGetValue(current,out current))return false;
            }
            return true;
        }
    }
}
