using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void ReliabilityChecks()
        {
            LedgerRecoveryChecks();
            TransferReliabilityChecks();
            PrivacyReliabilityChecks();
            DamagedJobChecks();
            Case("R01 • 记录筛选取消、空末页和并发更新不阻塞主连接",()=>{
                using var db=new Store(Dir("record-reader"));
                for(int i=0;i<150;i++)db.SaveJob(new WorkPlan{Id="item"+i,Note="演练",Finished=true,State="已完成"});
                using var stop=new CancellationTokenSource();
                stop.Cancel();
                try{db.JobPage(0,"演练",0,10,stop.Token);throw new Exception("取消失效");}
                catch(OperationCanceledException)when(stop.IsCancellationRequested){}
                Eq(db.JobPage(0,"演练",1000,10).Total,150);
                Eq(db.JobPage(2,"",0,0).Total,150);
                var write=Task.Run(()=>{
                    for(int i=150;i<180;i++)db.SaveJob(new WorkPlan{Id="item"+i,Note="演练",Finished=true,State="已完成"});
                });
                for(int i=0;i<8;i++)
                {
                    var page=db.JobPage(0,"",0,500);
                    Eq(page.Rows.Count,page.Total);
                    Eq(page.Rows.Select(r=>r.Id).Distinct().Count(),page.Total);
                    db.Set("probe","ok");
                }
                write.GetAwaiter().GetResult();
                Eq(db.JobPage(2,"演练",0,500).Rows.Count,180);
                Eq(db.Get("probe"),"ok");
            });
            Case("S07 • 另一连接持有旧读快照，关闭不等待并保留已提交记录",()=>{
                string path=Dir("close-reader");
                var db=new Store(path);
                db.Set("last","first");
                using(var c=new SqliteConnection(new SqliteConnectionStringBuilder{
                    DataSource=Path.Combine(path,"space.db"),Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString()))
                {
                    c.Open();
                    using var read=c.BeginTransaction(deferred:true);
                    using var cmd=c.CreateCommand();
                    cmd.Transaction=read;
                    cmd.CommandText="SELECT v FROM meta WHERE k='last'";
                    Eq((string)cmd.ExecuteScalar(),"first");
                    db.Set("last","second");
                    var time=Stopwatch.StartNew();
                    var closing=Task.Run(()=>db.Dispose());
                    bool finished=closing.Wait(700);
                    Console.WriteLine($"CLOSE old-reader held={time.Elapsed.TotalMilliseconds:F2} finished={finished}");
                    Eq((string)cmd.ExecuteScalar(),"first");
                    read.Rollback();
                    closing.GetAwaiter().GetResult();
                    Require(finished);
                }
                using var opened=new Store(path);
                Eq(opened.Get("last"),"second");
                Eq(opened.Integrity(),"ok");
            });
            Case("R01 • 已完成记录出现未合并的新步骤，提示与待核对一致",()=>
            {
                using var db=new Store(Dir("stepAfterDone"));
                var plan=new WorkPlan{State="已完成",Finished=true,Items={new PlanItem{Source=@"X:\sample"}}};
                db.SaveJob(plan);db.SaveStep(plan,plan.Items.Single());
                Require(db.HasUnresolvedJobs());
                Eq(db.JobPage(1,"",0,500).Total,1);
                Eq(db.JobPage(2,"",0,500).Total,0);
                Eq(db.Job(plan.Id).Status,"需核对");
                db.MarkReviewed(plan.Id);Require(!db.HasUnresolvedJobs());
            });
            PublicationChecks();
            FeedReliabilityChecks();
            foreach(string action in new[]{"remove","review","restore","step"})
                Case("R02 • 旧回调 "+action, () =>
                {
                    using var db=new Store(Dir(action));
                    var job=new WorkPlan{Finished=true,State="需核对",Items={new PlanItem{Source=@"X:\sample"}}};
                    db.SaveJob(job);
                    var stale=db.Job(job.Id);
                    if(action=="remove")db.ForgetJob(job.Id);
                    if(action=="review")db.MarkReviewed(job.Id);
                    if(action=="restore"){job.State="已恢复";db.SaveJob(job);}
                    if(action=="step"){job.Items[0].Note="新增步骤";db.SaveStep(job,job.Items[0]);}
                    for(int i=0;i<2;i++)
                    {
                        Require(!db.TrySetIndexNote(stale.Id,stale.Updated,"迟到"));
                    }
                    var current=db.Job(job.Id);
                    Require(action switch{
                        "remove"=>current==null,
                        "review"=>current.State=="已核对",
                        "restore"=>current.State=="已恢复",
                        _=>current.Items[0].Note=="新增步骤"
                    },current?.State+" / "+current?.Items.First().Note);
                });
            Case("R03 • 确认期间的任务切换", () =>
            {
                using var first=new System.Threading.CancellationTokenSource();
                using var second=new System.Threading.CancellationTokenSource();
                var active=first;
                bool Confirm(){active=second;return true;}
                if(MainWindow.ConfirmStop(active,Confirm,()=>active))active.Cancel();
                Require(!second.IsCancellationRequested,"误取消新任务");
            });
            Case("R03 • 完成、拒绝和同一任务",()=>
            {
                using var original=new System.Threading.CancellationTokenSource();
                Require(!MainWindow.ConfirmStop(original,()=>false,()=>original));
                Require(MainWindow.ConfirmStop(original,()=>true,()=>original));
                Require(MainWindow.ConfirmStop(original,()=>{original.Dispose();return true;},()=>null));
            });
            Case("R02 • 只写索引说明，同一版本仅成功一次",()=>
            {
                using var db=new Store(Dir("note"));
                var job=new WorkPlan{Finished=true,State="已完成",Note="保留"};
                db.SaveJob(job);
                Require(db.TrySetIndexNote(job.Id,job.Updated,"新说明"));
                Require(!db.TrySetIndexNote(job.Id,job.Updated,"过期"));
                var read=db.Job(job.Id);
                Eq(read.Note,"保留");Eq(read.IndexNote,"新说明");Require(read.Updated>job.Updated);
            });
            Case("R01 • 250/500 上下边界，重启与人工核对", () =>
            {
                string path=Dir("jobs");
                using(var db = new Store(path))
                {
                    for(int i=0;i<501;i++)
                    {
                        db.SaveJob(new WorkPlan{Id=i.ToString("D5"),Started=638000000000000000L+(i>0?1:0),
                            Finished=i>0,State="已完成",Note=i==0?"最早 Écran":"other"});
                        if(i+1 is 249 or 250 or 251 or 499 or 500 or 501)
                        {
                            var review=db.JobPage(1,"",0,500);
                            Console.WriteLine($"jobs={i+1} startup={db.HasUnresolvedJobs()} review={review.Total}");
                            Require(db.HasUnresolvedJobs());Eq(review.Total,1);Eq(review.Rows.Single().Id,"00000");
                            Eq(db.JobPage(2,"",0,500).Total,i);
                        }
                    }
                }
                using(var db=new Store(path))
                {
                    Require(db.HasUnresolvedJobs());
                    var found=db.JobPage(1,"éCRAN",0,1);
                    Eq(found.Total,1);Eq(found.Rows.Single().Id,"00000");
                    var ids=new List<string>();
                    for(int start=0;start<501;start+=64)
                    {
                        var page=db.JobPage(0,"",start,64);
                        Eq(page.Total,501);ids.AddRange(page.Rows.Select(r=>r.Id));
                    }
                    Require(ids.SequenceEqual(Enumerable.Range(0,501).Reverse().Select(i=>i.ToString("D5"))));
                    db.MarkReviewed("00000");
                    Eq(db.JobPage(1,"",0,500).Total,0);Eq(db.JobPage(0,"已核对",0,1).Total,1);
                }
                using var again=new Store(path);
                Require(!again.HasUnresolvedJobs());Eq(again.Job("00000").State,"已核对");
            });
        }

        private static void DamagedJobChecks()
        {
            Case("R01 • 相同来源的跳过行不继承另一行已提交的步骤",()=>{
                using var db=new Store(Dir("duplicate-skip"));
                var job=new WorkPlan{Items={
                    new PlanItem{Source=@"X:\sample",Step=ItemStep.Check},
                    new PlanItem{Source=@"X:\sample",Step=ItemStep.Skipped,Note="重复来源"}}};
                db.SaveJob(job);
                job.Items[0].Step=ItemStep.Complete;
                db.SaveStep(job,job.Items[0]);
                var resumed=db.Job(job.Id);
                Eq(resumed.Items[0].Step,ItemStep.Complete);
                Eq(resumed.Items[1].Step,ItemStep.Skipped);
                Eq(resumed.Items[1].Note,"重复来源");
            });
            foreach(string failure in new[]{"null-id","binary-id","empty-id","nul-id","text-stamp","binary-stamp","range-stamp"})
                Case("R01 • 无效的任务编号或时间不会阻断其他记录 "+failure,()=>{
                    string root=Dir("job-column-"+failure);
                    using var db=new Store(root);
                    db.SaveJob(new WorkPlan{Id="a",Finished=true,State="已完成"});
                    db.SaveJob(new WorkPlan{Id="b",Finished=true,State="已完成",Note="保留记录"});
                    using var con=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(root,"space.db"),Pooling=false}.ToString());
                    con.Open();
                    using var cmd=con.CreateCommand();
                    cmd.CommandText="UPDATE jobs SET "+(failure switch{
                        "null-id"=>"id=NULL",
                        "binary-id"=>"id=x'62'",
                        "empty-id"=>"id=''",
                        "nul-id"=>"id='b'||char(0)||'a'",
                        "text-stamp"=>"stamp='bad'",
                        "binary-stamp"=>"stamp=x'ff'",
                        _=>"stamp=9223372036854775807"
                    })+" WHERE id='a'";
                    Eq(cmd.ExecuteNonQuery(),1);
                    cmd.CommandText="SELECT group_concat(typeof(id)||quote(id)||typeof(stamp)||quote(stamp)||state||doc,'|' ORDER BY rowid) FROM jobs";
                    string original=(string)cmd.ExecuteScalar();
                    Eq(db.Jobs().Count,2);
                    Require(db.HasUnresolvedJobs());
                    var item=db.JobPage(1,"",0,10).Rows.Single();
                    Eq(item.Status,"需核对");Eq(db.JobPage(2,"",0,10).Rows.Single().Id,"b");
                    if(failure.EndsWith("-id",StringComparison.Ordinal))
                    {
                        Require(string.IsNullOrEmpty(item.Id));
                        foreach(Action operation in new Action[]{()=>db.MarkReviewed(item.Id),()=>db.ForgetJob(item.Id)})
                        {
                            bool stopped=false;
                            try{operation();}catch(InvalidDataException){stopped=true;}
                            Require(stopped);
                        }
                    }
                    else
                    {
                        Eq(item.Id,"a");Eq(item.Stamp,0L);
                    }
                    Eq(db.ProtectedJobIds().Count(),1);
                    Eq(db.Job("b").Note,"保留记录");
                    Eq((string)cmd.ExecuteScalar(),original);
                });
            foreach(string failure in new[]{"broken-header","missing-fields","wrong-header","wrong-body","invalid-body","extra-step","wrong-step"})
                Case("R01 R02 • 单条异常任务隔离，保留原始清单 "+failure,()=>{
                    string root=Dir("isolated-job-"+failure);
                    using var db=new Store(root);
                    var a=new WorkPlan{Id="a",Finished=true,State="已完成",Note="原记录",Items={new PlanItem{Source=@"X:\a"}}};
                    var b=new WorkPlan{Id="b",Finished=true,State="已完成",Note="另一条正常记录",Items={new PlanItem{Source=@"X:\b"}}};
                    db.SaveJob(a);db.SaveJob(b);
                    using var con=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(root,"space.db"),Pooling=false}.ToString());
                    con.Open();
                    using var cmd=con.CreateCommand();
                    cmd.CommandText=failure switch{
                        "broken-header"=>"UPDATE jobs SET state='{' WHERE id='a'",
                        "missing-fields"=>"UPDATE jobs SET state='{}' WHERE id='a'",
                        "wrong-header"=>"UPDATE jobs SET state=(SELECT state FROM jobs WHERE id='b') WHERE id='a'",
                        "wrong-body"=>"UPDATE jobs SET doc=json_set(doc,'$.Id','b') WHERE id='a'",
                        "invalid-body"=>"UPDATE jobs SET doc='{' WHERE id='a'",
                        "extra-step"=>@"INSERT INTO jobparts VALUES('a','X:\new',json_object('Source','X:\new','Stage','X:\pending'))",
                        _=>@"INSERT INTO jobparts VALUES('a','X:\a',json_object('Source','X:\b','Stage','X:\pending'))"
                    };
                    cmd.ExecuteNonQuery();
                    string Evidence()
                    {
                        cmd.CommandText="SELECT group_concat(id||state||doc,'|' ORDER BY id)||coalesce((SELECT group_concat(source||doc) FROM jobparts),'') FROM jobs";
                        return (string)cmd.ExecuteScalar();
                    }
                    string original=Evidence();
                    if(failure is "broken-header" or "missing-fields" or "wrong-header")
                    {
                        Require(db.HasUnresolvedJobs());
                        var page=db.JobPage(1,"",0,5);
                        Eq(page.Total,1);Eq(page.Rows.Single().Id,"a");
                        Eq(page.Rows[0].Status,"需核对");
                        Eq(db.JobPage(2,"",0,5).Rows.Single().Id,"b");
                        Eq(db.JobPage(0,"正常记录",0,5).Total,1);
                        Eq(db.JobPage(0,"",0,5).Rows.Select(r=>r.Id).Distinct().Count(),2);
                        Require(db.ProtectedJobIds().Contains("a"));
                    }
                    else
                    {
                        foreach(Action action in new Action[]{()=>db.MarkReviewed("a"),()=>db.ForgetJob("a")})
                        {
                            bool stopped=false;
                            try{action();}
                            catch(InvalidDataException){stopped=true;}
                            Require(stopped && Evidence()==original,"异常任务被改写或影响了另一条任务");
                        }
                    }
                    Eq(Evidence(),original);
                    Eq(db.Job("b").Note,b.Note);Eq(db.Job("b").Status,"已完成");
                    Eq(db.Integrity(),"ok");
                });
        }
    }
}
