using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private sealed class StopIndexAtStage : IProgress<ProgressInfo>
        {
            internal readonly CancellationTokenSource Source=new CancellationTokenSource();
            internal string Stage="建立目录和文件标识索引";
            public void Report(ProgressInfo info)
            {
                if(info.Stage==Stage)Source.Cancel();
            }
        }

        // 全部样本限定在本次新建的测试目录。这里只检查正确性，不设置依赖具体机器的毫秒阈值。
        private static void IndexSpeedChecks()
        {
            string sample=Dir("索引速度");
            string data=Dir("速度库");
            string Child(string name)=>Directory.CreateDirectory(Path.Combine(sample,name)).FullName;
            var areas=new ClassificationAreas(Path.Combine(sample,"档案"),Path.Combine(sample,"共享"),Path.Combine(sample,"程序"));
            var volume=Ntfs.VolumeAt(sample);
            string id=volume.Id;
            var flags=new Dictionary<string,Preference>(Info.CI);
            string folder=Child("文件列表"), other=Child("其他"), empty=Child("初始空目录");
            string pinned=Blob(other,"固定的文件.dat",8192);
            var app=Fixture("核实的应用",pinned,volume);
            app.Roots[0].Manual=true;
            app.Roots[0].ConfirmedIdentity=Ntfs.Fact(pinned).TagKey;
            var seed=new Snapshot{Volumes={volume},Apps={app}};
            for(int i=0;i<41;i++)Blob(folder,$"记录_甲%{i:D3}.txt",4096*(1+i%5));
            Blob(folder,"记录X甲Y000.txt",8192);
            Blob(other,"空.txt",0);
            string first=Blob(other,"原件.bin",12288);
            string alias=Path.Combine(other,"别名.bin");
            Require(CreateHardLinkW(alias,first,IntPtr.Zero));

            Case("SPD01 • 新库建表与建查找索引之间中止，不发布未完成代",()=>
            {
                using var store=new Store(data);
                var index=new FileIndex(store);
                var stop=new StopIndexAtStage();
                using(stop.Source)
                {
                    try
                    {
                        index.Update(seed,id,flags,stop.Source.Token,stop,true,testRoot:sample,areas:areas);
                        throw new InvalidOperationException("未停止");
                    }
                    catch(OperationCanceledException){Require(stop.Source.IsCancellationRequested);}
                }
                using(var sql=index.Read())
                {
                    Eq(FileIndex.Head(sql,id),0L);
                    Require(sql.Long("SELECT count(*) FROM entry")>40);
                    Eq(sql.Text("PRAGMA quick_check"),"ok");
                }
                var restore=seed.Copy();index.Restore(restore);
                Require(restore.Drive(id).NeedsCheck && restore.Drive(id).Generation==0);
            });

            using var db=new Store(data);
            var idx=new FileIndex(db);
            Snapshot Scan(Snapshot s,bool all,params string[] paths)=>idx.Update(s,id,flags,default,full:all,
                changed:paths,testRoot:sample,areas:areas);
            Snapshot snap=Scan(seed,true);
            Case("SPD02 • 重开未完成索引后补齐，保留人工单文件归属",()=>
            {
                using var sql=idx.Read();
                Eq(sql.Long("SELECT count(*) FROM sqlite_master WHERE type='index' AND name IN ('by_identity','by_parent','by_artwork','by_platform')"),4L);
                Eq(sql.Long("SELECT count(*) FROM scan"),1L);
                Eq(snap.Drive(id).Files,45L);
                Eq(snap.Apps[0].SizeOn(),(long?)Ntfs.Fact(pinned).Allocated);
                Eq(snap.Drive(id).Breakdown.Sum(p=>p.Bytes),snap.Drive(id).Measured);
                Eq(sql.Text("PRAGMA quick_check"),"ok");
            });
            Case("SPD03 • 重复通知、空目录新增、硬链接写入、改名、删除逐次对照完整扫描",()=>
            {
                void Compare(params string[] paths)
                {
                    var next=Scan(snap,false,paths);
                    var v=next.Drive(id);
                    Eq(v.Generation,snap.Drive(id).Generation);
                    Eq(v.Revision,snap.Drive(id).Revision+1);
                    var check=Scan(next,true);
                    var expected=check.Drive(id);
                    Eq(v.Files,expected.Files);Eq(v.Measured,expected.Measured);Eq(v.Skipped,expected.Skipped);
                    string Totals(Volume d)=>string.Join("\n",d.Breakdown.Select(b=>b.Kind+" "+b.Owner+" "+b.Bytes+" "+b.Files).OrderBy(k=>k));
                    Eq(Totals(v),Totals(expected));
                    snap=check;
                }
                Compare(empty,other);
                var file=Blob(empty,"新增.txt",16384);Compare(empty);
                Compare(empty,empty);
                File.WriteAllBytes(alias,new byte[28672]);Compare(other);
                var moved=Path.Combine(folder,"改名.txt");File.Move(file,moved);Compare(empty,folder);
                File.Delete(moved);Compare(folder);
            });
            Case("SPD04 • 精确搜索、通配符转义、末页与越界页计数",()=>
            {
                AnalysisPage Find(string q,int page,int size=8)=>idx.Search(new NavFrame{
                    Volume=id,Query=q,Page=page,Size=size,ByName=true},snap,flags,default);
                Eq(Find("记录_甲%000.txt",0).Total,1);
                Eq(Find("没有此项",0).Total,0);
                var all=Enumerable.Range(0,6).SelectMany(i=>{
                    var page=Find("记录_甲%",i);
                    Eq(page.Total,41);
                    return page.Items.Select(item=>item.Name);
                });
                Require(all.SequenceEqual(Enumerable.Range(0,41).Select(i=>$"记录_甲%{i:D3}.txt")));
                Eq(Find("记录_甲%",6).Total,41);
                Eq(Find("记录_甲%",6).Items.Count,0);
                Eq(Find("记录_甲%",0,41).Total,41);
                Eq(Find("记录_甲%",0,41).Items.Count,41);
            });

            Case("SPD05 • 目录明细延迟计算与含隐私过滤的完整计算一致",()=>
            {
                var mask=new PrivateSpace(new[]{new PrivateItem{Volume=id,Key="absent",Category=Kind.Docs,Name="不存在的项目"}});
                var hide=new PrivateSpace(new[]{new PrivateItem{Volume=id,Key=Ntfs.TryTag(Path.Combine(folder,"记录_甲%000.txt")),
                    Category=Kind.Docs,Name="记录_甲%000.txt"}});
                AnalysisPage Show(string path,bool byName,int page,PrivateSpace privacy,string category="")
                    =>idx.BrowsePage(new NavFrame{Mode="folder",Volume=id,Path=path,Size=7,Page=page,ByName=byName,
                        Category=category},snap.Drive(id),default,privacy);
                string Row(AnalysisRow r)=>string.Join("|",r.Key,r.Name,r.Path,r.Category,r.Owner,r.Role,r.Reason,r.Related,
                    r.Bytes,r.Logical,r.Directory);
                foreach(bool names in new[]{true,false})
                foreach(string path in new[]{sample,folder,other})
                foreach(string category in new[]{"",Kind.Docs})
                foreach(int page in new[]{0,1,5,7})
                {
                    var ranked=Show(path,names,page,null,category);
                    var complete=Show(path,names,page,mask,category);
                    Eq(ranked.Total,complete.Total);
                    Require(ranked.Items.Select(Row).SequenceEqual(complete.Items.Select(Row)));
                }
                var masked=Show(folder,true,0,hide);
                Eq(masked.Total,41);Eq(masked.Items.Count,7);
                Require(masked.Items.All(x=>x.Name!="记录_甲%000.txt"));
                var results=idx.Search(new NavFrame{Volume=id,Query="记录_甲%",Size=8},snap,flags,default,hide);
                Eq(results.Total,40);Eq(results.Items.Count,8);
            });
            Case("SPD06 • 参数复用不串行，重复主键报错后语句可重用，事务退出回滚",()=>
            {
                using(var sql=idx.Write())
                {
                    sql.Begin();
                    const long g=99999;
                    new ScanPath{Id=1,Directory=sample,Name="目录",Key="key",Marker="protect"}.Insert(sql,g);
                    var entry=new ScanPath{Id=2,Parent=1,Depth=1,Name="雪🌱'%.txt",Key="实体",Bytes=8192,Logical=8041,Links=1};
                    entry.Insert(sql,g);
                    try {entry.Insert(sql,g);throw new InvalidOperationException("重复主键应失败");}
                    catch(SqliteException ex)when(ex.SqliteErrorCode==19){}
                    new ScanPath{Id=3,Parent=1,Depth=1,Name="跳过.bin",Skip="没有访问权限"}.Insert(sql,g);
                    sql.AssignEntry(g,2,47);
                    Eq(sql.Text("SELECT name FROM entry WHERE g=$0 AND n=2",g),entry.Name);
                    Eq(sql.Long("SELECT count(*) FROM entry WHERE g=$0 AND n=2 AND tag=bill AND bill=47 AND bytes=8192 AND logical=8041 AND folder=0 AND dir IS NULL AND marker IS NULL AND skip IS NULL",g),1L);
                    Eq(sql.Long("SELECT count(*) FROM entry WHERE g=$0 AND n=3 AND k='' AND bytes IS NULL AND logical IS NULL AND skip IS NOT NULL AND marker IS NULL AND bill=0",g),1L);
                }
                using var read=idx.Read();
                Eq(read.Long("SELECT count(*) FROM entry WHERE g=99999"),0L);
            });
            Case("SPD07 • 身份覆盖索引按键核对，忽略重复键中的目录和跳过项",()=>
            {
                using var sql=idx.Write();sql.Begin();
                var copy=snap.Copy();var v=copy.Drive(id);var g=v.Generation;
                long last=sql.Long("SELECT max(n) FROM entry WHERE g=$0",g);
                string key=Ntfs.TryTag(first);
                new ScanPath{Id=last+1,Name="受限别名",Parent=1,Skip="权限不足",Key=key}.Insert(sql,g);
                new ScanPath{Id=last+2,Name="受限位置",Directory=Path.Combine(sample,"受限位置"),Parent=1,
                    Skip="权限不足",Key=Ntfs.TryTag(pinned)}.Insert(sql,g);
                FileIndex.Account(sql,g,copy,v,true);
                Eq(v.Files,snap.Drive(id).Files);
                Eq(v.Measured,snap.Drive(id).Measured);
                sql.Exec("UPDATE roll SET files=files+1 WHERE g=$0 AND n=1",g);
                bool stopped=false;
                try{FileIndex.Account(sql,g,copy,v,true);}
                catch(InvalidDataException){stopped=true;}
                Require(stopped,"损坏的实体合计不应通过");
            });
            Case("SPD08 • 目录批读与单句柄逐字段等价，链接与替换项回退",()=>
            {
                string test=Dir("批读交叉核对");
                for(int i=0;i<300;i++)Blob(test,"示例-"+i+".dat",i%5==0?0:3000);
                string file=Path.Combine(test,"示例-1.dat");
                Require(CreateHardLinkW(Path.Combine(test,"重复路径.dat"),file,IntPtr.Zero));
                using var sql=idx.Write();
                void Read(long g,bool batch)
                {
                    var reader=new TreeReader(volume,test,data,default){BatchMetadata=batch,Sequential=!batch};
                    reader.Populate(sql,g,null);
                }
                Read(91001,true);Read(91002,false);
                const string fields="name,k,folder,dir,bytes,logical,changed,links,flags,skip,marker";
                Eq(sql.Long("SELECT count(*) FROM entry WHERE g=91001"),302L);
                foreach(var pair in new[]{(91001,91002),(91002,91001)})
                    Eq(sql.Long("SELECT count(*) FROM (SELECT "+fields+" FROM entry WHERE g=$0 EXCEPT SELECT "+fields+" FROM entry WHERE g=$1)",pair.Item1,pair.Item2),0L);
                using var fast=new NtfsBatch();
                long beforePage=RustKernel.Calls(RustKernel.DirectoryPage);
                bool available=fast.TryRead(test,Ntfs.TryTag(test),default,out var rows);
                if(RustKernel.Enabled(RustKernel.DirectoryPage))Require(available && RustKernel.Calls(RustKernel.DirectoryPage)>beforePage);
                if(available)
                {
                    foreach(var r in rows)
                    {
                        if(r.BatchFact is not FileFact f)continue;
                        if(r.Path==file)Require(!fast.Confirm(Path.GetFileName(r.Path),f));
                        if(r.Path.EndsWith("示例-2.dat",StringComparison.Ordinal))
                        {
                            File.WriteAllBytes(r.Path,new byte[9216]);
                            Require(!fast.Confirm(Path.GetFileName(r.Path),f));
                        }
                    }
                }
                sql.Exec("DELETE FROM entry WHERE g IN (91001,91002)");
            });
            Case("SPD08b • 实际批读中止时不挂半批，重新打开后可完整读取",()=>
            {
                string test=Dir("批读取消");
                string separate=Dir("批读取消库");
                using var local=new Store(separate);
                var index=new FileIndex(local);
                for(int i=0;i<512;i++)Blob(test,"取消样本-"+i+".bin",500);
                foreach(var cut in new[]{"decode","insert"})
                {
                    using var stop=new CancellationTokenSource();
                    using(var writer=index.Write())
                    using(var registration=writer.CancelOn(stop.Token))
                    {
                        var reader=new TreeReader(volume,test,separate,stop.Token){BatchMetadata=true};
                        reader.Profile=(phase,_)=>{if(phase==cut)stop.Cancel();};
                        try{reader.Populate(writer,91003,null);throw new Exception("没有响应取消");}
                        catch(OperationCanceledException)when(stop.IsCancellationRequested){}
                    }
                    using var check=index.Read();
                    Eq(check.Long("SELECT count(*) FROM head WHERE g=91003"),0L);
                    Eq(check.Long("SELECT count(*) FROM entry WHERE g=91003"),0L);
                }
                using var retry=index.Write();
                new TreeReader(volume,test,separate,default){BatchMetadata=true}.Populate(retry,91003,null);
                Eq(retry.Long("SELECT count(*) FROM entry WHERE g=91003 AND skip IS NULL"),513L);
                Eq(retry.Text("PRAGMA integrity_check"),"ok");
            });
            Case("SPD09 • 文件号、卷号和创建时间与既有索引逐字符相等",()=>
            {
                var random=new Random(58);var bytes=new byte[32];
                var facts=new List<FileFact>();
                for(int i=0;i<600;i++)
                {
                    if(i==1)for(int j=0;j<bytes.Length;j++)bytes[j]=255;
                    else if(i>1)random.NextBytes(bytes);
                    facts.Add(new FileFact(new FileKey(BitConverter.ToUInt64(bytes,0),BitConverter.ToUInt64(bytes,8),
                        BitConverter.ToUInt64(bytes,16)),0,0,BitConverter.ToInt64(bytes,24),0,0,32,1));
                }
                System.Threading.Tasks.Parallel.ForEach(facts,new System.Threading.Tasks.ParallelOptions{MaxDegreeOfParallelism=3},
                    f=>Eq(f.TagKey,f.Key+"-"+f.Created.ToString("X16",System.Globalization.CultureInfo.InvariantCulture)));
            });
            Case("SPD10 • 待核对目录抽样保留顺序、单项范围及下一页标识",()=>
            {
                var key=Ntfs.TryTag(folder);
                var one=idx.ReviewCandidates(snap,id,"deep",0,1,default,key);
                Eq(one.Length,1);Eq(one[0].Key,key);
                Eq(idx.ReviewCandidates(snap,id,"deep",0,1,default,"missing").Length,0);
                bool more=false;
                var firstPage=idx.ReviewCandidates(snap,id,"deep",0,1,default,null,value=>more=value);
                Require(more && firstPage.Length==1);
                var all=idx.ReviewCandidates(snap,id,"deep",0,16,default);
                Require(all.Length==2 && all[0].Key==firstPage[0].Key);
                var second=idx.ReviewCandidates(snap,id,"deep",1,1,default,null,value=>more=value);
                Require(!more && second.Length==1 && second[0].Key==all[1].Key);
                var balanced=idx.ReviewCandidates(snap,id,"balanced",0,3,default);
                Eq(balanced.Length,2);Eq(balanced[1].Key,key);
                var single=idx.ReviewCandidates(snap,id,"balanced",0,1,default);
                Eq(single.Length,1);Eq(single[0].Key,key);
                using var stop=new CancellationTokenSource();stop.Cancel();
                try {idx.ReviewCandidates(snap,id,"deep",0,1,stop.Token);throw new InvalidOperationException("未取消");}
                catch(OperationCanceledException){}
            });
            Case("SPD11 • 大根目录按变更更新与逐文件重算相等，根目录别名写入仍计主路径",()=>
            {
                string top=Dir("大根核对");
                using var storage=new Store(Dir("大根索引"));
                var index=new FileIndex(storage);
                var initial=new Snapshot{Volumes={Ntfs.VolumeAt(top)}};
                string Part(int n)=>Path.Combine(top,"目录-"+n);
                for(int i=0;i<135;i++)
                {
                    Directory.CreateDirectory(Part(i));
                    foreach(string ext in new[]{".txt",".zip",".jpg",".bin"})Blob(Part(i),"项目"+ext,4096);
                }
                var bill=Blob(top,"根目录原件.bin",8192);
                var link=Path.Combine(Part(1),"链接.bin");
                Require(CreateHardLinkW(link,bill,IntPtr.Zero));
                var current=index.Update(initial,id,flags,default,full:true,testRoot:top,areas:areas);
                void Verify(params string[] paths)
                {
                    current=index.Update(current,id,flags,default,changed:paths,testRoot:top,areas:areas);
                    using var sql=index.Read();
                    var v=current.Drive(id);long g=v.Generation;
                    const string root="SELECT t,bytes,logical,files FROM roll WHERE g=$0 AND n=1";
                    const string files="SELECT bill,sum(bytes),sum(logical),count(*) FROM entry WHERE g=$0 AND bill>0 GROUP BY bill";
                    Require(sql.Long("SELECT count(*) FROM ("+root+")",g)>512);
                    Eq(sql.Long("SELECT count(*) FROM ("+root+" EXCEPT "+files+")",g),0L);
                    Eq(sql.Long("SELECT count(*) FROM ("+files+" EXCEPT "+root+")",g),0L);
                    Eq(v.Measured,sql.Long("SELECT sum(bytes) FROM entry WHERE g=$0 AND bill>0",g));
                    VolumeLedger.Verify(v);
                }
                var file=Blob(Part(1),"额外.txt",8192);Verify(Part(1));
                var newTag=Blob(Part(2),"额外.msi",16384);Verify(Part(2));
                File.Delete(newTag);Verify(Part(2));
                File.Move(file,Path.Combine(Part(3),"移至此处.bin"));Verify(Part(1),Part(3));
                File.WriteAllBytes(link,new byte[32768]);Verify(Part(1));
                File.Delete(bill);Verify(top);
                var sub=Directory.CreateDirectory(Path.Combine(Part(4),"新增")).FullName;Blob(sub,"内容.txt",8192);
                Verify(Part(4));
                File.Delete(Path.Combine(sub,"内容.txt"));Directory.Delete(sub);Verify(Part(4));
                var all=index.Update(current,id,flags,default,full:true,testRoot:top,areas:areas);
                Eq(current.Drive(id).Measured,all.Drive(id).Measured);
                Eq(current.Drive(id).Files,all.Drive(id).Files);
            });
            Case("SPD12 • 大量位置重名归并时保留字节与文件数，冲突路径留空",()=>
            {
                using var sql=idx.Write();sql.Begin();
                const long gen=761;
                var picture=new Snapshot{Volumes={Ntfs.VolumeAt(sample)}};
                var drive=picture.Drive(id);
                sql.Exec(@"WITH RECURSIVE ids(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM ids WHERE i<4100)
INSERT INTO decision(t,g,kind,owner,title,role,why,related,origin)
 SELECT 100000+i,$0,$1,'location:'||i,'目录 '||i,'资料','样本','','位置-'||i FROM ids;
INSERT INTO roll(g,n,t,bytes,logical,files) SELECT g,1,t,t-100000,t-100000,1 FROM decision WHERE g=$0",gen,Kind.Docs);
                FileIndex.Account(sql,gen,picture,drive,false);
                Eq(drive.Breakdown.Count,FileIndex.PositionLimit+1);
                Eq(drive.Breakdown.First().Bytes,3920L*3921/2);
                Eq(drive.Files,4100L);
                var prior=drive.Measured;
                sql.Exec(@"INSERT INTO decision(t,g,kind,owner,title,role,why,related,origin)
 VALUES(200000,$0,$1,'location:4100','目录 4100','新角色','样本','','另一位置');
 INSERT INTO roll(g,n,t,bytes,logical,files) VALUES($0,1,200000,509,509,1)",gen,Kind.Docs);
                FileIndex.Account(sql,gen,picture,drive,false);
                var item=drive.Breakdown.Single(x=>x.Owner=="location:4100");
                Eq(item.Path,"");Eq(item.Bytes,4609L);Eq(item.Files,2L);
                Eq(drive.Measured,prior+509);Eq(drive.Files,4101L);
                VolumeLedger.Verify(drive);
            });
            Case("SPD13 • 旧快照互读、异常回退与取消保存均保留原数据",()=>
            {
                using var storage=new Store(Dir("快照互读"));
                var state=snap.Copy();
                var disk=state.Drive(id);
                disk.CheckNote="临时状态";disk.NeedsCheck=true;disk.ChangeCount=17;disk.IndexError="仅本次";
                disk.Footprint=new ManagerFootprint{Main=9001,Index=21073,AlreadyCounted=512};
                disk.Capacity=new DiskCapacity{Reserved=65536,FileSystemUsed=9007200254740993L,Native=true};
                state.Apps[0].Note="雪🌱 </script> ' & \t"+new string('测',270000);
                state.Apps[0].Keys.Add("特殊字符\\与/路径");
                state.Warnings.Add("脱机样本");
                var expected=Info.Json(state);
                storage.Set("snapshot",expected);
                Eq(Info.Json(storage.ReadSnapshot()),expected,"旧格式读取");
                storage.SaveSnapshot(state);
                var document=storage.Get("snapshot");
                Require(!document.Contains("ChangeCount") && !document.Contains("临时状态") && !document.Contains("仅本次"));
                Eq(Info.Json(Info.Read<Snapshot>(document)),expected,"旧版读取新快照");
                Eq(Info.Json(storage.ReadSnapshot()),expected,"新快照读取");
                Eq(Info.Json(Info.Read<Volume>(SnapshotJson.Write(disk))),Info.Json(disk),"单卷恢复");
                Eq(storage.Get("previousSnapshot"),expected);
                try{storage.SaveSnapshot(new Snapshot(),new CancellationToken(true));throw new InvalidOperationException("应取消");}
                catch(OperationCanceledException){}
                Eq(storage.Get("snapshot"),document);
                storage.Set("snapshot",document.Substring(0,document.Length-12));
                var recovered=storage.ReadSnapshot();
                Require(recovered.Warnings.Count==state.Warnings.Count+1 && recovered.Apps.Count==1);
                Eq(recovered.Apps[0].Note,state.Apps[0].Note);
                storage.SaveSnapshot(state);
                Eq(storage.Get("previousSnapshot"),expected);
                Eq(storage.Integrity(),"ok");
            });
            Case("SPD14 • 跨两个批次的重复身份一份计量，采用最后核实的属性",()=>
            {
                using var sql=idx.Write();sql.Begin();
                const long g=813;
                var volumeCopy=new Snapshot{Volumes={Ntfs.VolumeAt(sample)}};
                var current=volumeCopy.Drive(id);
                var home=ScanPath.From(sample,Ntfs.Fact(sample));home.Id=1;home.Insert(sql,g);
                const int entities=2051;
                for(int i=0;i<entities;i++)
                {
                    string key="记录-"+i.ToString("D6");
                    for(int j=0;j<2;j++)
                        new ScanPath{Id=2+i*2+j,Parent=1,Depth=1,Name=key+"-"+j+".dat",Key=key,
                            Links=1,Changed=100+j,Bytes=4096*(1+j),Logical=3000*(1+j),Flags=32}.Insert(sql,g);
                }
                FileIndex.BeginWork(sql);
                var rules=new LocalClassifier(volumeCopy,current,sample,flags,db.Reviews(id),areas);
                FileIndex.Assign(sql,g,rules,new Definitions(sql,g),true,false,default,null);
                FileIndex.Account(sql,g,volumeCopy,current,true);
                Eq(current.Files,(long)entities);Eq(current.Measured,8192L*entities);
                Eq(sql.Long("SELECT count(*) FROM entry WHERE g=$0 AND folder=0 AND bytes=8192 AND logical=6000 AND changed=101",g),2L*entities);
                Eq(sql.Long("SELECT count(*) FROM entry WHERE g=$0 AND bill>0 AND n%2=0",g),(long)entities);

                // 混合三类删除和多路径属性变化。筛完后仍有超过 1024 组需要第二页。
                FileIndex.BeginWork(sql);
                sql.Exec(@"INSERT INTO work VALUES(1,0);
INSERT OR IGNORE INTO touched SELECT k FROM entry WHERE g=$0 AND folder=0;
DELETE FROM entry WHERE g=$0 AND folder=0 AND
 (((n-2)/2%6=3 AND n%2=0) OR ((n-2)/2%6=4 AND n%2=1) OR (n-2)/2%6=5);
UPDATE entry SET bytes=12288,logical=9000,changed=102,links=2
 WHERE g=$0 AND folder=0 AND (n-2)/2%6<3 AND n%2=1;",g);
                var incremental=new LocalClassifier(volumeCopy,current,sample,flags,db.Reviews(id),areas);
                FileIndex.Assign(sql,g,incremental,new Definitions(sql,g,true),false,false,default,null,true);
                FileIndex.Account(sql,g,volumeCopy,current,true);
                const long live=entities-entities/6;
                long pairs=entities/6*3+Math.Min(3,entities%6);
                Eq(current.Files,live);Eq(current.Measured,8192*live+4096*pairs);
                Eq(sql.Long("SELECT count(*) FROM entry WHERE g=$0 AND folder=0 AND bytes=12288 AND logical=9000 AND changed=102 AND links=2",g),pairs*2);
                Eq(sql.Long("SELECT count(*) FROM entry WHERE g=$0 AND folder=0 AND bill>0 AND n%2=1",g),
                    sql.Long("SELECT count(*) FROM entry WHERE g=$0 AND folder=0 AND (n-2)/2%6=3",g));
                Eq(sql.Long(@"SELECT count(*) FROM (SELECT k FROM entry WHERE g=$0 AND folder=0
 GROUP BY k HAVING sum(bill>0)<>1 OR min(n)<>min(CASE WHEN bill>0 THEN n END))",g),0L);
                Eq(sql.Text("PRAGMA integrity_check"),"ok");

                // 只剩一条、账目看似平衡，但元数据不完整，不能被成批略过。
                Eq(sql.Long(@"SELECT count(*) FROM entry WHERE g=$0 AND n=9 AND bill=tag AND bill>0
 AND k NOT IN (SELECT k FROM entry WHERE g=$0 AND n<>9)",g),1L);
                void CheckTouched()
                {
                    FileIndex.BeginWork(sql);
                    sql.Exec("INSERT OR IGNORE INTO touched SELECT k FROM entry WHERE g=$0 AND folder=0",g);
                    var check=new LocalClassifier(volumeCopy,current,sample,flags,db.Reviews(id),areas);
                    FileIndex.Assign(sql,g,check,new Definitions(sql,g,true),false,false,default,null,true);
                }
                CheckTouched();
                sql.Exec("SAVEPOINT incomplete; UPDATE entry SET links=NULL WHERE g=$0 AND n=9",g);
                bool refused=false;
                try{CheckTouched();}
                catch(InvalidOperationException){refused=true;}
                finally{sql.Exec("ROLLBACK TO incomplete; RELEASE incomplete");}
                Require(refused,"未拒绝不完整的单路径元数据");
                CheckTouched();
            });
            Case("SPD14b • 归属编号逐字段区分，重复对象与按需读回保持一致",()=>
            {
                using var sql=idx.Write();sql.Begin();
                const long g=814;
                static Ownership Create()=>new Ownership{Category=Kind.Media,Owner="样例",Title="相同名称",
                    Role="原件",Reason="依据",Related="关联",Origin="位置"};
                var changes=new Action<Ownership>[]
                {
                    o=>o.Category=Kind.Docs,o=>o.Owner="样例2",o=>o.Title+="2",o=>o.Role+="2",
                    o=>o.Reason+="2",o=>o.Related+="2",o=>o.Origin+="2"
                };
                var eager=new Definitions(sql,g);
                long primary=eager.Index(Create());
                var ids=new HashSet<long>{primary};
                foreach(var change in changes)
                {
                    var owner=Create();
                    Eq(eager.Index(owner),primary);
                    change(owner);
                    long otherId=eager.Index(owner);
                    Require(ids.Add(otherId));
                    Eq(eager.Index(Create()),primary);
                    Eq(eager.Index(owner),otherId);
                }
                sql.Exec(@"WITH RECURSIVE series(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM series WHERE i<2050)
INSERT INTO decision(g,kind,owner,title,role,why,related,origin) SELECT $0,$1,'临时'||i,'测试','','','','' FROM series",g,Kind.Docs);
                var lazy=new Definitions(sql,g,true);
                Eq(lazy.Index(Create()),primary);
                foreach(var change in changes)
                {
                    var owner=Create();change(owner);
                    Eq(lazy.Index(owner),eager.Index(owner));
                    Eq(lazy.Index(Create()),primary);
                }
                Eq(sql.Long("SELECT count(*) FROM decision WHERE g=$0",g),2058L);
            });
            Case("SPD14c • 目录汇总 16384 行边界、旧库空值、实数与溢出保持原 SQL 语义",()=>
            {
                using var sql=idx.Write();sql.Begin();
                const long g=815;
                var dataCopy=new Snapshot{Volumes={Ntfs.VolumeAt(sample)}};
                var current=dataCopy.Drive(id);
                var home=ScanPath.From(sample,Ntfs.Fact(sample));home.Id=1;home.Insert(sql,g);
                var defs=new Definitions(sql,g);
                long tag=defs.Index(new Ownership{Category=Kind.Docs,Owner="合成",Title="测试"});
                sql.Exec(@"WITH RECURSIVE series(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM series WHERE i<16384)
INSERT INTO entry(g,n,p,depth,name,k,folder,bytes,logical,changed,links,flags,tag,bill)
 SELECT $0,i+1,1,1,'样本'||i,'标记'||i,0,4096,1000,1,1,32,$1,$1 FROM series",g,tag);
                void Sum(bool valid)
                {
                    FileIndex.BeginWork(sql);
                    sql.Exec("INSERT INTO work VALUES(1,0)");
                    var rules=new LocalClassifier(dataCopy,current,sample,flags,db.Reviews(id),areas);
                    long calls=RustKernel.Calls(RustKernel.Totals);
                    FileIndex.Assign(sql,g,rules,defs,false,false,default,null);
                    Eq(RustKernel.Calls(RustKernel.Totals)-calls,valid && RustKernel.Enabled(RustKernel.Totals)?1L:0L);
                    Eq(sql.Long(@"SELECT count(*) FROM (SELECT t,bytes,logical,files FROM roll WHERE g=$0 AND n=1
 EXCEPT SELECT bill,sum(bytes),sum(logical),count(*) FROM entry WHERE g=$0 AND p=1 AND bill>0 GROUP BY bill)",g),0L);
                    Eq(sql.Long("SELECT count(*) FROM roll WHERE g=$0 AND n=1",g),1L);
                }
                Sum(true);
                sql.Exec("UPDATE entry SET logical=NULL WHERE g=$0 AND n=511",g);Sum(false);
                sql.Exec("UPDATE entry SET logical=12.75 WHERE g=$0 AND n=511",g);Sum(false);
                Eq(sql.Text("SELECT typeof(logical) FROM roll WHERE g=$0 AND n=1",g),"real");
                sql.Exec("UPDATE entry SET logical=1000 WHERE g=$0 AND n=511",g);Sum(true);
                sql.Exec("SAVEPOINT overflow_case; UPDATE entry SET bytes=$1 WHERE g=$0 AND n=2",g,long.MaxValue);
                bool overflow=false;
                try{Sum(false);}
                catch(SqliteException error)when(error.SqliteErrorCode==1 && error.Message.Contains("integer overflow"))
                {overflow=true;}
                finally{sql.Exec("ROLLBACK TO overflow_case; RELEASE overflow_case");}
                Require(overflow);Sum(true);
                sql.Exec(@"INSERT INTO entry(g,n,p,depth,name,k,folder,bytes,logical,changed,links,flags,tag,bill)
 VALUES($0,16386,1,1,'超出一项','溢出键',0,4096,1000,1,1,32,$1,$1)",g,tag);
                Sum(false);
                Eq(sql.Long("SELECT files FROM roll WHERE g=$0 AND n=1",g),16385L);
            });
            Case("SPD15 • 大目录取消保留待核对位置，逐项读取与默认增量相同",()=>
            {
                string root=Dir("增量取消"),batch=Directory.CreateDirectory(Path.Combine(root,"批次")).FullName;
                using var storage=new Store(Dir("大批次索引"));
                var index=new FileIndex(storage);
                var initial=new Snapshot{Volumes={Ntfs.VolumeAt(root)}};
                for(int i=0;i<1100;i++)Blob(batch,i+".bin",0);
                var prior=index.Update(initial,id,flags,default,full:true,testRoot:root,areas:areas);
                string written=Blob(batch,"新增.txt",8192);
                index.MarkDirty(id,new[]{batch},1);
                var stop=new StopIndexAtStage{Stage="核对变化的目录"};
                using(stop.Source)
                {
                    try
                    {
                        index.Update(prior,id,flags,stop.Source.Token,stop,testRoot:root,areas:areas);
                        throw new InvalidOperationException("应取消增量");
                    }
                    catch(OperationCanceledException){Require(stop.Source.IsCancellationRequested);}
                }
                Eq(index.Pending(id).Length,1);
                var last=storage.ReadSnapshot();index.Restore(last);
                Eq(last.Drive(id).Revision,prior.Drive(id).Revision);Eq(last.Drive(id).Files,1100L);
                // 在读旧行、取当前成员和提交前分别模拟取消及错误。两边都要退出，
                // 待核对范围、最后发布的修订与磁盘上的索引仍可供下一次重试。
                foreach(string phase in new[]{"refresh-previous","refresh-current","prepared"})
                foreach(bool interrupt in new[]{true,false})
                {
                    using var signal=new CancellationTokenSource();
                    var fault=new IOException("合成读取中止");
                    bool reached=false;
                    index.Phase=stage=>
                    {
                        if(stage!=phase)return;
                        reached=true;
                        if(interrupt)signal.Cancel();
                        else throw fault;
                    };
                    try
                    {
                        index.Update(last,id,flags,signal.Token,testRoot:root,areas:areas);
                        throw new InvalidOperationException("误发布中断的增量");
                    }
                    catch(OperationCanceledException e)when(interrupt && signal.IsCancellationRequested)
                    {Require(e.CancellationToken==signal.Token);}
                    catch(IOException e)when(!interrupt && ReferenceEquals(e,fault)){}
                    finally{index.Phase=null;}
                    Require(reached,phase);
                    Eq(index.Pending(id).Length,1);
                    last=storage.ReadSnapshot();index.Restore(last);
                    Eq(last.Drive(id).Revision,prior.Drive(id).Revision);
                    Eq(last.Drive(id).Files,1100L);
                    using var check=index.Read();
                    Eq(check.Long("SELECT count(*) FROM entry WHERE g=$0 AND folder=0",last.Drive(id).Generation),1100L);
                    Eq(check.Text("PRAGMA integrity_check"),"ok");
                }
                var normal=index.Update(last,id,flags,default,testRoot:root,areas:areas);
                Eq(index.Pending(id).Length,0);Eq(normal.Drive(id).Files,1101L);
                Eq(normal.Drive(id).Measured,Ntfs.Fact(written).Allocated);
                storage.Toggle("serialScan",true);
                var serial=index.Update(normal,id,flags,default,changed:new[]{batch},testRoot:root,areas:areas);
                Eq(serial.Drive(id).Measured,normal.Drive(id).Measured);
                var recheck=index.Update(serial,id,flags,default,full:true,testRoot:root,areas:areas);
                Eq(recheck.Drive(id).ScanWorkers,1);Eq(serial.Drive(id).Measured,recheck.Drive(id).Measured);
                Eq(recheck.Drive(id).Files,1101L);
            });
            Case("SPD15b • 目录核对在批次内取消或提前退出，再读其他目录不带上次成员",()=>
            {
                string top=Dir("增量目录重用");
                ScanPath Parent(string name,int count,int number)
                {
                    string dir=Directory.CreateDirectory(Path.Combine(top,name)).FullName;
                    for(int i=0;i<count;i++)Blob(dir,name+"-"+i+".bin",i%5==0?1024:0);
                    var folder=ScanPath.From(dir,Ntfs.Fact(dir));
                    folder.Id=number;folder.Depth=1;
                    return folder;
                }
                var large=Parent("第一层",321,11);
                var small=Parent("第二层",128,12);
                var serial=new TreeReader(volume,top,data,default){Sequential=true};
                var reader=new TreeReader(volume,top,data,default);
                void Verify(ScanPath dir,int previous)
                {
                    var expected=serial.Children(dir).ToDictionary(x=>x.Name,StringComparer.Ordinal);
                    foreach(var item in reader.Children(dir,previous))
                    {
                        Require(expected.Remove(item.Name,out var old));
                        Eq(item.Parent,dir.Id);Eq(item.Depth,2);Eq(item.Key,old.Key);
                        Eq(item.Bytes,old.Bytes);Eq(item.Logical,old.Logical);Eq(item.Marker,old.Marker);
                        Eq(item.Flags,old.Flags);Eq(item.Links,old.Links);Eq(item.Changed,old.Changed);
                        Eq(item.Skip,old.Skip);
                    }
                    Eq(expected.Count,0);
                }
                foreach(int prior in new[]{0,47,48,127,128,1023,1024,NtfsBatch.RefreshLimit-1,NtfsBatch.RefreshLimit})
                {
                    foreach(int delivered in new[]{1,257})
                    {
                        using var signal=new CancellationTokenSource();
                        using var it=reader.Children(large,prior,signal.Token).GetEnumerator();
                        for(int i=0;i<delivered;i++)Require(it.MoveNext());
                        signal.Cancel();
                        try{it.MoveNext();throw new InvalidOperationException("取消后仍在交付同一批次");}
                        catch(OperationCanceledException ex){Require(ex.CancellationToken==signal.Token);}
                    }
                    using(var active=reader.Children(large,prior).GetEnumerator())
                    {
                        Require(active.MoveNext());
                        bool blocked=false;
                        try{_=reader.Children(small,prior).First();}
                        catch(InvalidOperationException){blocked=true;}
                        Require(blocked && active.MoveNext() && active.Current.Parent==large.Id);
                    }
                    Verify(small,prior);
                }
                Verify(large,321);
            });
            Case("SPD16 • 媒体浅页、深页与只在第 1024 项后出现的分类都完整有序",()=>
            {
                using var storage=new Store(Dir("浅页索引"));
                var index=new FileIndex(storage);
                var state=new Snapshot{Volumes={Ntfs.VolumeAt(sample)}};
                var v=state.Drive(id);
                using(var sql=index.Write())
                {
                    sql.Exec("INSERT INTO scan(vol,root,full) VALUES($0,$1,1)",id,sample);
                    long g=sql.Long("SELECT last_insert_rowid()");
                    sql.Begin();
                    var head=ScanPath.From(sample,Ntfs.Fact(sample));head.Id=1;head.Insert(sql,g);
                    for(int i=0;i<1400;i++)
                    {
                        long length=i<1100?8192:i<1350?4096:0;
                        new ScanPath{Id=i+2,Parent=1,Depth=1,Name="文件-"+i+(i<1100?".png":".txt"),
                            Key="item-"+i,Bytes=length,Logical=length,Links=1,Flags=32}.Insert(sql,g);
                    }
                    var rules=new LocalClassifier(state,v,sample,flags,storage.Reviews(id),areas);
                    FileIndex.BeginWork(sql);
                    FileIndex.Assign(sql,g,rules,new Definitions(sql,g),true,false,default,null);
                    FileIndex.Account(sql,g,state,v,true);
                    sql.Exec("INSERT INTO head(vol,g) VALUES($0,$1)",id,g);
                    sql.Commit();
                }
                foreach(string kind in new[]{Kind.Media,Kind.Docs})
                {
                    int total=kind==Kind.Media?1100:250;
                    int start=kind==Kind.Media?0:1100;
                    foreach(int off in new[]{0,200,total-20,total})
                    {
                        var rows=index.CategoryFiles(state.Volumes,kind,off,20,default);
                        Eq(rows.TotalFiles,(long)total);
                        Eq(rows.HasMore,off+20<total);
                        Require(rows.Rows.Select(e=>e.Key).SequenceEqual(Enumerable.Range(start+off,Math.Min(20,total-off)).Select(i=>"item-"+i)));
                    }
                    var privacy=new PrivateSpace(new[]{new PrivateItem{Name="隐藏的文件",Category=kind,Volume=id,Key="item-"+start}});
                    var firstPage=index.CategoryFiles(state.Volumes,kind,0,20,default,privacy);
                    Eq(firstPage.TotalFiles,(long)total-1);Eq(firstPage.Rows[0].Key,"item-"+(start+1));
                    Require(firstPage.HasMore);
                }
            });
            Case("SPD17 • 其他已用只列已计费文件，跨卷同名、同大小和硬链接不重算",()=>
            {
                using var storage=new Store(Dir("其他已用索引"));
                var index=new FileIndex(storage);
                var state=new Snapshot();
                using(var sql=index.Write())
                {
                    sql.Begin();
                    for(int g=1;g<=2;g++)
                    {
                        string root=Child("其他已用卷"+g);
                        var disk=new Volume{Id="sample-"+g,Online=true,Generation=g,Revision=3,LastFull=1,
                            IndexRoot=root,Root=root,Total=900000,Free=100000};
                        state.Volumes.Add(disk);
                        sql.Exec("INSERT INTO scan(g,vol,root,full,rev) VALUES($0,$1,$2,1,3)",g,disk.Id,root);
                        sql.Exec("INSERT INTO head(vol,g) VALUES($0,$1)",disk.Id,g);
                        sql.Exec("INSERT INTO entry(g,n,p,depth,name,k,folder,dir) VALUES($0,1,0,0,'','root',1,$1)",g,root);
                        void Add(int n,string kind,string key,long amount)
                        {
                            int bill=g*100+n;
                            string owner="owner-"+n;
                            sql.Exec("INSERT INTO decision VALUES($0,$1,$2,$3,'样本','用途','核对','','')",bill,g,kind,owner);
                            sql.Exec(@"INSERT INTO entry(g,n,p,depth,name,k,folder,bytes,logical,tag,bill,flags,changed)
 VALUES($0,$1,1,1,$2,$3,0,$4,$4,$5,$5,32,14)",g,n,"文件"+n+".dat",key,amount,bill);
                            disk.Breakdown.Add(new StoragePart{Kind=kind,Owner=owner,Bytes=amount,Files=1});
                        }
                        Add(2,Kind.Pending,"pending",8192);
                        Add(3,Kind.Shared,"shared",8192);
                        Add(4,"旧版其他分类","other",4096);
                        Add(5,Kind.Docs,"document",16384);
                        Add(6,Kind.System,"system",32768);
                        Add(7,Kind.Pending,"empty",0);
                        sql.Exec(@"INSERT INTO entry(g,n,p,depth,name,k,folder,bytes,logical,tag,bill,flags,changed)
 VALUES($0,8,1,1,'别名.dat','shared',0,8192,8192,$1,0,32,14)",g,g*100+3);
                        disk.Measured=disk.Breakdown.Sum(x=>x.Bytes);
                        disk.Files=disk.Breakdown.Sum(x=>x.Files);
                    }
                    sql.Commit();
                }
                var inputs=new[]{state.Volumes[1],state.Volumes[0],state.Volumes[0]};
                var expected=new[]{"sample-1|pending","sample-1|shared","sample-2|pending","sample-2|shared",
                    "sample-1|other","sample-2|other"};
                var split=new UsageSplit(inputs);
                Require(split.Gap>0);
                Eq(split.OutsideFiles,40960L);
                for(int offset=0;offset<=expected.Length;offset+=2)
                {
                    var page=index.OtherFiles(inputs,offset,2,default);
                    Eq(page.TotalBytes,split.OutsideFiles);Eq(page.TotalFiles,6L);Eq(page.HiddenBytes,0L);
                    Eq(page.HasMore,offset+2<expected.Length);
                    Require(page.Rows.Select(e=>e.Identity).SequenceEqual(expected.Skip(offset).Take(2)));
                    Require(page.Rows.All(e=>!Kind.OnHome(e.Kind) && e.Charged && !e.Folder && e.Bytes>0 && e.Name!="别名.dat"));
                }
                var one=index.OtherFiles(inputs.Skip(1),0,1,default);
                Eq(one.Rows.Single().Identity,expected[0]);Eq(one.TotalFiles,3L);Require(one.HasMore);
                var hidden=new PrivateSpace(new[]{
                    new PrivateItem{Name="原名",Category=Kind.Pending,Volume="sample-1",Key="PENDING"},
                    new PrivateItem{Name="共享项",Category=Kind.Shared,Volume="sample-2",Owner="owner-3"}});
                var visible=index.OtherFiles(inputs,0,512,default,hidden);
                Eq(visible.TotalBytes,40960L);Eq(visible.HiddenBytes,16384L);Eq(visible.VisibleBytes,24576L);
                Eq(visible.TotalFiles,4L);Require(!visible.HasMore);
                Require(visible.Rows.Select(e=>e.Identity).SequenceEqual(new[]{expected[1],expected[2],expected[4],expected[5]}));
                Eq(visible.Rows.Sum(e=>e.Bytes),visible.VisibleBytes);
                foreach(bool generation in new[]{false,true})
                {
                    var stale=state.Volumes[0].Copy();
                    if(generation)stale.Generation++;else stale.Revision++;
                    try{index.OtherFiles(new[]{stale},0,10,default);throw new Exception("接受了旧索引");}
                    catch(IOException){}
                }
                try{index.OtherFiles(inputs,0,10,new CancellationToken(true));throw new Exception("未取消");}
                catch(OperationCanceledException){}
            });
        }
    }
}
