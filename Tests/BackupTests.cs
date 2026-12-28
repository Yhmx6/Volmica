using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ComponentModel;
using Microsoft.Data.Sqlite;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private sealed class ExportObserver : IProgress<ProgressInfo>
        {
            internal Action<ProgressInfo> Observe;
            internal double Last=-1;
            public void Report(ProgressInfo value)
            {
                Require(value.Progress>=Last && value.Progress<=1);
                Last=value.Progress.Value;
                Observe?.Invoke(value);
            }
        }

        private static void BackupChecks()
        {
            Case("S09 • 分页中可读写，副本固定同一版，排除服务设置与索引",()=>
            {
                string home=Dir("backup-view"),folder=Dir("export-view"),path=Path.Combine(folder,"space.db");
                using var db=new Store(home);
                db.Set("sample","start");
                db.Set("blob",new string('S',4*1024*1024));
                db.Set("aiProfile","simulation");db.Set("aiUsage","sample");
                db.Set("credentialIdentity","example");db.Set("credentialProvider","example");
                db.Toggle("tracking",true);db.Toggle("paused",true);db.Set("collectorState","started");
                db.Set(PrivateSpace.Setting,Info.Json(new[]{new PrivateItem{Name="a",Volume="vol",Key="file",Category=Kind.Docs}}));
                db.SaveJob(new WorkPlan{Id="backup-demo",Finished=false,State="需核对"});
                using(var temp=new FileIndex(db).Write())temp.Exec("INSERT INTO ai_cache VALUES('synthetic','{}',99)");
                int batches=0;
                var observer=new ExportObserver{Observe=info=>
                {
                    Require(!File.Exists(path),"完成之前暴露最终文件");
                    if(info.Stage!="复制本机数据" || ++batches!=1)return;
                    var modify=Task.Run(()=>{Eq(db.Get("sample"),"start");db.Set("sample","after");});
                    Require(modify.Wait(2500),"占用了主连接锁");
                }};
                db.BackupTo(path,default,observer);
                Require(batches>1 && observer.Last>=.98);
                Eq(db.Get("sample"),"after");Eq(db.Get("aiProfile"),"simulation");Require(db.Flag("tracking"));
                Require(!Directory.EnumerateFiles(home,".WSM-*").Any());
                Eq(Directory.EnumerateFiles(folder).Count(),1);
                using var copy=new Store(folder);
                Eq(copy.Integrity(),"ok");Eq(copy.Get("sample"),"start");
                foreach(var key in new[]{"aiProfile","aiUsage","credentialIdentity","credentialProvider"})Eq(copy.Get(key),"");
                Require(!copy.Flag("tracking") && !copy.Flag("paused") && copy.Get("collectorState")=="disabled");
                Require(!new FileIndex(copy).Exists && copy.HasUnresolvedJobs() && PrivateSpace.Read(copy.Get(PrivateSpace.Setting),null).Entity("vol","file"));
                Console.WriteLine($"S09 concurrent write, batches={batches}, checked bytes={new FileInfo(path).Length}");
            });
            foreach(string stage in new[]{"核对备份位置","复制本机数据","核验备份内容","保存备份","复读备份"})
                Case("S09 • 取消 "+stage,()=>
                {
                    string home=Dir("backup-cancel-"+stage),folder=Dir("export-cancel-"+stage),file=Path.Combine(folder,"sample.db");
                    using var db=new Store(home);
                    db.Set("blob",new string('T',2*1024*1024));
                    using var stop=new CancellationTokenSource();
                    var progress=new ExportObserver{Observe=info=>{if(info.Stage==stage)stop.Cancel();}};
                    try{db.BackupTo(file,stop.Token,progress);throw new Exception("取消后仍报告成功");}
                    catch(OperationCanceledException)when(stop.IsCancellationRequested){}
                    Eq(Directory.EnumerateFiles(folder).Count(),0);Require(!Directory.EnumerateFiles(home,".WSM-*").Any());
                    Eq(db.Integrity(),"ok");
                });
            Case("S09 • 同名、并发目标和已有日志均不覆盖",()=>
            {
                string home=Dir("backup-race"),folder=Dir("export-race");
                using var db=new Store(home);
                string file=Path.Combine(folder,"same.db");
                File.WriteAllText(file,"keep");
                try{db.BackupTo(file);throw new Exception("同名被接受");}catch(IOException){}
                Eq(File.ReadAllText(file),"keep");
                foreach(string name in new[]{"CON.db","abc.exe","test\u202ef.db",".WSM-xx.db","copy.db:stream.db","NUL.db"})
                {
                    try{db.BackupTo(Path.Combine(folder,name));throw new Exception("接受了受限名称");}
                    catch(IOException){}
                }
                string other=Path.Combine(folder,"reserved.db");
                File.WriteAllText(other+"-wal","prior");
                try{db.BackupTo(other);throw new Exception("遗留 WAL 被接受");}catch(IOException){}
                Eq(File.ReadAllText(other+"-wal"),"prior");Require(!File.Exists(other));
                string competing=Path.Combine(folder,"race.db");
                var progress=new ExportObserver{Observe=info=>
                {
                    if(info.Stage=="复读备份" && !File.Exists(competing))File.WriteAllText(competing,"winner");
                }};
                try{db.BackupTo(competing,default,progress);throw new Exception("未检测目标变化");}catch(IOException){}
                Eq(File.ReadAllText(competing),"winner");
                Require(!Directory.EnumerateFiles(folder,".WSM-*").Any() && !Directory.EnumerateFiles(home,".WSM-*").Any());
            });
            Case("S09 • 自建目录拒绝创建，恢复其原权限，原备份保留",()=>
            {
                string home=Dir("backup-permission"),folder=Dir("denied");
                string old=Path.Combine(folder,"old.db");File.WriteAllText(old,"keep");
                var id=Ntfs.TryTag(folder);
                Require(Ntfs.SafeParents(folder,out _) && Ntfs.Under(folder,Root) && !string.IsNullOrEmpty(id));
                using var db=new Store(home);
                using var user=WindowsIdentity.GetCurrent();
                var descriptor=Directory.GetAccessControl(folder,AccessControlSections.Access);
                var deny=new FileSystemAccessRule(user.User,FileSystemRights.CreateFiles,AccessControlType.Deny);
                descriptor.AddAccessRule(deny);
                try
                {
                    Directory.SetAccessControl(folder,descriptor);
                    try{db.BackupTo(Path.Combine(folder,"new.db"));throw new Exception("未拒绝");}
                    catch(Win32Exception error)when(error.NativeErrorCode==5){}
                    catch(UnauthorizedAccessException){}
                }
                finally
                {
                    Require(Ntfs.TryTag(folder)==id && Ntfs.SafeParents(folder,out _));
                    descriptor.RemoveAccessRuleSpecific(deny);
                    Directory.SetAccessControl(folder,descriptor);
                }
                Eq(File.ReadAllText(old),"keep");Eq(Directory.EnumerateFiles(folder).Count(),1);
                db.BackupTo(Path.Combine(folder,"retry.db"));Require(File.Exists(Path.Combine(folder,"retry.db")));
            });
            Case("S09 • 同盘双副本、异盘分别计量，模拟空间不足",()=>
            {
                foreach(var pair in new[]{(99L,200L,false),(100L,99L,false),(199L,199L,true)})
                {
                    try{VerifiedBackup.CheckSpace(100,pair.Item1,pair.Item2,pair.Item3);throw new Exception("空间不足未拦截");}
                    catch(IOException){}
                }
                VerifiedBackup.CheckSpace(100,200,200,true);VerifiedBackup.CheckSpace(100,100,100,false);
                string home=Dir("backup-full"),folder=Dir("export-full");
                using var db=new Store(home);
                var progress=new ExportObserver{Observe=info=>
                {
                    if(info.Stage=="复读备份")throw new IOException("simulated disk full");
                }};
                try{db.BackupTo(Path.Combine(folder,"export.db"),default,progress);throw new Exception("写满后报告成功");}
                catch(IOException ex)when(ex.Message=="simulated disk full"){}
                Require(!Directory.EnumerateFiles(folder).Any() && !Directory.EnumerateFiles(home,".WSM-*").Any());
                Eq(db.Integrity(),"ok");
            });
            foreach(bool ignored in new[]{false,true})
            Case("S09 • "+(ignored?"静默跳过":"明确拒绝")+"移除配置时不留下最终 .db",()=>
            {
                var home=Dir("backup-fail-"+ignored);
                var output=Dir("backup-failed-output-"+ignored);
                using var db=new Store(home);
                db.Set("aiProfile","synthetic");
                using(var fault=new SqliteConnection(new SqliteConnectionStringBuilder{
                    DataSource=Path.Combine(home,"space.db"),Mode=SqliteOpenMode.ReadWrite,Pooling=false}.ToString()))
                {
                    fault.Open();
                    using var cmd=fault.CreateCommand();
                    cmd.CommandText=@"CREATE TRIGGER deny_export BEFORE DELETE ON meta WHEN OLD.k='aiProfile'
BEGIN SELECT RAISE("+(ignored?"IGNORE":"ABORT,'S09-redact'")+"); END";
                    cmd.ExecuteNonQuery();
                }
                string file=Path.Combine(output,"test.db");
                try{db.BackupTo(file);throw new Exception("错误报告成功");}
                catch(SqliteException ex)when(!ignored && ex.Message.Contains("S09-redact")){}
                catch(IOException ex)when(ignored && ex.Message.Contains("未能排除模型设置")){}
                Eq(db.Get("aiProfile"),"synthetic");
                Console.WriteLine("S09 redaction fault published="+File.Exists(file));
                Require(!File.Exists(file) && !Directory.EnumerateFiles(output).Any(),"未校验的目标或暂存残留");
            });
        }
    }
}
