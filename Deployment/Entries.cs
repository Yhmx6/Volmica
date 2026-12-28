using System;
using System.Collections.Generic;
using System.IO;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Linq;
using static Volmica.Deployment.Files;

namespace Volmica.Deployment
{
    internal interface IEntries
    {
        Dictionary<string,string> Registration();
        void ChangeValue(string name,string value);
        void FinishRegistration(bool empty);
        byte[] ReadLink(int slot);
        bool PointsTo(byte[] data,string target);
        byte[] MakeLink(string target);
        void RemoveLink(int slot,string expected);
        void AddLink(int slot,byte[] data);
    }

    internal enum DesktopChoice { Auto, On, Off, Keep }
    internal sealed class SkipDesktop : IOException
    {
        internal readonly Feedback Reason;
        internal SkipDesktop(Feedback reason):base("未写入可选的桌面入口"){Reason=reason;}
    }

    internal sealed class LinkEdit
    {
        public int Slot {get;set;}
        public string Before {get;set;}
        public string After {get;set;}
    }
    internal sealed class Entries
    {
        internal const int Desktop=3;
        private readonly IEntries system;
        private bool desktopNotWritten;
        private string retainedDesktop;
        internal Feedback Result {get;private set;}
        private readonly string root;
        internal Entries(string directory,IEntries entries){system=entries;root=directory;}
        internal static Dictionary<string,string> Values(string folder,string version,bool legacy=false)
        {
            string exe=Path.Combine(folder,legacy?OldApp:App);
            string uninstall="\""+Path.Combine(folder,legacy?OldRemove:Remove)+"\"";
            return new Dictionary<string,string>{
                {"DisplayName",legacy?"Windows 空间管理器":"Volmica"},{"DisplayVersion",version},{"Publisher","YHMX"},
                {"InstallLocation",folder},{"DisplayIcon","\""+exe+"\",0"},{"UninstallString",uninstall},
                {"QuietUninstallString",uninstall+" /S"},{"NoModify","1"},{"NoRepair","1"}
            };
        }

        internal Dictionary<string,string> Read()=>system.Registration();
        private static string Enc(byte[] value)=>value==null?null:Convert.ToBase64String(value);
        private static string Value(Dictionary<string,string> map,string key)=>map.TryGetValue(key,out var s)?s:null;

        // 开始菜单的槽 1 为历史名称，槽 2 为 Volmica。桌面单独核对和登记。
        internal (int Slot,string Hash) Plan(List<LinkEdit> edits,int slot,string previousExe,
            string previousHash,bool silent,bool uninstall)
        {
            byte[] owned=null;
            if(slot!=0)
            {
                byte[] data=system.ReadLink(slot);
                if(data!=null && (previousHash==null || previousHash==Digest(data)) &&
                    system.PointsTo(data,Path.Combine(root,previousExe)))owned=data;
            }
            int next=0;
            if(!uninstall)
            {
                if(owned!=null)next=slot==1 && !silent && system.ReadLink(2)==null?2:slot;
                else if(!silent && slot==0 && system.ReadLink(2)==null)next=2;
            }
            if(next==slot && owned!=null && previousExe==App)return (next,Digest(owned));
            byte[] replacement=next==0?null:system.MakeLink(Path.Combine(root,App));
            if(next!=0)
            {
                Check(replacement!=null && system.PointsTo(replacement,Path.Combine(root,App)),"快捷入口校验失败");
                edits.Add(new LinkEdit{Slot=next,Before=next==slot?Enc(owned):null,After=Enc(replacement)});
            }
            if(owned!=null && next!=slot)edits.Add(new LinkEdit{Slot=slot,Before=Enc(owned)});
            return (next,replacement==null?null:Digest(replacement));
        }

        private static bool LinkError(Exception ex)=>ex is IOException || ex is UnauthorizedAccessException ||
            ex is InvalidDataException || ex is Win32Exception || ex is COMException ||
            ex is System.Security.SecurityException || ex is NotSupportedException || ex is ArgumentException;

