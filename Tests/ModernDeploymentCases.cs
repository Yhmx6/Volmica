using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using static Volmica.Deployment.Files;

namespace Volmica.Deployment
{
    // 从安装包解出的 content 与编译时清单逐项对照。只使用模拟登记和快捷方式。
    internal sealed partial class DeploymentCases
    {
        private DeploymentCases(string folder,string content,string baselineRoot,Package package)
        {
            home=folder;
            source=content;
            baselines=baselineRoot;
            build=package;
        }

        internal static int RunModern(string[] args)
        {
            string Read(string name)=>File.ReadAllText(Path.Combine(args[2],name),Encoding.UTF8).Trim();
            bool local=File.Exists(Path.Combine(args[2],"local.txt"));
            var package=new Package(Read("version.txt"),ReadMap(Read("payload.txt")),
                ReadMap(File.ReadAllText(args[4])),local?Read("local.txt"):null);
            string dir=Path.Combine(Environment.CurrentDirectory,"modern-"+Guid.NewGuid().ToString("N"));
            Parents(dir);
            Check(!Exists(dir) && package.Manifest.ContainsKey("Volmica.dll") &&
                !Exists(Path.Combine(args[1],"portable.mode")),"需要新的测试位置与已解包的安装文件");
            Directory.CreateDirectory(dir);
            var cases=new DeploymentCases(dir,args[1],args[3],package);
            cases.ModernScenarios(local);
            Console.WriteLine("PASS="+cases.count+" FAIL=0 NTFS, simulated registration and shortcuts");
            return 0;
        }

