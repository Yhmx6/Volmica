using System;
using System.Windows;
using System.Windows.Media;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    internal sealed partial class SpaceTile
    {
        // 应用名称按中文字、英文词和组合字形换行。只在接近单行宽度时略缩小字号。
        private static FormattedText AppTitle(string title, double width, double font, int lines, Brush color, double ppd)
        {
            var text = new FormattedText(title ?? "", Info.Display, FlowDirection.LeftToRight, Strong, font, color, ppd);
            double natural = text.Width;
            if (natural > width && natural < width * 1.17)
                text.SetFontSize(Math.Max(11, font * (width - .5) / natural));
            text.MaxTextWidth = width;
            text.MaxLineCount = lines;
            text.Trimming = TextTrimming.CharacterEllipsis;
            text.TextAlignment = TextAlignment.Center;
            return text;
        }

        // 滚动区的纵向布局需要排版后才知道图标余量。临时保留 WPF 这次排出的
        // 字形，确定纵坐标后仍按图标、名称、容量的原顺序绘制。
        private static DrawingGroup CaptionRun(FormattedText text,double x)
        {
            var run=new DrawingGroup();
            using(var line=run.Open())line.DrawText(text,new Point(x,0));
            return run;
        }
        private static void PlaceRun(DrawingContext dc,DrawingGroup run,double top,double ppd)
        {
            var position=new TranslateTransform(0,Math.Round(top*ppd)/ppd);
            position.Freeze();
            run.Transform=position;
            dc.DrawDrawing(run);
        }

        internal void DrawApplication(DrawingContext dc, Rect area, double ppd, Brush ink, Brush secondary, double round = 0)
        {
            double w = area.Width, h = area.Height;
            double cx = area.Left + w / 2, cy = area.Top + h / 2;
            double Fit(double rest, double held) => rest + round * (held - rest);
            double inset = Fit(Math.Min(13, Math.Max(4, w * .05)), 11.5);
            double width = w - 2 * inset;
            double font = Fit(Math.Min(18.5, Math.Max(12, Math.Min(w * .109, h * .141))), 13.2);
            double digits = Fit(Math.Max(11.5, font * .87), 13);
            string quantity = CardValue;
            bool record=h>=76 && round==0 && ScrollFace;
            var value = record?Quantity(quantity,digits,secondary,ppd):FittedQuantity(quantity,width,digits,10,secondary,ppd);
            var amountRun=record?CaptionRun(value,cx):null;
            if(record && value.Width>width)
            {
                amountRun=null;
                value=FittedQuantity(quantity,width,digits,10,secondary,ppd);
            }
            FormattedText unit = null;
            if (value.Width > width)
            {
                width = w - 4;
                inset = 2;
                value = FittedQuantity(quantity, width, digits, 9.5, secondary, ppd);
                int at = quantity.LastIndexOf(' ');
                if (value.Width > width && at > 0)
                {
                    value = FittedQuantity(quantity.Substring(0, at), width, 11, 9.5, secondary, ppd);
                    unit = Quantity(quantity.Substring(at + 1), 10, secondary, ppd);
                }
            }

            if (h < 76 && w >= 110)
            {
                double size = Math.Min(34, h * .55);
                double usable = width - size - 9;
                if (usable >= value.Width)
                {
                    double x = area.Left + inset + 1;
                    DrawMark(dc, x + size * .5, cy, size, ink, ppd);
                    var line = AppTitle(Node.Name, usable, 12.5, 1, ink, ppd);
                    line.TextAlignment = value.TextAlignment = TextAlignment.Left;
                    x += size + 8;
                    dc.DrawText(line, new Point(x, cy - (line.Height + value.Height + 1) * .5));
                    DrawQuantity(dc, value, x, cy + (line.Height + 1) * .5, ppd);
                    return;
                }
            }

            // 从实际的两行字高反推图标大小，避免第二行压住容量。小块保留最少 4 DIP 的边距。
            var name = AppTitle(Node.Name, width, font, h >= 88 ? 2 : 1, ink, ppd);
            var nameRun=record?CaptionRun(name,area.Left+inset):null;
            double gap = Fit(Math.Min(14, Math.Max(3, h * .054)), 4);
            double leading = Math.Min(3, h * .012);
            double reserved = name.Height + value.Height + (unit?.Height ?? 0) + leading;
            double maxIcon = h - reserved - gap - Math.Min(18, Math.Max(8, h * .13));
            double icon = Math.Min(maxIcon, Fit(Math.Min(64, Math.Min(w * .46, h * .41)), name.Height > 22 ? 32 : 40));
            if (icon < 16) icon = gap = 0;
            double top = cy - (icon + gap + reserved) * .5;
            if (icon > 0)
            {
                DrawMark(dc, cx, top + icon * .5, icon, ink, ppd);
                top += icon + gap;
            }
            if(nameRun!=null)PlaceRun(dc,nameRun,top,ppd);
            else dc.DrawText(name,new Point(area.Left+inset,Math.Round(top*ppd)/ppd));
            double baseline = top + name.Height + leading + value.Height * .5;
            if(amountRun!=null)PlaceRun(dc,amountRun,baseline-value.Height*.5,ppd);
            else DrawQuantity(dc,value,cx,baseline,ppd);
            if (unit != null)
                DrawQuantity(dc, unit, cx, baseline + (value.Height + unit.Height) / 2, ppd);
        }
    }
}
