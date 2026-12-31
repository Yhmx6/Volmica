using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
#if NET10_0_OR_GREATER
using System.Text.Json;
#else
using System.Web.Script.Serialization;
#endif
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
        public string[] CreatedFolders {get;set;}=Array.Empty<string>();
        public string[] RemovedFolders {get;set;}=Array.Empty<string>();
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
            if(!Before.ContainsKey(App) || !After.ContainsKey(App) ||
                !Before.Keys.Union(After.Keys).Where(n=>n!=Remove && n!=Marker)
                    .All(n=>Before.TryGetValue(n,out var a) && After.TryGetValue(n,out var b) && a==b))return map;
            return map.Where(x=>!other.TryGetValue(x.Key,out var hash) || hash!=x.Value)
                .ToDictionary(x=>x.Key,x=>x.Value);
        }
#if NET10_0_OR_GREATER
        private static readonly JsonSerializerOptions Options=new JsonSerializerOptions{
            MaxDepth=100,AllowDuplicateProperties=false,PropertyNameCaseInsensitive=true};
        internal byte[] Encode()=>JsonSerializer.SerializeToUtf8Bytes(this,Options);
#else
        internal byte[] Encode()=>Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(this));
#endif
        internal static Plan Decode(byte[] data,string root,HashSet<string> permitted=null)
        {
#if NET10_0_OR_GREATER
            Check(data!=null && data.Length<=3*2097152 && new UTF8Encoding(false,true).GetCharCount(data)<=2097152,"恢复记录过大");
            Plan p;
            try { p=JsonSerializer.Deserialize<Plan>(data,Options); }
            catch(JsonException e){throw new InvalidDataException("恢复记录不完整",e);}
            Check(p!=null && p.Before!=null && p.After!=null && p.Next!=null && p.Prior!=null &&
                p.Links!=null && p.Links.All(e=>e!=null),"恢复记录不完整");
#else
            var p=new JavaScriptSerializer().Deserialize<Plan>(Encoding.UTF8.GetString(data));
#endif
            permitted??=Allowed;
            Check(CI.Equals(root,p.DirectoryName) && Guid.TryParseExact(p.Token,"N",out _) &&
                p.Before.Keys.Concat(p.After.Keys).All(permitted.Contains) &&
                p.CreatedFolders!=null && p.RemovedFolders!=null &&
                !p.CreatedFolders.Except(Folders(p.After.Keys)).Any() &&
                !p.RemovedFolders.Except(Folders(p.Before.Keys)).Any() &&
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
        internal readonly HashSet<string> Permitted;
        private readonly bool modern;
        private readonly string localBaseline;
        private string Protocol=>modern?ModernProduct:Product;
        internal Package(string version,Dictionary<string,string> manifest,Dictionary<string,string> legacyHashes,string verifiedLocal=null)
        {
            Version=version;
            Manifest=new Dictionary<string,string>(manifest,StringComparer.Ordinal);
            LegacyHashes=new Dictionary<string,string>(legacyHashes,StringComparer.Ordinal);
            modern=Manifest.ContainsKey("Volmica.dll");
            localBaseline=verifiedLocal;
            Permitted=new HashSet<string>(Allowed,StringComparer.Ordinal);
            if(modern)
            {
                string[] required={App,"Volmica.dll","Volmica.deps.json","Volmica.runtimeconfig.json","coreclr.dll",
                    "hostfxr.dll","hostpolicy.dll","PresentationFramework.dll","Microsoft.Data.Sqlite.dll","e_sqlite3.dll",
                    "VirtualizingWrapPanel.dll","使用说明.html","LICENSE.txt",@"ThirdParty\关于第三方组件.txt"};
                Check(Manifest.Count<=1024 && required.All(Manifest.ContainsKey) && Manifest.Keys.All(ImageName) &&
                    Manifest.Keys.Distinct(CI).Count()==Manifest.Count && Manifest.Values.All(LinkDigest) &&
                    (localBaseline==null || LinkDigest(localBaseline)),"自包含包清单异常");
                Permitted.UnionWith(Manifest.Keys);
            }
            else Check(Manifest.Count==Payload.Length && Payload.All(Manifest.ContainsKey),"包清单不完整");
        }
        internal static string Combined(Dictionary<string,string> hashes)=>Digest(Encoding.ASCII.GetBytes(
            string.Concat(hashes.OrderBy(x=>x.Key,CI).Select(x=>x.Value))));

        // 同一应用载荷的不同安装协议不可彼此接手未完成的事务。
        internal string BuildId=>Digest(Encoding.UTF8.GetBytes(Protocol+"|"+Version+"|"+(modern?
            string.Join("\n",Manifest.OrderBy(p=>p.Key,CI).Select(p=>p.Key+"="+p.Value))+"|"+localBaseline:Combined(Manifest))));

        private static Dictionary<string,string> Ini(string file)
        {
            Check(new FileInfo(file).Length<=262144,"安装标记异常");
            string[] lines=File.ReadAllLines(file);
            Check(lines.Length>=3 && lines[0]=="[Installation]","安装标记未知");
            return lines.Skip(1).Where(x=>x.Length>0).Select(x=>x.Split(new[]{'='},2)).ToDictionary(x=>x[0],x=>x[1]);
        }
        private byte[] NewMarker(string version,int slot,string link,string desktop,Dictionary<string,string> hashes,IEnumerable<string> owned)
        {
            var lines=new List<string>{"[Installation]","Product="+Protocol,"Version="+version,"Link="+slot,"LinkHash="+link,
                "DesktopHash="+desktop};
            if(modern)foreach(var name in owned.OrderBy(n=>n,CI))lines.Add("Folder."+name+"=1");
            foreach(var pair in hashes.OrderBy(x=>x.Key,CI))lines.Add("File."+pair.Key+"="+pair.Value);
            return Encoding.UTF8.GetBytes(string.Join("\r\n",lines)+"\r\n");
        }

        // RC 1 和桌面修订共用一份载荷。RC 2 另有同版本的试验构建，只认公开包的 19 项指纹。
        private bool IsPublishedPredecessor(Dictionary<string,string> fields,string version,bool uninstall)
        {
            // RC 1 的登记版本也为 1.3.0。现代清单只能走逐文件修复检查，
            // 不能读取旧框架清单，更不能把同号的另一套运行时当作升级来源。
            if(uninstall || fields["Product"]==ModernProduct ||
                (modern?Version!="1.3.0":Version!="1.3.0-rc.3"))return false;
            string expected=version switch
            {
                "1.3.0"=>"B284031DDE28F1C1372D3AF08D078CF16DA32B75E10A6AA4C1324B35AED2F806",
                "1.3.0-rc.2" when fields["Product"]==Product=>
                    "2CEE16570EEF2DD0AA2E4E175884F2DD85DC5372D0023BEE0EFE820C0B3B11AE",
                "1.3.0-rc.3" when modern && fields["Product"]==Product=>
                    "EC765D88B379A24E21F8AD6FB7ED1A73ABB76AC76ABF2400C0EDEA092FB74194",
                _=>null
            };
            if(expected==null)return false;
            var hashes=Payload.ToDictionary(name=>name,name=>fields["File."+name]);
            if(!hashes.Values.All(LinkDigest))return false;
            string actual=Combined(hashes);
            return actual==expected || version=="1.3.0-rc.3" && actual==localBaseline;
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
            bool currentMarker=fields["Product"]==Protocol;
            bool framework=fields["Product"]==Product;
            Require(currentMarker || !uninstall && (previous || framework || fields["Product"]==PreviousProduct),
                Feedback.Version,"请使用对应版本安装或卸载");
            string version=p.Prior["DisplayVersion"];
            bool oldName=previous && !version.Contains("-ui.preview.");
            string exe=oldName?OldApp:App,remove=oldName?OldRemove:Remove;
            Require(Same(p.Prior,Entries.Values(root,version,oldName)),Feedback.Changed,"安装位置或登记不符");
            Check(int.TryParse(fields["Link"],out int slot) && slot>=0 && slot<=2,"未知入口编号");
            var names=oldName?Previous:modern && currentMarker?Manifest.Keys.ToArray():Payload;
            if(previous)
            {
                Require(LegacyHashes.ContainsKey(version) &&
                    new Version(version.Split('-')[0])<new Version(Version.Split('-')[0]),Feedback.Version,"旧版本未核实或禁止降级");
                foreach(var name in names)
                    p.Before.Add(name,Hash(Path.Combine(root,name),true)??throw new IOException("旧版不完整"));
                string sourceHash=Combined(p.Before);
                // 另一个已核对的 1.2.0 发行包。保留原清单，只接受完整匹配的组合。
                Require(sourceHash==LegacyHashes[version] || modern && version=="1.2.0" &&
                    sourceHash=="FD8CF78EB4C12AD89C87F5FC0B304637EB841D9963327287A468C58F4F1433BA",
                    Feedback.Changed,"旧版文件已变化");
                string un=Path.Combine(root,remove);
                p.Before.Add(remove,Hash(un,true)??throw new IOException("缺少旧卸载入口"));
                var info=FileVersionInfo.GetVersionInfo(un);
                Check(info.ProductVersion==version && info.ProductName==p.Prior["DisplayName"] &&
                    info.FileDescription.EndsWith("安装程序",StringComparison.Ordinal),"旧卸载文件不符");
            }
            else
            {
                bool upgrade=IsPublishedPredecessor(fields,version,uninstall);
                Require(((currentMarker || !modern) && version==Version || upgrade) && fields["Version"]==version,Feedback.Version,"请使用原安装包，禁止跨版覆盖");
                if(modern && currentMarker)
                    Require(fields.Keys.Count(k=>k.StartsWith("File.",StringComparison.Ordinal))==Manifest.Count+1,
                        Feedback.Version,"同版本组件数量不匹配");
                foreach(var name in names.Concat(new[]{remove}))
                {
                    string recorded=fields["File."+name];
                    if(!upgrade && name!=remove)Require(recorded==Manifest[name],Feedback.Version,"同版本文件清单不匹配");
                    string current=Hash(Path.Combine(root,name),true);
                    if(current==null)
                    {
                        Require(!modern || !upgrade,Feedback.Changed,"升级前的程序文件不完整");
                        continue; // 已经不存在，无需删除；修复时补回。
                    }
                    Require(current==recorded,Feedback.Changed,"文件已被替换，未覆盖或删除");
                    p.Before.Add(name,current);
                }
            }
            p.Before.Add(Marker,sha);
            var known=Folders(p.Before.Keys);
            p.RemovedFolders=modern && currentMarker?known.Where(n=>fields.TryGetValue("Folder."+n,out var flag) && flag=="1").ToArray():known;
            string menu=previous?null:fields["LinkHash"];
            string desktop=currentMarker || framework?fields["DesktopHash"]:null;
            Require((previous || (slot==0?menu=="":LinkDigest(menu))) &&
                (desktop==null || desktop=="" || LinkDigest(desktop)),Feedback.Changed,"入口记录不完整");
            return (slot,exe,menu,desktop);
        }
        internal (Plan Change,byte[] Marker) Prepare(string root,Entries entries,string source,bool silent,DesktopChoice desktop)
        {
            bool uninstall=source==null;
            Require(root.Length+46+Permitted.Max(name=>name.Length)<260,Feedback.Folder,"安装目录过长，请选择更短的位置。");
            var p=new Plan{Build=BuildId,DirectoryName=root,Token=Guid.NewGuid().ToString("N"),Existed=Exists(root),
                HadNotices=Exists(Path.Combine(root,"ThirdParty")),Prior=entries.Read()};
            var current=Inspect(p,uninstall);
            var next=entries.Plan(p.Links,current.Slot,current.Exe,current.LinkHash,silent,uninstall);
            string desktopHash=entries.PlanDesktop(p.Links,current.DesktopHash,desktop,silent,uninstall);
            if(uninstall)return (p,null);
            p.Next=Entries.Values(root,Version);
            string[] destinations=Folders(Manifest.Keys);
            foreach(string name in destinations)Parents(Path.Combine(root,name));
            p.CreatedFolders=destinations.Where(name=>!Exists(Path.Combine(root,name))).ToArray();
            foreach(string name in Permitted)
                if(!p.Before.ContainsKey(name))Require(!Exists(Path.Combine(root,name)),Feedback.Changed,"同名文件不属于原安装");
            foreach(var pair in Manifest)
            {
                Require(Hash(Path.Combine(source,pair.Key))==pair.Value,Feedback.Payload,"解包不完整或文件损坏");
                p.After.Add(pair.Key,pair.Value);
            }
            p.After.Add(Remove,Hash(Path.Combine(source,Remove))??throw new Blocked(Feedback.Payload,"无法生成卸载程序"));
            byte[] marker=NewMarker(Version,next.Slot,next.Hash,desktopHash,p.After,p.CreatedFolders.Union(p.RemovedFolders).Intersect(destinations));
            p.After.Add(Marker,Digest(marker));
            return (p,marker);
        }
    }
}
