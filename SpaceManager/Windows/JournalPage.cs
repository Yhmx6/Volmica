using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace SpaceManager
{
    internal static partial class ChangeJournal
    {
        internal static bool Continuous(bool online,long id,long first,long next,long expected,long start,long end)=>
            online && id!=0 && id==expected && first>=0 && start>0 && first<=start && start<=end && end<=next;

        [StructLayout(LayoutKind.Sequential)]
        internal readonly record struct JournalHit(ulong Parent,ulong Created);

        // 两个集合只属于本轮 Replay。整轮验证完成前不向调用方交付路径或新游标。
        internal static bool Collect(byte[] block,int got,long cursor,long end,JournalHit[] hits,
            HashSet<ulong> folders,HashSet<ulong> created,CancellationToken token,out long next)
        {
            token.ThrowIfCancellationRequested();
            next=cursor;
            if(got<8 || got>block.Length || got>65536 || cursor<=0 || end<=cursor)return false;
            long advance=BitConverter.ToInt64(block,0);
            if(advance<=cursor)return false;
            int count=RustKernel.Process(RustKernel.Journal,block.AsSpan(0,got),MemoryMarshal.AsBytes(hits.AsSpan()),token,cursor,end);
            if(count<0)
            {
                count=0;
                for(int i=8;i<got;)
                {
                    token.ThrowIfCancellationRequested();
                    if(got-i<60 || BitConverter.ToUInt16(block,i+4)!=2)return false;
                    int size=BitConverter.ToInt32(block,i);
                    long usn=BitConverter.ToInt64(block,i+24);
                    if(size<60 || size>got-i || (size&7)!=0 || usn<cursor || usn>=advance)return false;
                    if(usn<end)
                    {
                        if(count>=hits.Length)return false;
                        bool made=(BitConverter.ToUInt32(block,i+52)&Ntfs.DirectoryFlag)!=0 &&
                            (BitConverter.ToUInt32(block,i+40)&0x100)!=0;
                        hits[count++]=new JournalHit(BitConverter.ToUInt64(block,i+16),made?BitConverter.ToUInt64(block,i+8):0);
                    }
                    i+=size;
                }
            }
            if(count>hits.Length || count>(got-8)/64)return false;
            for(int i=0;i<count;i++)
            {
                if((i&127)==0)token.ThrowIfCancellationRequested();
                var hit=hits[i];
                folders.Add(hit.Parent);
                if(hit.Created!=0 && created.Count<8192)created.Add(hit.Created);
                if(folders.Count>2048)return false;
            }
            next=advance;
            return true;
        }
    }
}
