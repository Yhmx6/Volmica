using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    // Windows 的用户可用量可能受配额影响。容量环只能取同一批在线卷的总量和整卷空闲。
    internal readonly struct CapacityReading
    {
        internal readonly long Total,Available;
        internal readonly long? Used,Free;
        internal bool Known=>Used.HasValue;
        internal double Fraction=>Known?Used.Value/(double)Total:0;
        internal CapacityReading(IEnumerable<Volume> source)
        {
            long total=0,free=0,available=0;
            bool known=true;
            foreach(var disk in source)
            {
                if(disk==null || !disk.Online || disk.Total<=0){known=false;continue;}
                total=checked(total+disk.Total);
                available=checked(available+Math.Max(0,disk.Available));
                if(!disk.WholeVolumeKnown || disk.Free<0 || disk.Free>disk.Total)known=false;
                else free=checked(free+disk.Free);
            }
            Total=total;Available=available;
            Free=known && total>0?free:(long?)null;
            Used=Total-Free;
        }
        internal string Title=>Known
            ? $"已用 {Desk.Amount(Used)}，{Desk.Percent(Used,Total)}，剩余 {Desk.Amount(Free)}，{Desk.Percent(Free,Total)}"
            : "整盘占用待核实";
        internal string Account=>$"当前账户可用 {Desk.Amount(Available)}，{Desk.Percent(Available,Total)}";
        internal void Paint(DrawingContext dc,double w,double h,double px,Brush ink,Brush dim)
        {
            double diameter=DiskCanvas.RingDiameter(w,h);
            double cx=w*.5,cy=h*.5;
            string used=Desk.Amount(Used),free=Desk.Amount(Free),pct=Desk.Percent(Used,Total);
            void Line(string label,double y,double width,double font,Brush color,Typeface type)
            {
                if(width<10 || font<7)return;
                while(font>9.25 && Desk.Fit(label,width,font,type,px)==null)font-=.4;
                Write(dc,label,cx-width*.5,cy+y,width,font,color,px,type,TextAlignment.Center);
            }
            if(diameter<64)
            {
                Line(Known?"已用 "+pct:"待核实",-Math.Min(10,h*.15),w-12,12,ink,Strong);
                if(h>=46)Line(Known?"剩余 "+free:"可用 "+Desk.Amount(Available),Math.Min(11,h*.16),w-12,11,dim,Body);
                return;
            }
            FreeRing.Draw(dc,new Point(cx,cy),diameter*.5,Fraction);
            double labelSize=Math.Min(14,Math.Max(10,diameter*.093));
            double amountSize=Math.Min(24,Math.Max(11,diameter*.146));
            double gap=diameter*.172;
            if(!Known)
            {
                Line("占用待核实",-gap,diameter*.73,labelSize,ink,Strong);
                Line("账户可用",0,diameter*.8,labelSize,dim,Body);
                Line(Desk.Amount(Available),gap,diameter*.76,labelSize,ink,Strong);
                return;
            }
            if(diameter<96)
            {
                Line("已用 "+pct,-gap,diameter*.78,10,ink,Strong);
                Line("剩余",0,diameter*.76,10,dim,Body);
                Line(free,gap,diameter*.75,10.5,ink,Strong);
                return;
            }
            Line("已用  "+pct,-gap,diameter*.77,labelSize,ink,Strong);
            Line(used,0,diameter*.82,amountSize,ink,Strong);
            Line("剩余  "+free,gap,diameter*.78,labelSize,dim,Body);
        }
    }
}
