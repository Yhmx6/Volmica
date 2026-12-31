using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Security.AccessControl;
using System.Security.Principal;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        // 独立临时库与空白样本。无交互桌面、真实应用登记、系统回收站或网络依赖。
        private static void CompatibilityChecks()
        {
            var prefs=new Dictionary<string,Preference>();
            var when=new DateTime(2026,12,28,8,15,0);
            const string family="Demo.Reader_0123456789abc";
            HistoryRecord Entry(string entry,long time)=>new HistoryRecord{
                Family=family,Identity="app:"+family+"!"+entry,Stamp=when.ToUniversalTime(),Millis=time,Switches=3};
            var app=new Installed{Id="msix:"+family,Name="同名阅读器",PackageFamily=family};
            var catalog=new Snapshot{Apps={app}};
            Case("W04 • 高对比度、动效关闭或无句柄时降级",()=>{
                Require(!MainWindow.CanAnimate(true,true,true) && !MainWindow.CanAnimate(false,true,false));
                Require(MainWindow.CanAnimate(true,true,false));
                Require(!DesktopWindows.TryFrame(IntPtr.Zero,true,true));
            });
            Case("W05 • 三档缩放、负坐标与工作区四边",()=>{
                foreach(int dpi in new[]{96,120,144}){
                    int w=1920*dpi/96,h=1080*dpi/96;
                    var r=new WorkArea.Box{Left=-w,Top=-h,Right=0,Bottom=0};
                    var fit=WorkArea.Fit(r,r,_=>true);
                    Eq(fit.Width,w-4);Eq(fit.Height,h-4);
                    Eq(WorkArea.Fit(r,fit,_=>throw new Exception("不重复留边")),fit);
                    var point=DesktopWindows.Coordinates(new IntPtr(unchecked((-h<<16)|(-w&0xffff))));
                    Eq(point.X,(double)-w);Eq(point.Y,(double)-h);
                    foreach(int size in new[]{35,46}){
                        var logical=new System.Windows.Size(size,52);
                        Require(DesktopWindows.InButton(new System.Windows.Point(size-96d/dpi,1),logical));
                        Require(!DesktopWindows.InButton(new System.Windows.Point(size,1),logical));
                    }
                }
            });
            Case("W06a • 区分没有记录和无法匹配，排除项不披露",()=>{
                var book=new HistoryBook(true);
                book.SetFixture(new HistoryRead{ReadAt=when},catalog,prefs);
                Require(book.Status.Contains("无记录"),book.Status);
                book.SetFixture(new HistoryRead{ReadAt=when,Rows={Entry("A",8000)}},new Snapshot(),prefs);
                Require(book.Status.Contains("未匹配") && !book.Status.Contains(family),book.Status);
                book.Bind(catalog,new Dictionary<string,Preference>{{app.Id,new Preference{Id=app.Id,Excluded=true}}});
                Require(book.Items.Count==0 && !book.Status.Contains("未匹配"));
            });
            Case("W06b • 多入口不叠加，同名包不串用，卸载再登记",()=>{
                var other=new Installed{Id="other",Name=app.Name,PackageFamily="Demo.Other_0123456789abc"};
                var db=new Snapshot{Apps={app,other}};
                var book=new HistoryBook(true);
                book.SetFixture(new HistoryRead{ReadAt=when,Rows={Entry("Main",1300),Entry("Editor",8400)}},db,prefs);
                Eq(book.Items.Count,1);Eq(book.Find(app.Id).Millis,8400L);Require(book.Find(other.Id)==null);
                string report=StatsView.ExportHtml(book.Items,book.Status);
                Require(report.Contains("8400") && report.Contains("08:15:00") && !report.Contains(family));
                app.Offline=true;book.Bind(db,prefs);Eq(book.Items.Count,0);
                app.Offline=false;book.Bind(db,prefs);Eq(book.Items.Count,1);
                other.PackageFamily=family;book.Bind(db,prefs);Eq(book.Items.Count,0);
                Require(book.Label(app.Id,false)=="匹配冲突");
            });
            Case("W06c • 权限失效保留原批次和时间，恢复时替换",()=>{
                var book=new HistoryBook(true);
                book.SetFixture(new HistoryRead{ReadAt=when,Rows={Entry("Main",7600)}},catalog,prefs);
                book.SetReaderForTest(()=>Task.FromResult(new HistoryRead{Issue="没有读取权限"}));
                Require(book.Acquire(true).GetAwaiter().GetResult());book.Bind(catalog,prefs);
                Require(book.Status.Contains("权限") && book.Status.Contains("08:15:00"),book.Status);
                Eq(book.Items.Single().Millis,7600L);
                book.SetReaderForTest(()=>Task.FromResult(new HistoryRead{ReadAt=when.AddMinutes(5),Rows={Entry("Main",9000)}}));
                Require(book.Acquire(true).GetAwaiter().GetResult());book.Bind(catalog,prefs);
                Eq(book.Items.Single().Millis,9000L);Require(book.Status.Contains("08:20:00") && book.Issue=="");
            });
            Case("W06 • 偏好归属不明时清空历史，迟到的结果和强制刷新均不再显示",()=>{
                var book=new HistoryBook(true);
                var prior=new HistoryRead{ReadAt=when,Rows={Entry("Main",7600)}};
                book.SetFixture(prior,catalog,prefs);
                Eq(book.Items.Count,1);
                var waiting=new TaskCompletionSource<HistoryRead>();
                int calls=0;
                book.SetReaderForTest(()=>{calls++;return waiting.Task;});
                var late=book.Acquire(true);
                Require(book.Loading);
                book.PauseForUnknownOwner();
                waiting.SetResult(prior);
                Require(!late.GetAwaiter().GetResult() && !book.Acquire(true).GetAwaiter().GetResult());
                book.Bind(catalog,prefs);
                Require(book.Paused && !book.Loading && !book.ReadAt.HasValue && book.Status.Contains("暂停"));
                Require(book.Find(app.Id)==null && book.Items.Count==0 && calls==1);
            });
            Case("W06e • 格式未知不伪装成零，部分可读、无权限分开提示",()=>{
                var read=new HistoryRead();
                var name=WindowsHistory.ShellName(family+"!Main");
                var bytes=new byte[72];
                read.Accept(WindowsHistory.ShellName("UEME_CTLSESSION"),0,3,bytes,16,when);
                Eq(read.Unsupported,0);
                read.Accept(name,234,3,bytes,120,when);read.Complete(when);
                Require(read.Issue.Contains("格式") && read.ReadAt==null);
                var mixed=new HistoryRead();
                mixed.Accept(name,0,3,bytes,16,when);
                BitConverter.GetBytes(4020).CopyTo(bytes,12);
                mixed.Accept(name,0,3,bytes,72,when);mixed.Complete(when);
                var book=new HistoryBook(true);book.SetFixture(mixed,catalog,prefs);
                Eq(book.Items.Single().Millis,4020L);
                Require(book.Status.Contains("部分格式未知") && book.Issue=="" && book.ReadAt==when);
                try{mixed.Accept(name,5,3,bytes,72,when);throw new Exception("未拒绝");}
                catch(UnauthorizedAccessException e){mixed.Fail(e);}
                Require(mixed.Rows.Count==0 && mixed.Issue.Contains("权限") && mixed.ReadAt==null);
            });
            Case("W06d • 已登记包的合成清单、同名入口、缺图和更新",()=>{
                string folder=Dir(@"WindowsApps\Demo.Reader_1.0.0.0_x64__0123456789abc");
                var manifest=Path.Combine(folder,"AppxManifest.xml");
                string EntryXml(string id)=>"<Application Id='"+id+"'><VisualElements DisplayName='阅读器' Square44x44Logo='logo.png'/></Application>";
                void Write(string entries)=>File.WriteAllText(manifest,"<Package><Identity Name='Demo.Reader' Version='1.0.0.0'/><Applications>"+entries+"</Applications></Package>");
                ManifestArtwork Lookup(string version="1.0.0.0")=>PackageArtwork.Read(folder,family,"阅读器",version,64);
                Write(EntryXml("A")+EntryXml("B"));
                Require(Lookup().Ambiguous && Lookup().Files.Count==0,Lookup().Reason);
                Write(EntryXml("A"));Eq(Lookup().Files.Count,0);
                var file=Path.Combine(folder,"logo.png");
                File.WriteAllBytes(file,Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="));
                Require(Lookup().Files.Any(),Lookup().Reason);
                Require(Lookup("2.0.0.0").Files.Count==0);
                File.Move(manifest,manifest+".old");Eq(Lookup().Files.Count,0);
            });
            TransferChecks();
        }

        private static void TransferChecks()
        {
            var from=Dir("文件源");
            var dest=Dir("目标");
            var home=Dir("状态");
            var disk=Ntfs.VolumeAt(from);
            Require(disk.Format=="NTFS" && Ntfs.SafeParents(from,out _) && Ntfs.SafeParents(dest,out _) &&
                Ntfs.Under(from,Root) && Ntfs.Under(dest,Root) && Ntfs.Under(home,Root));
            var rules=new CacheBook(Dir("模拟缓存"),false);
            var sink=new NoBin();
            Transfers Worker(Store store)=>new Transfers(store,new FilePolicy(new Snapshot(),store.DirectoryPath,rules),sink);
            Case("W07a • NTFS 复制校验、同盘移动身份与重新打开任务库",()=>{
                var original=Blob(from,"文件甲.txt",4701);
                var bytes=File.ReadAllBytes(original);
                var second=Blob(from,"文件乙.txt",981);
                var identity=Ntfs.TryTag(second);
                string jobId;
                using(var db=new Store(home)){
                    var engine=Worker(db);
                    var copy=engine.Prepare(new[]{original},WorkType.Copy,dest,Conflict.Skip,default);
                    Eq(copy.JobCount,1);Eq(engine.Execute(copy,default).State,"已完成");
                    var duplicate=copy.Items.Single().Target;
                    Require(File.ReadAllBytes(duplicate).SequenceEqual(bytes) && File.ReadAllBytes(original).SequenceEqual(bytes));
                    Eq(engine.Prepare(new[]{original},WorkType.Copy,dest,Conflict.Skip,default).JobCount,0);
                    var move=engine.Prepare(new[]{second},WorkType.Move,dest,Conflict.Skip,default);
                    Require(move.JobCount==1 && move.Items.Single().LocalMove);
                    jobId=move.Id;Eq(engine.Execute(move,default).State,"已完成");
                    Require(!File.Exists(second) && Ntfs.TryTag(move.Items.Single().Target)==identity);
                }
                using var reopened=new Store(home);
                var job=reopened.Job(jobId);
                Eq(job.State,"已完成");Require(job.Items.Single().Relocated && job.Items.Single().Submitted);
                Eq(Ntfs.TryTag(job.Items.Single().Target),identity);Eq(sink.Calls,0);
            });
            Case("W07b • 取消、源变化、同名竞争均保留原件",()=>{
                using var db=new Store(home);
                var worker=Worker(db);
                var original=Blob(from,"取消样本.txt");
                WorkPlan Next()=>worker.Prepare(new[]{original},WorkType.Copy,dest,Conflict.Skip,default);
                var plan=Next();var target=plan.Items.Single().Target;
                Require(worker.Execute(plan,new CancellationToken(true)).State!="已完成" && !File.Exists(target) && File.Exists(original));
                plan=Next();File.AppendAllText(original,"变更");
                Require(worker.Execute(plan,default).State!="已完成" && !File.Exists(target) && File.Exists(original));
                plan=Next();File.WriteAllText(target,"已有内容");
                Require(worker.Execute(plan,default).State!="已完成" && File.Exists(original));
                Eq(File.ReadAllText(target),"已有内容");Eq(sink.Calls,0);
            });
            Case("W07c • 隔离目标目录拒写、恢复权限后重试",()=>{
                using var db=new Store(home);
                var worker=Worker(db);
                var folder=Dir("拒写目标");
                var original=Blob(from,"权限样本.txt");
                var id=Ntfs.TryTag(folder);
                Require(!string.IsNullOrEmpty(id) && Ntfs.SafeParents(folder,out _) && Ntfs.Under(folder,Root));
                using var user=WindowsIdentity.GetCurrent();
                var acl=new DirectoryInfo(folder).GetAccessControl(AccessControlSections.Access);
                var deny=new FileSystemAccessRule(user.User,FileSystemRights.CreateFiles,AccessControlType.Deny);
                acl.AddAccessRule(deny);
                WorkPlan Prepare()=>worker.Prepare(new[]{original},WorkType.Copy,folder,Conflict.Skip,default);
                try{
                    new DirectoryInfo(folder).SetAccessControl(acl);
                    bool refused=false;
                    try{refused=Prepare().JobCount==0;}
                    catch(System.ComponentModel.Win32Exception e)when(e.NativeErrorCode==5){refused=true;}
                    catch(UnauthorizedAccessException){refused=true;}
                    Require(refused && File.Exists(original) && !Directory.EnumerateFileSystemEntries(folder).Any());
                }
                finally{
                    Require(Ntfs.TryTag(folder)==id && Ntfs.SafeParents(folder,out _));
                    acl.RemoveAccessRuleSpecific(deny);new DirectoryInfo(folder).SetAccessControl(acl);
                }
                Eq(worker.Execute(Prepare(),default).State,"已完成");Eq(sink.Calls,0);
            });
            Case("W07d • 回收器模拟拒绝，绝不把原件作为已回收",()=>{
                using var db=new Store(home);
                var worker=Worker(db);
                var path=Blob(from,"模拟回收失败.txt",8000);
                var original=File.ReadAllBytes(path);
                var plan=worker.Prepare(new[]{path},WorkType.Recycle,null,Conflict.Skip,default);
                Eq(plan.JobCount,1);
                var result=worker.Execute(plan,default);
                Require(sink.Calls==1 && !result.Items.Single().Recycled && result.State!="已完成" && File.ReadAllBytes(path).SequenceEqual(original));
            });
        }
    }
}
