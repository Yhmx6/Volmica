using System;
using System.Linq;
using System.Windows;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void OneScreenChecks()
        {
            SpaceLeaf[] Data(int n)=>Enumerable.Range(0,n).Select(i=>new SpaceLeaf{
                Id="item:"+i,Category=Kind.App,Name="示例 "+i,Bytes=10000000L/(1L+i*i)
            }).ToArray();
            Case("OS01 • 一屏布局含首末项，跨行共用净面积尺度，完整填充无越界",()=>{
                foreach(var box in new[]{(316,245),(620,400),(1370,920),(2240,450),(780,1390)})
                foreach(int count in new[]{1,3,9,54,87,181,512,2048})
                {
                    int w=box.Item1,h=box.Item2;
                    var nodes=Data(count).Select(SpaceNode.One).ToArray();
                    var tiles=OneScreenLayout.Arrange(nodes,w,h);
                    Eq(tiles.Length,count);
                    var weights=OneScreenLayout.Weights(count,Math.Max(1,w/125),i=>nodes[i].Bytes);
                    double net=tiles[0].Square.Width*tiles[0].Square.Height/weights[0];
                    double sum=0;
                    for(int i=0;i<count;i++)
                    {
                        var t=tiles[i];
                        Require(t.Square.Width>0 && t.Square.Height>0 && t.Slot.Contains(t.Square));
                        Require(t.Slot.Left>=0 && t.Slot.Top>=0 && t.Slot.Right<=w+.00001 && t.Slot.Bottom<=h+.00001);
                        Require(Math.Abs(t.Square.Width*t.Square.Height/weights[i]-net)<.0001);
                        if(i>0)
                        {
                            var previous=tiles[i-1].Slot;
                            Require(previous.Top==t.Slot.Top ? previous.Right<=t.Slot.Left+.00001 :
                                previous.Bottom<=t.Slot.Top+.00001 && t.Slot.Left==0);
                        }
                        sum+=t.Slot.Width*t.Slot.Height;
                    }
                    Require(Math.Abs(sum-w*h)<.0001);
                }
            });
            Case("OS02 • 大文件分类合计包含全部字节，尾块准确指向下一项，常规分类全显示",()=>{
                var source=Data(719);
                var rows=OneScreenLayout.Summary(source.Take(512).ToArray(),source.Length,source.Sum(x=>x.Bytes),Kind.App,512);
                Eq(rows.Length,512);
                Eq(rows.Sum(x=>x.Bytes),source.Sum(x=>x.Bytes));
                var more=(OneScreenLayout.Overflow)rows.Last().Source;
                Eq(more.First,511);Eq(more.Count,208L);
                Require(rows.Take(511).Concat(source.Skip(more.First)).SequenceEqual(source));
                Require(ReferenceEquals(OneScreenLayout.Summary(source,719,null,Kind.App,2048),source));
            });
        }
    }
}
