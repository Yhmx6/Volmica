using System;
using System.Windows;

namespace SpaceManager
{
    // 明细已在内存的分类用同一把面积尺。带只用于虚拟化，不再各自瓜分固定高度。
    // 只缓存面积和每带起点，真正的矩形按需生成。未知文件页仍按索引偏移读取，不预读全卷。
    internal sealed class ExpandedLayout
    {
        private readonly double[] areas;
        private readonly double width,baseArea;
        private readonly double[] tops;
        private const double Gap=5;
        internal const double FileBandHeight=312;
        internal static int Columns(double width)=>Math.Max(1,Math.Min(64,(int)(width/125)));
        internal readonly int PerBand,Count;
        internal double Top(int number)=>tops==null?number*FileBandHeight:tops[number];
        internal double Height(int number)=>Top(number+1)-Top(number);
        // 预画和正式打开共用同一个边界，保留 1 DIP 余量接住非整数缩放下的最后一行。
        internal static bool InFirstView(double bandTop,TileSpot spot,double height)=>bandTop+spot.Slot.Top<height+1;
        internal int FirstViewCount(TileSpot[] slots,double height)
        {
            int count=0;
            while(count<slots.Length && InFirstView(Top(count/PerBand),slots[count],height))count++;
            return count;
        }
        internal int At(double y)
        {
            if(tops==null)return Math.Max(0,Math.Min(Count-1,(int)(y/FileBandHeight)));
            int index=Array.BinarySearch(tops,y);
            return Math.Max(0,Math.Min(Count-1,index<0?~index-1:index));
        }
        internal int FirstAt(double offset)
        {
            int number=At(offset),index=number*PerBand;
            var slots=Spots(number);
            if(slots!=null)
                for(int i=0;i<slots.Length;i++)
                    if(Top(number)+slots[i].Slot.Bottom>offset+.001)return index+i;
            return index;
        }
        internal double RowTop(int index)
        {
            int number=index/PerBand;
            var slots=Spots(number);
            return Top(number)+(slots==null?0:slots[index%PerBand].Slot.Top);
        }
        internal double RowHeight(int index)
        {
            int number=index/PerBand;
            var slots=Spots(number);
            return slots==null?Height(number):slots[index%PerBand].Slot.Height;
        }
        internal ExpandedLayout(double available,long total,SpaceLeaf[] items)
        {
            width=Math.Max(16,available);
            int columns=Columns(width);
            PerBand=columns*3;
            Count=checked((int)((total-1)/PerBand+1));
            if(items==null)return;
            if(items.LongLength!=total || total<=0)throw new ArgumentException(nameof(items));
            areas=OneScreenLayout.Weights(items.Length,columns,i=>items[i].Bytes);
            baseArea=(width/columns-Gap)*99;
            for(int i=0;i<items.Length;i++)areas[i]*=baseArea;
            tops=new double[Count+1];
            for(int i=0;i<Count;i++)tops[i+1]=tops[i]+Arrange(i,null);
        }
        internal TileSpot[] Spots(int number)
        {
            if(areas==null)return null;
            var spots=new TileSpot[Math.Min(PerBand,areas.Length-number*PerBand)];
            Arrange(number,spots);
            return spots;
        }
        private double Arrange(int number,TileSpot[] target)
        {
            int start=number*PerBand,n=Math.Min(PerBand,areas.Length-start);
            // 用理想边长决定换行。最后一带用空位补齐计算，末尾单项不会撑满整屏。
            double Area(int i)=>i>=n?baseArea:areas[start+i];
            double Ideal(double area)=>Math.Sqrt(area/baseArea)*(width/(PerBand/3));
            double remaining=0,y=0;
            for(int i=0;i<PerBand;i++)remaining+=Ideal(Area(i));
            int lines=Math.Min(PerBand,Math.Max(1,(int)Math.Round(remaining/width)));
            int first=0;
            while(first<n)
            {
                double goal=remaining/lines,extent=0,sum=0;
                int end=first;
                while(end<=PerBand-lines)
                {
                    double area=Area(end),ideal=Ideal(area);
                    if(lines>1 && end>first && extent+ideal*.5>goal)break;
                    extent+=ideal;sum+=area;end++;
                }
                // 先扣除每块的缝隙，再用同一行的净面积反算净高。这样各行的
                // (宽 - 间距) × (高 - 间距) 正好是目标面积，而非含边距的槽位面积。
                double height=sum/(width-(end-first)*Gap),x=0;
                if(target!=null)
                    for(int i=first;i<end && i<n;i++)
                    {
                        double w=Area(i)/height+Gap;
                        target[i]=TileSpot.Panel(new Rect(x,y,w,height+Gap),Gap);
                        x+=w;
                    }
                remaining-=extent;lines--;first=end;y+=height+Gap;
            }
            return y;
        }
    }
}
