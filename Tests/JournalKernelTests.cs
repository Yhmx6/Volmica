using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static int JournalCheck()
        {
            try
            {
                ChangeJournal.Replay(new Volume(),null,null,new CancellationToken(true),out _);
                throw new Exception("失效的请求仍进入重放");
            }
            catch(OperationCanceledException){}
            const int count=1023;
            var page=new byte[8+64*count];
            var scratch=new ChangeJournal.JournalHit[1024];
            var folders=new HashSet<ulong>();
            var created=new HashSet<ulong>();
            BitConverter.GetBytes(100L+64*count).CopyTo(page,0);
            for(int i=0;i<count;i++)
            {
                int p=8+64*i;
                page[p]=64;page[p+4]=2;
                BitConverter.GetBytes((long)(i<2?5:10000+i)).CopyTo(page,p+8);
                BitConverter.GetBytes((long)(i%128+1)).CopyTo(page,p+16);
                BitConverter.GetBytes(100L+64*i).CopyTo(page,p+24);
                BitConverter.GetBytes(i==0?0x1000:i==1?0x2000:0x100).CopyTo(page,p+40);
                if(i%5==2)page[p+52]=16;
                page[p+56]=2;page[p+58]=60;page[p+60]=65;
            }
            long next=0;
            bool Decode(int got,long end=100000,CancellationToken token=default)=>
                ChangeJournal.Collect(page,got,100,end,scratch,folders,created,token,out next);
            Require(Decode(page.Length,228) && folders.SetEquals(new ulong[]{1,2}) && created.Count==0);
            folders.Clear();
            Require(Decode(page.Length) && folders.Count==128 && created.Count==205 && created.Contains(10002));
            var expected=Enumerable.Range(0,count).Where(i=>i%5==2).Select(i=>(ulong)(10000+i));
            Require(created.SetEquals(expected));
            created.Clear();folders.Clear();
            foreach(int len in new[]{0,7,9,page.Length-1,page.Length+1})Require(!Decode(len) && next==100);
            int last=page.Length-64;
            page[last+4]=3;Require(!Decode(page.Length));page[last+4]=2;
            page[last]=63;Require(!Decode(page.Length));page[last]=64;
            page[32]=99;Require(!Decode(page.Length));page[32]=100;
            Require(folders.Count==0 && created.Count==0);
            var saved=BitConverter.ToInt64(page,0);
            BitConverter.GetBytes(100L).CopyTo(page,0);
            Require(!Decode(page.Length));
            BitConverter.GetBytes(saved).CopyTo(page,0);
            Require(ChangeJournal.Continuous(true,2,80,200,2,100,200));
            Require(!ChangeJournal.Continuous(false,2,80,200,2,100,200));
            Require(!ChangeJournal.Continuous(true,3,80,200,2,100,200));
            Require(!ChangeJournal.Continuous(true,2,101,200,2,100,200));
            Require(!ChangeJournal.Continuous(true,2,80,199,2,100,200));
            for(ulong j=5000;j<7048;j++)folders.Add(j);
            Require(!Decode(page.Length) && next==100);
            folders.Clear();
            try{Decode(page.Length,100000,new CancellationToken(true));throw new Exception("取消未传递");}
            catch(OperationCanceledException){}
            Require(Decode(page.Length) && next==saved);
            using var process=Process.GetCurrentProcess();
            long calls=RustKernel.Calls(RustKernel.Journal);
            var cpu=process.TotalProcessorTime;
            var sw=Stopwatch.StartNew();
            for(int i=0;i<2048;i++)
            {
                folders.Clear();created.Clear();
                Require(Decode(page.Length) && folders.Count==128 && created.Count==205 && next==saved);
            }
            sw.Stop();
            long hits=RustKernel.Calls(RustKernel.Journal)-calls;
            Eq(hits,Environment.GetEnvironmentVariable("VOLMICA_RUST") is "all" or "journal"?2048L:0L);
            Console.WriteLine($"PASS journal records={2048*count} calls={hits} ms={sw.Elapsed.TotalMilliseconds:F3} cpu={(process.TotalProcessorTime-cpu).TotalMilliseconds:F3} peak={process.PeakWorkingSet64}");
            return 0;
        }
    }
}
