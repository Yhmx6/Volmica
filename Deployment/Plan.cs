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
        internal byte[] Encode()=>Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(this));
        internal static Plan Decode(byte[] data,string root)
        {
            var p=new JavaScriptSerializer().Deserialize<Plan>(Encoding.UTF8.GetString(data));
            Check(CI.Equals(root,p.DirectoryName) && Guid.TryParseExact(p.Token,"N",out _) &&
                p.Before.Keys.Concat(p.After.Keys).All(Allowed.Contains) &&
                (p.After.Count==0 || p.After.ContainsKey(Marker)) && (p.Before.Count==0 || p.Before.ContainsKey(Marker)) &&
                p.Links.All(e=>e.Slot==1 || e.Slot==2),"恢复记录不完整");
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

        private static Dictionary<string,string> Ini(string file)
        {
            Check(new FileInfo(file).Length<=16384,"安装标记异常");
            string[] lines=File.ReadAllLines(file);
            Check(lines.Length>=3 && lines[0]=="[Installation]","安装标记未知");
            return lines.Skip(1).Where(x=>x.Length>0).Select(x=>x.Split(new[]{'='},2)).ToDictionary(x=>x[0],x=>x[1]);
        }
        private static byte[] NewMarker(string version,int slot,string link,Dictionary<string,string> hashes)
        {
            var lines=new List<string>{"[Installation]","Product="+Product,"Version="+version,"Link="+slot,"LinkHash="+link};
            foreach(var pair in hashes.OrderBy(x=>x.Key,CI))lines.Add("File."+pair.Key+"="+pair.Value);
            return Encoding.UTF8.GetBytes(string.Join("\r\n",lines)+"\r\n");
        }

        private (int Slot,string Exe,string LinkHash) Inspect(Plan p,bool uninstall)
        {
            string root=p.DirectoryName;
            Check(!Exists(Path.Combine(root,"portable.mode")),"不允许安装到便携目录");
            if(!p.Existed || !Directory.EnumerateFileSystemEntries(root).Any())
            {
                Check(!uninstall && p.Prior.Count==0,"目录与登记不符");
                return (0,null,null);
            }
            string marker=Path.Combine(root,Marker);
            string sha=Hash(marker,true);
            Check(sha!=null && p.Prior.Count!=0,"未确认的非空目录");
            var fields=Ini(marker);
            bool previous=fields["Product"]==Legacy;
            Check(!previous || !uninstall,"请使用对应版本卸载");
            Check(previous || fields["Product"]==Product,"其他产品的标记");
            string version=p.Prior["DisplayVersion"];
            bool oldName=previous && !version.Contains("-ui.preview.");
            string exe=oldName?OldApp:App,remove=oldName?OldRemove:Remove;
            Check(Same(p.Prior,Entries.Values(root,version,oldName)),"安装位置或登记不符");
            Check(int.TryParse(fields["Link"],out int slot) && slot>=0 && slot<=2,"未知入口编号");
            var names=oldName?Previous:Payload;
            if(previous)
            {
                Check(LegacyHashes.ContainsKey(version) &&
                    new Version(version.Split('-')[0])<new Version(Version.Split('-')[0]),"旧版本未核实或禁止降级");
                foreach(var name in names)
                    p.Before.Add(name,Hash(Path.Combine(root,name),true)??throw new IOException("旧版不完整"));
                Check(Combined(p.Before)==LegacyHashes[version],"旧版文件已变化");
                string un=Path.Combine(root,remove);
                p.Before.Add(remove,Hash(un,true)??throw new IOException("缺少旧卸载入口"));
                var info=FileVersionInfo.GetVersionInfo(un);
                Check(info.ProductVersion==version && info.ProductName==p.Prior["DisplayName"] &&
                    info.FileDescription.EndsWith("安装程序",StringComparison.Ordinal),"旧卸载文件不符");
            }
            else
            {
                Check(version==Version && fields["Version"]==version,"请使用原安装包，禁止跨版覆盖");
                foreach(var name in names.Concat(new[]{remove}))
                {
                    string recorded=fields["File."+name];
                    if(name!=remove)Check(recorded==Manifest[name],"同版本文件清单不匹配");
                    string current=Hash(Path.Combine(root,name),true);
                    if(current==null)continue; // 已经不存在，无需删除；修复时补回。
                    Check(current==recorded,"文件已被替换，未覆盖或删除");
                    p.Before.Add(name,current);
                }
            }
            p.Before.Add(Marker,sha);
            return (slot,exe,previous?null:fields["LinkHash"]);
        }
        internal (Plan Change,byte[] Marker) Prepare(string root,Entries entries,string source,bool silent)
        {
            bool uninstall=source==null;
            var p=new Plan{Build=Combined(Manifest),DirectoryName=root,Token=Guid.NewGuid().ToString("N"),Existed=Exists(root),
                HadNotices=Exists(Path.Combine(root,"ThirdParty")),Prior=entries.Read()};
            var current=Inspect(p,uninstall);
            var next=entries.Plan(p.Links,current.Slot,current.Exe,current.LinkHash,silent,uninstall);
            if(uninstall)return (p,null);
            p.Next=Entries.Values(root,Version);
            foreach(string name in Allowed)
                if(!p.Before.ContainsKey(name))Check(!Exists(Path.Combine(root,name)),"同名文件不属于原安装");
            foreach(var pair in Manifest)
            {
                Check(Hash(Path.Combine(source,pair.Key))==pair.Value,"解包不完整或文件损坏");
                p.After.Add(pair.Key,pair.Value);
            }
            p.After.Add(Remove,Hash(Path.Combine(source,Remove))??throw new IOException("无法生成卸载程序"));
            byte[] marker=NewMarker(Version,next.Slot,next.Hash,p.After);
            p.After.Add(Marker,Digest(marker));
            return (p,marker);
        }
    }
}
