using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using static Volmica.Deployment.Files;

namespace Volmica.Deployment
{
    // 从静态解包的副本读取字节。测试进程没有 WindowsEntries 类型，不会写注册表或真实快捷方式。
    internal sealed partial class DeploymentCases
    {
        private sealed class Simulated : IEntries
        {
            internal Dictionary<string,string> Values=new Dictionary<string,string>();
            internal readonly Dictionary<int,byte[]> Links=new Dictionary<int,byte[]>();
            public Dictionary<string,string> Registration()=>new Dictionary<string,string>(Values);
            public void ChangeValue(string name,string value)
            {
                if(value==null)Values.Remove(name);else Values[name]=value;
            }
            public void FinishRegistration(bool empty){Check(!empty || Values.Count==0,"登记未清空");}
            internal bool DenyRead,DenyAdd,DenyRemoval,WrongTarget;
            internal int DesktopReads,DesktopWrites;
            public byte[] ReadLink(int slot)
            {
                if(slot==Entries.Desktop){DesktopReads++;if(DenyRead)throw new UnauthorizedAccessException();}
                return Links.TryGetValue(slot,out var bytes)?bytes:null;
            }
            public bool PointsTo(byte[] data,string target)=>Encoding.UTF8.GetString(data)==target;
            public byte[] MakeLink(string target)=>Encoding.UTF8.GetBytes(WrongTarget?target+" --extra":target);
            public void RemoveLink(int slot,string expected)
            {
                if(slot==Entries.Desktop && DenyRemoval)throw new UnauthorizedAccessException();
                Check(Digest(Links[slot])==expected,"入口变化");
                Links.Remove(slot);
            }
            public void AddLink(int slot,byte[] data)
            {
                if(slot==Entries.Desktop){DesktopWrites++;if(DenyAdd)throw new UnauthorizedAccessException();}
                Links.Add(slot,data);
            }
        }
        private readonly string home,source,baselines;
        private readonly Package build;
        private string root;
        private int count;
        private Simulated system;
        private DeploymentCases(string folder,string content,string version,string baselineRoot,string table)
        {
            home=folder;
            source=content;
            baselines=baselineRoot;
            build=new Package(version,Payload.ToDictionary(x=>x,x=>Hash(Path.Combine(content,x))),ReadMap(File.ReadAllText(table)));
        }
        internal static int Run(string[] args)
        {
            string dir=Path.Combine(Environment.CurrentDirectory,"checks-"+Guid.NewGuid().ToString("N"));
            Parents(dir);
            Check(!Exists(dir),"拒绝复用测试目录");
            Directory.CreateDirectory(dir);
            var cases=new DeploymentCases(dir,args[1],args[2],args[3],args[4]);
            cases.Scenarios();
            Console.WriteLine("PASS="+cases.count+" FAIL=0 simulated entries; files on NTFS");
            return 0;
        }
        private void Case(string title,Action body)
        {
            root=Path.Combine(home,checked(++count).ToString(),"App");
            system=new Simulated();
            Console.WriteLine("CASE "+title);
            body();
            Console.WriteLine("OK "+title);
        }
        private string At(string name)=>Path.Combine(root,name);
        private Transaction Tx(Action<string> visit=null)=>new Transaction(root,build,system,visit);
        private void Complete(bool installed)
        {
            Check(Same(system.Values,installed?Entries.Values(root,build.Version):new Dictionary<string,string>()),"登记错误");
            foreach(var item in build.Manifest)
                Check(Hash(At(item.Key))==(installed?item.Value:null),"载荷错误 "+item.Key);
            Check(Exists(At(Marker))==installed && Exists(At(Remove))==installed,"标记或卸载入口异常");
            Check(!Exists(At(OldApp)) && !Exists(At(OldRemove)) && !Exists(At(OldApp+".config")),"新旧混装");
            if(Directory.Exists(Path.GetDirectoryName(root)))
                Check(!Directory.GetFileSystemEntries(Path.GetDirectoryName(root),"App.volmica-*").Any(),"事务残留");
        }
        private void Fresh(bool silent=false)
        {
            Tx().Attempt(source,silent);
            Complete(true);
            Check(File.ReadAllText(At(Marker)).Contains("Product="+Product+"\r\n"),"旧程序仍可直接覆盖");
        }
        private void RemoveAll()
        {
            Tx().Attempt(null,true);
            Complete(false);
        }
        private void Seed(string v,int slot)
        {
            bool old=!v.Contains("preview");
            var files=old?Previous:Payload;
            Directory.CreateDirectory(At("ThirdParty"));
            foreach(string name in files.Concat(new[]{old?OldRemove:Remove}))
                File.Copy(Path.Combine(baselines,v,name),At(name));
            Write(At(Marker),Encoding.ASCII.GetBytes("[Installation]\r\nProduct="+Legacy+"\r\nLink="+slot+"\r\n"));
            system.Values=Entries.Values(root,v,old);
            if(slot!=0)system.Links[slot]=system.MakeLink(At(old?OldApp:App));
        }
        private static void Crash(Action operation)
        {
            try{operation();}
            catch(EndOfStreamException){return;}
            throw new Exception("没有触发中断");
        }
        private void Interrupt(string point,string input)
        {
            Crash(()=>Tx(step=>{if(step==point)throw new EndOfStreamException();}).Attempt(input,false));
        }
        private void Scenarios()
        {
            DesktopCases();
            Case("D02 新装、修复、重复卸载拒绝",()=>{
                Fresh();Fresh();RemoveAll();
                Check(Tx().Run(null,true)!=0,"误报卸载");
            });
            foreach(string point in new[]{"prepare","copy","staged","active","published-"+Marker,"published-"+App,
                "link-created","desktop-created","registration-InstallLocation","registration-NoRepair","done"})
                Case("D02 新装中断再进入 "+point,()=>{
                    Interrupt(point,source);
                    Tx().Recover();
                    Complete(point=="done");
                    if(point!="done")Fresh();
                    RemoveAll();
                });
            foreach(string point in new[]{"copy","published-System.Memory.dll","registration-DisplayName"})
                Case("D02 模拟写满或权限拒绝 "+point,()=>{
                    bool fired=false;
                    int code=Tx(step=>{
                        if(!fired && point==step){fired=true;if(point=="copy")throw new IOException("模拟写满");throw new UnauthorizedAccessException();}
                    }).Run(source,false);
                    Check(code==6,"误报成功或未恢复");
                    Complete(false);Fresh();
                });
            Case("D02 权限持续失败，保留恢复记录，下一次恢复",()=>{
                int code=Tx(step=>{if(step=="registration-DisplayName")throw new UnauthorizedAccessException();}).Run(source,false);
                Check(code==8 && Exists(root+".volmica-active.txn"),"恢复未完成却返回成功");
                Tx().Recover();Complete(false);Fresh();
            });
            Case("D02 中断后拒绝另一份同版本载荷",()=>{
                Interrupt("published-"+App,source);
                var changed=new Dictionary<string,string>(build.Manifest);
                changed[App]=Digest(new byte[]{8});
                var another=new Package(build.Version,changed,build.LegacyHashes);
                Check(new Transaction(root,another,system).Run(source,true)==8 && Exists(root+".volmica-active.txn"),"混用另一包");
                Tx().Recover();Complete(false);Fresh();
            });
            Case("D06 入口在登记期间改指，保留用户目标并恢复旧状态",()=>{
                int code=Tx(step=>{
                    if(step=="registration-DisplayName")system.Links[2]=system.MakeLink("outside");
                }).Run(source,false);
                Check(code==6 && system.PointsTo(system.Links[2],"outside"),"覆盖切换期间的用户入口");
                Complete(false);
            });
            Case("D02 拒绝非空目录和便携目录",()=>{
                Directory.CreateDirectory(root);
                File.WriteAllText(At("user"),"untouched");
                Check(Tx().Run(source,false)==6 && File.ReadAllText(At("user"))=="untouched","覆盖用户文件");
                File.WriteAllText(At("portable.mode"),"untouched");
                Check(Tx().Run(source,false)==6 && File.ReadAllText(At("portable.mode"))=="untouched","误装到便携目录");
            });
            Case("D02 拒绝损坏的提取内容",()=>{
                string bad=Path.Combine(home,"corrupt");
                Directory.CreateDirectory(Path.Combine(bad,"ThirdParty"));
                foreach(string n in Payload)File.Copy(Path.Combine(source,n),Path.Combine(bad,n));
                File.AppendAllText(Path.Combine(bad,App),"damaged");
                var tx=Tx();
                Check(tx.Run(bad,false)==6 && tx.Result==Feedback.Payload,"解压不全被接受");
                Complete(false);Fresh();var original=Snapshot();
                Check(Tx().Run(bad,false)==6 && original==Snapshot(),"同版快速修复跳过了来源校验");
                RemoveAll();
            });
            Case("D04 DLL 实际占用，保留入口和登记后重试",()=>{
                Fresh();
                var tx=Tx();
                using(var held=File.Open(At("System.Memory.dll"),FileMode.Open,FileAccess.Read,FileShare.None))
                    Check(tx.Run(null,true)==6 && tx.Result==Feedback.InUse,"锁定误报");
                Complete(true);Check(system.Links.ContainsKey(2),"缺少入口");
                RemoveAll();
            });
            Case("D04 已不存在、用户资料和额外文件",()=>{
                Fresh();
                Directory.CreateDirectory(At("Data"));
                File.WriteAllText(At(@"Data\space.db"),"demo");
                File.WriteAllText(At(@"ThirdParty\extra.txt"),"mine");
                Drop(At("System.Buffers.dll"),build.Manifest["System.Buffers.dll"]);
                RemoveAll();
                Check(File.ReadAllText(At(@"Data\space.db"))=="demo" && File.ReadAllText(At(@"ThirdParty\extra.txt"))=="mine","用户文件丢失");
            });
            Case("D04 同名组件被改写",()=>{
                Fresh();
                File.WriteAllText(At("System.Memory.dll"),"external");
                Check(Tx().Run(null,true)==6 && system.Values.Count==9 && Exists(At(Remove)) &&
                    File.ReadAllText(At("System.Memory.dll"))=="external","误删同名文件");
            });
            foreach(string point in new[]{"retired-"+App,"retired-"+Remove,"link-removed","desktop-removed","registration-UninstallString","done"})
                Case("D04 卸载中断 "+point,()=>{
                    Fresh();Interrupt(point,null);Tx().Recover();
                    Complete(point!="done");
                    if(point!="done")RemoveAll();
                });
            Case("D06 静默新装和未登记自建入口",()=>{
                Fresh(true);Check(system.Links.Count==0 && system.DesktopReads==0,"静默新建或读取桌面");
                system.Links[2]=system.MakeLink(At(App));
                RemoveAll();Check(system.Links.ContainsKey(2),"误删自建入口");
            });
            Case("D06 同名占用",()=>{
                system.Links[2]=system.MakeLink("portable");
                Fresh();RemoveAll();
                Check(system.PointsTo(system.Links[2],"portable"),"改写同名入口");
            });
            Case("D06 用户改指后修复和卸载",()=>{
                Fresh();system.Links[2]=system.MakeLink("portable");
                Fresh();RemoveAll();
                Check(system.PointsTo(system.Links[2],"portable"),"改写用户入口");
            });
            Case("D05 拒绝未知新版、拒绝覆盖登记",()=>{
                Fresh();
                system.Values["DisplayVersion"]="9.9.9";
                Check(Tx().Run(source,false)==6 && Tx().Run(null,false)==6 && system.Values["DisplayVersion"]=="9.9.9","降级覆盖");
            });
            if(baselines=="-"){Console.WriteLine("SKIP legacy installation samples");return;}
            LegacyCases();
        }

