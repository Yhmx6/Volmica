using System;
using System.Collections.Generic;
using System.Linq;

namespace SpaceManager
{
    // 这是显示偏好。既不移动文件，也不改变原始索引、归属、权限或操作清单。
    internal sealed class PrivateItem
    {
        public string Name="",Category="",Owner="",Volume="",Key="",Location="";
        public long? Bytes;
        internal string Identity=>Volume+"\0"+(Key!=""?"file\0"+Key:"object\0"+Owner);
        internal bool Valid=>!string.IsNullOrWhiteSpace(Name) && !string.IsNullOrEmpty(Category) &&
            Owner!=null && Key!=null && Volume!=null && Location!=null &&
            (Key!=""?Volume!="" && Owner=="":!string.IsNullOrWhiteSpace(Owner)) &&
            Volume!=VolumeScreen.EveryDisk && !Volume.Contains('\0') && !Key.Contains('\0') && !Owner.Contains('\0');

        internal static PrivateItem From(SpaceLeaf leaf,string scope)
        {
            if(leaf==null || leaf.Source is OneScreenLayout.Overflow or VolumeReserve ||
               leaf.Category is Kind.System or Kind.Shared or Kind.Residual)return null;
            if(leaf.App is AppRow app)return From(app);
            if(leaf.Source is not StoragePart part)return null;
            if(part.Entry is CatalogEntry file)
            {
                if(file.Key=="" || file.Volume=="" || file.Folder)return null;
                return new PrivateItem{Name=file.Name,Category=leaf.Category,Volume=file.Volume,
                    Key=file.Key,Location=Relative(file.Path),Bytes=leaf.Bytes};
            }
            if(string.IsNullOrWhiteSpace(part.Owner) || part.Owner.StartsWith("more:",StringComparison.Ordinal))return null;
            string volume=ObjectAccount.CanUnify(part)?"":string.IsNullOrEmpty(leaf.Origin)?scope:leaf.Origin;
            if(!ObjectAccount.CanUnify(part) && (string.IsNullOrEmpty(volume) || volume==VolumeScreen.EveryDisk))return null;
            return new PrivateItem{Name=part.Title,Category=part.Kind,Owner=part.Owner,Volume=volume,Bytes=leaf.Bytes};
        }
        internal static PrivateItem From(AppRow row)
        {
            if(row==null || string.IsNullOrEmpty(row.OwnerId))return null;
            if(row.App!=null)return new PrivateItem{Name=row.Name,Category=row.Purpose.Name,Owner=row.OwnerId,Bytes=row.Bytes};
            if(row.Location==null)return null;
            return From(new SpaceLeaf{Source=row.Location,Category=row.Location.Kind,Bytes=row.Bytes},row.VolumeId);
        }
        internal static string Relative(string path) =>
            !string.IsNullOrEmpty(path) && path.Length>3 && path[1]==':' && path[2]=='\\'?path.Substring(2).TrimEnd('\\'):"";
    }

