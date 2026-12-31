using System;
using System.Linq;
using System.Threading;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void AutomaticPair(bool expectNative)
        {
            Case("AUTO04 • 大双卷必须命中相应分支，校验取消、隐私、回退与并发换版",()=>
            {
                using var s=new SearchSample(Dir("paired-auto-wide"));
                s.Batch(120000);
                s.AddDisk(2,@"Y:\");
                using(var db=s.Index.Write())
                {
                    db.Exec(@"INSERT INTO entry(g,n,p,depth,name,k,folder,bytes,logical,tag,bill,search_alias)
SELECT 2,n,p,depth,name||'-2026-12-31-document-set-long-sample-directory-member-240000.txt',
 k,folder,bytes,logical,2,2,search_alias FROM entry WHERE g=1 AND n>1");
                    db.Checkpoint();
                }
                s.Add(120002,"PrivateProject folder",null,true,2);
                s.Add(120002,"PrivateProject top",9999,true,1);
                using(var db=s.Index.Write())db.Checkpoint();
                Require(new System.IO.FileInfo(s.Index.FileName).Length>=48L*1024*1024,"测试库没有到达自动并行的大小门槛");
                int merged=0,reused=0;
                s.Index.Phase=p=>{if(p=="search-parallel-merged")merged++;if(p=="search-count-reused")reused++;};
                var top=s.Find();
                // 首次查找前不会主动加载内核，必须在查找后核对分支。
                bool enabled=Environment.ProcessorCount>=4 && RustKernel.CanMerge;
                Require(RustKernel.LoadAttempted,"首查没有进入自动分支");
                Eq(RustKernel.Enabled(RustKernel.Search),expectNative);
                Eq(top.Total,240002);
                Eq(top.Items.First().Name,"PrivateProject top");
                Eq(s.Find(page:1875).Items[1].Volume,"vol2");
                Eq(s.Find(page:3750).Items.Last().Name,"PrivateProject folder");
                Eq(s.Find(page:3751).Items.Count,0);
                Eq(merged,enabled?1:0);
                if(!expectNative)
                {
                    Require(reused>0,"回退没有复用计数");
                    Eq(s.Index.CachedSearchBytes,0);
                }
                var hidden=new PrivateSpace(new[]{new PrivateItem{Volume="vol2",Key="id2",Category=Kind.Docs,Name="hidden"}});
                Eq(s.Find(hidden:hidden).Total,240001);
                Eq(s.Index.CachedSearchBytes,0);
                if(!enabled)return;
                foreach(string stage in new[]{"search-parallel-open","search-parallel-read","search-parallel-merged"})
                {
                    using var stop=new CancellationTokenSource();
                    s.Index.Phase=p=>{if(p==stage)stop.Cancel();};
                    try{s.Find(token:stop.Token);throw new Exception("未响应并行查询取消 "+stage);}
                    catch(OperationCanceledException ex){Eq(ex.CancellationToken,stop.Token);}
                    Eq(s.Index.CachedSearchBytes,0);
                }
                bool changed=false;
                s.Index.Phase=p=>{
                    if(p!="search-parallel-open")return;
                    using var db=s.Index.Write();
                    db.Begin();
                    db.Exec("UPDATE entry SET name='new.txt' WHERE g=2 AND n=2");
                    db.Exec("UPDATE scan SET rev=2 WHERE g=2");
                    db.Commit();
                    changed=true;
                };
                Eq(s.Find().Total,240002);
                Require(changed);
                Eq(s.Index.CachedSearchBytes,0);
                s.Index.Phase=null;
                s.Data.Volumes[1].Revision=2;
                Eq(s.Find().Total,240001);
            });
        }
        private static void AutomaticSearchChecks()
        {
            Case("AUTO01 • 小库、按名称排序和隐私过滤沿用原路径",()=>
            {
                using var small=new SearchSample(Dir("small-auto"));
                small.Batch(513);
                using(var db=small.Index.Write())db.Checkpoint();
                long before=RustKernel.Calls(RustKernel.Search);
                bool loaded=RustKernel.LoadAttempted;
                Eq(small.Find().Total,513);
                Eq(small.Find(page:8).Items.Single().Key,"id514");
                Eq(small.Find(name:true).Total,513);
                Eq(small.Index.CachedSearchBytes,0);
                Eq(RustKernel.Calls(RustKernel.Search),before);
                Eq(RustKernel.LoadAttempted,loaded);
            });
            Case("AUTO03 • 双卷并行与普通路径分页一致，取消、隐私、写入和换代不发布旧缓存",()=>
            {
                using var s=new SearchSample(Dir("paired-auto"));
                s.Batch(120000);
                s.AddDisk(2,@"Y:\");
                using(var db=s.Index.Write())
                {
                    db.Exec(@"INSERT INTO entry(g,n,p,depth,name,k,folder,bytes,logical,tag,bill,search_alias)
SELECT 2,n,p,depth,name,k,folder,bytes,logical,2,2,search_alias FROM entry WHERE g=1 AND n>1");
                    db.Checkpoint();
                }
                s.Add(120002,"PrivateProject folder",null,true,2);
                s.Add(120002,"PrivateProject top",9999,true,1);
                using(var db=s.Index.Write())db.Checkpoint();
                bool enabled=Environment.ProcessorCount>=4 && RustKernel.CanMerge;
                int merged=0;
                s.Index.Phase=p=>{if(p=="search-parallel-merged")merged++;};
                var top=s.Find();
                Eq(top.Total,240002);
                Eq(top.Items.First().Name,"PrivateProject top");
                Eq(s.Find(page:1875).Items[1].Volume,"vol2");
                Eq(s.Find(page:3750).Items.Last().Name,"PrivateProject folder");
                Eq(s.Find(page:3751).Items.Count,0);
                if(enabled)Eq(merged,1);
                var hidden=new PrivateSpace(new[]{new PrivateItem{Volume="vol2",Key="id2",Category=Kind.Docs,Name="hidden"}});
                Eq(s.Find(hidden:hidden).Total,240001);
                Eq(s.Index.CachedSearchBytes,0);
                if(!enabled)return;
                using var stop=new CancellationTokenSource();
                s.Index.Phase=p=>{if(p=="search-parallel-read")stop.Cancel();};
                try{s.Find(token:stop.Token);throw new Exception("未响应并行查询取消");}
                catch(OperationCanceledException ex){Eq(ex.CancellationToken,stop.Token);}
                Eq(s.Index.CachedSearchBytes,0);
                bool changed=false;
                s.Index.Phase=p=>{
                    if(p!="search-parallel-open")return;
                    using var db=s.Index.Write();
                    db.Begin();
                    db.Exec("UPDATE entry SET name='new.txt' WHERE g=2 AND n=2");
                    db.Exec("UPDATE scan SET rev=2 WHERE g=2");
                    db.Commit();
                    changed=true;
                };
                Eq(s.Find().Total,240002);
                Require(changed);
                Eq(s.Index.CachedSearchBytes,0);
                s.Index.Phase=null;
                s.Data.Volumes[1].Revision=2;
                Eq(s.Find().Total,240001);
            });
            AutomaticPair(true);
            Case("AUTO02 • 大库同词翻页、离线同名、空页、切换隐私、关闭前取消",()=>
            {
                const int total=393216;
                using var s=new SearchSample(Dir("auto-page"));
                s.Batch(total);
                s.AddDisk(2,@"Y:\");
                s.Add(2,"PrivateProject-0000002.txt",4096,false,2);
                s.Add(3,"PrivateProject-Écran_%.txt",null,true,2);
                s.Data.Volumes.Reverse();
                using(var db=s.Index.Write())db.Checkpoint();
                var before=RustKernel.Calls(RustKernel.Search);
                Eq(s.Find().Total,total+2);
                Eq(s.Find(page:total/128).Items.First().Key,"id"+(total/2+2));
                var end=s.Find(page:total/64);
                Eq(end.Items.Count,2);
                Require(end.Items.All(x=>x.Volume=="vol2"));
                Eq(end.Items.Last().Key,"id3");
                Eq(s.Find(page:total/64+1).Items.Count,0);
                Require(RustKernel.Calls(RustKernel.Search)>before);
                Require(s.Index.CachedSearchBytes is >0 and <=8388608);
                var calls=RustKernel.Calls(RustKernel.Search);
                Eq(s.Find(name:true).Total,total+2);
                var hidden=new PrivateSpace(new[]{new PrivateItem{Key="id2",Volume="vol1",Category=Kind.Docs,Name="hidden"}});
                Eq(s.Find(hidden:hidden).Total,total+1);
                Eq(s.Index.CachedSearchBytes,0);
                Eq(RustKernel.Calls(RustKernel.Search),calls);
                Eq(s.Find("e\u0301cran_%").Items.Single().Key,"id3");
                s.Index.ClearSearchCache();

                using var cancel=new CancellationTokenSource();
                bool built=false;
                s.Index.Phase=phase=>
                {
                    if(phase=="search-matched")built=true;
                    if(built && phase=="search-closed")cancel.Cancel();
                };
                try
                {
                    foreach(int page in new[]{0,13,total/128,total/64})
                        s.Find(page:page,token:cancel.Token);
                    throw new Exception("关闭读事务时必须能取消");
                }
                catch(OperationCanceledException ex){Eq(ex.CancellationToken,cancel.Token);}
                finally{s.Index.Phase=null;}
                Require(built);
                Eq(s.Index.CachedSearchBytes,0);
                // 清空可能在读事务提交后、页面发布前抢先发生。旧任务不应把句柄挂回去。
                s.Index.Phase=phase=>{if(phase=="search-closed")s.Index.ClearSearchCache();};
                try{Eq(s.Find().Total,total+2);}
                finally{s.Index.Phase=null;}
                Eq(s.Index.CachedSearchBytes,0);
                Eq(s.Find(page:total/128).Total,total+2);
                Require(s.Index.CachedSearchBytes>0);
                Eq(s.Find("e\u0301cran_%").Items.Single().Key,"id3");
                Require(s.Index.CachedSearchBytes is >0 and <1024);
                s.Index.ClearSearchCache();
                // 数据库仍有几十万条，但这次仅选取包含两项的代。
                s.Data.Volumes.RemoveAll(v=>v.Generation!=2);
                calls=RustKernel.Calls(RustKernel.Search);
                Eq(s.Find().Total,2);
                Eq(RustKernel.Calls(RustKernel.Search),calls);
                Eq(s.Index.CachedSearchBytes,0);
            });
        }
    }
}