        private string DesktopHash()=>File.ReadLines(At(Marker)).Single(x=>x.StartsWith("DesktopHash=",StringComparison.Ordinal)).Substring(12);
        private bool DesktopReady()=>system.Links.TryGetValue(Entries.Desktop,out var data) &&
            system.PointsTo(data,At(App)) && DesktopHash()==Digest(data);

        // RC 1 的标记没有桌面字段。使用本次同版载荷，独立生成旧格式的登记和清单。
        private void SeedPrevious()
        {
            Directory.CreateDirectory(At("ThirdParty"));
            foreach(string name in Payload.Concat(new[]{Remove}))File.Copy(Path.Combine(source,name),At(name));
            system.Values=Entries.Values(root,build.Version);
            system.Links[2]=system.MakeLink(At(App));
            var lines=new List<string>{"[Installation]","Product=YHMX.Volmica.2","Version="+build.Version,"Link=2",
                "LinkHash="+Digest(system.Links[2])};
            foreach(var name in Payload.Concat(new[]{Remove}).OrderBy(n=>n,CI))lines.Add("File."+name+"="+Hash(At(name)));
            Write(At(Marker),Encoding.UTF8.GetBytes(string.Join("\r\n",lines)+"\r\n"));
        }

        private void DesktopCases()
        {
            const int desk=Entries.Desktop;
            Case("D06 默认交互新装、重复修复、卸载两个入口",()=>{
                var tx=Tx();
                Check(tx.Run(source,false)==0 && tx.Result==Feedback.DesktopReady,"未报告桌面就绪");
                Complete(true);
                Check(system.Links.Count==2 && system.Links.ContainsKey(2) && DesktopReady(),"桌面或开始菜单入口缺失");
                Fresh();Fresh(true);
                Check(DesktopReady() && system.DesktopWrites==1,"修复重写或丢失桌面入口");
                RemoveAll();Check(system.Links.Count==0,"受管图标残留");
            });
            Case("D06 取消后记住选择，重新选择后只撤掉桌面入口",()=>{
                Tx().Attempt(source,false,DesktopChoice.Off);
                Fresh();
                Check(system.DesktopReads==0 && DesktopHash()=="" && system.Links.Count==1,"取消失效");
                Tx().Attempt(source,false,DesktopChoice.On);
                Check(DesktopReady(),"重新选择无效");
                var tx=Tx();
                Check(tx.Run(source,false,DesktopChoice.Off)==0 && tx.Result==Feedback.DesktopRemoved,"未移除已选入口");
                Fresh();Check(!system.Links.ContainsKey(desk) && system.Links.ContainsKey(2),"误删开始菜单或未记住取消");
                RemoveAll();
            });
            Case("D06 修复尊重手动删除，可明确重建",()=>{
                Fresh();system.Links.Remove(desk);
                Fresh();Fresh(true);
                Check(DesktopHash()=="" && !system.Links.ContainsKey(desk),"修复强制重建");
                Tx().Attempt(source,false,DesktopChoice.On);
                Check(DesktopReady(),"手动重建失败");RemoveAll();
            });
            Case("D06 静默显式创建和移除，开始菜单保持不变",()=>{
                Tx().Attempt(source,true,DesktopChoice.On);Fresh(true);
                Check(DesktopReady() && system.Links.Count==1,"静默显式开关失效");
                Tx().Attempt(source,true,DesktopChoice.Off);
                Check(system.Links.Count==0 && DesktopHash()=="","静默显式移除失败");RemoveAll();
            });
            foreach(bool same in new[]{true,false})
                Case("D06 用户自建同名桌面保留，同目标 "+same,()=>{
                    var mine=system.MakeLink(same?At(App):"portable");
                    system.Links[desk]=mine;
                    var tx=Tx();
                    Check(tx.Run(source,false)==0 && tx.Result==Feedback.DesktopConflict,"未报告同名冲突");
                    Fresh();Check(DesktopHash()=="","错误认领");RemoveAll();
                    Check(system.Links.Single().Value==mine,"自建入口被替换");
                });
            Case("D06 目标和指纹分别核对，带参数的入口保留",()=>{
                Fresh();
                var mine=system.MakeLink(At(App)+" --data mine");
                string old=DesktopHash();
                system.Links[desk]=mine;
                File.WriteAllText(At(Marker),File.ReadAllText(At(Marker)).Replace("DesktopHash="+old,"DesktopHash="+Digest(mine)));
                Tx().Attempt(source,false,DesktopChoice.Off);
                Check(DesktopHash()=="","带参数仍被认领");RemoveAll();
                Check(system.Links[desk]==mine,"误删带参数入口");
            });
            Case("D06 桌面改指后直接卸载",()=>{
                Fresh();var mine=system.MakeLink("other");system.Links[desk]=mine;
                RemoveAll();Check(system.Links[desk]==mine,"误删改指入口");
            });
            Case("D06 桌面读取被拒时继续安装，不认领",()=>{
                system.DenyRead=true;var tx=Tx();
                Check(tx.Run(source,false)==0 && tx.Result==Feedback.DesktopUnavailable,"未降级或错误报告");
                Complete(true);Check(DesktopHash()=="" && system.Links.Count==1,"不可用桌面被认领");
                RemoveAll();
            });
            Case("D06 写桌面被拒只重试一次，回退后保留程序和开始菜单",()=>{
                system.DenyAdd=true;var tx=Tx();
                Check(tx.Run(source,false)==0 && tx.Result==Feedback.DesktopUnavailable && system.DesktopWrites==1,"写入失败处理不正确");
                Complete(true);Check(DesktopHash()=="" && system.Links.ContainsKey(2),"写失败留下无效归属");RemoveAll();
            });
            Case("D06 拒绝辅助组件生成的异常目标",()=>{
                system.WrongTarget=true;var tx=Tx();
                Check(tx.Run(source,true,DesktopChoice.On)==0 && tx.Result==Feedback.DesktopUnavailable &&
                    system.Links.Count==0 && DesktopHash()=="","接受异常目标");
                RemoveAll();
            });
            Case("D06 已登记桌面临时不可读时保留归属，卸载受阻可重试",()=>{
                Fresh();var original=DesktopHash();
                system.DenyRead=true;var repair=Tx();
                Check(repair.Run(source,false)==0 && repair.Result==Feedback.DesktopUnavailable && DesktopHash()==original,"丢失旧归属");
                var remove=Tx();
                Check(remove.Run(null,true)==6 && remove.Result==Feedback.DesktopBusy,"误报已清理桌面");
                Complete(true);system.DenyRead=false;RemoveAll();Check(system.Links.Count==0,"未能重试");
            });
            Case("D06 删除受管桌面被拒，恢复程序与登记再重试",()=>{
                Fresh();var original=Snapshot();system.DenyRemoval=true;var tx=Tx();
                Check(tx.Run(null,true)==6 && tx.Result==Feedback.DesktopBusy && original==Snapshot(),"删除受阻未恢复");
                Complete(true);system.DenyRemoval=false;RemoveAll();
            });
            Case("D06 准备期间出现完全相同的自建桌面入口",()=>{
                var mine=system.MakeLink(At(App));
                var tx=Tx(step=>{if(step=="active")system.Links[desk]=mine;});
                Check(tx.Run(source,false)==0 && tx.Result==Feedback.DesktopConflict && DesktopHash()=="","误认领同名入口");
                RemoveAll();Check(system.Links[desk]==mine,"删除同名入口");
            });
            Case("D06 登记期间用户改指，回退保留桌面改动",()=>{
                var mine=system.MakeLink("mine");
                var tx=Tx(step=>{if(step=="registration-NoRepair")system.Links[desk]=mine;});
                Check(tx.Run(source,false)==6 && system.Links[desk]==mine,"登记失败时误删用户目标");
                Complete(false);
            });
            Case("D06 显式取消桌面后中断，恢复所有入口",()=>{
                Fresh();string old=Snapshot();
                Crash(()=>Tx(s=>{if(s=="desktop-removed")throw new EndOfStreamException();}).Attempt(source,false,DesktopChoice.Off));
                Tx().Recover();Check(old==Snapshot() && DesktopReady(),"恢复受管入口失败");RemoveAll();
            });
            foreach(bool silent in new[]{false,true})
                Case("D06 兼容第 2 版安装标记，静默 "+silent,()=>{
                    SeedPrevious();Fresh(silent);
                    Check(DesktopReady()==!silent && system.Links.ContainsKey(2),"RC 1 转换失败");RemoveAll();
                });
            Case("D06 第 2 版标记迁移中断后还原标记、卸载器与入口",()=>{
                SeedPrevious();string old=Snapshot();Interrupt("desktop-created",source);
                Tx().Recover();Check(old==Snapshot(),"未恢复 RC 1");Fresh();RemoveAll();
            });
            Case("D05 旧协议中断记录保留给原包",()=>{
                Interrupt("active",source);
                string file=root+".volmica-active.txn";
                var p=Plan.Decode(File.ReadAllBytes(file),root);
                p.Build=Package.Combined(build.Manifest);
                File.WriteAllBytes(file,p.Encode());
                Check(Tx().Run(source,false)==8 && Exists(file),"错误接手旧事务");
                p.Build=build.BuildId;File.WriteAllBytes(file,p.Encode());
                Tx().Recover();Complete(false);
            });
            Case("D06 拒绝损坏的桌面指纹",()=>{
                Fresh();File.WriteAllText(At(Marker),File.ReadAllText(At(Marker)).Replace("DesktopHash="+DesktopHash(),"DesktopHash=bad"));
                var old=Snapshot();
                Check(Tx().Run(null,true)==6 && old==Snapshot(),"无效桌面指纹未阻断");
            });
            Case("D02 同版无变化不写入，仅改快捷方式不替换程序文件",()=>{
                Fresh();var old=Snapshot();
                var steps=new List<string>();
                Tx(steps.Add).Attempt(source,false);
                Check(steps.Count==0 && old==Snapshot(),"无变化时仍重写");
                Tx(steps.Add).Attempt(source,false,DesktopChoice.Off);
                Check(steps.Contains("desktop-removed") && !steps.Contains("copy") &&
                    !Payload.Any(name=>steps.Contains("retired-"+name) || steps.Contains("published-"+name)),"桌面选择触发全量重装");
                Complete(true);RemoveAll();
            });
            Case("D02 缺失组件仍完整修复，保留未改动的桌面图标",()=>{
                Fresh();
                Drop(At("System.Buffers.dll"),build.Manifest["System.Buffers.dll"]);
                var steps=new List<string>();
                Tx(steps.Add).Attempt(source,false);
                Complete(true);
                Check(steps.Contains("published-"+App) && steps.Contains("published-System.Buffers.dll") &&
                    DesktopReady() && system.DesktopWrites==1,"缺失文件未修复或重写入口");
                RemoveAll();
            });
            Case("D06 已有桌面入口在修复期间改指，完成时不误报可用",()=>{
                Fresh();var mine=system.MakeLink("outside");
                Drop(At("System.Memory.dll"),build.Manifest["System.Memory.dll"]);
                var tx=Tx(s=>{if(s=="active")system.Links[desk]=mine;});
                Check(tx.Run(source,false)==0 && tx.Result==Feedback.DesktopConflict,"改指后误报就绪");
                Complete(true);RemoveAll();Check(system.Links[desk]==mine,"撤掉了用户入口");
            });
            Case("D06 失败后再次运行遇到登记错误，禁止误报成功",()=>{
                system.DenyAdd=true;
                int tried=0;
                int code=Tx(s=>{
                    if(s=="active")tried++;
                    if(tried==2 && s=="registration-NoRepair"){tried++;throw new IOException();}
                }).Run(source,false);
                Check(code==6 && tried==3 && system.Links.Count==0,"重试次数或退出码错误");
                Complete(false);
            });
            Case("D06 被修改的恢复记录不能写入外部目标",()=>{
                Fresh();Interrupt("desktop-removed",null);
                string file=root+".volmica-active.txn";
                var original=File.ReadAllBytes(file);
                var p=Plan.Decode(original,root);
                p.Links.Single(e=>e.Slot==desk).Before=Convert.ToBase64String(system.MakeLink("outside"));
                File.WriteAllBytes(file,p.Encode());
                Check(Tx().Run(null,true)==8 && Exists(file) && !system.Links.ContainsKey(desk),"写入了未核实的入口");
                File.WriteAllBytes(file,original);Tx().Recover();Complete(true);
                Check(DesktopReady(),"未恢复原桌面");RemoveAll();
            });
            Case("D02 上次提交后中断，报告已清理而非重复变更",()=>{
                Interrupt("done",source);var tx=Tx();
                Check(tx.Run(source,false,DesktopChoice.Off)==0 && tx.Result==Feedback.Resumed &&
                    DesktopReady() && system.DesktopWrites==1,"恢复时误用新选项");
                Complete(true);RemoveAll();
            });
            Case("D05 仅自称 RC 1 但载荷不同，禁止冒充旧版覆盖",()=>{
                SeedPrevious();
                system.Values=Entries.Values(root,"1.3.0");
                File.WriteAllText(At(Marker),File.ReadAllText(At(Marker)).Replace("Version="+build.Version,"Version=1.3.0"));
                var before=Snapshot();var tx=Tx();
                Check(tx.Run(source,false)==6 && tx.Result==Feedback.Version && before==Snapshot(),"借版本号绕过载荷检查");
            });
            Case("D05 RC 2 同号非公开载荷不能升级或跨包卸载",()=>{
                Fresh();
                system.Values=Entries.Values(root,"1.3.0-rc.2");
                var marker=At(Marker);
                File.WriteAllText(marker,File.ReadAllText(marker).Replace("Version="+build.Version,"Version=1.3.0-rc.2"));
                var before=Snapshot();
                foreach(var input in new[]{source,null})
                {
                    var tx=Tx();
                    Check(tx.Run(input,false)==6 && tx.Result==Feedback.Version && before==Snapshot(),"误认同号测试包");
                }
            });
            Case("D02 空间和目录预检给出明确原因",()=>{
                Transaction.CheckSpace(1024,1024);
                try{Transaction.CheckSpace(1023,1024);throw new Exception("空间不足未阻断");}
                catch(Blocked e){Check(e.Reason==Feedback.Space,"余量错误未分类");}
                Directory.CreateDirectory(root);
                File.WriteAllText(At("portable.mode"),"mine");
                var tx=Tx();
                Check(tx.Run(source,false)==6 && tx.Result==Feedback.Folder && system.DesktopReads==0,"目录未提前阻断");
            });
        }

