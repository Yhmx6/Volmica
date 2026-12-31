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
        // 背景取光和标题栏定位会让两张读数卡在一帧内重绘数次。只复用文字和
        // 环图的绘制命令，悬停、焦点和真实底片始终由按钮重新绘制。
        private DrawingGroup categoryText,capacityText;
        private (double width,double height,double dpi,bool dark,Brush ink,Brush accent,string category,string amount) categoryKey;
        private (string Name,long bytes)[] categoryRows=Array.Empty<(string,long)>();
        private (double width,double height,double dpi,bool dark,Brush ink,Brush dim,
            long total,long? used,long available) capacityKey;
        private void ResetReadings()
        {
            categoryText=capacityText=null;
            categoryKey=default;
            categoryRows=Array.Empty<(string,long)>();
            capacityKey=default;
        }
        private void UpdateDistribution()=>distribution=DistributionFor(CategorySummary?Group:null);
        private (string Name,long bytes)[] DistributionFor(SpaceNode category)
        {
            if(Data?.Classified!=true || Data.SourceDisks.Length<2 || Compact)return Array.Empty<(string,long)>();
            long? total=category?.Bytes;
            if(category==null)total=Data.Split.Other;
            if(!(total>0))return Array.Empty<(string,long)>();
            var amounts=Data.SourceDisks.Select(v=>(v.Name,bytes:category!=null
                ? v.Breakdown.Where(p=>p.Kind==category.Name).Sum(p=>p.Bytes)+(category.Name==Kind.System?UsageSplit.ReserveOf(v)??0:0)
                :new UsageSplit(new[]{v}).Other??0L)).Where(x=>x.bytes>0).ToArray();
            // 保持盘签顺序，读数交叉时不互换位置。无法核对的总量不做推算。
            return amounts.Length>=2 && amounts.Sum(i=>i.bytes)==total?amounts:Array.Empty<(string,long)>();
        }
        private static int BarCount(double h,int length)
        {
            int n=Math.Min(4,Math.Min(length,Math.Max(0,(int)((h-143)/37))));
            return n<2?0:n;
        }
        private void PaintCategorySummary(DrawingContext dc,double w,double h,double px,Brush ink)=>
            ReadCategory(dc,w,h,px,ink,Group,distribution);

        private void ReadCategory(DrawingContext dc,double w,double h,double px,Brush ink,
            SpaceNode group,(string Name,long bytes)[] rows)
        {
            string amount=(group.Partial?"≥ ":"")+Desk.Amount(group.Bytes);
            if(!GlassArt.Active || Resizing || SystemParameters.HighContrast)
            {
                if(dc!=null)DrawCategorySummary(dc,w,h,px,ink,group.Name,amount,rows);
                return;
            }
            var key=(w,h,px,Desk.Dark,ink,Desk.Focus,group.Name,amount);
            // 只保留一个分类的字形，数字、盘名或分量有任何改变即重画。
            if(categoryText==null || categoryKey!=key || !categoryRows.AsSpan().SequenceEqual(rows))
            {
                var drawing=new DrawingGroup();
                using(var copy=drawing.Open())DrawCategorySummary(copy,w,h,px,ink,group.Name,amount,rows);
                categoryText=drawing;
                categoryKey=key;
                categoryRows=rows;
            }
            dc?.DrawDrawing(categoryText);
        }
        private void DrawCategorySummary(DrawingContext dc,double w,double h,double px,Brush ink,
            string category,string amount,(string Name,long bytes)[] rows)
        {
            double font=Math.Min(17,Math.Max(12,w*.09)),cx=w*.5;
            int count=BarCount(h,rows.Length);
            double symbol=h<123?0:Math.Min(44,Math.Min(w*.27,h*.19));
            double lines=count*37;
            double titleY=(h-lines)*.5+(symbol>0?symbol*.5-5:-font*.77);
            if(symbol>0)CategoryMark.Draw(dc,category,new Point(cx,titleY-symbol*.5-17),symbol,
                GlassArt.Active?CategoryGlass.For(category,Desk.Dark).Icon:ink);
            Write(dc,Kind.Display(category),6,titleY,w-12,font,ink,px,Strong,TextAlignment.Center);
            double valueSize=Math.Min(w*.125,Math.Min(22,font*1.25));
            WriteQuantity(dc,amount,cx,titleY+font*1.57,w-22,valueSize,ink,px,Strong);
            PaintBars(dc,count,w,titleY+font*1.57+35,px,ink,rows);
        }
        private void PaintBars(DrawingContext dc,int count,double w,double y,double px,Brush ink,(string Name,long bytes)[] rows)
        {
            if(count<=0)return;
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