        private void PriorFramework(string variant)
        {
            const string version="1.3.0-rc.3";
            Directory.CreateDirectory(At("ThirdParty"));
            foreach(var n in Payload.Concat(new[]{Remove}))
                File.Copy(Path.Combine(baselines,variant,n),At(n));
            system.Values=Entries.Values(root,version);
            system.Links[2]=system.MakeLink(At(App));
            system.Links[Entries.Desktop]=system.MakeLink(At(App));
            string link=Digest(system.Links[2]);
            var lines=new List<string>{"[Installation]","Product="+Product,"Version="+version,
                "Link=2","LinkHash="+link,"DesktopHash="+link};
            foreach(string n in Payload.Concat(new[]{Remove}).OrderBy(n=>n,CI))
                lines.Add("File."+n+"="+Hash(At(n)));
            Write(At(Marker),Encoding.UTF8.GetBytes(string.Join("\r\n",lines)+"\r\n"));
        }
        private void ModernScenarios(bool local)
        {
            void Valid()
            {
                Complete(true);
                Check(File.ReadAllText(At(Marker)).Contains("Product="+ModernProduct+"\r\n"),"新版安装标记");
                Check(!Exists(At("portable.mode")) && !Exists(At(App+".config")),"混入旧版配置或便携标记");
            }
            void Install()
            {
                Tx().Attempt(source,false);
                Valid();
            }
            Case("N01 只接受嵌入清单，拒绝越界、重复与混装",()=>{
                foreach(string n in new[]{@"..\app.dll",@"zh-Hans\..\app.dll",@"Data\file.dll","portable.mode",
                    @"C:\app.dll",@"ThirdParty\\x.txt","extra.exe",@"ja\file.dll","test:stream.dll"})
                    Check(!ImageName(n),"非法清单项");
                var invalid=new Dictionary<string,string>(build.Manifest){{"VOLMICA.DLL",build.Manifest["Volmica.dll"]}};
                try{_ = new Package(build.Version,invalid,build.LegacyHashes);throw new Exception("同名文件未拒绝");}
                catch(InvalidDataException){}
                var p=new Plan{DirectoryName=root,Token=Guid.NewGuid().ToString("N"),CreatedFolders=new[]{@"..\other"}};
                try{Plan.Decode(p.Encode(),root,build.Permitted);throw new Exception("越界恢复未拒绝");}
                catch(InvalidDataException){}
                Directory.CreateDirectory(root);
                File.WriteAllText(At("portable.mode"),"sample");
                var before=Snapshot();
                Check(Tx().Run(source,true)==6 && before==Snapshot(),"便携目录被修改");
            });
            Case("N02 新装、重复修复、模拟用户文件、缺件补回、卸载",()=>{
                Install();
                int count=0;
                Tx(_=>count++).Attempt(source,true);
                Check(count==0,"重复安装改写文件");
                var language=build.Manifest.Keys.First(n=>n.StartsWith(@"zh-Hans\",StringComparison.Ordinal));
                Drop(At(language),build.Manifest[language]);
                Install();
                var user=At(@"zh-Hans\sample.txt");
                File.WriteAllText(user,"keep");
                File.WriteAllText(At("extra.dat"),"detached");
                RemoveAll();
                Check(File.ReadAllText(user)=="keep" && File.ReadAllText(At("extra.dat"))=="detached",
                    "额外文件被改动");
                Check(!Directory.Exists(At("ThirdParty")) && !Directory.Exists(At("ja")),"空目录未回收");
                Check(Tx().Run(null,true)==6,"重复卸载应拒绝");
            });
            Case("N10 同号现代安装拒绝另一套自洽的载荷，保留原有安装和入口",()=>{
                Install();
                var marker=File.ReadAllLines(At(Marker));
                const string key="File.Volmica.dll=";
                int slot=Array.FindIndex(marker,x=>x.StartsWith(key,StringComparison.Ordinal));
                Check(slot>=0,"缺少主程序集清单");
                File.WriteAllText(At("Volmica.dll"),"different local build");
                marker[slot]=key+Hash(At("Volmica.dll"));
                File.WriteAllLines(At(Marker),marker,new UTF8Encoding(false));
                var saved=Snapshot();
                Check(Tx().Run(source,true)==6 && Snapshot()==saved,"误接管了同号现代安装");
                Check(Tx().Run(null,true)==6 && Snapshot()==saved,"误卸载了同号现代安装");
            });
            Case("N09 独占冲突重试，拒绝替换内容和持续锁定",()=>{
                string sample=Path.Combine(home,"held-"+Guid.NewGuid().ToString("N"));
                // 创建时直接独占，避免写完再打开的间隙被其他读者占用。测试的冲突只来自持有的句柄。
                var original=Encoding.UTF8.GetBytes("sample");
                string digest=Digest(original);
                using(var held=File.Open(sample,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    held.Write(original,0,original.Length);
                    held.Flush();
                    var release=System.Threading.Tasks.Task.Run(()=>{System.Threading.Thread.Sleep(90);held.Dispose();});
                    Drop(sample,digest);
                    release.GetAwaiter().GetResult();
                }
                Check(!Exists(sample),"短期冲突未恢复");
                using(var held=File.Open(sample,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    var changed=Encoding.UTF8.GetBytes("different");
                    held.Write(changed,0,changed.Length);
                    held.Flush();
                    try{Drop(sample,digest);throw new Exception("误删锁定文件");}
                    catch(System.ComponentModel.Win32Exception e)when(e.NativeErrorCode==32){}
                }
                try{Drop(sample,digest);throw new Exception("误删变更文件");}
                catch(InvalidDataException){}
                Check(File.ReadAllText(sample)=="different","原件改变");
                Drop(sample,Hash(sample));
            });
            Case("N03 写入中断、已提交清理中断、卸载中断",()=>{
                Interrupt("copy",source);
                Tx().Recover();
                Complete(false);
                Check(!Exists(root),"暂存中断污染目标目录");
                Interrupt("done",source);
                var finish=Tx();
                finish.Attempt(source,true);
                Check(finish.Result==Feedback.Resumed,"已提交重复写入");
                Valid();
                var before=Snapshot();
                Interrupt("retired-coreclr.dll",null);
                Tx().Recover();
                Check(before==Snapshot(),"中断卸载未还原");
                RemoveAll();
                Check(!Directory.Exists(root),"卸载残留空目录");
            });
            Case("N04 升级 1.2.0 及重命名入口",()=>{
                Seed("1.2.0",1);
                Install();
                Check(system.Links.Values.All(x=>system.PointsTo(x,At(App))),"旧入口目标未更新");
                RemoveAll();
            });
            Case("N05 RC3 升级时被占用、同号文件变化、程序集发布中断与原样恢复",()=>{
                PriorFramework("1.3.0-rc.3");
                string original=Snapshot();
                using(var held=File.Open(At(App),FileMode.Open,FileAccess.Read,FileShare.None))
                    Check(Tx().Run(source,false)==6,"未阻止占用中的升级");
                Check(Snapshot()==original,"占用后现场变化");
                var bytes=File.ReadAllBytes(At("使用说明.html"));
                File.WriteAllText(At("使用说明.html"),"user");
                string altered=Snapshot();
                Check(Tx().Run(source,false)==6 && altered==Snapshot(),"用户改动被覆盖");
                File.WriteAllBytes(At("使用说明.html"),bytes);
                Interrupt("published-Volmica.dll",source);
                Tx().Recover();
                Check(original==Snapshot(),"升级回滚不一致");
                Check(!Exists(At("zh-Hans")) && !Exists(At(@"ThirdParty\Rust")),"回滚残留新版目录");
                Install();
                Check(DesktopReady(),"原快捷方式丢失");
                RemoveAll();
            });
            Case("N06 拒绝旧目录里额外同名运行时，保留未受管的语言目录",()=>{
                PriorFramework("1.3.0-rc.3");
                Directory.CreateDirectory(At("ja"));
                File.WriteAllText(At("coreclr.dll"),"unowned");
                string before=Snapshot();
                Check(Tx().Run(source,true)==6 && before==Snapshot(),"接管了外来文件");
                Drop(At("coreclr.dll"),Digest(Encoding.UTF8.GetBytes("unowned")));
                Install();
                RemoveAll();
                Check(Directory.Exists(At("ja")),"误删原有语言目录");
            });
            if(local)Case("N07 本机独立核对的同号旧版，通用包拒绝，配对构建接续",()=>{
                PriorFramework("local");
                string prior=Snapshot();
                var other=new Package(build.Version,build.Manifest,build.LegacyHashes);
                Check(new Transaction(root,other,system).Run(source,true)==6 && Snapshot()==prior,"误认旧版");
                Install();
                RemoveAll();
            });
            if(!local)Case("N07 通用包拒绝同版本号的非发行载荷",()=>{
                PriorFramework("1.3.0-rc.3");
                File.WriteAllText(At("使用说明.html"),"different build");
                string field="File.使用说明.html=";
                var marker=File.ReadAllLines(At(Marker));
                int i=Array.FindIndex(marker,x=>x.StartsWith(field,StringComparison.Ordinal));
                Check(i>=0,"找不到原载荷条目");
                marker[i]=field+Hash(At("使用说明.html"));
                File.WriteAllLines(At(Marker),marker,new UTF8Encoding(false));
                var before=Snapshot();
                Check(Tx().Run(source,true)==6 && Snapshot()==before,"通用包误接管未发布的同号安装");
            });
            Case("N08 新版卸载后按旧版清单装回并逐项核对",()=>{
                Install();
                string oldSource=Path.Combine(baselines,local?"local":"1.3.0-rc.3");
                var priorFiles=Payload.ToDictionary(k=>k,k=>Hash(Path.Combine(oldSource,k)));
                var oldPackage=new Package("1.3.0-rc.3",priorFiles,build.LegacyHashes);
                var older=new Transaction(root,oldPackage,system);
                Check(older.Run(oldSource,true)==6,"允许了反向覆盖");
                Valid();
                RemoveAll();
                older.Attempt(oldSource,false);
                Check(Same(system.Values,Entries.Values(root,oldPackage.Version)) &&
                    priorFiles.All(x=>Hash(At(x.Key))==x.Value) && !Exists(At("coreclr.dll")) &&
                    !Exists(At("volmica_kernel.dll")) && !Exists(At("Volmica.dll")),"旧版回退出现混装");
                older.Attempt(null,true);
                Check(!Exists(root) && system.Values.Count==0,"回退演练未结束");
            });
        }
    }
}
