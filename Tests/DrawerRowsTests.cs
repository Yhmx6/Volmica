using System;
using System.Linq;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void DrawerDataChecks()
        {
            Case("DR01 • 空间分析筛选覆盖结果末项、保留顺序与原读取边界",()=>{
                var data=new InsightResult{Included=2,Skipped=7,Limited=true};
                for(int i=0;i<1300;i++)
                    data.Items.Add(new InsightItem{Path="样本/"+i+".zip",Role="归档",Title=i==1299?"Tail":null,Group=i%10==0?"同组":null});
                Eq(SpaceTools.MatchingItems(data,"tail").Single(),data.Items.Last());
                Eq(SpaceTools.MatchingItems(data,"同组").Count,130);
                Eq(SpaceTools.MatchingItems(data,"无匹配").Count,0);
                Require(SpaceTools.MatchingItems(data,"").SequenceEqual(data.Items));
                Require(data.Limited && data.Skipped==7 && data.Items.Count==1300);
            });
            Case("DR02 • 图标核对末项可检索，待核实和缺失不混淆",()=>{
                var rows=Enumerable.Range(0,80).Select(i=>new MainWindow.PictureStatus{
                    Name="演示应用-"+i,NeedsReview=true,AlsoUsedBy=i%7==0?"共用":""
                }).ToList();
                Eq(MainWindow.MatchingArt(rows,"应用-79",0).Single(),rows.Last());
                Eq(MainWindow.MatchingArt(rows,"",1).Count,12);
                Eq(MainWindow.MatchingArt(rows,"",2).Count,0);
                Require(MainWindow.MatchingArt(rows,"",3).SequenceEqual(rows));
            });
            Case("DR03 • 归属勾选不能混入其它目录或索引代，滚动远跳只保留相邻范围",()=>{
                var scope=new IndexedDetail{Volume="v",Generation=8,Revision=4,Key="k",Path="模拟目录",Directory=true};
                var frame=new NavFrame{Volume="v",Generation=8,Key="k",Path=scope.Path};
                var volume=new Volume{Id="v",Generation=8,Revision=4};
                Require(MainWindow.RangeMatches(scope,frame,volume));
                var other=frame.Copy();other.Path="其它目录";Require(!MainWindow.RangeMatches(scope,other,volume));
                other=frame.Copy();other.Key="new";Require(!MainWindow.RangeMatches(scope,other,volume));
                other=frame.Copy();other.Generation++;Require(!MainWindow.RangeMatches(scope,other,volume));
                volume.Revision++;Require(!MainWindow.RangeMatches(scope,frame,volume));
                Require(!MainWindow.RangeMatches(scope,frame,null));
                const int total=2000000,size=32;
                AnalysisPage Read(int b)=>new AnalysisPage{Total=total,Items=Enumerable.Range(b*size,size)
                    .Select(i=>new AnalysisRow{Key="item:"+i}).ToList()};
                var cache=Read(0);
                foreach(int target in new[]{0,28,93,1000000,total-1,4})
                {
                    var range=new RowRange(total,38,300,target*38d);
                    for(int i=0;i<4;i++)
                    {
                        int missing=cache.Missing(range,size);
                        if(missing<0)break;
                        cache.Include(Read(missing),missing,size,range);
                    }
                    Require(cache.Items.Count<=size*4);
                    Eq(cache.At(target).Key,"item:"+target);
                }
            });
        }
    }
}
