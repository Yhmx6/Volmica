using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Collections.Generic;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void SearchBoundaryChecks()
        {
            if(RustKernel.AutomaticSearch)AutomaticSearchChecks();
            if(!RustKernel.AutomaticSearch && RustKernel.Enabled(RustKernel.Search))NativeSearchChecks();
            else Case("S11 • 默认翻页复用计数，实时合入应用，清空、隐私和取消不留旧总数",()=>
            {
                using var s=new SearchSample(Dir("sql-count"));
                s.Batch(131072);
                s.AddDisk(2,@"Y:\");
                s.Add(8,"PrivateProject-末项",1,false,2);
                using(var write=s.Index.Write())write.Checkpoint();
                int reused=0;
                void Probe(string phase){if(phase=="search-count-reused")reused++;}
                s.Index.Phase=Probe;
                Eq(s.Find().Total,131073);Eq(reused,0);
                var end=s.Find(page:2048);
                Eq(end.Items.Single().Volume,"vol2");Eq(reused,1);
                Eq(s.Find(page:2049).Items.Count,0);Eq(reused,2);
                s.Data.Apps.Add(new Installed{Id="current",Name="PrivateProject 应用",Publisher="当前",Kind="示例"});
                var page=s.Find();
                Eq(page.Total,131074);Eq(page.Items[0].Owner,"current");Eq(page.Items[1].Key,"id2");Eq(reused,3);
                s.Data.Apps.Clear();
                var hidden=new PrivateSpace(new[]{new PrivateItem{Key="id2",Volume="vol1",Category=Kind.Docs,Name="hidden"}});
                Eq(s.Find(hidden:hidden).Total,131072);
                Eq(s.Find().Total,131073);Eq(reused,3);
                s.Index.ClearSearchCache();
                using var cancel=new CancellationTokenSource();
                s.Index.Phase=phase=>{Probe(phase);if(phase=="search-closed")cancel.Cancel();};
                try{s.Find(token:cancel.Token);throw new Exception("未处理关闭时的取消");}
                catch(OperationCanceledException ex){Eq(ex.CancellationToken,cancel.Token);}
                s.Index.Phase=phase=>{Probe(phase);if(phase=="search-page")s.Index.ClearSearchCache();};
                Eq(s.Find().Total,131073);Eq(reused,3);
                s.Index.Phase=Probe;
                Eq(s.Find().Total,131073);Eq(reused,3);
                Eq(s.Find(page:1).Total,131073);Eq(reused,4);
                using(var writer=s.Index.Write())
                {
                    writer.Begin();
                    writer.Exec("UPDATE entry SET name='复查_100%', search_alias=NULL WHERE g=2 AND n=8");
                    writer.Exec("UPDATE scan SET rev=rev+1 WHERE g=2");
                    writer.Commit();
                    try{s.Find();throw new Exception("旧修订可读");}catch(IOException){}
                    s.Data.Volumes[1].Revision++;
                    Eq(s.Find().Total,131072);
                    Eq(s.Find().Total,131072);
                    Eq(reused,4);
                    writer.Checkpoint();
                }
                Require(s.Find("复查_100%").CanAccelerate);
                Eq(s.Find("复查_100%").Total,1);Eq(reused,4);
                Eq(s.Index.AccelerateSearch(default),1L);
                using(var db=s.Index.Write())db.Checkpoint();
                Eq(s.Find("复查_100%").Items.Single().Volume,"vol2");
                Eq(s.Find("复查_100%").Total,1);Eq(reused,5);
                Eq(s.Find("复查_100_").Total,0);Eq(reused,5);
                s.Index.ClearSearchCache();
            });
            if(RustKernel.AutomaticSearch || !RustKernel.Enabled(RustKernel.Search))
                Case("S12 • 计数与前几页编号分开命中，跨卷同号和局部重叠不漏项",()=>
                {
                    using var s=new SearchSample(Dir("sql-page"));
                    s.Batch(131072);
                    s.AddDisk(2,@"Y:\");
                    s.Add(2,"PrivateProject-别卷同号",9000,false,2);
                    s.Add(3,"PrivateProject-别卷目录",8192,true,2);
                    using(var writer=s.Index.Write())writer.Checkpoint();
                    var reference=s.Find(size:1025);
                    var tail=s.Find(page:255,size:513);
                    int reused=0,expectedHits=0;
                    s.Index.Phase=phase=>{if(phase=="search-page-reused")reused++;};
                    void Check(int page,int size,bool hit)
                    {
                        var actual=s.Find(page:page,size:size);
                        if(hit)expectedHits++;
                        Eq(reused,expectedHits);
                        Eq(actual.Total,reference.Total);
                        int offset=page*size;
                        var control=offset>=255*513?tail:reference;
                        int position=control==tail?offset-255*513:offset;
                        var expected=control.Items.Skip(position).Take(size).ToArray();
                        Eq(expected.Length,Math.Clamp(reference.Total-offset,0,size),"SQL 对照范围");
                        Require(actual.Items.Select(r=>(r.Volume,r.Key,r.Bytes,r.Directory,r.Name))
                            .SequenceEqual(expected.Select(r=>(r.Volume,r.Key,r.Bytes,r.Directory,r.Name))),
                            $"page={page} size={size} count={actual.Items.Count}");
                    }
                    Check(0,64,false);Check(0,64,true);Check(2,5,true);Check(3,16,true);
                    Check(3,20,true);Check(1,64,true);Check(2,64,true);Check(3,64,true);
                    Check(3,70,false);Check(4,64,true);Check(0,512,false);Check(0,64,true);
                    Check(7,64,false);Check(8,64,true);Check(9,64,true);Check(4,64,false);Check(0,64,true);
                    Check(13,64,false);Check(12,64,false);Check(11,64,true);Check(10,64,true);Check(9,64,true);
                    Check(8,64,false);Check(7,64,true);Check(6,64,true);Check(5,64,true);
                    Check(2046,64,false);Check(2047,64,true);Check(2048,64,true);Check(2049,64,false);
                    Check(0,64,true);
                    using var cts=new CancellationTokenSource();
                    s.Index.Phase=phase=>{if(phase=="search-page-reused")cts.Cancel();};
                    try{s.Find(token:cts.Token);throw new Exception("命中时未处理取消");}
                    catch(OperationCanceledException ex){Eq(ex.CancellationToken,cts.Token);}
                    s.Index.Phase=null;
                    s.Index.ClearSearchCache();
                });
            Case("S13 • 三卷反向、任意页长、对象改变、空目录和稀疏编号按完整 SQL 顺序交付",()=>
            {
                using var s=new SearchSample(Dir("range-order"));
                s.Batch(114688);
                s.AddDisk(2,@"Y:\");s.AddDisk(3,@"Z:\");
                using(var db=s.Index.Write())
                {
                    db.Begin();
                    db.Exec(@"UPDATE entry SET name=printf('窗口_%05d',n),bytes=(n%13)*4096
 WHERE g=1 AND n BETWEEN 2 AND 1191");
                    foreach(int disk in new[]{2,3})
                        db.Exec(@"INSERT INTO entry(g,n,p,depth,name,k,folder,bytes,logical,tag,bill,search_alias)
 SELECT $0,n*3,1,1,name,k,0,bytes,logical,$0,$0,'' FROM entry WHERE g=1 AND n BETWEEN 2 AND 1191",disk);
                    db.Commit();
                }
                s.Add(120000,"窗口_目录",8192,true);
                s.Add(4001,"窗口_空",null,true,2);
                s.Add(4002,"窗口_无汇总",null,true,3);
                using(var db=s.Index.Write())db.Checkpoint();
                s.Data.Volumes.Reverse();
                var baseline=s.Find("窗口_",size:4096);
                Eq(baseline.Total,3573);
                Eq(baseline.Items.Count,3573);
                var length=new[]{1,2,17,61,64,65,81,127,128,129,193,256,511,512};
                var random=new Random(923);
                for(int step=0;step<70;step++)
                {
                    int size=length[step%length.Length];
                    int objects=step%7;
                    s.Data.Apps.Clear();
                    for(int j=0;j<objects;j++)s.Data.Apps.Add(new Installed{Id="app"+j,Name="窗口_"+j,Publisher="测试"});
                    int total=objects+baseline.Total;
                    int page=(step%5) switch
                    {
                        0=>0,1=>1,2=>random.Next(total/size+2),3=>(total-1)/size,_=>Math.Max(0,(total-1)/size-1)
                    };
                    var part=s.Find("窗口_",size:size,page:page);
                    int start=page*size;
                    Eq(part.Total,total);Eq(part.Items.Count,Math.Clamp(total-start,0,size));
                    int prefix=Math.Clamp(objects-start,0,size);
                    Eq(part.Items.Count(row=>row.Mode=="app"),prefix);
                    var expected=baseline.Items.Skip(Math.Max(0,start-objects)).Take(size-prefix);
                    Require(part.Items.Skip(prefix).Select(t=>(t.Volume,t.Key,t.Name,t.Directory,t.Bytes))
                        .SequenceEqual(expected.Select(t=>(t.Volume,t.Key,t.Name,t.Directory,t.Bytes))),
                        $"step={step} page={page} size={size} objects={objects}");
                    if(step%17==8)s.Index.ClearSearchCache();
                }
                s.Index.ClearSearchCache();
            });
            Case("RUST04 • 热索引包含目录、中文和组合字符，切隐私后不复用，写入后重取",()=>
            {
                using var s=new SearchSample(Dir("packed-search"));
                s.Batch(131072);
                s.Add(200001,"样本-Écran_%.txt",5000);
                s.Add(200002,"样本-e\u0301cran_%",9000,true);
                s.Add(200003,"样本-空",null,true);
                using(var db=s.Index.Write())db.Checkpoint();
                // 第一次打开后已存在只读 WAL 伴随文件。
                long prior=RustKernel.Calls(RustKernel.Search);
                Eq(s.Find("样本").Total,3);
                Eq(s.Find("éCRAN_%").Items.First().Key,"id200002");
                Eq(s.Find("样本",page:2,size:1).Items.Single().Key,"id200003");
                Eq(s.Find("样本",page:3,size:1).Items.Count,0);
                long hot=RustKernel.Calls(RustKernel.Search);
                if(RustKernel.AutomaticSearch)Eq(hot,prior);
                else if(RustKernel.Enabled(RustKernel.Search))Require(hot>prior);
                var hide=new PrivateSpace(new[]{new PrivateItem{Key="id200002",Name="hidden",Volume="vol1",Category=Kind.Docs}});
                Eq(s.Find("样本",hidden:hide).Total,2);
                Eq(RustKernel.Calls(RustKernel.Search),hot);
                Eq(s.Index.CachedSearchBytes,0);
                Eq(s.Find("样本").Total,3);
                using(var db=s.Index.Write())
                {
                    db.Exec("UPDATE entry SET name='样本-新增',search_alias='' WHERE g=1 AND n=2");
                    db.Checkpoint();
                }
                Eq(s.Find("样本").Total,4);
                Eq(s.Find("新增").Items.Single().Key,"id2");
            });
            Case("D10 • 固定盘大索引只读映射、并发写、通配符、旧修订及关闭释放",()=>{
                using var s=new SearchSample(Dir("mapped-read"));
                s.Batch(131072);
                using(var flush=s.Index.Write())flush.Checkpoint();
                string file=s.Index.FileName;
                Require(new FileInfo(file).Length>=16L*1024*1024);
                using(var normal=s.Index.Read())Eq(normal.Long("PRAGMA query_only"),1L);
                using(var reader=new IndexSql(file,false,searchReader:true))
                {
                    Eq(reader.Long("PRAGMA query_only"),1L);
                    long ceiling=reader.Long("PRAGMA mmap_size");
                    Console.WriteLine("D10 read map limit="+ceiling);
                    Require(ceiling>=0 && ceiling<=512L*1024*1024);
                    Eq(reader.Long("SELECT count(*) FROM entry WHERE n>1"),131072L);
                    using(var writer=s.Index.Write())
                    {
                        writer.Begin();
                        writer.Exec("UPDATE entry SET name='Changed_100%.txt',search_alias='' WHERE g=1 AND n=2");
                        writer.Exec("UPDATE scan SET rev=rev+1 WHERE g=1");
                        writer.Commit();
                    }
                    Eq(reader.Text("SELECT name FROM entry WHERE g=1 AND n=2"),"PrivateProject-0000002.txt");
                    try{s.Find();throw new Exception("接受了旧版搜索");}catch(IOException){}
                    s.Data.Volumes[0].Revision++;
                    Eq(s.Find("changed_100%").Total,1);
                    Eq(s.Find("changed_100_").Total,0);
                    Eq(s.Find("PrivateProject").Total,131071);
                    Eq(s.Find("PrivateProject",page:2047).Items.Count,63);
                    var hide=new PrivateSpace(new[]{new PrivateItem{Name="x",Key="id2",Volume="vol1",Category=Kind.Docs}});
                    Eq(s.Find("100%",hidden:hide).Total,0);
                    Eq(reader.Long("SELECT rev FROM scan WHERE g=1"),1L);
                }
                using(var check=s.Index.Read())Eq(check.Text("PRAGMA integrity_check"),"ok");
                using var held=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None);
                Require(held.Length>0);
            });
            Case("S10 • 正反向读取任意边界都与顺序切片相同",()=>
            {
                foreach(int count in new[]{0,1,2,3,63,64,65,127,128,129,511,1025,4095,4096,4097})
                foreach(int size in new[]{1,7,63,64,65,128})
                for(int skip=0;skip<count+size;skip++)
                {
                    var slice=SearchOrder.Slice(count,skip,size);
                    int take=Math.Max(0,Math.Min(count-skip,size));
                    Eq(slice.Take,take);
                    if(take>0)
                    {
                        long first=slice.Reverse?count-slice.Skip-take:slice.Skip;
                        Eq(first,(long)skip);
                        Require(slice.Skip<=skip && slice.Skip<=count-skip-take);
                    }
                }
                Eq(SearchOrder.Slice(long.MaxValue,long.MaxValue-3,64),(true,0L,3));
            });
            Case("S02 S10 • 同一 Unicode 搜索规则作用于索引、标签、发布者和分类",()=>
            {
                using var s=new SearchSample(Dir("fold"));
                s.Data.Apps.Add(new Installed{Id="via-tags",Name="Tagged"});
                s.Data.Apps.Add(new Installed{Id="via-author",Name="Foreign",Publisher="écran"});
                s.Preferences["via-tags"]=new Preference{Id="via-tags",Tags="e\u0301cran"};
                s.Data.Volumes[0].Breakdown.Add(new StoragePart{Title="Écran",Owner="project",Kind=Kind.Project});
                s.Add(2,"档案—ÉCRAN-ΑΘΉΝΑ.txt");
                s.Add(3,"目录_άβατο%.txt");
                s.Add(4,"🌱中文_ë.txt");
                s.Add(5,"100%_done.bin");
                var hits=s.Find("écran");
                Eq(hits.Total,4);Eq(hits.Items.Last().Key,"id2");
                var words=new[]{"αθήνα","άβατο","🌱中","中文","%","_","%_","100%_d","100X","dOne","e\u0308","';--"};
                using var db=s.Index.Read();
                foreach(string word in words)
                {
                    var expected=new List<string>();
                    db.Read("SELECT k,name FROM entry WHERE n>1 ORDER BY n",r=>
                    {
                        if(SearchText.Key(r.GetString(1)).Contains(SearchText.Key(word)))expected.Add(r.GetString(0));
                    });
                    var actual=s.Find(word).Items.Where(r=>r.Key!="").Select(r=>r.Key);
                    Require(expected.SequenceEqual(actual),"indexed "+word);
                    var catalog=s.Index.BrowseCatalog(s.Data.Volumes,word,0,20,default).Rows;
                    Require(expected.SequenceEqual(catalog.Select(x=>x.Key)),"catalog "+word);
                }
            });
            Case("S04 • 组间、跨卷、重复名、离线与末页逆读",()=>
            {
                using var s=new SearchSample(Dir("deep"));
                s.Batch(8255);
                s.AddDisk(2,@"Y:\");
                s.Add(2,"PrivateProject-0000002.txt",4096,g:2);
                s.Add(3,"PrivateProject-x",8192,true,g:2);
                s.Data.Apps.Add(new Installed{Id="tool",Name="PrivateProject"});
                Eq(s.Find().Total,8258);
                Eq(s.Find().Items[0].Mode,"app");Eq(s.Find().Items[1].Key,"id3");
                Require(s.Find().Items[1].Directory);
                foreach(bool name in new[]{false,true})
                {
                    var full=s.Find(name:name,size:8300);
                    Eq(full.Total,8258);Eq(full.Items.Count,8258);
                    Eq(full.Items.Count(x=>x.Volume=="vol2" && x.Role.Contains("离线")),2);
                    foreach(int page in new[]{0,1,63,64,65,98,128,129,130,int.MaxValue})
                    {
                        var p=s.Find(page:page,name:name);
                        Eq(p.Total,8258);
                        Require(p.Items.Select(x=>x.Volume+x.Token).SequenceEqual(full.Items.Skip(page>130?8300:page*64)
                            .Take(64).Select(x=>x.Volume+x.Token)),"order "+page+" byName="+name);
                    }
                }
                Eq(s.Find("不会命中").Total,0);
                Eq(s.Find(size:1).Items.Single().Mode,"app");
                Eq(s.Find(size:1).Total,8258);
                var old=s.Data.Volumes.Last();
                s.Data.Volumes.Remove(old);Eq(s.Find().Total,8256);
                s.Data.Volumes.Add(old);old.Revision++;
                try{s.Find();throw new Exception("接收了旧修订");}catch(IOException){}
            });
            Case("S04 • 读事务释放时收到取消，丢弃完整页且下次查询可用",()=>
            {
                using var s=new SearchSample(Dir("cancel-search-close"));
                s.Batch(97);
                using var stop=new CancellationTokenSource();
                bool reached=false;
                s.Index.Phase=stage=>{if(stage=="search-closed"){reached=true;stop.Cancel();}};
                try{s.Find(token:stop.Token);throw new Exception("关闭读连接后仍返回过期结果");}
                catch(OperationCanceledException e){Require(reached && e.CancellationToken==stop.Token);}
                finally{s.Index.Phase=null;}
                var fresh=s.Find();
                Eq(fresh.Total,97);
                Eq(fresh.Items.Count,64);
            });
            Case("S04 • 空查询也遵守已取消的请求",()=>
            {
                using var s=new SearchSample(Dir("cancel-search-empty"));
                using var stop=new CancellationTokenSource();
                stop.Cancel();
                try{s.Find(" ",token:stop.Token);throw new Exception("已取消仍返回空结果");}
                catch(OperationCanceledException e){Eq(e.CancellationToken,stop.Token);}
            });
            Case("S04 • 查询迟到、改词、切序、切换隐私、同条数换代、取消后复用",()=>
            {
                using var s=new SearchSample(Dir("stale"));
                s.Batch(70);
                var read=new NavFrame{Mode="search",Query="PrivateProject",Size=64};
                var active=read.Copy();
                var p=s.Find();p.AppliedPrivacy=PrivateSpace.Empty;p.Stamp=AnalysisPage.ReadStamp(s.Data,read);
                bool Current(string q,PrivateSpace rule)=>p.Current(s.Data,read,active,q,rule);
                Require(Current(read.Query,PrivateSpace.Empty));
                Require(!Current("PrivateProject-0",PrivateSpace.Empty));
                active.ByName=true;Require(!Current(read.Query,PrivateSpace.Empty));active.ByName=false;
                Require(!Current(read.Query,new PrivateSpace(new[]{new PrivateItem{Key="id2",Volume="vol1"}})));
                using(var stop=new CancellationTokenSource())
                {
                    stop.Cancel();
                    try{s.Find(token:stop.Token);throw new Exception("迟到搜索未取消");}catch(OperationCanceledException){}
                }
                using(var reader=s.Index.Read())
                {
                    Eq(reader.Long("SELECT count(*) FROM entry WHERE n>1"),70L);
                    using(var other=s.Index.Write())
                    {
                        other.Begin();
                        other.Exec("UPDATE entry SET name='PrivateProject-替换' WHERE n=2");
                        other.Exec("UPDATE scan SET rev=rev+1");
                        other.Commit();
                    }
                    Eq(reader.Text("SELECT name FROM entry WHERE n=2"),"PrivateProject-0000002.txt");
                }
                try{s.Find();throw new Exception("接受了旧查询");}catch(IOException){}
                s.Data.Volumes.Single().Revision++;
                Require(!Current(read.Query,PrivateSpace.Empty));
                Eq(s.Find("替换").Total,1);
            });
            Case("S04 • 缺少加速索引、旧版列、重建、旧写入行的匹配一致",()=>
            {
                using var s=new SearchSample(Dir("old"));
                s.Add(2,"e\u0301cran_報告%.txt");
                using(var db=s.Index.Write())db.Exec("DROP INDEX by_search_size");
                Eq(s.Find("ÉCRAN_報告%").Total,1);
                using(var db=s.Index.Write())
                {
                    db.Exec("DROP INDEX IF EXISTS by_search_size; ALTER TABLE entry DROP COLUMN search_alias");
                }
                Eq(s.Find("ÉCRAN_報告%").Total,1);
                Eq(s.Index.BrowseCatalog(s.Data.Volumes,"Écran",0,20,default).Rows.Count,1);
                using(var db=s.Index.Write())
                {
                    Require(!db.HasAlias);
                    db.PrepareSearchIndex();Require(db.HasSearchIndex);
                    Eq(db.Long("PRAGMA user_version"),1L);
                    Eq(db.Text("PRAGMA quick_check"),"ok");
                }
                Eq(s.Find("Écran").Total,1);
                using(var db=s.Index.Write())
                {
                    new ScanPath{Id=3,Parent=1,Depth=1,Name="écran.tif",Key="id3",Flags=32,Bytes=4096,Logical=412}.Insert(db,1);
                    Require(db.Scalar("SELECT search_alias FROM entry WHERE n=2") is DBNull);
                    Eq(db.Text("SELECT search_alias FROM entry WHERE n=3"),"ÉCRAN.TIF");
                }
                Eq(s.Find("écran").Total,2);Eq(s.Find("tif").Total,1);
            });
            Case("S04 • 旧库原名与加速列逐词等价，组合字符及通配符不作简单匹配",()=>
            {
                using var s=new SearchSample(Dir("legacy-fold"));
                string[] names={"普通-YeAR_100%.txt","Year100A","e\u0301","E","é","KiTe","kite","𠀀🌱","X_0","X%0",
                    "x00","临界一\u9fff","a\u030a","Å","汉字_foo","A-文件夹","foo[bar]","test-ab","x 0","ßİiı","αθήνα",
                    "数据-000012-%.txt","春_%.项","👩‍💻 试验","窗口_百分号100%","符号％","资料-A7","临界000012"};
                for(int i=0;i<names.Length;i++)s.Add(i+2,names[i]);
                using(var db=s.Index.Write())db.Exec("DROP INDEX by_search_size; ALTER TABLE entry DROP COLUMN search_alias");
                var terms=new[]{"e","É","year_","%","100%","_","一","\u9fff","x_0","x%0","x 0","kite","a","å","𠀀","[bar]","foo","İ","ß","ΑΘΉΝΑ","x\0q",
                    "000012","_%","🌱","👩‍💻","％","口_百","资料-a7","数据-","A7","符号%","-000"};
                void Compare()
                {
                    foreach(var word in terms)
                    {
                        string key=SearchText.Key(word);
                        var expected=names.Where(x=>SearchText.Contains(x,key)).ToArray();
                        var rows=s.Find(word);
                        Eq(rows.Total,expected.Length,word);
                        Require(rows.Items.Select(x=>x.Name).SequenceEqual(expected),word);
                        var entries=s.Index.BrowseCatalog(s.Data.Volumes,word,0,64,default);
                        Require(entries.Rows.Select(x=>x.Name).SequenceEqual(expected),"catalog "+word);
                    }
                }
                Compare();
                using(var read=s.Index.Read())Require(!read.HasAlias);
                Eq(s.Index.AccelerateSearch(default),(long)names.Length);
                Compare();
            });
            Case("S04 • 旧库直接搜索不写入，仅在需要加速时给出入口",()=>
            {
                using var s=new SearchSample(Dir("old-search"));
                s.Add(2,"écran-旧版.txt");
                Require(!s.Find("ÉCRAN").Note.Contains("加速搜索"));
                using(var db=s.Index.Write())db.Exec("DROP INDEX by_search_size; ALTER TABLE entry DROP COLUMN search_alias");
                var old=s.Find("ÉCRAN");
                Eq(old.Total,1);
                using(var check=s.Index.Read())Require(!check.HasAlias);
                Console.WriteLine("before explicit user action: "+old.Note);
                Require(old.Note.Contains("加速搜索"),"旧索引缺少就地加速入口");
                Require(old.CanAccelerate && s.Find("找不到的名称").CanAccelerate);
                using(var previous=s.Index.Read())
                {
                    Require(!previous.HasAlias);
                    Eq(previous.Long("SELECT count(*) FROM entry"),2L);
                    Eq(s.Index.AccelerateSearch(default),1L);
                    Eq(previous.Long("SELECT 1 FROM pragma_table_info('entry') WHERE name='search_alias'"),0L);
                    Eq(previous.Long("SELECT count(*) FROM entry"),2L);
                }
                var next=s.Find("e\u0301cran");
                Require(!next.CanAccelerate && !next.Note.Contains("加速搜索"));
                Eq(next.Items.Single().Token,old.Items.Single().Token);
                Eq(s.Index.AccelerateSearch(default),0L);
                using(var db=s.Index.Write())db.Exec("UPDATE entry SET search_alias=NULL WHERE n=2");
                Require(s.Find("Écran").CanAccelerate);
                Eq(s.Index.AccelerateSearch(default),1L);
                using(var db=s.Index.Write())db.Exec("DROP INDEX by_search_size");
                Require(s.Find("Écran").CanAccelerate);
                Eq(s.Index.AccelerateSearch(default),0L);
                Require(!s.Find("Écran").CanAccelerate);
            });
            Case("S04 • 在各阶段取消旧库加速，结构和两个卷的已发布结果一并保留",()=>
            {
                using var s=new SearchSample(Dir("cancel-search"));
                s.Batch(131);
                s.AddDisk(2,@"Y:\");
                s.Add(2,"e\u0301cran_副本%",123456,true,2);
                s.Add(3,"ÉCRAN_副本%.txt",4096,false,2,2);
                using(var db=s.Index.Write())db.Exec("DROP INDEX by_search_size; ALTER TABLE entry DROP COLUMN search_alias");
                foreach(string label in new[]{"检查已有索引","更新名称匹配","建立搜索索引","核验搜索索引","提交搜索索引"})
                {
                    var progress=new StopIndexAtStage{Stage=label};
                    using var stop=progress.Source;
                    try{s.Index.AccelerateSearch(stop.Token,progress);throw new Exception("已取消仍提交 "+label);}
                    catch(OperationCanceledException)when(stop.IsCancellationRequested){}
                    using var db=s.Index.Read();
                    Require(!db.HasAlias);
                    Eq(db.Long("SELECT count(*) FROM head"),2L);
                    Eq(db.Long("SELECT sum(rev) FROM scan"),2L);
                    Eq(s.Find().Total,131);Eq(s.Find("écran_副本%").Total,2);
                    Eq(db.Text("PRAGMA integrity_check"),"ok");
                }
                Eq(s.Index.AccelerateSearch(default),133L);
                var p=s.Find("écran_副本%");
                Eq(p.Total,2);Eq(p.Items[0].Bytes,123456L);Require(!p.CanAccelerate);
                Eq(s.Find().Total,131);
                Eq(s.Index.BrowseCatalog(s.Data.Volumes,"écran_副本%",0,64,default).Rows.Count,2);
                using var sql=s.Index.Read();
                Eq(sql.Long("PRAGMA user_version"),1L);
                Eq(sql.Long("SELECT count(*) FROM head"),2L);
                Eq(sql.Long("SELECT sum(rev) FROM scan"),2L);
                Eq(sql.Text("PRAGMA integrity_check"),"ok");
            });
            Case("S04 • 无库、异常结构、更新被拒及未来版本不得改写",()=>
            {
                using(var profile=new Store(Dir("missing-index")))
                {
                    var missing=new FileIndex(profile);
                    Require(!missing.Exists);
                    try{missing.AccelerateSearch(default);throw new Exception("创建了不存在的库");}catch(IOException){}
                    Require(!missing.Exists);
                }
                using var s=new SearchSample(Dir("denied-search"));
                s.Add(2,"Écran-旧版.txt");
                using(var db=s.Index.Write())
                    db.Exec("DROP INDEX by_search_size; ALTER TABLE entry DROP COLUMN search_alias; "+
                        "CREATE TRIGGER denied BEFORE UPDATE ON entry BEGIN SELECT RAISE(IGNORE); END");
                try{s.Index.AccelerateSearch(default);throw new Exception("异常结构被接受");}catch(IOException){}
                using(var db=s.Index.Write())
                {
                    Require(!db.HasAlias);
                    db.Exec("DROP TRIGGER denied; CREATE INDEX by_search_size ON decision(owner)");
                }
                try{s.Index.AccelerateSearch(default);throw new Exception("索引名称冲突仍报告成功");}catch(IOException){}
                using(var db=s.Index.Write())
                {
                    Require(!db.HasAlias);
                    db.Exec("DROP INDEX by_search_size; PRAGMA user_version=2");
                }
                try{s.Index.AccelerateSearch(default);throw new Exception("改写了未来版本的索引");}catch(IOException){}
                using var old=s.Index.Read();
                Require(!old.HasAlias);Eq(old.Long("PRAGMA user_version"),2L);
                Eq(old.Text("SELECT name FROM entry WHERE n=2"),"Écran-旧版.txt");
                Eq(old.Text("PRAGMA integrity_check"),"ok");
            });
            Case("S03 • 按实体过滤多个硬链接，精确文件根与无关的父目录",()=>
            {
                using var s=new SearchSample(Dir("hidden-leaf"));
                string key=new FileFact(new FileKey(1234,7,0),1,4096,99,99,99,0,2).TagKey;
                s.Add(2,"PrivateProject.dat",key:key);
                s.Add(3,"PrivateProject-link.dat",key:key);
                s.Add(4,"PrivateProject-copy.dat");
                s.Add(5,"PrivateProject-copy.dat.bak");
                s.Data.Volumes.Single().Breakdown.Add(new StoragePart{Owner="private",Path=@"X:\PrivateProject-copy.dat"});
                var privacy=new PrivateSpace(new[]{new PrivateItem{Key=key.ToLowerInvariant(),Volume="vol1"},
                    new PrivateItem{Owner="private",Volume="vol1"}},s.Data);
                var output=s.Find(hidden:privacy);
                Eq(output.Total,1);Eq(output.Items.Single().Key,"id5");
                Eq(s.Find().Total,4);
            });
        }
    }
}
