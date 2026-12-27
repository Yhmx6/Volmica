using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SpaceManager
{

    // A leaf belongs to exactly one bucket at each level of a single disk.
    // Source is an AppRow or FileRow and is intentionally absent from groups.
    internal sealed class SpaceLeaf
    {
        internal string Mark => Initials(Name);
        internal static string Initials(string name)
        {
            string text = (name ?? "").Trim();
            foreach (var prefix in new[] { "Microsoft ", "Windows ", "Adobe ", "Google ", "Autodesk " })
                if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && text.Length > prefix.Length)
                {
                    text = text.Substring(prefix.Length).Trim();
                    break;
                }
            if (text.Length == 0) return "?";
            var first = StringInfo.GetNextTextElement(text).ToUpperInvariant();
            if (text[0] > 127 || text.Length < 2) return first;
            var words = text.Split(new[] { ' ', '-', '_', '.' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length > 1 && words[1][0] < 128 && char.IsLetter(words[1][0]))
                return first + char.ToUpperInvariant(words[1][0]);
            return char.IsLetter(text[1]) && text[1] < 128 ? first + char.ToLowerInvariant(text[1]) : first;
        }
        public string Id, Name, Category, Subcategory;
        public long? Bytes;
        public bool Partial;
        // 概览、合并与隐私过滤只需要软件身份。行文字与分盘图例等到显示单个方块时才生成。
        private sealed class PendingApp
        {
            internal Installed Product;
            internal Snapshot Snapshot;
            internal Preference Preference;
            internal string Volume;
        }
        private object source;
        internal void SetProduct(Installed app,Snapshot snapshot,Preference pref,string volume)
            =>source=new PendingApp{Product=app,Snapshot=snapshot,Preference=pref,Volume=volume};
        internal Type SourceType=>source is PendingApp?typeof(AppRow):source?.GetType();
        internal Installed Product=>source is PendingApp pending?pending.Product:(source as AppRow)?.App;
        public object Source
        {
            get
            {
                if(source is PendingApp pending)
                    source=new AppRow(pending.Product,pending.Snapshot,pending.Preference,pending.Volume,null,false);
                return source;
            }
            set=>source=value;
        }
        internal string Origin = ""; // 全机视图只保存原卷身份，不能用于文件操作。
        internal string OriginLabel = "";
        // 仅供规范化产品取图。容量、目录和交互仍使用当前卷原有的 Source。
        internal Snapshot ArtworkCatalog;
        public bool Match = true;
        public AppRow App => Source as AppRow;
        public FileRow File => Source as FileRow;
        public static SpaceLeaf FromApp(AppRow row, bool match)
        {
            return new SpaceLeaf
            {
                Id = row.Id, Name = row.Name, Category = row.Purpose.Name, Subcategory = row.Purpose.Subtitle,
                Bytes = row.Bytes, Partial = row.App.HasGap(row.VolumeId), Source = row, Match = match
            };
        }
    }

    internal sealed class SpaceNode
    {
        public readonly string Key;
        public readonly string Name;
        public readonly SpaceLeaf[] Items;
        public readonly long? Bytes;
        public readonly bool Partial;
        public readonly string Category;
        public bool IsGroup => Leaf == null;
        public readonly SpaceLeaf Leaf;
        public int Matches => Items.Count(i => i.Match);
        public string Amount => Bytes.HasValue ? (Partial ? "≥ " : "") + Info.Bytes(Bytes) : "待核实";
        public readonly List<SpaceNode> Children = new List<SpaceNode>();
        public bool Contains(string id) => id != null && Items.Any(i => Info.CI.Equals(i.Id, id));

        private SpaceNode(string key, string name, SpaceLeaf[] items, bool leaf = false)
        {
            Key = key;
            Name = name;
            Items = items;
            Leaf = leaf ? items[0] : null;
            if (items.Length > 0 && items.All(i => i.Category == items[0].Category))
                Category = items[0].Category;
            long total = 0;
            bool known = false;
            foreach (var item in items)
            {
                Partial |= item.Partial || !item.Bytes.HasValue;
                if (!item.Bytes.HasValue)
                    continue;
                if (item.Bytes.Value > long.MaxValue - total)
                {
                    Partial = true;
                    total = long.MaxValue;
                }
                else
                    total += Math.Max(0, item.Bytes.Value);
                known = true;
            }
            if (known)
                Bytes = total;
        }
        // 隐藏项目不改变分类占用或比较口径。名称、提示和操作入口只来自可见子项。
        internal SpaceNode VisibleTo(PrivateSpace space,string scope)
        {
            if(!space.Active || !IsGroup)return this;
            var visible=Items.Where(i=>!space.Hidden(i,scope)).ToArray();
            return visible.Length==Items.Length?this:new SpaceNode(this,visible);
        }
        private SpaceNode(SpaceNode group,SpaceLeaf[] visible)
        {
            Key=group.Key;Name=group.Name;Items=visible;Category=group.Category;
            Bytes=group.Bytes;Partial=group.Partial;
        }
        public static SpaceNode One(SpaceLeaf item) => new SpaceNode("id:" + item.Id,item.Name,new[] {item},true);
        internal static SpaceNode Group(string key,string name,IEnumerable<SpaceLeaf> entries)
        {
            return new SpaceNode(key,name,entries.OrderByDescending(i=>i.Bytes).ThenBy(i=>i.Name,StringComparer.CurrentCultureIgnoreCase).ThenBy(i=>i.Id,Info.CI).ToArray());
        }
        public SpaceNode Follow(List<string> path)
        {
            SpaceNode node = this;
            for (int i = 0; i < path.Count; i++)
            {
                var target = path[i];
                var next = node.Children.Find(c => c.Key == target && c.IsGroup);
                if (next == null)
                {
                    path.RemoveRange(i, path.Count - i);
                    break;
                }
                node = next;
            }
            return node;
        }
        public string Trail(List<string> path)
        {
            var labels = new List<string> { Name };
            var n = this;
            foreach (var key in path)
            {
                n = n.Children.FirstOrDefault(c => c.Key == key);
                if (n == null)
                    break;
                labels.Add(n.Name);
            }
            return string.Join("  ›  ", labels);
        }
    }

}

