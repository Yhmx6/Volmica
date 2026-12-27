using System;
using System.Linq;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void ScrollingRowsChecks()
        {
            Case("SR01 • 连续列表单行边界、像素锚点与大索引首尾",()=>{
                foreach(int height in new[]{40,44,54})
                foreach(int count in new[]{0,1,48,134,1000000000,int.MaxValue})
                {
                    var first=new RowRange(count,height,368,-500);
                    Eq(first.First,0);Eq(first.Start,0);Eq(first.Offset,0d);
                    var last=new RowRange(count,height,368,double.MaxValue);
                    Eq(last.End,count);
                    Require(last.End-last.Start<=Math.Ceiling(368d/height)+4);
                    Eq(RowRange.Target(count,count-1,int.MaxValue),Math.Max(0,count-1));
                    Eq(RowRange.Target(count,count-1,-count),0);
                    if(count<48)continue;
                    var middle=new RowRange(count,height,368,21*height+.75);
                    Eq(middle.First,21);Eq(middle.Offset,21*height+.75);
                    var wider=new RowRange(count,height,572,middle.Offset);
                    Eq(wider.First,middle.First);
                    Eq(new RowRange(count,height,368,22*height-.01).First,21);
                    Eq(new RowRange(count,height,368,22*height).First,22);
                }
            });
            Case("SR02 • 目录查询按需合并、反向与跳跃滚动、旧行身份和索引变化",()=>{
                const int count=1000003,size=64;
                AnalysisPage Batch(int n)=>new AnalysisPage{
                    Total=count,Items=Enumerable.Range(n*size,Math.Min(size,count-n*size))
                        .Select(i=>new AnalysisRow{Key="entry-"+i}).ToList()};
                var page=Batch(0);
                var firstItem=page.At(63);
                void Scroll(int at)
                {
                    var range=new RowRange(count,54,483,at*54d);
                    int rounds=0;
                    for(int missing=page.Missing(range,size);missing>=0;missing=page.Missing(range,size))
                    {
                        Require(++rounds<=3);
                        page.Include(Batch(missing),missing,size,range);
                    }
                    for(int i=range.Start;i<range.End;i++)Eq(page.At(i).Key,"entry-"+i);
                    Require(page.Items.Count<=size*4);
                }
                Scroll(57);Scroll(62);Scroll(67);Scroll(59);
                Require(ReferenceEquals(firstItem,page.At(63)));
                Scroll(368);Scroll(64);Scroll(count-1);Scroll(0);
                int prior=page.Items.Count;
                var changed=Batch(1);changed.Total--;
                bool rejected=false;
                try{page.Include(changed,1,size,new RowRange(count,54,483,57*54));}
                catch(System.IO.IOException){rejected=true;}
                Require(rejected && page.Items.Count==prior);
                var snap=new Snapshot{Volumes={new Volume{Id="A",Generation=1},new Volume{Id="B",Generation=1}}};
                var search=new NavFrame{Mode="search"};
                var folder=new NavFrame{Volume="A"};
                var all=AnalysisPage.ReadStamp(snap,search);
                var local=AnalysisPage.ReadStamp(snap,folder);
                snap.Volumes[1].Revision++;
                Require(all!=AnalysisPage.ReadStamp(snap,search) && local==AnalysisPage.ReadStamp(snap,folder));
                snap.Volumes[0].Generation++;
                Require(local!=AnalysisPage.ReadStamp(snap,folder));
            });
        }
    }
}
