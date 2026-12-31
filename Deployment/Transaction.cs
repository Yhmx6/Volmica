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
        internal Feedback Result {get;private set;}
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
        private static void CreateFolders(string path,IEnumerable<string> keys)
        {
            Parents(path);
            Directory.CreateDirectory(path);
            Parents(path);
            foreach(string name in Folders(keys))
            {
                string folder=Path.Combine(path,name);
                Parents(folder);
                Directory.CreateDirectory(folder);
                Parents(folder);
            }
        }
        private void Clean(Plan p,string phase)
        {
            string area=Area(p);
            Parents(area);
            foreach(string group in new[]{"new","old"})
            {
                var files=p.Changes(group=="new");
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
                foreach(string name in Folders(files.Keys).Reverse())Empty(Path.Combine(dir,name));
                Empty(dir);
            }
            Empty(area);
            Check(!Exists(area),"暂存中有其他文件，保留现场");
            var discard=phase!="done"?p.CreatedFolders:p.After.Count==0?p.RemovedFolders:Array.Empty<string>();
            foreach(string name in discard.OrderByDescending(n=>n.Length))Empty(Path.Combine(root,name));
            if(phase=="done" && p.After.Count==0 || phase!="done" && !p.Existed)Empty(root);
            string journal=Journal(phase);
            Drop(journal,Digest(p.Encode()));
        }
        private void Undo(Plan p)
        {
            string old=Path.Combine(Area(p),"old"),staged=Path.Combine(Area(p),"new");
            foreach(string name in Order(p.Changes(true),false))
            {
                string from=Path.Combine(root,name),to=Path.Combine(staged,name);
                if(Exists(to) || !Exists(from))continue;
                if(p.Before.ContainsKey(name) && !Exists(Path.Combine(old,name)))continue;
                Move(from,to,p.After[name]);
                signal("undo-new");
            }
            foreach(string name in Order(p.Changes(false),true))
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
            var p=Plan.Decode(File.ReadAllBytes(file),root,package.Permitted);
            Check(p.Build==package.BuildId,"需要与中断前相同的安装包");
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
        internal void Attempt(string source,bool silent,DesktopChoice desktop=DesktopChoice.Auto)
        {
            string command=source==null?"remove":"install";
            Result=Feedback.Normal;
            if(Recover()==command){Result=Feedback.Resumed;return;}
            var (p,marker)=package.Prepare(root,entries,source,silent,desktop);
            var incoming=p.Changes(true);
            var outgoing=p.Changes(false);
            if(incoming.Count==0 && outgoing.Count==0 && p.Links.Count==0 && Same(p.Prior,p.Next))
            {
                Verify(root,p.After,p.Before);
                entries.Verify(p);
                Result=entries.Result;
                return;
            }
            if(source!=null)
            {
                long needed=incoming.Keys.Sum(n=>n==Marker?marker.Length:new FileInfo(Path.Combine(source,n)).Length);
                CheckSpace(new DriveInfo(Path.GetPathRoot(root)).AvailableFreeSpace,needed);
            }
            string area=Area(p),old=Path.Combine(area,"old"),stage=Path.Combine(area,"new");
            Check(!Exists(area),"暂存位置已存在");
            Directory.CreateDirectory(Path.GetDirectoryName(root));
            string draft=area+".tmp";
            byte[] record=p.Encode();
            Write(draft,record);
            try{Move(draft,Journal("prepare"),Digest(record));}
            finally{if(Exists(draft))Drop(draft,Digest(record));}
            signal("prepare");
            CreateFolders(stage,incoming.Keys);
            CreateFolders(old,outgoing.Keys);
            foreach(var pair in incoming)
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
            Verify(stage,incoming,new Dictionary<string,string>());
            Check(Same(entries.Read(),p.Prior),"切换前登记发生变化");
            Verify(root,p.Before,p.After);
            Phase("prepare","active");
            if(source!=null)CreateFolders(root,incoming.Keys);
            // 需要替换程序时先撤下可执行文件，备齐旧文件后才投放新版，主程序最后就位。
            foreach(string name in Order(outgoing,false))
            {
                Move(Path.Combine(root,name),Path.Combine(old,name),p.Before[name]);
                signal("retired-"+name);
            }
            foreach(string name in Order(incoming,true))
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
            Result=entries.Result;
        }
        internal static void CheckSpace(long available,long needed)=>
            Require(available>=needed,Feedback.Space,"暂存空间不足");

        internal static Feedback Explain(Exception error)
        {
            if(error is Blocked blocked)return blocked.Reason;
            if(error is UnauthorizedAccessException || error is System.Security.SecurityException)return Feedback.Access;
            if(error is PathTooLongException || error is ArgumentException || error is NotSupportedException)return Feedback.Folder;
            if(error is InvalidDataException || error is KeyNotFoundException)return Feedback.Changed;
            int code=error is System.ComponentModel.Win32Exception native?native.NativeErrorCode:error.HResult&65535;
            switch(code)
            {
                case 5:return Feedback.Access;
                case 32:case 33:return Feedback.InUse;
                case 39:case 112:return Feedback.Space;
                default:return Feedback.Normal;
            }
        }

        internal int Run(string source,bool silent,DesktopChoice desktop=DesktopChoice.Auto)
        {
            Feedback skipped=Feedback.Normal;
            while(true)
            {
                try
                {
                    Attempt(source,silent,desktop);
                    if(skipped!=Feedback.Normal && Result==Feedback.Normal)Result=skipped;
                    return 0;
                }
                catch(Exception ex)
                {
                    try
                    {
                        if(Recover()==(source==null?"remove":"install")){Result=Feedback.Resumed;return 0;}
                    }
                    catch{return 8;} // 恢复未完成，不能开始另一轮。
                    // 仅在可选的新图标没有写入且已完全回退时，允许不创建图标再试一次。
                    if(ex is SkipDesktop optional && source!=null && skipped==Feedback.Normal)
                    {
                        skipped=optional.Reason;
                        desktop=DesktopChoice.Keep;
                        continue;
                    }
                    Result=Explain(ex);
                    return 6;
                }
            }
        }
    }
}