        // 未提供过桌面选项的旧包传 null。空串表示已经选择不由安装器管理。
        internal string PlanDesktop(List<LinkEdit> edits,string hash,DesktopChoice choice,bool silent,bool uninstall)
        {
            Result=Feedback.Normal;
            retainedDesktop=null;
            desktopNotWritten=false;
            bool tracked=!string.IsNullOrEmpty(hash);
            bool create=!uninstall && (choice==DesktopChoice.On || choice==DesktopChoice.Auto && hash==null && !silent);
            bool remove=uninstall || choice==DesktopChoice.Off;
            if(!tracked && !create)return null;
            string target=Path.Combine(root,App);
            try
            {
                var data=system.ReadLink(Desktop);
                if(data!=null)
                {
                    // 同名不代表归属。没有我们的指纹时，连目标也不读取。
                    if(!tracked || Digest(data)!=hash || !system.PointsTo(data,target))
                    {
                        Result=Feedback.DesktopConflict;
                        return null;
                    }
                    if(remove)
                    {
                        edits.Add(new LinkEdit{Slot=Desktop,Before=Enc(data)});
                        Result=Feedback.DesktopRemoved;
                        return null;
                    }
                    Result=Feedback.DesktopReady;
                    retainedDesktop=hash;
                    return hash; // 已有有效入口，不重写。
                }
                if(!create)return null; // 用户删掉的图标仅在明确要求时重建。
                var link=system.MakeLink(target);
                Check(link!=null && system.PointsTo(link,target),"桌面快捷方式校验失败");
                edits.Add(new LinkEdit{Slot=Desktop,After=Enc(link)});
                Result=Feedback.DesktopReady;
                return Digest(link);
            }
            catch(Exception ex) when(LinkError(ex))
            {
                Require(!remove,Feedback.DesktopBusy,"无法核对已有桌面快捷方式");
                Result=Feedback.DesktopUnavailable;
                return hash; // 暂时无法读取时保留旧归属，供后续重试。
            }
        }

        private void CreateDesktop(LinkEdit edit,Action<string> signal)
        {
            // 使用不可覆盖的写入。若在计划后有同名文件出现，回退也不能删除它。
            desktopNotWritten=true;
            try
            {
                if(system.ReadLink(Desktop)!=null)throw new SkipDesktop(Feedback.DesktopConflict);
                system.AddLink(Desktop,Convert.FromBase64String(edit.After));
            }
            catch(Exception ex) when(!(ex is SkipDesktop) && LinkError(ex))
            {
                throw new SkipDesktop(Feedback.DesktopUnavailable);
            }
            desktopNotWritten=false;
            signal("desktop-created");
            Check(Enc(system.ReadLink(Desktop))==edit.After,"写入后桌面入口已变化");
        }

        internal void Verify(Plan plan)
        {
            foreach(var edit in plan.Links)
                Check(Enc(system.ReadLink(edit.Slot))==edit.After,"入口在切换期间发生变化");
            Check(Same(Read(),plan.Next),"安装登记发生变化");
            if(retainedDesktop!=null)
            {
                try
                {
                    var current=system.ReadLink(Desktop);
                    if(current==null)Result=Feedback.DesktopUnavailable;
                    else if(Digest(current)!=retainedDesktop)Result=Feedback.DesktopConflict;
                }
                catch(Exception ex) when(LinkError(ex)){Result=Feedback.DesktopUnavailable;}
            }
        }
        internal void Apply(Plan plan,bool undo,Action<string> signal)
        {
            var prior=undo?plan.Next:plan.Prior;
            var next=undo?plan.Prior:plan.Next;
            foreach(var edit in undo?plan.Links.AsEnumerable().Reverse():plan.Links)
            {
                Check(edit.Slot==1 || edit.Slot==2 || edit.Slot==Desktop,"未知入口");
                if(edit.Slot==Desktop)
                {
                    if(undo && desktopNotWritten)continue;
                    if(undo)Check(system.PointsTo(Convert.FromBase64String(edit.Before??edit.After),Path.Combine(root,App)),
                        "恢复记录中的桌面目标不匹配");
                    if(!undo && edit.After!=null){CreateDesktop(edit,signal);continue;}
                }
                string start=undo?edit.After:edit.Before,finish=undo?edit.Before:edit.After;
                string current=Enc(system.ReadLink(edit.Slot));
                if(current==finish)continue;
                if(current!=null)
                {
                    // 回退时，安装器不再拥有用户临时改指的入口。保留新指向，继续恢复程序和登记。
                    if(undo && current!=start)continue;
                    Check(current==start,"快捷入口已被修改，拒绝覆盖");
                    try{system.RemoveLink(edit.Slot,Digest(Convert.FromBase64String(current)));}
                    catch(Exception ex) when(edit.Slot==Desktop && LinkError(ex))
                    {
                        throw new Blocked(Feedback.DesktopBusy,"无法移除受管的桌面入口");
                    }
                    signal(edit.Slot==Desktop?"desktop-removed":"link-removed");
                }
                if(finish!=null)
                {
                    system.AddLink(edit.Slot,Convert.FromBase64String(finish));
                    signal("link-created");
                }
                Check(Enc(system.ReadLink(edit.Slot))==finish,"入口核对失败");
            }
            var registration=Read();
            var keys=Values(root,"").Keys;
            Check(registration.Keys.All(keys.Contains),"未知登记项，保留现场");
            foreach(string key in keys)
            {
                string current=Value(Read(),key),wanted=Value(next,key);
                if(current==wanted)continue;
                Check(current==Value(prior,key),"登记已被外部修改");
                system.ChangeValue(key,wanted);
                signal("registration-"+key);
            }
            system.FinishRegistration(next.Count==0);
            Check(Same(Read(),next),"卸载登记不完整");
        }
    }
}
