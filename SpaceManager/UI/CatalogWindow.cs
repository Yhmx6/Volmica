using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpaceManager
{
    // BrowseCatalog 只给出是否还有后续记录。末尾保留一个加载位置，不为总数再查一遍全库。
    internal sealed class CatalogWindow
    {
        internal const int Batch=48;
        private readonly Dictionary<int,CatalogEntry[]> blocks=new Dictionary<int,CatalogEntry[]>();
        internal int Count {get;private set;}
        internal bool HasMore {get;private set;}
        internal int Cached=>blocks.Count;
        internal CatalogEntry At(int index)
        {
            if(index<0 || index>=Count || !blocks.TryGetValue(index/Batch,out var entries))return null;
            int local=index%Batch;
            return local<entries.Length?entries[local]:null;
        }
        internal int Need(RowRange range)
        {
            if(Count==0)return -1;
            if(At(range.First)==null)return range.First/Batch;
            int end=(int)Math.Min((long)range.End+5,Count);
            for(int i=range.Start/Batch;i<=(end-1)/Batch;i++)
                if(!blocks.ContainsKey(i))return i;
            return -1;
        }
        internal void Store(int block,CatalogPage page,RowRange range)
        {
            int start=checked(block*Batch);
            if(page.Rows.Count>Batch || page.HasMore && page.Rows.Count!=Batch ||
               Count>0 && (start>=Count || start+page.Rows.Count<Count-1 && !page.HasMore))
                throw new IOException("文件地图已变化，请重新读取。");
            int end=checked(start+page.Rows.Count+(page.HasMore?1:0));
            if(end>=Count){Count=end;HasMore=page.HasMore;}
            blocks[block]=page.Rows.ToArray();
            foreach(int key in blocks.Keys.Where(k=>k!=block && (k<range.Start/Batch-1 || k>range.End/Batch+1)).ToArray())
                blocks.Remove(key);
        }
    }
}
