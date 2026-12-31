using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void NativeSearchChecks()
        {
            Case("RUST04a • 稀疏长编号、同大小、空汇总和跨片子串，与 SQL 逐页相同",()=>
            {
                using var s=new SearchSample(Dir("packed-order"));
                s.Batch(131072);
                s.Add(200001,"组合-🌱-Écran_%.txt",4096,true);
                s.Add(200002,"组合-🌱-e\u0301cran_%.txt",4096);
                s.Add(200003,"组合-🌱-Écran_%.png",null,true);
                s.Add(200004,"组合-🌱-Écran_%.pdf",0);
                s.Add(200005,"组合-🌱-Écran_%.zip",4096);
                using(var sql=s.Index.Write())
                {
                    using var onWriter=sql.ReadNames(1,default);
                    Require(onWriter==null);
                    sql.Exec("UPDATE entry SET n=$0 WHERE g=1 AND n=200005",long.MaxValue);
                    sql.Checkpoint();
                }
                var before=RustKernel.Calls(RustKernel.Search);
                foreach(string q in new[]{"组合-🌱","e\u0301cran_","🌱-É","%","_.","n_%","-éCRAN_%."})
                {
                    // 大页始终沿用原 SQL，作为独立对照。
                    var reference=s.Find(q,size:513);
                    for(int page=0;page<5;page++)
                    {
                        var p=s.Find(q,page:page,size:2);
                        Eq(p.Total,reference.Total);
                        Require(p.Items.Select(x=>(x.Token,x.Bytes,x.Directory))
                            .SequenceEqual(reference.Items.Skip(page*2).Take(2).Select(x=>(x.Token,x.Bytes,x.Directory))));
                    }
                }
                Eq(RustKernel.Calls(RustKernel.Search)-before,35L);
                // 超长词、非法代理项和 NUL 均不进入原生路径。
                Eq(s.Find(new string('Z',4097)).Total,0);
                Eq(s.Find("样本\0末尾").Total,0);
                Eq(s.Find("\ud800").Total,0);
                Eq(RustKernel.Calls(RustKernel.Search)-before,35L);
                Require(s.Index.CachedSearchBytes>0);
                s.Index.ClearSearchCache();
                Eq(s.Index.CachedSearchBytes,0);
            });
            Case("RUST04b • 取消、隐私变更抢在发布前，不能留下半批或晚到的缓存",()=>
            {
                using var s=new SearchSample(Dir("packed-cancel"));
                s.Batch(131072);
                using(var sql=s.Index.Write())sql.Checkpoint();
                using var cts=new CancellationTokenSource();
                s.Index.Phase=phase=>{if(phase=="search-packed")cts.Cancel();};
                try{s.Find(token:cts.Token);throw new Exception("取消未传递");}
                catch(OperationCanceledException e){Require(e.CancellationToken==cts.Token);}
                finally{s.Index.Phase=null;}
                Eq(s.Index.CachedSearchBytes,0);
                using var ready=new ManualResetEventSlim();
                using var resume=new ManualResetEventSlim();
                s.Index.Phase=phase=>{
                    if(phase=="search-packed"){ready.Set();Require(resume.Wait(10000));}
                };
                var query=Task.Run(()=>s.Find());
                try
                {
                    Require(ready.Wait(10000));
                    s.Index.ClearSearchCache();
                }
                finally{resume.Set();}
                Eq(query.GetAwaiter().GetResult().Total,131072);
                s.Index.Phase=null;
                Eq(s.Index.CachedSearchBytes,0);
                Eq(s.Find().Total,131072);
                Require(s.Index.CachedSearchBytes>0);
                var hidden=new PrivateSpace(new[]{new PrivateItem{Key="id2",Volume="vol1",Category=Kind.Docs,Name="hidden"}});
                Eq(s.Find("",hidden:hidden).Total,0);
                Eq(s.Index.CachedSearchBytes,0);
                Eq(s.Find(hidden:hidden).Total,131071);
                Eq(s.Index.CachedSearchBytes,0);
            });
            Case("RUST04c • 跨读事务写入不复用旧块，缺别名的旧行退回 SQL，补齐后恢复",()=>
            {
                using var s=new SearchSample(Dir("packed-write"));
                s.Batch(131072);
                using(var sql=s.Index.Write())sql.Checkpoint();
                s.Index.Phase=phase=>{
                    if(phase!="search-packed")return;
                    using var other=s.Index.Write();
                    other.Begin();
                    other.Exec("UPDATE entry SET name='末尾-écran.txt',search_alias=NULL WHERE g=1 AND n=131073");
                    other.Exec("UPDATE scan SET rev=rev+1 WHERE g=1");
                    other.Commit();
                };
                try{Eq(s.Find().Total,131072);}
                finally{s.Index.Phase=null;}
                Eq(s.Index.CachedSearchBytes,0);
                try{s.Find();throw new Exception("接受了旧修订");}catch(IOException){}
                s.Data.Volumes[0].Revision++;
                using(var db=s.Index.Write())db.Checkpoint();
                var stale=s.Find("ÉCRAN");
                Eq(stale.Total,1);Require(stale.CanAccelerate);
                Eq(s.Index.CachedSearchBytes,0);
                Eq(s.Index.AccelerateSearch(default),1L);
                using(var db=s.Index.Write())db.Checkpoint();
                Eq(s.Find("ÉCRAN").Total,1);
                Require(s.Index.CachedSearchBytes>0);
                Eq(s.Find().Total,131071);
                s.Index.ClearSearchCache();
                using var read=s.Index.Read();
                Eq(read.Text("PRAGMA integrity_check"),"ok");
            });
            Case("RUST04e • 双卷同名、离线卷、第二卷修订与中断重试",()=>
            {
                using var s=new SearchSample(Dir("packed-union"));
                s.Batch(131072);
                s.AddDisk(2,@"Y:\");
                s.Add(200001,"双卷-🌱",4096);
                s.Add(200001,"双卷-🌱",4096,false,2);
                s.Add(200002,"双卷-目录",null,true,2);
                using(var db=s.Index.Write())db.Checkpoint();
                int builds=0;
                using var cancel=new CancellationTokenSource();
                s.Index.Phase=phase=>{if(phase=="search-packed" && ++builds==1)cancel.Cancel();};
                try{s.Find("双卷",token:cancel.Token);throw new Exception("取消未生效");}
                catch(OperationCanceledException e){Eq(e.CancellationToken,cancel.Token);}
                Eq(s.Index.CachedSearchBytes,0);
                var online=s.Find("双卷",size:1);
                Eq(online.Total,3);Eq(online.Items.Single().Volume,"vol1");
                s.Data.Volumes.Reverse();
                var other=s.Find("双卷",page:1,size:1).Items.Single();
                Require(other.Role.Contains("离线"));Eq(other.Volume,"vol2");
                Require(s.Find("双卷",page:2,size:1).Items.Single().Bytes==null);
                Eq(s.Find("双卷",page:3,size:1).Items.Count,0);
                Eq(builds,2);
                using(var writer=s.Index.Write())
                {
                    writer.Begin();
                    writer.Exec("UPDATE entry SET name='改动',search_alias=NULL WHERE g=2 AND n=200001");
                    writer.Exec("UPDATE scan SET rev=rev+1 WHERE g=2");
                    writer.Commit();
                    try{s.Find("双卷");throw new Exception("旧修订被接受");}catch(IOException){}
                    s.Data.Volumes[0].Revision++;
                    Eq(s.Find("改动").Total,1);
                    Eq(s.Index.CachedSearchBytes,0);
                    writer.Checkpoint();
                }
                Eq(s.Find("双卷").Total,2);
                Eq(s.Index.CachedSearchBytes,0);
                Eq(s.Index.AccelerateSearch(default),1L);
                using(var db=s.Index.Write())db.Checkpoint();
                Eq(s.Find("改动").Total,1);
                Require(s.Index.CachedSearchBytes is >0 and <=33554432);
                s.Index.ClearSearchCache();
            });
            Case("RUST04f • 三卷以第二卷为主流，暂存超限后原归并仍逐页一致",()=>
            {
                using var s=new SearchSample(Dir("packed-sides"));
                s.Batch(114688);
                s.AddDisk(2,@"Y:\");s.AddDisk(3,@"Z:\");
                s.Add(114690,"多卷-首",4096);
                s.Add(190001,"多卷-首",4096,false,2);
                s.Add(190002,"多卷-末",0,false,2);
                s.Add(2,"多卷-首",4096,false,3);
                s.Add(3,"多卷-目录",8192,true,3);
                s.Add(4,"多卷-空",null,true,3);
                using(var db=s.Index.Write())db.Checkpoint();
                Require(new FileInfo(s.Index.FileName).Length>=16L*1024*1024,"合成索引应达到名称快照门槛");
                s.Data.Volumes.Reverse();
                int staged=0,fallback=0;
                s.Index.Phase=phase=>
                {
                    if(phase=="search-side-ready")staged++;
                    if(phase=="search-side-refused")fallback++;
                };
                void Pages()
                {
                    var sql=s.Find("多卷-",size:513);
                    Eq(sql.Total,6);
                    for(int i=0;i<4;i++)
                    {
                        var page=s.Find("多卷-",page:i,size:2);
                        Eq(page.Total,sql.Total);
                        Require(page.Items.Select(x=>(x.Volume,x.Key,x.Directory,x.Bytes)).SequenceEqual(
                            sql.Items.Skip(i*2).Take(2).Select(x=>(x.Volume,x.Key,x.Directory,x.Bytes))));
                    }
                    Require(s.Index.CachedSearchBytes is >0 and <=33554432);
                    s.Index.ClearSearchCache();
                }
                Pages();
                Eq(staged,1);Eq(fallback,0);
                // 暂存按原名称长度收费，即使编码后的名称数据很小也不得突破 8 MiB。
                using(var db=s.Index.Write())
                {
                    db.Exec("UPDATE entry SET name=name||$0 WHERE g=1 AND n BETWEEN 4096 AND 98000",new string('x',104));
                    db.Checkpoint();
                }
                Pages();Eq(staged,1);Eq(fallback,1);
            });
            Case("RUST04d • 预算不足只比当前行，旧别名可退回 SQL，隐私和取消均不保留名称",()=>
            {
                using var s=new SearchSample(Dir("packed-stream"));
                s.Batch(131072);
                s.Add(200002,"组合-🌱-Écran_%.txt",4096,true);
                s.Add(200003,"组合-🌱-e\u0301cran_%.txt",null,true);
                s.Add(200004,"组合-🌱-écran_%.png");
                using(var db=s.Index.Write())
                {
                    // 用分散的长序列覆盖抽样区，故意使预测量超过上限。
                    db.Exec("UPDATE entry SET name=printf('%d-',n)||$0||n||'.z' WHERE g=1 AND n BETWEEN 2 AND 1025",
                        string.Concat(Enumerable.Repeat("0123456789abcdef",21)));
                    db.Exec("UPDATE entry SET search_alias=NULL WHERE g=1 AND n=200004");
                    db.Checkpoint();
                }
                int streams=0,estimate=0;
                s.Index.Phase=p=>{if(p=="search-stream")streams++;if(p=="search-pack-begin")estimate++;};
                foreach(string word in new[]{"ÉcRAN","_%","🌱","cRan_%.","e\u0301CRAN","9AbCDef","-0123","不存在","Project-010"})
                {
                    var sql=s.Find(word,size:513);
                    for(int page=0;page<2;page++)
                    {
                        var current=s.Find(word,page:page,size:3);
                        Eq(current.Total,sql.Total);
                        Require(current.Items.Select(x=>(x.Token,x.Bytes,x.Directory))
                            .SequenceEqual(sql.Items.Skip(page*3).Take(3).Select(x=>(x.Token,x.Bytes,x.Directory))));
                        Eq(s.Index.CachedSearchBytes,0);
                    }
                }
                Eq(estimate,1);Eq(streams,18);
                var hidden=new PrivateSpace(new[]{new PrivateItem{Key="id200004",Volume="vol1",Category=Kind.Docs,Name="hidden"}});
                Eq(s.Find("écran",hidden:hidden).Total,2);
                Eq(s.Find("écran",name:true).Total,3);
                Eq(streams,18);
                using var cancel=new CancellationTokenSource();
                s.Index.Phase=p=>{if(p=="search-stream")cancel.Cancel();};
                try{s.Find(token:cancel.Token);throw new Exception("流式取消未传递");}
                catch(OperationCanceledException e){Require(e.CancellationToken==cancel.Token);}
                finally{s.Index.Phase=null;}
                Eq(s.Find("écran").Total,3);
                Eq(s.Index.CachedSearchBytes,0);
                using var read=s.Index.Read();
                read.EnableStreaming();
                Require(read.StreamNames);
                Eq(read.Long("SELECT vm_literal('abc','AbC')"),1L);
                Eq(read.Long("SELECT vm_literal('a','bc')"),0L);
                Eq(read.Long("SELECT vm_literal('ab',NULL) IS NULL"),1L);
                Eq(read.Long("SELECT vm_literal('ab',12) IS NULL"),1L);
                Eq(read.Long("SELECT vm_literal('ab','xx'||char(0)||'ab') IS NULL"),1L);
                Eq(read.Long("SELECT vm_literal('ab',$0) IS NULL",new string('Z',17000)),1L);
                Eq(read.Text("PRAGMA integrity_check"),"ok");
            });
        }
    }
}
