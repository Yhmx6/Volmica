using System;
using System.Windows;

namespace SpaceManager
{
    // 两列关联共享纵坐标，中心随视口停留。画布的范围与已创建的卡片数互相独立。
    internal readonly struct BoardExtent
    {
        internal readonly int Count;
        internal readonly double Width,Height,Step,Outer,Inner,Half,CardHeight;
        private readonly double first;
        internal BoardExtent(int count,bool compact)
        {
            Count=count;
            Outer=compact?155:210;
            Inner=compact?178:244;
            Half=compact?56:65;
            CardHeight=compact?92:104;
            Width=16+Inner+Math.Min(count,2)*(Outer+(compact?104:126));
            int rows=(int)((count+1L)/2);
            Step=compact?(rows<=2?142:120):(rows<=2?176:143);
            Height=Math.Max(compact?190:240,Step*(rows-1)+(compact?110:126));
            first=(Height-Step*(rows-1))*.5;
        }
        internal Rect Box(int index)
        {
            double x=index%2==0?8:Width-Outer-8;
            return new Rect(x,first+index/2*Step-CardHeight/2,Outer,CardHeight);
        }
        internal Rect Center(double y,double scale,double viewport)
        {
            double x=Count==1?Width-Inner/2-8:Width/2;
            double middle=Math.Max(Half+8,Math.Min(Height-Half-8,(viewport*.5-y)/scale));
            return new Rect(x-Inner/2,middle-Half,Inner,Half*2);
        }
        internal (int start,int end) Visible(double y,double scale,double viewport)
        {
            int start=(int)Math.Max(0,Math.Floor((-y/scale-first-CardHeight*.5)/Step));
            int end=(int)Math.Max(0,Math.Ceiling(((viewport-y)/scale-first+CardHeight*.5)/Step)+1);
            return ((int)Math.Min(Count,start*2L),(int)Math.Min(Count,end*2L));
        }
        internal double Max(double scale,double viewport)=>Height*scale>viewport-17.99?Height*scale-viewport+18:0;
    }
}
