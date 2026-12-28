using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using static Volmica.Deployment.Files;

namespace Volmica.Deployment
{
    internal sealed class Plan
    {
        public string DirectoryName {get;set;}
        public string Token {get;set;}
        public string Build {get;set;}
        public bool Existed {get;set;}
        public bool HadNotices {get;set;}
        public Dictionary<string,string> Before {get;set;}=new Dictionary<string,string>();
        public Dictionary<string,string> After {get;set;}=new Dictionary<string,string>();
        public Dictionary<string,string> Prior {get;set;}=new Dictionary<string,string>();
        public Dictionary<string,string> Next {get;set;}=new Dictionary<string,string>();
        public List<LinkEdit> Links {get;set;}=new List<LinkEdit>();
        // 同版修订只在整套应用都已核实且一致时跳过重复复制。恢复按同一规则推导。
        internal Dictionary<string,string> Changes(bool incoming)
        {
            var map=incoming?After:Before;
            var other=incoming?Before:After;
            if(!Payload.All(n=>Before.TryGetValue(n,out var a) && After.TryGetValue(n,out var b) && a==b))return map;
            return map.Where(x=>!other.TryGetValue(x.Key,out var hash) || hash!=x.Value)
                .ToDictionary(x=>x.Key,x=>x.Value);
        }
        internal byte[] Encode()=>Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(this));
        internal static Plan Decode(byte[] data,string root)
        {
            var p=new JavaScriptSerializer().Deserialize<Plan>(Encoding.UTF8.GetString(data));
            Check(CI.Equals(root,p.DirectoryName) && Guid.TryParseExact(p.Token,"N",out _) &&
                p.Before.Keys.Concat(p.After.Keys).All(Allowed.Contains) &&
                (p.After.Count==0 || p.After.ContainsKey(Marker)) && (p.Before.Count==0 || p.Before.ContainsKey(Marker)) &&
                p.Links.Select(e=>e.Slot).Distinct().Count()==p.Links.Count &&
                p.Links.All(e=>e.Slot==1 || e.Slot==2 || e.Slot==Entries.Desktop &&
                    (e.Before==null ^ e.After==null)),"恢复记录不完整");
            foreach(var map in new[]{p.Prior,p.Next})
                if(map.Count!=0)Check(Same(map,Entries.Values(root,map["DisplayVersion"],map["DisplayName"]=="Windows 空间管理器")),"恢复登记不匹配");
            return p;
        }
    }

    internal sealed class Package
    {
        internal readonly string Version;
        internal readonly Dictionary<string,string> Manifest,LegacyHashes;
        internal Package(string version,Dictionary<string,string> manifest,Dictionary<string,string> legacyHashes)
        {
            Version=version;
            Manifest=manifest;
            LegacyHashes=legacyHashes;
            Check(manifest.Count==Payload.Length && Payload.All(manifest.ContainsKey),"包清单不完整");
        }
        internal static string Combined(Dictionary<string,string> hashes)=>Digest(Encoding.ASCII.GetBytes(
            string.Concat(hashes.OrderBy(x=>x.Key,CI).Select(x=>x.Value))));

        // 同一应用载荷的不同安装协议不可彼此接手未完成的事务。
        internal string BuildId=>Digest(Encoding.UTF8.GetBytes(Product+"|"+Version+"|"+Combined(Manifest)));

        private static Dictionary<string,string> Ini(string file)
        {
            Check(new FileInfo(file).Length<=16384,"安装标记异常");
            string[] lines=File.ReadAllLines(file);
            Check(lines.Length>=3 && lines[0]=="[Installation]","安装标记未知");
            return lines.Skip(1).Where(x=>x.Length>0).Select(x=>x.Split(new[]{'='},2)).ToDictionary(x=>x[0],x=>x[1]);
        }
        private static byte[] NewMarker(string version,int slot,string link,string desktop,Dictionary<string,string> hashes)
        {
            var lines=new List<string>{"[Installation]","Product="+Product,"Version="+version,"Link="+slot,"LinkHash="+link,
                "DesktopHash="+desktop};
            foreach(var pair in hashes.OrderBy(x=>x.Key,CI))lines.Add("File."+pair.Key+"="+pair.Value);
            return Encoding.UTF8.GetBytes(string.Join("\r\n",lines)+"\r\n");
        }

        // RC 1 和桌面修订共用一份载荷。RC 2 另有同版本的试验构建，只认公开包的 19 项指纹。
        private bool IsPublishedPredecessor(Dictionary<string,string> fields,string version,bool uninstall)
        {
            if(uninstall || Version!="1.3.0-rc.3")return false;
            string expected=version switch
            {
                "1.3.0"=>"B284031DDE28F1C1372D3AF08D078CF16DA32B75E10A6AA4C1324B35AED2F806",
                "1.3.0-rc.2" when fields["Product"]==Product=>
                    "2CEE16570EEF2DD0AA2E4E175884F2DD85DC5372D0023BEE0EFE820C0B3B11AE",
                _=>null
            };
            if(expected==null)return false;
            var hashes=Payload.ToDictionary(name=>name,name=>fields["File."+name]);
            return hashes.Values.All(LinkDigest) && Combined(hashes)==expected;
        }
        private static bool LinkDigest(string s)=>s.Length==64 && s.All(c=>c>='0' && c<='9' || c>='A' && c<='F');

        private (int Slot,string Exe,string LinkHash,string DesktopHash) Inspect(Plan p,bool uninstall)
        {
            string root=p.DirectoryName;
            Require(!Exists(Path.Combine(root,"portable.mode")),Feedback.Folder,"不允许安装到便携目录");
            if(!p.Existed || !Directory.EnumerateFileSystemEntries(root).Any())
            {
                Require(!uninstall && p.Prior.Count==0,Feedback.Changed,"目录与登记不符");
                return (0,null,null,null);
            }
            string marker=Path.Combine(root,Marker);
            string sha=Hash(marker,true);
            Require(sha!=null && p.Prior.Count!=0,p.Prior.Count==0?Feedback.Folder:Feedback.Changed,"未确认的非空目录");
            var fields=Ini(marker);
            bool previous=fields["Product"]==Legacy;
            bool currentMarker=fields["Product"]==Product;
            Require(currentMarker || !uninstall && (previous || fields["Product"]==PreviousProduct),
                Feedback.Version,"请使用对应版本安装或卸载");
            string version=p.Prior["DisplayVersion"];
            bool oldName=previous && !version.Contains("-ui.preview.");
            string exe=oldName?OldApp:App,remove=oldName?OldRemove:Remove;
            Require(Same(p.Prior,Entries.Values(root,version,oldName)),Feedback.Changed,"安装位置或登记不符");
            Check(int.TryParse(fields["Link"],out int slot) && slot>=0 && slot<=2,"未知入口编号");
            var names=oldName?Previous:Payload;
            if(previous)
            {
                Require(LegacyHashes.ContainsKey(version) &&
                    new Version(version.Split('-')[0])<new Version(Version.Split('-')[0]),Feedback.Version,"旧版本未核实或禁止降级");
                foreach(var name in names)
                    p.Before.Add(name,Hash(Path.Combine(root,name),true)??throw new IOException("旧版不完整"));
                Require(Combined(p.Before)==LegacyHashes[version],Feedback.Changed,"旧版文件已变化");
                string un=Path.Combine(root,remove);
                p.Before.Add(remove,Hash(un,true)??throw new IOException("缺少旧卸载入口"));
                var info=FileVersionInfo.GetVersionInfo(un);
                Check(info.ProductVersion==version && info.ProductName==p.Prior["DisplayName"] &&
                    info.FileDescription.EndsWith("安装程序",StringComparison.Ordinal),"旧卸载文件不符");
            }
            else
            {
                bool upgrade=IsPublishedPredecessor(fields,version,uninstall);
                Require((version==Version || upgrade) && fields["Version"]==version,Feedback.Version,"请使用原安装包，禁止跨版覆盖");
                foreach(var name in names.Concat(new[]{remove}))
                {
                    string recorded=fields["File."+name];
                    if(!upgrade && name!=remove)Require(recorded==Manifest[name],Feedback.Version,"同版本文件清单不匹配");
                    string current=Hash(Path.Combine(root,name),true);
                    if(current==null)continue; // 已经不存在，无需删除；修复时补回。
                    Require(current==recorded,Feedback.Changed,"文件已被替换，未覆盖或删除");
                    p.Before.Add(name,current);
                }
            }
            p.Before.Add(Marker,sha);
            string menu=previous?null:fields["LinkHash"];
            string desktop=currentMarker?fields["DesktopHash"]:null;
            Require((previous || (slot==0?menu=="":LinkDigest(menu))) &&
                (desktop==null || desktop=="" || LinkDigest(desktop)),Feedback.Changed,"入口记录不完整");
            return (slot,exe,menu,desktop);
        }
        internal (Plan Change,byte[] Marker) Prepare(string root,Entries entries,string source,bool silent,DesktopChoice desktop)
        {
            bool uninstall=source==null;
            var p=new Plan{Build=BuildId,DirectoryName=root,Token=Guid.NewGuid().ToString("N"),Existed=Exists(root),
                HadNotices=Exists(Path.Combine(root,"ThirdParty")),Prior=entries.Read()};
            var current=Inspect(p,uninstall);
            var next=entries.Plan(p.Links,current.Slot,current.Exe,current.LinkHash,silent,uninstall);
            string desktopHash=entries.PlanDesktop(p.Links,current.DesktopHash,desktop,silent,uninstall);
            if(uninstall)return (p,null);
            p.Next=Entries.Values(root,Version);
            foreach(string name in Allowed)
                if(!p.Before.ContainsKey(name))Require(!Exists(Path.Combine(root,name)),Feedback.Changed,"同名文件不属于原安装");
            foreach(var pair in Manifest)
            {
                Require(Hash(Path.Combine(source,pair.Key))==pair.Value,Feedback.Payload,"解包不完整或文件损坏");
                p.After.Add(pair.Key,pair.Value);
            }
            p.After.Add(Remove,Hash(Path.Combine(source,Remove))??throw new Blocked(Feedback.Payload,"无法生成卸载程序"));
            byte[] marker=NewMarker(Version,next.Slot,next.Hash,desktopHash,p.After);
            p.After.Add(Marker,Digest(marker));
            return (p,marker);
        }
    }
}
