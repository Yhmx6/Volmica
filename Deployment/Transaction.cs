using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static Volmica.Deployment.Files;

namespace Volmica.Deployment
{
    // 日志状态由同一目录内的改名决定，未提交一律恢复旧版。没有日志就没有权限碰暂存目录。
    internal sealed class Transaction
    {
        private readonly Package package;
        private readonly string root,prefix;
        private readonly Entries entries;
        private readonly Action<string> signal;
        internal Transaction(string folder,Package build,IEntries system,Action<string> checkpoint=null)
        {
            root=Target(folder);
            package=build;
            prefix=root+".volmica-";
            entries=new Entries(root,system);
            signal=checkpoint??(_=>{});
        }
        private string Area(Plan plan)=>prefix+plan.Token;
        private string Journal(string phase)=>prefix+phase+".txn";
        private void Phase(string from,string to)
        {
            File.Move(Journal(from),Journal(to));
            signal(to);
        }
        private static IEnumerable<string> Order(Dictionary<string,string> map,bool incoming)
        {
            int Rank(string name)=>name==App || name==OldApp?0:name==Marker?3:name==Remove || name==OldRemove?2:1;
            return map.Keys.OrderBy(x=>incoming?-Rank(x):Rank(x)).ThenBy(x=>x,CI);
        }
        private static void Verify(string dir,Dictionary<string,string> expected,Dictionary<string,string> removed)
        {
            foreach(var pair in expected)
                Check(Hash(Path.Combine(dir,pair.Key))==pair.Value,"程序文件核对失败");
            foreach(var name in removed.Keys.Except(expected.Keys))
                Check(!Exists(Path.Combine(dir,name)),"检测到未移除的旧文件");
        }
        private static void Empty(string path)
        {
            Parents(path);
            if(Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())Directory.Delete(path,false);
        }
        private void Clean(Plan p,string phase)
        {
            string area=Area(p);
            Parents(area);
            foreach(string group in new[]{"new","old"})
            {
                var files=group=="new"?p.After:p.Before;
                string dir=Path.Combine(area,group);
                Parents(dir);
                foreach(var pair in files)
                {
                    string file=Path.Combine(dir,pair.Key);
                    // prepare 阶段尚未触及安装目录，new 内只可能是新建的暂存副本（可能没写完）。
                    if(group=="new" && phase=="prepare")
                    {
                        string actual=Hash(file);
                        if(actual!=null)Drop(file,actual);
                    }
                    else Drop(file,pair.Value);
                }
                Empty(Path.Combine(dir,"ThirdParty"));
                Empty(dir);
            }
            Empty(area);
            Check(!Exists(area),"暂存中有其他文件，保留现场");
            if(phase=="done" && p.After.Count==0 || phase!="done" && !p.HadNotices)Empty(Path.Combine(root,"ThirdParty"));
            if(phase=="done" && p.After.Count==0 || phase!="done" && !p.Existed)Empty(root);
            string journal=Journal(phase);
            Drop(journal,Digest(p.Encode()));
        }
        private void Undo(Plan p)
        {
            string old=Path.Combine(Area(p),"old"),staged=Path.Combine(Area(p),"new");
            foreach(string name in Order(p.After,false))
            {
                string from=Path.Combine(root,name),to=Path.Combine(staged,name);
                if(Exists(to) || !Exists(from))continue;
                if(p.Before.ContainsKey(name) && !Exists(Path.Combine(old,name)))continue;
                Move(from,to,p.After[name]);
                signal("undo-new");
            }
            foreach(string name in Order(p.Before,true))
            {
                string from=Path.Combine(old,name);
                if(Exists(from))Move(from,Path.Combine(root,name),p.Before[name]);
                signal("undo-old");
            }
            Verify(root,p.Before,p.After);
            entries.Apply(p,true,signal);
            Phase("active","restored");
        }
        // 返回已完成但上一次清理未结束的操作类型。相同请求不再执行第二遍。
        internal string Recover()
        {
            var phases=new[]{"prepare","active","restored","done"}.Where(x=>Exists(Journal(x))).ToArray();
            if(phases.Length==0)return null;
            Check(phases.Length==1,"存在多个待核对记录");
            string phase=phases[0],file=Journal(phase);
            Check(new FileInfo(file).Length<=2097152,"恢复记录过大");
            var p=Plan.Decode(File.ReadAllBytes(file),root);
            Check(p.Build==Package.Combined(package.Manifest),"需要与中断前相同的安装包");
            Check(Digest(p.Encode())==Hash(file),"恢复记录已更改");
            if(phase=="active"){Undo(p);phase="restored";}
            if(phase=="done")
            {
                Verify(root,p.After,p.Before);
                Check(Same(entries.Read(),p.Next),"已提交的登记发生变化");
            }
            Clean(p,phase);
            return phase=="done"?(p.After.Count==0?"remove":"install"):null;
        }
        internal void Attempt(string source,bool silent)
        {
            string command=source==null?"remove":"install";
            if(Recover()==command)return;
            var (p,marker)=package.Prepare(root,entries,source,silent);
            string area=Area(p),old=Path.Combine(area,"old"),stage=Path.Combine(area,"new");
            Check(!Exists(area),"暂存位置已存在");
            Directory.CreateDirectory(Path.GetDirectoryName(root));
            string draft=area+".tmp";
            byte[] record=p.Encode();
            Write(draft,record);
            try{Move(draft,Journal("prepare"),Digest(record));}
            finally{if(Exists(draft))Drop(draft,Digest(record));}
            signal("prepare");
            Directory.CreateDirectory(Path.Combine(stage,"ThirdParty"));
            Directory.CreateDirectory(Path.Combine(old,"ThirdParty"));
            Parents(stage);
            Parents(old);
            foreach(var pair in p.After)
            {
                string file=Path.Combine(stage,pair.Key);
                if(pair.Key==Marker)Write(file,marker);
                else
                {
                    using var input=File.OpenRead(Path.Combine(source,pair.Key));
                    using var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                    byte[] buffer=new byte[131072];
                    int n;
                    while((n=input.Read(buffer,0,buffer.Length))>0)
                    {
                        output.Write(buffer,0,n);
                        signal("copy");
                    }
                    output.Flush(true);
                }
                Check(Hash(file)==pair.Value,"暂存内容与清单不符");
                signal("staged");
            }
            Verify(stage,p.After,new Dictionary<string,string>());
            Check(Same(entries.Read(),p.Prior),"切换前登记发生变化");
            Verify(root,p.Before,p.After);
            Phase("prepare","active");
            if(source!=null)Directory.CreateDirectory(Path.Combine(root,"ThirdParty"));
            // 先撤下可执行文件，备齐旧文件后才投放新版，主程序最后就位。
            foreach(string name in Order(p.Before,false))
            {
                Move(Path.Combine(root,name),Path.Combine(old,name),p.Before[name]);
                signal("retired-"+name);
            }
            foreach(string name in Order(p.After,true))
            {
                Move(Path.Combine(stage,name),Path.Combine(root,name),p.After[name]);
                signal("published-"+name);
            }
            Verify(root,p.After,p.Before);
            entries.Apply(p,false,signal);
            Verify(root,p.After,p.Before);
            entries.Verify(p);
            Phase("active","done");
            Clean(p,"done");
        }
        internal int Run(string source,bool silent)
        {
            try{Attempt(source,silent);return 0;}
            catch
            {
                try
                {
                    string completed=Recover();
                    return completed==(source==null?"remove":"install")?0:6;
                }
                catch{return 8;} // 未知状态，原安装程序仍是恢复入口。
            }
        }
    }
}
