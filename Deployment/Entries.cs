using System;
using System.Collections.Generic;
using System.IO;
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

    internal sealed class LinkEdit
    {
        public int Slot {get;set;}
        public string Before {get;set;}
        public string After {get;set;}
    }
    internal sealed class Entries
    {
        private readonly IEntries system;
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

        // 槽 1 为历史名称，槽 2 为 Volmica。只依据标记记载的槽和当前实际目标认领。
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
            byte[] replacement=next==0?null:system.MakeLink(Path.Combine(root,App));
            if(next!=0)
            {
                Check(replacement!=null && system.PointsTo(replacement,Path.Combine(root,App)),"快捷入口校验失败");
                edits.Add(new LinkEdit{Slot=next,Before=next==slot?Enc(owned):null,After=Enc(replacement)});
            }
            if(owned!=null && next!=slot)edits.Add(new LinkEdit{Slot=slot,Before=Enc(owned)});
            return (next,replacement==null?null:Digest(replacement));
        }

        internal void Verify(Plan plan)
        {
            foreach(var edit in plan.Links)
                Check(Enc(system.ReadLink(edit.Slot))==edit.After,"入口在切换期间发生变化");
            Check(Same(Read(),plan.Next),"安装登记发生变化");
        }
        internal void Apply(Plan plan,bool undo,Action<string> signal)
        {
            var prior=undo?plan.Next:plan.Prior;
            var next=undo?plan.Prior:plan.Next;
            foreach(var edit in undo?plan.Links.AsEnumerable().Reverse():plan.Links)
            {
                Check(edit.Slot==1 || edit.Slot==2,"未知入口");
                string start=undo?edit.After:edit.Before,finish=undo?edit.Before:edit.After;
                string current=Enc(system.ReadLink(edit.Slot));
                if(current==finish)continue;
                if(current!=null)
                {
                    // 回退时，安装器不再拥有用户临时改指的入口。保留新指向，继续恢复程序和登记。
                    if(undo && current!=start)continue;
                    Check(current==start,"快捷入口已被修改，拒绝覆盖");
                    system.RemoveLink(edit.Slot,Digest(Convert.FromBase64String(current)));
                    signal("link-removed");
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
