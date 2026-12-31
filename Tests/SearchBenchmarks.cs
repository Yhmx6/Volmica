using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Linq;
using System.Collections.Generic;
using System.Threading;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static int PrepareOlderSearch(FileIndex index,int expected,bool interrupt)
        {
            using var process=Process.GetCurrentProcess();
            using var stop=new CancellationTokenSource();
            var before=LengthOrZero(index.FileName);
            var cpu=process.TotalProcessorTime;
            if(interrupt)stop.CancelAfter(1500);
            var timer=Stopwatch.StartNew();
            long updated=-1;
            try{updated=index.AccelerateSearch(stop.Token);}
            catch(OperationCanceledException)when(interrupt && stop.IsCancellationRequested){}
            timer.Stop();
            var used=(process.TotalProcessorTime-cpu).TotalMilliseconds;
            process.Refresh();
            Require(updated==(interrupt?-1:expected));
            var after=LengthOrZero(index.FileName);
            using var db=index.Read();
            Require(interrupt?!db.HasAlias:db.HasSearchIndex);
            Eq(db.Long("PRAGMA user_version"),1L);
            Eq(db.Text("PRAGMA integrity_check"),"ok");
            Eq(db.Long("SELECT count(*) FROM entry WHERE n>1"),(long)expected);
            Console.WriteLine($"ACCELERATE rows={updated} ms={timer.Elapsed.TotalMilliseconds:F4} cpu={used:F4} before={before} after={after} work={process.WorkingSet64} peak={process.PeakWorkingSet64} heap={GC.GetTotalMemory(false)} handles={process.HandleCount} integrity=ok");
            return 0;
        }

        // 目录必须是本机测试创建的独立夹。两个版本使用相同命名、同一份逻辑样本和同一个测试程序集。
        private static int SearchBenchmark(string sample,string action)
        {
            int count=sample switch{"100k"=>100000,"1m" or "mixed"=>1000000,"union"=>240000,"limit" or "wide"=>300000,_=>throw new ArgumentException()};
            bool union=sample=="union";
            bool varied=union || sample is "mixed" or "limit" or "wide";
            CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
            string dir=Path.Combine(Environment.CurrentDirectory,"qa-search-"+sample);
            if(action=="seed")
            {
                if(Directory.Exists(dir))throw new IOException("样本已存在");
                using var seed=new SearchSample(dir);
                if(union)seed.AddDisk(2,@"Y:\");
                using var sql=seed.Index.Write();
                var timer=Stopwatch.StartNew();
                sql.Begin();
                if(union)
                {
                    SeedVariedNames(sql,count/2,sample);
                    sql.Exec(@"INSERT INTO entry(g,n,p,depth,name,k,folder,dir,bytes,logical,tag,bill,changed,flags,links,search_alias)
 SELECT 2,n,p,depth,name,printf('%016X-%032X-%016X',2,n,3),folder,replace(dir,'X:','Y:'),bytes,logical,2,2*bill,changed,flags,links,search_alias
 FROM entry WHERE g=1 AND n>1");
                    sql.Exec("INSERT INTO roll SELECT 2,n,2,bytes,logical,files FROM roll WHERE g=1");
                }
                else if(varied)SeedVariedNames(sql,count,sample);
                else
                {
                    // 本样本只含常用汉字和 ASCII，与产品写入的空别名完全相同。
                    bool alias=sql.Long("SELECT 1 FROM pragma_table_info('entry') WHERE name='search_alias'")!=0;
                    sql.Exec(@"WITH RECURSIVE seq(n) AS (VALUES(2) UNION ALL SELECT n+1 FROM seq WHERE n<=$0)
INSERT INTO entry(g,n,p,depth,name,k,folder,bytes,logical,tag,bill,changed,flags,links"+(alias?",search_alias":"")+@")
SELECT 1,n,1,1,printf('样本文件-PrivateProject-%07d.txt',n),printf('%016X-%032X-%016X',1,n,3),
 0,4096*(1+(n*137)%257),4096*(1+(n*137)%257),1,1,1,32,1"+(alias?",''":"")+" FROM seq",count);
                }
                sql.Commit();
                Console.WriteLine("seed ms="+timer.Elapsed.TotalMilliseconds);
                sql.Checkpoint();
                File.WriteAllText(Path.Combine(dir,"synthetic.txt"),sample);
                return 0;
            }
            if(!Directory.Exists(dir) || !Ntfs.SafeParents(dir,out _) ||
               File.ReadAllText(Path.Combine(dir,"synthetic.txt"))!=sample)throw new IOException("缺少独立样本");
            using var store=new Store(dir);
            var index=new FileIndex(store);
            if(action is "accelerate" or "interrupt")return PrepareOlderSearch(index,count,action=="interrupt");
            var data=new Snapshot{Volumes={new Volume{Generation=1,Revision=1,Id="vol1",Root=@"X:\",IndexRoot=@"X:\",Online=true}}};
            if(union)data.Volumes.Insert(0,new Volume{Generation=2,Revision=1,Id="vol2",Root=@"Y:\",IndexRoot=@"Y:\",Online=false});
            var prefs=new Dictionary<string,Preference>();
            PrivateItem Hidden(int n)=>new PrivateItem{Volume="vol1",Key=$"{1:X16}-{n:X32}-{3:X16}",Category=Kind.Docs,Name="hidden"};
            var unused=new PrivateSpace(new[]{Hidden(count+99)});
            var some=new PrivateSpace(Enumerable.Range(2,512).Select(Hidden).ToArray());
            var all=new PrivateSpace(new[]{new PrivateItem{Category=Kind.Docs,Name="hidden",Owner="owner1"}});
            using var process=Process.GetCurrentProcess();
            string version=FileVersionInfo.GetVersionInfo(typeof(FileIndex).Assembly.Location).ProductVersion;
            Console.WriteLine($"READY version={version} sample={count} sqlite={store.SQLiteVersion} bytes={LengthOrZero(index.FileName)}");
            // 同一驱动可以加载未提供诊断计数的旧版。-1 表示无读数。
            var cached=typeof(FileIndex).GetProperty("CachedSearchBytes",BindingFlags.NonPublic|BindingFlags.Instance);
            var kernel=typeof(FileIndex).Assembly.GetType("SpaceManager.RustKernel");
            var calls=kernel?.GetMethod("Calls",BindingFlags.Static|BindingFlags.NonPublic);
            int CacheSize()=>(int?)cached?.GetValue(index)??-1;
            long Searches()=>(long?)calls?.Invoke(null,new object[]{5u})??-1;
            void Query(string name)
            {
                if(name=="memory")
                {
                    process.Refresh();
                    Console.WriteLine($"MEMORY cached={CacheSize()} private={process.PrivateMemorySize64} work={process.WorkingSet64} peak={process.PeakWorkingSet64} heap={GC.GetTotalMemory(false)} handles={process.HandleCount}");
                    return;
                }
                int nearby=0;
                if(name.StartsWith("page",StringComparison.Ordinal) &&
                    (!int.TryParse(name.AsSpan(4),NumberStyles.None,CultureInfo.InvariantCulture,out nearby) ||
                        nearby is <1 or >64))throw new ArgumentException("未登记页码");
                string term=nearby==0?name:"normal";
                int page=name switch{"deep"=>(count-1)/64,"middle"=>count/128,"endpage"=>(count+63)/64,_=>nearby};
                string q=varied?term switch{
                    "normal" or "privacy" or "some" or "all" or "deep" or "middle" or "endpage" or "cancel" or "name"=>"-",
                    "none"=>"肯定不存在-q0q0","short"=>"样","inside" or "cancel-inside"=>"cT-","exact"=>"Écran_%",
                    "prefix"=>"e\u0301cr","wildcard"=>"_%","astral"=>"🌱","ext"=>".pNg","folder"=>"目录-",
                    "rare"=>"0000123","edge"=>"9.t","one"=>"a","extra"=>"项",
                    "longstart"=>"-000000000000000000000","longrun"=>new string('0',125),
                    "longend"=>"0000000000000000123.dat","longspan"=>"-"+new string('0',125)+"123.dat",
                    _=>throw new ArgumentException("未登记场景")
                }:term switch{
                    "none"=>"肯定不存在-q0q0", "exact"=>"样本文件-PrivateProject-0000123.txt",
                    "prefix"=>"样本文件-PrivateProject-000012", "inside" or "cancel-inside"=>"ject-000012", "short"=>"样",
                    "p1"=>"p","p2"=>"pr","p3"=>"pri","p4"=>"priv","p5"=>"priva","p6"=>"private",
                    "edge"=>"件-p","extra"=>"样本文件","ext"=>".txt",
                    "normal" or "privacy" or "some" or "all" or "deep" or "middle" or "endpage" or "cancel" or "name"=>"PrivateProject",
                    _=>throw new ArgumentException("未登记场景")};
                var privacy=name switch{"privacy"=>unused,"some"=>some,"all"=>all,_=>PrivateSpace.Empty};
                int expected=varied?term switch{
                    "none" or "all"=>0,"normal" or "deep" or "middle" or "endpage" or "privacy" or "name"=>count,"some"=>count-512,_=>-1
                }:term switch{"none" or "all"=>0,"exact"=>1,"prefix" or "inside"=>10,"some"=>count-512,_=>count};
                var f=new NavFrame{Query=q,Page=page,Size=64,ByName=name=="name",Mode="search"};
                using var cancellation=new CancellationTokenSource();
                int rows=0,total=0;string first="",last="",order="";
                double signalled=-1;
                var timer=new Stopwatch();
                List<(string Stage,double Ms)> timings=null;
                if(action=="trace")
                {
                    timings=new();
                    index.Phase=stage=>timings.Add((stage,timer.Elapsed.TotalMilliseconds));
                }
                var startCpu=process.TotalProcessorTime;
                bool interrupt=name is "cancel" or "cancel-inside";
                if(interrupt)cancellation.CancelAfter(10);
                using var listener=cancellation.Token.Register(()=>signalled=timer.Elapsed.TotalMilliseconds);
                timer.Start();
                try
                {
                    var p=index.Search(f,data,prefs,cancellation.Token,privacy);
                    timer.Stop();
                    rows=p.Items.Count;total=p.Total;first=p.Items.FirstOrDefault()?.Name;last=p.Items.LastOrDefault()?.Name;
                    if(rows!=Math.Clamp(total-page*64,0,64) || (!interrupt && expected>=0 && total!=expected))throw new Exception($"count {total} rows {rows}, expected {expected}");
                    if(privacy.Active && p.Items.Any(x=>privacy.Entity(x.Volume,x.Key) || privacy.Owner(x.Owner,x.Volume)))throw new Exception("隐藏失效");
                    order=string.Join(",",p.Items.Select(x=>union?x.Volume+"."+x.Key.Substring(33,16)+"."+(x.Bytes?.ToString()??"null")+"."+x.Directory:varied?x.Key.Substring(33,16):x.Name.Substring(x.Name.Length-11,7)));
                }
                catch(OperationCanceledException)when(interrupt && cancellation.IsCancellationRequested){timer.Stop();rows=-1;}
                var cpu=(process.TotalProcessorTime-startCpu).TotalMilliseconds;
                process.Refresh();
                if(timings!=null)foreach(var part in timings)Console.WriteLine($"PHASE {part.Stage} at={part.Ms:F3}");
                Console.WriteLine($"KERNEL search={Searches()} cached={CacheSize()} private={process.PrivateMemorySize64}");
                Console.WriteLine($"RESULT {name} ms={timer.Elapsed.TotalMilliseconds:F4} cpu={cpu:F4} work={process.WorkingSet64} peak={process.PeakWorkingSet64} heap={GC.GetTotalMemory(false)} handles={process.HandleCount} total={total} rows={rows} first={first} last={last} order={order} signalMs={signalled:F3}");
            }
            if(action is "listen" or "trace")
            {
                string line;
                while((line=Console.ReadLine())!=null && line!="end")Query(line);
            }
            else Query(action);
            return 0;
        }
    }
}
