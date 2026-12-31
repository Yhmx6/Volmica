using System;
using System.Diagnostics;
using System.Globalization;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static int IndexBenchmark(string mode)
        {
            CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
            if(mode.StartsWith("compat-",StringComparison.Ordinal))return CheckIndexCompatibility(mode);
            const int large=4864,small=2048;
            bool compact=mode is "seed-small" or "update-small";
            int interval=compact?64:128;
            string label=compact?"isolated-small-v1":"isolated-index-v1";
            string root=Path.Combine(Environment.CurrentDirectory,compact?"qa-index-small":"qa-index-sample");
            string marker=Path.Combine(root,"ready");
            string tree=Path.Combine(root,"tree");
            string big=Path.Combine(tree,"large");
            string Box(int i)=>Path.Combine(tree,"batch-"+(i/interval));
            string Sample(int i)=>Path.Combine(i<large?big:Box(i),"样本-"+i+(i%5==0?".jpg":".txt"));
            if(mode is "seed" or "seed-small")
            {
                if(Directory.Exists(root))throw new InvalidOperationException("样本目录已存在");
                Directory.CreateDirectory(big);
                for(int i=0;i<large+small;i++)
                {
                    if(i>=large && i%interval==0)Directory.CreateDirectory(Box(i));
                    using var stream=new FileStream(Sample(i),FileMode.CreateNew,FileAccess.Write);
                    if(i%11!=0)stream.Write(new byte[1550],0,1550);
                }
                for(int i=0;i<small;i+=interval)
                    Require(CreateHardLinkW(Path.Combine(Box(i+large),"alias.bin"),Sample(i+1),IntPtr.Zero));
                File.WriteAllText(marker,label);
                return 0;
            }
            if(!Ntfs.SafeParents(tree,out _) || !File.Exists(marker) || File.ReadAllText(marker)!=label)
                throw new IOException("需要自建样本");
            var vol=Ntfs.VolumeAt(tree);
            if(!vol.Supported)throw new IOException("需要本地 NTFS");
            long expected=(large+small-(large+small+10)/11)*Ntfs.Fact(Sample(1)).Allocated;
            var data=Path.Combine(root,"case-"+Guid.NewGuid().ToString("N"));
            using var process=Process.GetCurrentProcess();
            var timer=new Stopwatch();
            var cpu=process.TotalProcessorTime;
            string version=FileVersionInfo.GetVersionInfo(typeof(FileIndex).Assembly.Location).ProductVersion;
            void Reset()
            {
                cpu=process.TotalProcessorTime;
                timer.Restart();
            }
            using var store=new Store(data);
            var idx=new FileIndex(store);
            var prefs=store.Preferences();
            var areas=new ClassificationAreas(Path.Combine(tree,"demo"),Path.Combine(tree,"common"),Path.Combine(tree,"programs"));
            double elapsed=0;
            var phases=new List<(string Stage,long Timestamp)>();
            void Observe(object obj)
            {
                // 同一个驱动也运行在尚无分段计时的对照版本上。
                var prop=obj.GetType().GetProperty("Phase",BindingFlags.NonPublic|BindingFlags.Instance);
                prop?.SetValue(obj,new Action<string>(stage=>{if(stage!="writer-closed")phases.Add((stage,timer.ElapsedTicks));}));
            }
            void Lap(string stage)
            {
                timer.Stop();
                var duration=timer.Elapsed.TotalMilliseconds;
                elapsed+=duration;
                var cost=(process.TotalProcessorTime-cpu).TotalMilliseconds;
                process.Refresh();
                Console.WriteLine($"LAP {stage} ms={duration:F4} cpu={cost:F4} work={process.WorkingSet64} peak={process.PeakWorkingSet64} heap={GC.GetTotalMemory(false)} handles={process.HandleCount} main={LengthOrZero(Path.Combine(data,"space.db"))} index={LengthOrZero(idx.FileName)} wal={LengthOrZero(idx.FileName+"-wal")}");
                double start=0;
                foreach(var step in phases)
                {
                    double end=step.Timestamp*1000d/Stopwatch.Frequency;
                    Console.WriteLine($"PHASE {stage}-{step.Stage} ms={end-start:F4}");start=end;
                }
                if(phases.Count!=0)Console.WriteLine($"PHASE {stage}-remaining ms={duration-start:F4}");
                phases.Clear();Reset();
            }
            Console.WriteLine($"READY version={version} mode={mode} count={large+small} aliases={small/interval} expected={expected} sqlite={store.SQLiteVersion}");
            if(mode=="snapshot")
            {
                var mini=new Snapshot{Volumes={vol},Apps=Enumerable.Range(0,60).Select(n=>new Installed{Id="p"+n,Name="应用 "+n,Publisher="样本"}).ToList()};
                for(int i=0;i<6;i++)
                {
                    Reset();store.SaveSnapshot(mini);Lap("save"+i);
                    var copy=store.ReadSnapshot();Lap("restore"+i);Eq(copy.Apps.Count,60);
                }
                return 0;
            }
            if(mode=="attributes")
            {
                Reset();
                var children=Ntfs.Enumerate(tree).SelectMany(dir=>Ntfs.Enumerate(dir.Path)).ToArray();
                Lap("enumerate");
                var facts=children.Select(x=>Ntfs.Fact(x.Path)).ToArray();
                Lap("attributes");
                var sums=facts.GroupBy(x=>x.TagKey).Select(g=>g.First()).ToArray();
                Lap("identity");
                Eq(children.Length,large+small+small/interval);
                Eq(sums.Length,large+small);Eq(sums.Sum(f=>f.Allocated),expected);
                return 0;
            }
            bool many=mode is "update-many" or "update-small";
            // 加一个剪辑工程文件，使同目录的原始素材整体重新分类，覆盖单个增量之外的大批量路径。
            bool project=mode=="update-project";
            if(many || project)mode="update";
            bool profile=mode.EndsWith("-profile",StringComparison.Ordinal);
            if(profile)mode=mode[..^8];
            if(mode is not ("batch" or "regular" or "serial" or "update" or "split"))throw new ArgumentException("未登记场景");
            var source=new Snapshot{Volumes={vol}};
            Observe(idx);
            Reset();
            using(var sql=idx.ScanWriter(true))
            {
                Observe(sql);
                long epoch=DateTime.UtcNow.Ticks;
                sql.Exec("INSERT INTO scan(vol,root,full) VALUES($0,$1,$2)",vol.Id,tree,epoch);
                long g=sql.Long("SELECT last_insert_rowid()");
                var reader=new TreeReader(vol,tree,data,default){BatchMetadata=mode=="batch",Sequential=mode=="serial"};
                var costs=new System.Collections.Concurrent.ConcurrentDictionary<string,long>();
                if(profile)
                {
                    var hook=typeof(TreeReader).GetProperty("Profile",BindingFlags.NonPublic|BindingFlags.Instance);
                    if(hook==null)throw new InvalidOperationException("缺少计时探针");
                    hook.SetValue(reader,new Action<string,long>((part,ticks)=>costs.AddOrUpdate(part,ticks,(_,n)=>n+ticks)));
                }
                Lap("init");
                if(mode=="split")
                {
                    // 独立计时保留全部样本；产品实际路径仍用有界队列重叠读取和写入。
                    var rows=new List<ScanPath>();
                    reader.Walk(rows.Add,default);
                    Lap("walk");
                    sql.Begin();
                    foreach(var row in rows)row.Insert(sql,g);
                    sql.Commit();
                    Lap("rows");
                }
                else
                {
                    reader.Populate(sql,g,null);
                    Lap("read-write");
                }
                if(profile)foreach(var item in costs.OrderBy(p=>p.Key))
                    Console.WriteLine(item.Key=="confirmed"?$"CONFIRMED {item.Value}":$"COST {item.Key} ms={item.Value*1000d/Stopwatch.Frequency:F4}");
                if(sql.PendingLookups)sql.EnsureLookups();
                Lap("indexes");
                sql.Begin();FileIndex.BeginWork(sql);
                var rules=new LocalClassifier(source,vol,tree,prefs,store.Reviews(vol.Id),areas);
                FileIndex.Assign(sql,g,rules,new Definitions(sql,g),true,true,default,null);
                Lap("assign");
                vol.LastFull=vol.SweepTime=epoch;vol.Revision=1;vol.IndexRoot=tree;
                vol.RulesVersion=FileIndex.InputStamp(source,vol.Id,prefs,0);
                FileIndex.Account(sql,g,source,vol,true);Lap("account");
                Eq(vol.Files,(long)(large+small));Eq(vol.Measured,expected);Eq(vol.Skipped,0L);
                source.Saved=epoch;
                sql.Exec("UPDATE scan SET checked=$0,rev=1,doc=$1,stamp=$2 WHERE g=$3",epoch,SnapshotJson.Write(vol),vol.RulesVersion,g);
                sql.Exec("INSERT INTO head VALUES($0,$1)",vol.Id,g);sql.Commit();
                store.SaveSnapshot(source);sql.Checkpoint();
                Lap("commit");
            }
            Console.WriteLine($"KERNEL accepted={NtfsBatch.AcceptedRows} overLimit={NtfsBatch.LimitFallbacks} pages={RustKernel.Calls(RustKernel.DirectoryPage)} links={RustKernel.Calls(RustKernel.Links)} totals={RustKernel.Calls(RustKernel.Totals)}");
            Console.WriteLine($"PIPELINE sum={elapsed:F3} files={vol.Files} bytes={vol.Measured} groups={vol.Breakdown.Count} skipped={vol.Skipped}");
            Reset();
            var saved=store.ReadSnapshot();idx.Restore(saved);Lap("summary");
            var page=idx.BrowsePage(new NavFrame{Size=64,Volume=vol.Id,Path=big},vol,default);
            Lap("first64");
            Eq(page.Total,large);Eq(page.Items.Count,64);
            if(mode!="update")return 0;
            var changes=many?Enumerable.Range(0,small/interval).Select(i=>Box(large+i*interval)).ToArray():new[]{big};
            var repeated=changes.Concat(changes).Concat(changes).ToArray();
            var added=Path.Combine(changes[0],"delta-"+Guid.NewGuid().ToString("N")+(project?".prproj":".txt"));
            try
            {
                using(var stream=new FileStream(added,FileMode.CreateNew,FileAccess.Write))stream.Write(new byte[8192],0,8192);
                var tag=Ntfs.Fact(added);
                Reset();
                idx.MarkDirty(vol.Id,changes,1);Lap("mark");
                var next=idx.Update(saved,vol.Id,prefs,default,testRoot:tree,changed:changes,areas:areas);
                Lap("added");
                Eq(next.Drive(vol.Id).Files,(long)large+small+1);
                Eq(next.Drive(vol.Id).Measured,expected+tag.Allocated);
                var key=next.Drive(vol.Id).Revision;
                Reset();
                var same=idx.Update(next,vol.Id,prefs,default,testRoot:tree,changed:repeated,areas:areas);
                Lap("duplicate");
                Eq(same.Drive(vol.Id).LastScopeCount,changes.Length);
                Eq(same.Drive(vol.Id).Measured,expected+tag.Allocated);Eq(same.Drive(vol.Id).Revision,key+1);
                Eq(idx.Pending(vol.Id).Length,0);
                if(project)
                {
                    using var db=idx.Read();
                    Eq(db.Long(@"SELECT count(*) FROM entry e JOIN decision d ON d.g=e.g AND d.t=e.tag
 WHERE e.g=$0 AND e.folder=0 AND d.kind=$1",same.Drive(vol.Id).Generation,Kind.Project),large+1L);
                }
                if(Ntfs.TryTag(added)!=tag.TagKey || !Ntfs.SafeParents(added,out _))throw new IOException("新增样本已变化");
                File.Delete(added);
            }
            finally
            {
                if(File.Exists(added))Console.WriteLine("未完成的独立样本已保留");
            }
            return 0;
        }
    }
}
