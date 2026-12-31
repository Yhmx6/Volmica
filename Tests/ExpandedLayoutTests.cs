using System;
using System.Linq;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        internal static void ExpandedLayoutChecks()
        {
            SpaceLeaf[] Sample(long?[] sizes)=>sizes.Select((size,i)=>new SpaceLeaf{
                Id=i.ToString(),Name="样本 "+i,Category=Kind.App,Bytes=size
            }).ToArray();
            static double Area(TileSpot tile)=>tile.Square.Width*tile.Square.Height;
            Case("EL01 • 全展开跨带按净面积递减，尾带单项不放大",()=>{
                var sample=Sample(new long?[]{53900,20900,13800,13500,12900,10900,8000,5300,4800,
                    4600,4600,4600,4000,3900,3800,3300,3000,2700,2400,2100,2000,1700,1600,1500,
                    1200,1100,1100,1050,1030,1020,1018,969,949,898,810,799,779,713,695,674,646,
                    602,593,547,532,515,498,421,400,342,329,319,317,311,3,1,0,null});
                foreach(int w in new[]{316,480,720,1000,1370,1940,2710})
                {
                    var layout=new ExpandedLayout(w,sample.Length,sample);
                    int count=0;
                    double previous=double.MaxValue;
                    for(int i=0;i<layout.Count;i++)
                    {
                        Eq(layout.At(layout.Top(i)),i);
                        Eq(layout.At(layout.Top(i+1)-.001),i);
                        var row=layout.Spots(i);
                        for(int k=0;k<row.Length;k++)
                        {
                            double top=layout.RowTop(count);
                            Eq(layout.RowTop(layout.FirstAt(top)),top);
                            var slot=row[k].Square;
                            Require(slot.Left>=0 && slot.Right<=w && slot.Top>=0 && slot.Bottom<=layout.Height(i));
                            Require(slot.Width>=45 && slot.Height>=45);
                            for(int j=0;j<k;j++)Require(!slot.IntersectsWith(row[j].Square));
                            double area=Area(row[k]);
                            Require(area<=previous+.0001);
                            if(count>0 && sample[count].Bytes==sample[count-1].Bytes)
                                Require(Math.Abs(previous-area)<.0001);
                            previous=area;count++;
                        }
                    }
                    Eq(count,sample.Length);
                    Require(Area(layout.Spots(0)[0])>2*previous);
                }
            });
            Case("EL02 • 同容量跨带一致，超大文件索引按需定位",()=>{
                const int width=1370;
                var equal=Sample(Enumerable.Repeat<long?>(4096,91).ToArray());
                var plan=new ExpandedLayout(width,equal.Length,equal);
                var first=Area(plan.Spots(0)[0]);
                for(int band=0;band<plan.Count;band++)
                    foreach(var tile in plan.Spots(band))Require(Math.Abs(first-Area(tile))<.0001);
                Eq(plan.Spots(plan.Count-1).Length,1);
                var files=new ExpandedLayout(width,1000000000,null);
                Eq(files.At(files.Top(files.Count-1)),files.Count-1);
                Require(files.Spots(files.Count-1)==null && files.Height(files.Count-1)==312);
            });
            Case("EL04 • 首屏预画覆盖每一条可见行，视口边缘保留小数缩放余量",()=>
            {
                var apps=Sample(Enumerable.Range(1,163).Select(i=>(long?)(22000000000/Math.Pow(i,1.18))).ToArray());
                foreach(int width in new[]{316,640,925,1078,1370,1940})
                {
                    var plan=new ExpandedLayout(width,apps.Length,apps);
                    var all=Enumerable.Range(0,plan.Count).SelectMany(plan.Spots).ToArray();
                    foreach(double height in new[]{320,455,555.2,738.4,854.4,plan.Top(1)-1,plan.Top(1)-.01,plan.Top(plan.Count)})
                    {
                        int count=plan.FirstViewCount(all,height);
                        Require(count>0 && count<=apps.Length);
                        for(int i=0;i<all.Length;i++)
                        {
                            double y=plan.Top(i/plan.PerBand)+all[i].Slot.Top;
                            Eq(i<count,y<height+1);
                            if(i>=count)Require(y>=height);
                        }
                        var front=all.Take(Math.Min(all.Length,(plan.At(height)+1)*plan.PerBand)).ToArray();
                        Eq(plan.FirstViewCount(front,height),Math.Min(count,front.Length));
                    }
                }
            });
            Case("EL03 • 密集单屏最小边裁切后按可见面积核对容量",()=>{
                foreach(int n in new[]{3,7,9,10,27,58,91,180})
                {
                    var nodes=Sample(Enumerable.Range(1,n).Select(i=>(long?)(1L<<40)/(i*i)).ToArray())
                        .Select(SpaceNode.One).ToArray();
                    var tiles=OrderedLayout.Arrange(nodes,1370,920,false,5,true,true);
                    for(int i=1;i<tiles.Length;i++)Require(Area(tiles[i])<=Area(tiles[i-1])+.0001);
                    Require(Math.Abs(tiles.Sum(t=>t.Slot.Width*t.Slot.Height)-1370*920)<.01);
                }
            });
        }
    }
}
