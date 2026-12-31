using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        internal static void NtfsBatchChecks()
        {
            byte[] Record(string name,uint flags=32,int next=0)
            {
                var chars=Encoding.Unicode.GetBytes(name);
                var row=new byte[(88+chars.Length+7)&~7];
                BitConverter.GetBytes(next).CopyTo(row,0);
                BitConverter.GetBytes(111L).CopyTo(row,8);
                BitConverter.GetBytes(222L).CopyTo(row,24);
                BitConverter.GetBytes(333L).CopyTo(row,32);
                BitConverter.GetBytes(17L).CopyTo(row,40);
                BitConverter.GetBytes(4096L).CopyTo(row,48);
                BitConverter.GetBytes(flags).CopyTo(row,56);
                BitConverter.GetBytes(chars.Length).CopyTo(row,60);
                BitConverter.GetBytes(1234UL).CopyTo(row,72);
                chars.CopyTo(row,88);
                return row;
            }
            List<DiskItem> Read(byte[] data)
            {
                var list=new List<DiskItem>();
                Require(NtfsBatch.Decode(data,@"Q:\模拟",4321,list,CancellationToken.None));
                return list;
            }
            Case("NB01 • 批量目录记录保持文件号、创建时间和实际占用",()=>
            {
                var a=Record(".",16,96);
                var b=Record("测试.txt");
                var block=new byte[a.Length+b.Length];
                a.CopyTo(block,0);b.CopyTo(block,a.Length);
                var rows=Read(block);
                Require(rows.Count==1 && rows[0].Path==@"Q:\模拟\测试.txt");
                var f=rows[0].BatchFact.Value;
                var baseline=new FileFact(new FileKey(4321,1234,0),17,4096,111,222,333,32,1);
                Require(f.TagKey==baseline.TagKey && f.Size==17 && f.Allocated==4096 && f.Changed==333);
                Require(Marshal.SizeOf(typeof(NtfsBatch.Stat))==72);
            });
            Case("NB02 • 同名替换、硬链接、权限、占用变化均回退",()=>
            {
                var fact=Read(Record("x"))[0].BatchFact.Value;
                var good=new NtfsBatch.Stat{Id=1234,Created=111,Modified=222,Changed=333,Flags=32,Links=1,
                    Length=17,Allocated=4096,EffectiveAccess=Ntfs.ReadAttributes};
                Require(NtfsBatch.Matches(fact,good));
                var s=good;s.Id++;Require(!NtfsBatch.Matches(fact,s));
                s=good;s.Links=2;Require(!NtfsBatch.Matches(fact,s));
                s=good;s.EffectiveAccess=0;Require(!NtfsBatch.Matches(fact,s));
                s=good;s.Allocated=0;Require(!NtfsBatch.Matches(fact,s));
                s=good;s.ReparseTag=1;Require(!NtfsBatch.Matches(fact,s));
                s=good;s.Created++;Require(!NtfsBatch.Matches(fact,s));
                s=good;s.Changed++;Require(!NtfsBatch.Matches(fact,s));
                s=good;s.Length++;Require(!NtfsBatch.Matches(fact,s));
                s=good;s.Flags|=Ntfs.Offline;Require(!NtfsBatch.Matches(fact,s));
            });
            Case("NB03 • 目录、特殊文件和非标准名称不进入快速计量",()=>
            {
                foreach(uint flag in new[]{Ntfs.DirectoryFlag,Ntfs.Reparse,Ntfs.Offline,Ntfs.Compressed,
                    Ntfs.Sparse,Ntfs.Encrypted,0x40000u,0x400000u,Ntfs.SystemAttr})
                    Require(!Read(Record("x",flag))[0].BatchFact.HasValue);
                Require(!Read(Record("x."))[0].BatchFact.HasValue);
                var high=Record("x");high[80]=1;
                Require(!Read(high)[0].BatchFact.HasValue);
            });
            Case("NB04 • 截断、错位或越界目录批次拒绝发布，取消向上传递",()=>
            {
                var odd=Record("a");odd[60]=1;
                foreach(var data in new[]{new byte[80],odd,Record("x",32,8),Record("x",32,999),
                    Record("x",32,int.MaxValue),Record(@"a\b"),Record("a:b"),Record("a\0b")})
                    Require(!NtfsBatch.Decode(data,@"Q:\模拟",123,new List<DiskItem>(),CancellationToken.None));
                bool cancelled=false;
                try{NtfsBatch.Decode(Record("x"),@"Q:\模拟",123,new List<DiskItem>(),new CancellationToken(true));}
                catch(OperationCanceledException){cancelled=true;}
                Require(cancelled);
            });
            Case("NB07 • 批读上限内保留完整目录，再多一项退回",()=>
            {
                var rows=new List<DiskItem>(NtfsBatch.RefreshLimit);
                var row=Record("边界.txt");
                while(rows.Count<NtfsBatch.RefreshLimit)
                    Require(NtfsBatch.Decode(row,@"Q:\模拟",123,rows,default,NtfsBatch.RefreshLimit));
                long before=NtfsBatch.LimitFallbacks;
                Require(!NtfsBatch.Decode(row,@"Q:\模拟",123,rows,default,NtfsBatch.RefreshLimit));
                Eq(rows.Count,NtfsBatch.RefreshLimit);
                Eq(NtfsBatch.LimitFallbacks-before,1L);
            });
            Case("NB06 • MFT 新目录必须连到本轮可核对的已知父级",()=>
            {
                byte[] Folder(ulong id,ulong parent,uint flags=16)
                {
                    var record=new byte[64];
                    BitConverter.GetBytes(64).CopyTo(record,0);
                    BitConverter.GetBytes((ushort)2).CopyTo(record,4);
                    BitConverter.GetBytes(id).CopyTo(record,8);
                    BitConverter.GetBytes(parent).CopyTo(record,16);
                    BitConverter.GetBytes(134L).CopyTo(record,24);
                    BitConverter.GetBytes(flags).CopyTo(record,52);
                    return record;
                }
                var page=new byte[8+2*64];
                Folder(814,812).CopyTo(page,8);Folder(812,529).CopyTo(page,72);
                var wanted=new HashSet<ulong>{814,812};
                var links=new Dictionary<ulong,ulong>();
                bool Decode(int size)
                {
                    links.Clear();
                    return ChangeJournal.DecodeParents(page,size,wanted,links,100,200,CancellationToken.None);
                }
                var known=new HashSet<ulong>{529};
                Require(Decode(page.Length) && links.Count==2 && ChangeJournal.LinkedToKnown(links,known));
                Require(!Decode(page.Length-1));
                Folder(812,814).CopyTo(page,72);
                Require(Decode(page.Length) && !ChangeJournal.LinkedToKnown(links,known));
                Folder(812,550).CopyTo(page,72);
                Require(Decode(page.Length) && !ChangeJournal.LinkedToKnown(links,known));
                Folder(812,529,16|Ntfs.Reparse).CopyTo(page,72);
                Require(!Decode(page.Length));
                Folder(812,529).CopyTo(page,72);page[12]=3;
                Require(!Decode(page.Length));
                page[12]=2;
                BitConverter.GetBytes(200L).CopyTo(page,32);Require(!Decode(page.Length));
                bool cancelled=false;
                try{ ChangeJournal.DecodeParents(page,page.Length,wanted,links,100,200,new CancellationToken(true)); }
                catch(OperationCanceledException){cancelled=true;}
                Require(cancelled);
            });
            Case("NB05 • 已确认范围可增量刷新，强制重建不被覆盖",()=>
            {
                var q=new RefreshCoordinator();
                var roots=new Dictionary<string,string>{{"q",@"Q:\"}};
                q.AddConfirmed(roots,false);
                q.Add("other",RefreshOrigin.Watcher);
                var r=q.Take();
                Require(r.Manual && !r.Full && r.ConfirmedRoots.Count==1 && q.Count==1);
                Require(!r.Covers(new Volume{Id="other",Online=true,Root=@"R:\",Format="NTFS"}));
                q.AddConfirmed(roots,false);
                q.AddConfirmed(roots,true);
                q.AddConfirmed(roots,false);
                Require(q.Count==2 && q.Take().Full && q.Take().Automatic);
            });
        }
    }
}
