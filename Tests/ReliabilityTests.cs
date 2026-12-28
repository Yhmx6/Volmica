using System;
using System.Linq;
using System.Collections.Generic;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void ReliabilityChecks()
        {
            LedgerRecoveryChecks();
            TransferReliabilityChecks();
            PrivacyReliabilityChecks();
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
    }
}
