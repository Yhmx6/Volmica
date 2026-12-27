using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace SpaceManager
{
    // 每个方块仍使用滚动视图的面积权重。先按长宽比换行，再扣除间距，所有行共用同一缩放系数。
    internal static class OneScreenLayout
    {
        internal const int FileLimit=512;
        internal const int KnownLimit=2048;
        internal sealed class Overflow
        {
            internal readonly int First;
            internal readonly long Count;
            internal Overflow(int first,long count){First=first;Count=count;}
        }

        // 文件查询一次最多返回 512 项。保留合计与总数，最后一个方块能定位到滚动视图中的首个未显示项。
        internal static SpaceLeaf[] Summary(SpaceLeaf[] rows,long count,long? bytes,string category,int limit)
        {
            if(count<=limit)return rows;
            int n=limit-1;
            if(rows.Length<n || rows.LongLength>count)throw new InvalidOperationException("索引已变化");
            long? remaining=bytes;
            var summary=new SpaceLeaf[limit];
            Array.Copy(rows,summary,n);
            for(int i=0;i<n;i++)remaining-=summary[i].Bytes;
            if(remaining<0)throw new InvalidOperationException("分类容量已变化");
            summary[n]=new SpaceLeaf{Id="summary:"+category,Name="其余 "+(count-n).ToString("N0",Info.Display)+" 项",
                Category=category,Bytes=remaining,Source=new Overflow(n,count-n)};
            return summary;
        }

        internal static double[] Weights(int count,int columns,Func<int,long?> value)
        {
            var result=new double[count];
            double sum=0,largest=0;
            for(int i=0;i<count;i++)
            {
                double bytes=Math.Max(0,value(i)??0);
                result[i]=bytes;sum+=bytes;
                largest=Math.Max(largest,bytes);
            }
            double span=largest==0?0:Math.Min(6.4,columns-.65)*Math.Max(0,1-sum/count/largest);
            for(int i=0;i<count;i++)result[i]=span==0?1:1+span*Math.Pow(result[i]/largest,.74);
            return result;
        }

        internal static TileSpot[] Arrange(IList<SpaceNode> items,double w,double h,double? scrollWidth=null)
        {
            int n=items.Count;
            if(n==0 || w<1 || h<1)return Array.Empty<TileSpot>();
            int columns=Math.Max(1,Math.Min(64,(int)((scrollWidth??w)/125)));
            var area=Weights(n,columns,i=>items[i].Bytes);
            var edge=area.Select(Math.Sqrt).ToArray();
            var remaining=edge.Sum();
            int rows=Math.Max(1,Math.Min(n,(int)Math.Round(Math.Sqrt(n*h*1.19/w))));
            double gap=Math.Min(5,Math.Sqrt(w*h/n)*.043);
            gap=Math.Min(gap,h/(rows*3));
            var starts=new int[rows+1];
            var sums=new double[rows];
            for(int row=0;row<rows;row++)
            {
                int first=starts[row],end=first,left=rows-row;
                double target=remaining/left,taken=0;
                while(end<=n-left)
                {
                    if(left>1 && end>first && taken+edge[end]*.5>target)break;
                    sums[row]+=area[end];taken+=edge[end++];
                }
                starts[row+1]=end;
                remaining-=taken;
                gap=Math.Min(gap,w/((end-first)*3));
            }
            double required=0;
            for(int row=0;row<rows;row++)
                required+=sums[row]/(w-(starts[row+1]-starts[row])*gap);
            double scale=(h-gap*rows)/required;
            var tiles=new TileSpot[n];
            double y=0;
            for(int row=0;row<rows;row++)
            {
                int first=starts[row],end=starts[row+1];
                double span=w-gap*(end-first),height=scale*sums[row]/span,x=0;
                double bottom=row==rows-1?h:y+height+gap;
                for(int i=first;i<end;i++)
                {
                    double right=i==end-1?w:x+gap+area[i]*span/sums[row];
                    tiles[i]=TileSpot.Panel(new Rect(x,y,right-x,bottom-y),gap);
                    x=right;
                }
                y=bottom;
            }
            return tiles;
        }
    }
}
