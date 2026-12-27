using System;
using System.Linq;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void LibraryScrollChecks()
        {
            Case("LS01 • 合集选择器按需读至末尾，返回旧位置，缓存保持有界",()=>{
                const int batch=CatalogWindow.Batch,total=batch*30+7;
                CatalogPage Read(int n)
                {
                    int start=n*batch,limit=Math.Min(batch,total-start);
                    var page=new CatalogPage{HasMore=start+limit<total};
                    for(int i=start;i<start+limit;i++)
                        page.Rows.Add(new CatalogEntry{Volume="demo:"+i%3,Key="entry-"+i});
                    return page;
                }
                var stream=new CatalogWindow();
                stream.Store(0,Read(0),default);
                Eq(stream.Count,batch+1);Require(stream.HasMore);
                void Move(int index)
                {
                    var range=new RowRange(stream.Count,54,392,index*54d);
                    int reads=0;
                    for(int n=stream.Need(range);n>=0;n=stream.Need(range))
                    {
                        Require(++reads<=3);
                        stream.Store(n,Read(n),range);
                    }
                    Require(stream.Cached<=4);
                    for(int row=range.Start;row<range.End;row++)
                        Eq(stream.At(row).Key,"entry-"+row);
                }
                for(int i=0;i<30;i++)Move((i+1)*batch-5);
                Eq(stream.Count,total);Require(!stream.HasMore);Eq(stream.At(total-1).Key,"entry-"+(total-1));
                Move(0);Move(600);Move(49);Move(1207);
                Eq(stream.Count,total);
                var restored=new CatalogWindow();
                restored.Store(12,Read(12),default);
                Eq(restored.At(12*batch+2).Key,"entry-"+(12*batch+2));
                var invalid=Read(12);invalid.Rows.Clear();
                bool rejected=false;
                try{restored.Store(12,invalid,default);}
                catch(System.IO.IOException){rejected=true;}
                Require(rejected);
            });
            Case("LS02 • 长关联画板两列随视口加载，中心随滚动保留，所有卡片均可到达",()=>{
                foreach(bool narrow in new[]{true,false})
                foreach(int count in new[]{0,1,2,4,19,600,10001})
                {
                    var extent=new BoardExtent(count,narrow);
                    const double height=518;
                    foreach(double scale in new[]{.52,1,1.78})
                    {
                        double max=extent.Max(scale,height);
                        var seen=new bool[count];
                        for(double pos=0;;pos=Math.Min(max,pos+height*.71))
                        {
                            double top=max==0?(height-extent.Height*scale)/2:9-pos;
                            var hub=extent.Center(top,scale,height);
                            Require(hub.Top*scale+top>=-.01 && hub.Bottom*scale+top<=height+.01);
                            var (start,end)=extent.Visible(top,scale,height);
                            Require(start>=0 && start<=end && end<=count && end-start<30);
                            for(int n=start;n<end;n++)
                            {
                                var card=extent.Box(n);
                                Require(card.Left>=0 && card.Right<=extent.Width && card.Top>=0 && card.Bottom<=extent.Height);
                                Require(!hub.IntersectsWith(card));
                                if(card.Top*scale+top<height && card.Bottom*scale+top>0)seen[n]=true;
                            }
                            if(pos==max)break;
                        }
                        Require(seen.All(x=>x));
                    }
                }
            });
        }
    }
}