    internal sealed class PrivateSpace
    {
        internal const string Setting="private.display.v1";
        internal static readonly PrivateSpace Empty=new PrivateSpace(Array.Empty<PrivateItem>());
        internal readonly PrivateItem[] Items;
        internal readonly bool Damaged;
        internal bool Active=>Items.Length!=0;
        internal bool HasFiles=>files.Count>0;
        private readonly HashSet<string> owners=new HashSet<string>(Info.CI);
        private readonly HashSet<string> areas=new HashSet<string>(Info.CI);
        private readonly HashSet<string> files=new HashSet<string>(Info.CI);
        private readonly HashSet<string> paths=new HashSet<string>(Info.CI);
        private readonly HashSet<string> fallback=new HashSet<string>(Info.CI);
        // 新快照会从同一份清单重建目录映射。只有全部生效的隐藏条件一致，才可沿用已显示的项目。
        internal bool SameVisibility(PrivateSpace previous)=>this==previous || previous!=null &&
            !Damaged && !previous.Damaged && owners.SetEquals(previous.owners) && areas.SetEquals(previous.areas) &&
            files.SetEquals(previous.files) && paths.SetEquals(previous.paths) && fallback.SetEquals(previous.fallback);
        private static string Id(string vol,string key)=>vol+"\0"+key;
        internal PrivateSpace(PrivateItem[] items,Snapshot data=null,bool damaged=false)
        {
            Items=items;Damaged=damaged;
            foreach(var item in items)
            {
                if(item.Key!="")
                {
                    files.Add(Id(item.Volume,item.Key));
                    if(item.Location!="")fallback.Add(Id(item.Volume,item.Location));
                }
                else if(item.Volume=="")owners.Add(item.Owner);
                else areas.Add(Id(item.Volume,item.Owner));
            }
            if(!Active || data==null)return;
            void Root(string volume,string path)
            {
                var relative=PrivateItem.Relative(path);
                if(relative!="" && !string.IsNullOrEmpty(volume))paths.Add(Id(volume,relative));
            }
            foreach(var app in data.Apps.Where(a=>Owner(a.Id)))
                foreach(var root in app.Roots.Where(r=>!r.Historical && !r.RequiresReview))Root(root.VolId,root.Path);
            foreach(var disk in data.Volumes)
                foreach(var p in disk.Breakdown)
                    if(Owner(p.Owner,disk.Id))Root(disk.Id,p.Path);
        }
        internal static PrivateSpace Read(string json,Snapshot data)
        {
            if(string.IsNullOrWhiteSpace(json))return Empty;
            try
            {
                var items=Info.Read<PrivateItem[]>(json);
                if(items!=null && items.All(i=>i?.Valid==true))
                    return items.Length==0?Empty:new PrivateSpace(items.GroupBy(i=>i.Identity,Info.CI).Select(g=>g.First()).ToArray(),data);
            }
            catch(Exception e) when(e is ArgumentException or FormatException or InvalidOperationException or OverflowException){}
            // 不用空清单覆盖读不出的记录。
            return new PrivateSpace(Array.Empty<PrivateItem>(),damaged:true);
        }
        internal PrivateSpace Update(Store store,Snapshot data,PrivateItem item,bool remove)
        {
            if(Damaged || item?.Valid!=true)throw new InvalidOperationException("隐私空间记录不可用，原数据已保留。");
            var rest=Items.Where(i=>!Info.CI.Equals(i.Identity,item.Identity)).ToArray();
            if(remove && rest.Length==Items.Length || !remove && rest.Length!=Items.Length)return this;
            var next=remove?rest:new[]{item}.Concat(rest).ToArray();
            var updated=next.Length==0?Empty:new PrivateSpace(next,data);
            store.Set(Setting,Info.Json(next));
            return updated;
        }
        internal bool Owner(string owner,string volume=null)=>Active && !string.IsNullOrEmpty(owner) &&
            (owners.Contains(owner) || areas.Count!=0 && areas.Contains(Id(volume,owner)));
        internal bool Entity(string volume,string key)=>HasFiles && !string.IsNullOrEmpty(key) && files.Contains(Id(volume,key));
        internal IEnumerable<string> RootsOn(string volume)
        {
            string prefix=Id(volume,"");
            return paths.Where(x=>x.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)).Select(x=>x.Substring(prefix.Length));
        }
        internal bool Path(string volume,string path,string key=null)
        {
            if(!Active)return false;
            if(Entity(volume,key))return true;
            if(paths.Count==0 && fallback.Count==0)return false;
            string value=PrivateItem.Relative(path);
            if(value.Length==0)return false;
            if(string.IsNullOrEmpty(key) && fallback.Contains(Id(volume,value)))return true;
            if(paths.Count==0)return false;
            for(int end=value.Length;end>0;end=value.LastIndexOf('\\',end-1))
                if(paths.Contains(Id(volume,value.Substring(0,end))))return true;
            return false;
        }
        internal bool Hidden(StoragePart part,string volume)
        {
            if(!Active || part==null)return false;
            if(part.Entry is CatalogEntry file)return Hidden(file);
            return Owner(part.Owner,volume) || Path(volume,part.Path);
        }
        internal bool Hidden(CatalogEntry file)=>file!=null && (Owner(file.Owner,file.Volume) || Path(file.Volume,file.Path,file.Key));
        internal bool Hidden(SpaceLeaf leaf,string scope)
        {
            if(!Active || leaf==null)return false;
            string v=string.IsNullOrEmpty(leaf.Origin)?scope:leaf.Origin;
            if(leaf.Product is Installed product)return Owner(product.Id,v);
            if(leaf.App!=null)return Owner(leaf.App.OwnerId,v);
            return Hidden(leaf.Source as StoragePart,v);
        }
    }
}
