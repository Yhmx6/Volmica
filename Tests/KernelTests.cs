using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static int KernelCheck(string name)
        {
            if(name=="image")return ImageCheck();
            if(name=="journal")return JournalCheck();
            if(name is not ("abi" or "fallback"))throw new ArgumentException(nameof(name));
            var native=name=="abi";
            Require(RustKernel.Enabled(RustKernel.Probe)==native);
            var values=new byte[8*1024*1024];
            new Random(9).NextBytes(values);
            var output=new byte[8];
            long Sum(CancellationToken token)
            {
                int result=RustKernel.Process(RustKernel.Probe,values,output,token);
                if(result==1)return BitConverter.ToInt64(output);
                long total=0;
                for(int i=0;i<values.Length;i++)
                {
                    if((i&16383)==0)token.ThrowIfCancellationRequested();
                    total+=values[i];
                }
                return total;
            }
            Require(RustKernel.Process(RustKernel.Probe,values,output.AsSpan(0,7),default)<0);
            Require(RustKernel.Process(RustKernel.Probe,values,values.AsSpan(0,8),default)<0);
            long expected=0;
            foreach(byte v in values)expected+=v;
            Eq(Sum(default),expected);
            bool cancelled=false;
            using var cts=new CancellationTokenSource();
            using var job=Process.GetCurrentProcess();
            var start=job.TotalProcessorTime;
            var sw=Stopwatch.StartNew();
            for(int i=0;i<16;i++)Eq(Sum(default),expected);
            sw.Stop();
            Console.WriteLine($"PROBE native={native} ms={sw.Elapsed.TotalMilliseconds:F3} cpu={(job.TotalProcessorTime-start).TotalMilliseconds:F3} peak={job.PeakWorkingSet64}");
            long signal=0;
            using var cut=new ThreadGuard(()=>{Thread.Sleep(2);Interlocked.Exchange(ref signal,Stopwatch.GetTimestamp());cts.Cancel();});
            try{while(!cts.IsCancellationRequested)Sum(cts.Token);cts.Token.ThrowIfCancellationRequested();}
            catch(OperationCanceledException)when(cts.IsCancellationRequested){cancelled=true;}
            Require(cancelled);
            Console.WriteLine($"CANCEL ms={Stopwatch.GetElapsedTime(Interlocked.Read(ref signal)).TotalMilliseconds:F3}");
            Eq(Sum(default),expected);
            Console.WriteLine("PASS kernel "+name+" calls="+RustKernel.Calls(RustKernel.Probe));
            return 0;
        }

        private sealed class ThreadGuard:IDisposable
        {
            private readonly Thread thread;
            internal ThreadGuard(ThreadStart body){thread=new Thread(body){IsBackground=true};thread.Start();}
            public void Dispose()=>thread.Join();
        }
    }
}
