using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;

namespace SpaceManager
{
    internal sealed partial class Store
    {
        // 更新只跟随本次已提交并核实的移动。复制、源保留和未核实的任务永不改写成员。
        internal void RebindOfficialRoot(PlatformTicket ticket)
        {
            if(!ticket.VerifiedLocation || ticket.ConfirmedAt==0 || ticket.Abandoned ||
                !Ntfs.SafeParents(ticket.Observed,out _) || Ntfs.TryTag(ticket.Observed)!=ticket.ObservedKey ||
                Ntfs.VolumeAt(ticket.Observed).Id!=ticket.TargetVolume)throw new IOException("目标已变化，保留原有合集引用。");
            var item=new PlanItem{Submitted=true,Relocated=true,SourceVolume=ticket.PreviousVolume,
                Source=ticket.PreviousPath,Target=ticket.Observed,Folder=true,
                Files={new ManifestFile{Relative="",Folder=true,Key=ticket.PreviousKey,NewKey=ticket.ObservedKey}}};
            RebindOrganizedItems(item,ticket.TargetVolume);
        }
        private void RebindOrganizedItems(PlanItem item,string targetVolume)
        {
            if(!item.Submitted || !(item.Relocated || item.Recycled))return;
            if(item.Files.Count==0 || string.IsNullOrEmpty(item.SourceVolume) || string.IsNullOrEmpty(targetVolume))
                throw new IOException("缺少移动清单或卷身份，请核对。");
            var map=new Dictionary<string,(string Key,string Path,bool Folder)>(Info.CI);
            foreach(var file in item.Files)
            {
                if(string.IsNullOrEmpty(file.Key) || string.IsNullOrEmpty(file.NewKey))throw new IOException("缺少移动后的文件身份。");
                map[file.Key]=(file.NewKey,file.Original(item.Target),file.Folder);
            }
            // 仅这些分类器直接用目录的卷、文件号和创建时间构造归属。登记应用及人工对象的 ID 必须保持不变。
            string OwnerAfterMove(string owner,out string path)
            {
                path=null;
                int i=owner?.IndexOf(':')??-1;
                if(i<1 || owner.Substring(0,i) is not ("project" or "unity" or "game-mod" or "music-unknown" or
                    "local-game" or "library-unknown" or "wegame-lib" or "wegame-candidate" or "saves" or "library" or "candidate") ||
                    !map.TryGetValue(owner.Substring(i+1),out var dest) || !dest.Folder)return owner;
                path=dest.Path;
                return owner.Substring(0,i+1)+dest.Key;
            }
            lock(gate)
            {
                var affected=new List<(string Shelf,string Entity)>();
                Query("SELECT shelf,entity FROM members WHERE vol=$0",r=>{
                    if(map.ContainsKey(r.GetString(1)))affected.Add((r.GetString(0),r.GetString(1)));
                },item.SourceVolume);
                var links=new List<(string A,string B,RelationRule Value)>();
                bool Update(SavedLocation location)
                {
                    if(location==null || location.Volume!=item.SourceVolume || !map.TryGetValue(location.Key,out var fresh))return false;
                    location.Path=fresh.Path;location.Key=fresh.Key;location.Volume=targetVolume;
                    return true;
                }
                Query("SELECT a,b,doc FROM link_choices",r=>{
                    if(!r.GetString(0).StartsWith(item.SourceVolume+"|",StringComparison.Ordinal) &&
                        !r.GetString(1).StartsWith(item.SourceVolume+"|",StringComparison.Ordinal))return;
                    var rule=Info.Read<RelationRule>(r.GetString(2));
                    bool a=Update(rule.From),b=Update(rule.To);
                    if(a || b)links.Add((r.GetString(0),r.GetString(1),rule));
                });
                var corrections=Reviews(item.SourceVolume).GroupBy(r=>r.Key,Info.CI)
                    .Select(g=>g.Last()).Where(r=>!r.Disabled && map.TryGetValue(r.Key,out var next) &&
                        (r.Volume!=targetVolume || r.Key!=next.Key)).ToArray();
                var tags=FileTags();
                var prefs=item.Files.Any(f=>f.Folder)?Preferences():null;
                if(prefs!=null && HasDamagedPreferences)
                    throw new IOException("应用偏好异常，无法核实所有关联目录。原记录已保留，请核对移动后的资料。");
                var privacy=PrivateSpace.Read(Get(PrivateSpace.Setting),null);
                if(privacy.Damaged)throw new IOException("隐私清单无法读取，原记录已保留，请核对移动后的资料。");
                bool changed=false;
                foreach(var hidden in privacy.Items)
                {
                    if(hidden.Volume!="" && hidden.Volume!=item.SourceVolume)continue;
                    if(hidden.Key=="")
                    {
                        hidden.Owner=OwnerAfterMove(hidden.Owner,out var folder);
                        if(folder==null)continue;
                        if(hidden.Volume!="")hidden.Volume=targetVolume;
                        if(hidden.Category==Kind.Project)hidden.Name=Path.GetFileName(folder);
                        changed=true;
                        continue;
                    }
                    if(!map.TryGetValue(hidden.Key,out var next))continue;
                    hidden.Key=next.Key;hidden.Volume=targetVolume;
                    hidden.Name=Path.GetFileName(next.Path);hidden.Location=PrivateItem.Relative(next.Path);
                    if(!hidden.Valid || hidden.Location=="")throw new IOException("移动后的隐私身份不完整，请核对。");
                    changed=true;
                }
                Transaction(tx=>{
                    foreach(var m in affected)
                    {
                        var newFile=map[m.Entity];
                        Execute(@"UPDATE members SET vol=$0,entity=$1,path=$2 WHERE shelf=$3 AND vol=$4 AND entity=$5",
                            tx,targetVolume,newFile.Key,newFile.Path,m.Shelf,item.SourceVolume,m.Entity);
                    }
                    foreach(var edge in links)
                    {
                        var ids=PairIds(edge.Value.From.Identity,edge.Value.To.Identity);
                        Execute("DELETE FROM link_choices WHERE a=$0 AND b=$1",tx,edge.A,edge.B);
                        Execute("INSERT INTO link_choices(a,b,doc) VALUES($0,$1,$2)",tx,ids.a,ids.b,Info.Json(edge.Value));
                    }
                    foreach(string key in tags.Keys.Where(map.ContainsKey))
                    {
                        var dest=map[key];
                        Execute("UPDATE OR REPLACE filetags SET entity=$0,path=$1 WHERE entity=$2",tx,dest.Key,dest.Path,key);
                    }
                    RebindFolders(item,targetVolume,prefs,tx);
                    if(changed)Put(PrivateSpace.Setting,Info.Json(privacy.Items.GroupBy(x=>x.Identity,Info.CI).Select(g=>g.First()).ToArray()),tx);
                    foreach(var correction in corrections)
                    {
                        var moved=correction.Copy();
                        moved.Key=map[correction.Key].Key;moved.Volume=targetVolume;
                        moved.Owner=OwnerAfterMove(moved.Owner,out _);
                        moved.Association=OwnerAfterMove(moved.Association,out _);
                        moved.Seq=moved.Prior=0;moved.Changed=DateTime.UtcNow.Ticks;
                        moved.Origin="人工归属随已核实的移动保留";
                        // 同一结果被复核多次时，不覆盖后来在目标上作出的更正。
                        Execute(@"INSERT INTO review_log(vol,entity,doc) SELECT $0,$1,$2
WHERE NOT EXISTS(SELECT 1 FROM review_log WHERE vol=$0 AND entity=$1)",tx,moved.Volume,moved.Key,Info.Json(moved));
                    }
                });
                folderTags=null;
                CollectionsChanged();
            }
        }
    }
}
