using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using static Volmica.Deployment.Files;

namespace Volmica.Deployment
{
    // 从静态解包的副本读取字节。测试进程没有 WindowsEntries 类型，不会写注册表或真实快捷方式。
    internal sealed class DeploymentCases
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
            public byte[] ReadLink(int slot)=>Links.TryGetValue(slot,out var bytes)?bytes:null;
            public bool PointsTo(byte[] data,string target)=>Encoding.UTF8.GetString(data)==target;
            public byte[] MakeLink(string target)=>Encoding.UTF8.GetBytes(target);
            public void RemoveLink(int slot,string expected){Check(Digest(Links[slot])==expected,"入口变化");Links.Remove(slot);}
            public void AddLink(int slot,byte[] data)=>Links.Add(slot,data);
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
            Case("D02 新装、修复、重复卸载拒绝",()=>{
                Fresh();Fresh();RemoveAll();
                Check(Tx().Run(null,true)!=0,"误报卸载");
            });
            foreach(string point in new[]{"prepare","copy","staged","active","published-"+Marker,"published-"+App,
                "link-created","registration-InstallLocation","registration-NoRepair","done"})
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
                Check(Tx().Run(bad,false)==6,"解压不全被接受");
                Complete(false);
            });
            Case("D04 DLL 实际占用，保留入口和登记后重试",()=>{
                Fresh();
                using(var held=File.Open(At("System.Memory.dll"),FileMode.Open,FileAccess.Read,FileShare.None))
                    Check(Tx().Run(null,true)==6,"锁定误报");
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
            foreach(string point in new[]{"retired-"+App,"retired-"+Remove,"link-removed","registration-UninstallString","done"})
                Case("D04 卸载中断 "+point,()=>{
                    Fresh();Interrupt(point,null);Tx().Recover();
                    Complete(point!="done");
                    if(point!="done")RemoveAll();
                });
            Case("D06 静默新装和未登记自建入口",()=>{
                Fresh(true);Check(system.Links.Count==0,"静默新建");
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

        private void LegacyCases()
        {
            foreach(string version in build.LegacyHashes.Keys)
                Case("D05 旧版切换、卸载、恢复原版本清单 "+version,()=>{
                    int slot=version.Contains("preview")?2:1;
                    Seed(version,slot);
                    var original=Snapshot();
                    Tx().Attempt(source,false);
                    Complete(true);
                    Check(system.Links.Count==1 && system.PointsTo(system.Links[2],At(App)),"新入口异常");
                    RemoveAll();Check(system.Links.Count==0,"卸载未清理");
                    Seed(version,slot);
                    Check(original==Snapshot(),"恢复旧程序/入口/登记不符");
                });
            foreach(string point in new[]{"retired-"+OldApp,"retired-System.Memory.dll","retired-"+Marker,"published-"+Marker,
                "published-Volmica.exe.config","published-"+App,"link-created","link-removed","registration-DisplayVersion","registration-UninstallString","done"})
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
