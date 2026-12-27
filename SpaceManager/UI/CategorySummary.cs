using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    internal sealed partial class DiskCanvas
    {
        private (string Name,long bytes)[] distribution=Array.Empty<(string,long)>();
        private void UpdateDistribution()
        {
            distribution=Array.Empty<(string,long)>();
            if(Data?.Classified!=true || Data.SourceDisks.Length<2 || Compact)return;
            long? total=CategorySummary?Group.Bytes:Data.Split.Other;
            if(!(total>0))return;
            var amounts=Data.SourceDisks.Select(v=>(v.Name,bytes:CategorySummary
                ? v.Breakdown.Where(p=>p.Kind==Group.Name).Sum(p=>p.Bytes)+(Group.Name==Kind.System?UsageSplit.ReserveOf(v)??0:0)
                :new UsageSplit(new[]{v}).Other??0L)).Where(x=>x.bytes>0).ToArray();
            // 保持盘签顺序，读数交叉时不互换位置。无法核对的总量不做推算。
            if(amounts.Length>=2 && amounts.Sum(i=>i.bytes)==total)distribution=amounts;
        }
        private int BarCount(double h)
        {
            int n=Math.Min(4,Math.Min(distribution.Length,Math.Max(0,(int)((h-143)/37))));
            return n<2?0:n;
        }
        private void PaintCategorySummary(DrawingContext dc,double w,double h,double px,Brush ink)
        {
            var category=Group.Name;
            double font=Math.Min(17,Math.Max(12,w*.09)),cx=w*.5;
            int count=BarCount(h);
            double symbol=h<123?0:Math.Min(44,Math.Min(w*.27,h*.19));
            double lines=count*37;
            double titleY=(h-lines)*.5+(symbol>0?symbol*.5-5:-font*.77);
            if(symbol>0)CategoryMark.Draw(dc,category,new Point(cx,titleY-symbol*.5-17),symbol,
                GlassArt.Active?CategoryGlass.For(category,Desk.Dark).Icon:ink);
            Write(dc,Kind.Display(category),6,titleY,w-12,font,ink,px,Strong,TextAlignment.Center);
            string amount=(Group.Partial?"≥ ":"")+Desk.Amount(Group.Bytes);
            double valueSize=Math.Min(w*.125,Math.Min(22,font*1.25));
            WriteQuantity(dc,amount,cx,titleY+font*1.57,w-22,valueSize,ink,px,Strong);
            PaintBars(dc,count,w,titleY+font*1.57+35,px,ink);
        }
        private void PaintBars(DrawingContext dc,int count,double w,double y,double px,Brush ink)
        {
            if(count<=0)return;
            var rows=distribution;
            long total=rows.Sum(x=>x.bytes);
            double pad=Math.Max(16,w*.12),width=w-2*pad;
            var track=SystemParameters.HighContrast?SystemColors.WindowTextBrush:Brush(Desk.Dark?"#434FC3EF":"#28445978");
            var accent=SystemParameters.HighContrast?SystemColors.HighlightBrush:Desk.Focus;
            for(int i=0;i<count;i++,y+=37)
            {
                bool rest=i==count-1 && rows.Length>count;
                string name=rest?"其余":rows[i].Name;
                long bytes=rest?rows.Skip(i).Sum(x=>x.bytes):rows[i].bytes;
                double label=Math.Min(13,Math.Max(10,w*.076));
                Write(dc,name,pad,y,width*.32,label,ink,px,Strong);
                Write(dc,Desk.Amount(bytes),pad+width*.24,y,width*.76,label,ink,px,Body,TextAlignment.Right);
                var bar=new Rect(pad,y+13,width,3);
                dc.DrawRoundedRectangle(track,null,bar,1.5,1.5);
                bar.Width=width*(bytes/(double)total);
                dc.DrawRoundedRectangle(accent,null,bar,1.5,1.5);
            }
        }
    }
}
