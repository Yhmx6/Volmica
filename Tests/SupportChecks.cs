using System;
using System.IO;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void SupportChecks()
        {
            // 诊断页展示产品版本。程序集版本可能保持兼容，不能用它校验预发布后缀。
            var productVersion=System.Diagnostics.FileVersionInfo.GetVersionInfo(typeof(Info).Assembly.Location).ProductVersion;
            var header=$"Volmica {productVersion} · x64 · 未签名";
            Case("D09 诊断仅使用已知类别，不插入错误原文及附加数据",()=>{
                const string sensitive=@"X:\模拟目录\报表-A.docx  credential-canary question-canary archive.db";
                foreach(var pair in new (Exception error,string code)[]{
                    (null,"V00"),(new UnauthorizedAccessException(sensitive),"V01"),
                    (new DirectoryNotFoundException(sensitive),"V02"),(new Win32Exception(32,sensitive),"V03"),
                    (new InvalidDataException(sensitive),"V04"),(new IOException(sensitive),"V05"),
                    (new OperationCanceledException(sensitive),"V06"),(new TimeoutException(sensitive),"V07"),(new NewerProfileException(),"V08"),
                    (new Exception(sensitive,new Exception(sensitive)),"V99")})
                {
                    if(pair.error!=null)pair.error.Data["path"]=sensitive;
                    SupportSummary.Record(pair.error);
                    var text=SupportSummary.Latest;
                    Require(!string.IsNullOrWhiteSpace(productVersion) && text.StartsWith(header+"\n",StringComparison.Ordinal));
                    Require(text.Contains(pair.code) && text.Split('\n').Length>=3);
                    foreach(string token in new[]{@"X:\","模拟目录","报表","canary","archive.db"})Require(!text.Contains(token));
                }
            });
            SupportSummary.Clear();
            string dir=Path.Combine(Root,"diagnostics");
            Directory.CreateDirectory(dir);
            var policy=new FilePolicy(new Snapshot(),Path.Combine(Root,"private-data"));
            string At(string name)=>Path.Combine(dir,name);
            void Fails(Action operation)
            {
                try{operation();}
                catch(Exception ex) when(ex is IOException || ex is ArgumentException || ex is UnauthorizedAccessException ||
                    ex is Win32Exception || ex is OperationCanceledException)
                {
                    Require(!DiagnosticExport.Explain(ex).Contains(dir));
                    return;
                }
                throw new Exception("应拒绝保存");
            }
            Case("D09 空日志包含版本、构建及模式，不主动输出文件",()=>{
                var report=new SupportSummary.Report();
                Require(report.Count==0 && report.Dropped==0 && report.Text.Contains("V00") && report.Text.StartsWith(header+"\r\n",StringComparison.Ordinal));
                Require(report.Text.Contains("Windows ") && report.Text.Contains("CLR ") && report.Text.Contains("构建 ") &&
                    report.Text.Contains("尚无事件") && Directory.GetFileSystemEntries(dir).Length==0);
            });
            Case("D09 标题、嵌套异常、密钥、问答及换行注入不进文件",()=>{
                string secret=@"X:\内部样本\客户明细.docx credential-canary answer-canary private.db https://request.invalid/?q=canary"+"\r\n999  伪造记录";
                var ex=new IOException(secret,new Exception(secret)){Source=secret,HelpLink=secret};
                ex.Data["note"]=secret;
                var first=SupportSummary.Begin(SupportSummary.Classify(secret));
                first.End(LogResult.Failed,ex);
                var report=new SupportSummary.Report();
                Require(report.Count==2 && report.Text.Contains("#1  其他任务  开始") && report.Text.Contains("V05") &&
                    report.Text.Contains(" ms") && report.Text.Contains("HRESULT="));
                SupportSummary.Record(new TimeoutException(secret),LogArea.Model);
                string path=At("预览 日志.txt");
                DiagnosticExport.Write(report,path,policy);
                var bytes=File.ReadAllBytes(path);
                Require(bytes[0]==239 && bytes[1]==187 && bytes[2]==191);
                string text=File.ReadAllText(path,new UTF8Encoding(false,true));
                Require(text==report.Text && !text.Contains("V07") && new SupportSummary.Report().Text.Contains("V07"));
                foreach(string token in new[]{@"X:\","内部样本","客户明细","canary","private.db","request.invalid","伪造记录",dir})
                    Require(!text.Contains(token));
            });
            Case("D09 模块令牌和错误码可定位，排除原始堆栈与路径",()=>{
                SupportSummary.Clear();
                try{Transfers.NameTarget(dir,"NUL.txt");}
                catch(IOException ex){SupportSummary.Record(ex,LogArea.Rename);}
                var report=new SupportSummary.Report();
                Require(report.Count==1 && report.Text.Contains("  M06") && report.Text.Contains("更名") &&
                    !report.Text.Contains("NameTarget") && !report.Text.Contains("NUL") && !report.Text.Contains(dir));
                SupportSummary.Record(new Win32Exception(32,"sensitive"),LogArea.Backup);
                SupportSummary.Record(new Microsoft.Data.Sqlite.SqliteException("sensitive",5),LogArea.Index);
                string text=new SupportSummary.Report().Text;
                Require(text.Contains("Win32=32") && text.Contains("SQLite=5") && text.Contains("V03") && !text.Contains("sensitive"));
            });
            Case("D09 任务编号关联并发事件，区分部分完成、离线与取消",()=>{
                SupportSummary.Clear();
                var a=SupportSummary.Begin(SupportSummary.Classify("备份本机数据"));
                var b=SupportSummary.Begin(LogArea.BackgroundIndex);
                b.End(SupportSummary.Outcome(new RefreshRequest{Outcome=RefreshOutcome.Offline},null));
                a.End(LogResult.Cancelled);
                SupportSummary.Begin(LogArea.Transfer).End(SupportSummary.Outcome(null,new WorkPlan{State="部分完成",Note="private-canary"}));
                var report=new SupportSummary.Report();
                Require(report.Count==6 && report.Text.Contains("#1  备份  已取消") && report.Text.Contains("#2  后台索引  位置离线") &&
                    report.Text.Contains("#3  文件操作  结果待核对") && !report.Text.Contains("canary"));
                Require(SupportSummary.Outcome(new RefreshRequest{Outcome=RefreshOutcome.Failed},null)==LogResult.Failed);
                Require(SupportSummary.Outcome(null,new WorkPlan{State="已停止"})==LogResult.Failed);
            });
            Case("D09 并发记录有上限、顺序稳定，清空不回填旧任务",()=>{
                SupportSummary.Clear();
                Parallel.For(0,250,i=>SupportSummary.Begin(LogArea.Search).End());
                var report=new SupportSummary.Report();
                Require(report.Count==SupportSummary.Capacity && report.Dropped==500-SupportSummary.Capacity);
                var rows=report.Text.Split(new[]{"\r\n"},StringSplitOptions.RemoveEmptyEntries).Where(x=>char.IsDigit(x[0])).ToArray();
                Require(rows.Length==SupportSummary.Capacity);
                for(int i=0;i<rows.Length;i++)Require(int.Parse(rows[i].Split(' ')[0])==report.Dropped+i+1);
                var old=SupportSummary.Begin(LogArea.Refresh);
                SupportSummary.Clear();
                old.End(LogResult.Failed,new IOException());
                var fresh=new SupportSummary.Report();
                Require(fresh.Dropped==0 && fresh.Count==0 && fresh.Summary.Contains("V00") && report.Count==SupportSummary.Capacity);
                DiagnosticExport.Write(report,At("full.log"),policy);
                Require(File.ReadAllText(At("full.log"))==report.Text);
            });
            Case("D09 同名文件、目录、危险扩展名与保护目录不写入",()=>{
                var report=new SupportSummary.Report();
                File.WriteAllText(At("occupied.txt"),"untouched");
                Directory.CreateDirectory(At("folder.log"));
                foreach(var n in new[]{"occupied.txt","folder.log","bad.exe","bad.txt:extra.log","COM1.log","a\u202epdf.txt",".WSM-owned.txt","..\\out.txt"})
                    Fails(()=>DiagnosticExport.Write(report,At(n),policy));
                Fails(()=>DiagnosticExport.Write(report,At("blocked.txt"),new FilePolicy(new Snapshot(),dir)));
                Require(File.ReadAllText(At("occupied.txt"))=="untouched" && Directory.Exists(At("folder.log")) &&
                    !File.Exists(At("blocked.txt")) && !File.Exists(Path.Combine(Root,"out.txt")));
            });
            Case("D09 取消、写入中断和目标抢占不留半份日志",()=>{
                var report=new SupportSummary.Report();
                using var cts=new CancellationTokenSource();
                Fails(()=>DiagnosticExport.Write(report,At("cancel.txt"),policy,cts.Token,(n,max)=>cts.Cancel()));
                Fails(()=>DiagnosticExport.Write(report,At("early.txt"),policy,cts.Token));
                Fails(()=>DiagnosticExport.Write(report,At("interrupted.txt"),policy,default,(n,max)=>throw new IOException("模拟空间不足")));
                string raced=At("race.txt");
                Fails(()=>DiagnosticExport.Write(report,raced,policy,default,(n,max)=>{if(n==max)File.WriteAllText(raced,"mine");}));
                Require(File.ReadAllText(raced)=="mine" && !File.Exists(At("cancel.txt")) && !File.Exists(At("early.txt")) &&
                    !File.Exists(At("interrupted.txt")) && !Directory.EnumerateFiles(dir,"*.part").Any());
            });
            SupportSummary.Clear();
        }
    }
}