        private void LegacyCases()
        {
            foreach(string version in build.LegacyHashes.Keys)
                Case("D05 旧版切换、卸载、恢复原版本清单 "+version,()=>{
                    int slot=version.Contains("preview")?2:1;
                    Seed(version,slot);
                    var original=Snapshot();
                    Tx().Attempt(source,false);
                    Complete(true);
                    Check(system.Links.Count==2 && system.PointsTo(system.Links[2],At(App)) && DesktopReady(),"新入口异常");
                    RemoveAll();Check(system.Links.Count==0,"卸载未清理");
                    Seed(version,slot);
                    Check(original==Snapshot(),"恢复旧程序/入口/登记不符");
                });
            foreach(string point in new[]{"retired-"+OldApp,"retired-System.Memory.dll","retired-"+Marker,"published-"+Marker,
                "published-Volmica.exe.config","published-"+App,"link-created","link-removed","desktop-created","registration-DisplayVersion","registration-UninstallString","done"})
                Case("D03 升级中断 "+point,()=>{
                    Seed("1.2.0",1);
                    File.WriteAllText(At("extra.txt"),"user");
                    string before=Snapshot();
                    Interrupt(point,source);
                    Tx().Recover();
                    if(point=="done")Complete(true);
                    else Check(before==Snapshot(),"恢复旧版失败");
                    Check(File.ReadAllText(At("extra.txt"))=="user","用户资料被覆盖");
                });
            Case("D03 实锁 DLL、部分登记失败、恢复再次中断",()=>{
                Seed("1.2.0",1);
                string original=Snapshot();
                using(var held=File.Open(At("System.Buffers.dll"),FileMode.Open,FileAccess.Read,FileShare.None))
                    Check(Tx().Run(source,false)==6,"锁定误报成功");
                Check(Snapshot()==original,"锁定后改变旧版");
                Check(Tx(x=>{if(x=="registration-InstallLocation" || x=="registration-DisplayIcon")throw new UnauthorizedAccessException();}).Run(source,false)!=0,"登记失败误报");
                Tx().Recover();
                Check(Snapshot()==original,"登记未回退");
                Interrupt("published-"+App,source);
                Crash(()=>Tx(x=>{if(x=="undo-old")throw new EndOfStreamException();}).Recover());
                Tx().Recover();Check(Snapshot()==original,"二次恢复失败");
            });
            Case("D05 旧安装被改写和混装拒绝",()=>{
                Seed("1.2.0",1);
                File.AppendAllText(At("使用说明.html"),"edited");
                string prior=Snapshot();
                Check(Tx().Run(source,true)==6 && prior==Snapshot(),"覆盖被改写的旧文件");
            });
            Case("D03 旧 DLL 撤下前发生占用",()=>{
                Seed("1.2.0",1);
                string original=Snapshot();
                FileStream held=null;
                try
                {
                    int code=Tx(step=>{
                        if(step=="retired-"+OldApp)held=File.Open(At("System.Memory.dll"),FileMode.Open,FileAccess.Read,FileShare.None);
                    }).Run(source,false);
                    Check(code!=0,"切换中锁定误报");
                }
                finally{held?.Dispose();}
                Tx().Recover();
                Check(original==Snapshot(),"切换中锁定后未恢复原版");
            });
            Case("D06 旧入口改指、静默升级",()=>{
                Seed("1.2.0",1);system.Links[1]=system.MakeLink("portable");
                Fresh(true);RemoveAll();
                Check(system.Links.Count==1 && system.PointsTo(system.Links[1],"portable"),"改指被覆盖");
            });
            Case("D06 新名被占，旧入口就地升级",()=>{
                Seed("1.2.0",1);system.Links[2]=system.MakeLink("mine");
                Fresh();Check(system.PointsTo(system.Links[1],At(App)),"旧入口未更新");
                RemoveAll();Check(system.Links.Count==1 && system.PointsTo(system.Links[2],"mine"),"新名被改写");
            });
        }
        private string Snapshot()
        {
            return string.Join(";",Directory.GetFiles(root,"*",SearchOption.AllDirectories).OrderBy(x=>x).Select(x=>x+Hash(x)))+";"+
                string.Join(";",system.Values.OrderBy(x=>x.Key))+";"+string.Join(";",system.Links.OrderBy(x=>x.Key).Select(x=>x.Key+Digest(x.Value)));
        }
    }
}
