using System;
using System.Windows;
using System.Windows.Media;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    internal sealed partial class SpaceTile
    {
        private static string ShortCategory(string kind) => kind switch
        {
            Kind.Media => "影音",
            Kind.Archive => "备份",
            Kind.System => "系统",
            _ => Kind.Display(kind)
        };

        // 分类只有两字短名，应用与文件仍按实际名称换行。转场也从这里读取相同的字形与位置。
        private void DrawCategory(DrawingContext dc, Rect r, double ppd, Brush ink, Brush label, Brush iconTint)
        {
            void Mark(Point center, double size)
            {
                if (GlassArt.Active && !SystemParameters.HighContrast)
                    CategoryMark.Draw(dc, CategoryGlass.For(Node.Name, Desk.Dark), center, size);
                else
                    CategoryMark.Draw(dc, Node.Name, center, size, iconTint);
            }
            double w = r.Width, h = r.Height, a = Math.Min(w, h);
            double cx = r.Left + w / 2, cy = r.Top + h / 2;
            string title = ShortCategory(Node.Name);
            string amount = CardValue;
            double optical = Math.Min(a*1.23,Math.Sqrt(w*h));
            double font = Math.Min(23, Math.Max(14, 11.5+optical*.032));
            double quantity = Math.Min(39, Math.Max(15, 10+optical*.076));
            double icon = Math.Min(104, Math.Min(w * .415, h * .36));
            double space = Math.Min(14, Math.Max(3, a * .045));
            double inset = Math.Min(14, Math.Max(3, w * .055));
            double available = w - inset * 2;
            bool side = h < 108 && w >= 98 && w > h * 1.45;
            if (side)
            {
                icon = Math.Min(42, h * .5);
                space = Math.Min(15, w * .075);
                var numbers = Quantity(amount, quantity, ink, ppd, Strong);
                double labelWidth = Math.Max(numbers.Width, font * 2);
                icon = Math.Min(icon, available - labelWidth - space);
                if (icon >= 18)
                {
                    double start = cx - (labelWidth + icon + space) / 2;
                    Mark(new Point(start + icon / 2, cy), icon);
                    double textX = start + icon + space;
                    Write(dc, title, textX, cy - numbers.Height * .52, r.Right - textX, font, label, ppd, Strong);
                    numbers.TextAlignment = TextAlignment.Left;
                    DrawQuantity(dc, numbers, textX, cy + font * .66, ppd);
                    return;
                }
            }

            // 先给完整数字留空间。窄长方块容不下有效的字号时，单位在下一行居中显示。
            var line = FittedQuantity(amount, available, quantity, 11.5, ink, ppd, Strong);
            int unit = amount.IndexOf(' ');
            bool split = line.Width > available && unit > 0;
            if (split)
            {
                // 两行数字不会接近圆角，细长方块可借用一部分左右留白。
                line = FittedQuantity(amount.Substring(0, unit), w - 3, Math.Min(15, quantity),
                    9.5, ink, ppd, Strong);
            }
            double titleHeight = font * 1.33;
            double amountHeight = line.Height + (split ? 14 : 0);
            double iconGap = Math.Min(space, Math.Max(2, h * .036));
            double lineGap = Math.Min(5, Math.Max(1, h * .013));
            double textHeight = titleHeight + lineGap + amountHeight;
            icon = Math.Min(icon, h - textHeight - iconGap - Math.Min(16, h * .15));
            if (icon < 15) icon = iconGap = 0;
            double y = cy - (icon + iconGap + textHeight) * .5;
            if (icon > 0) Mark(new Point(cx, y + icon * .5), icon);
            y += icon + iconGap;
            Write(dc, title, r.Left + inset, y + titleHeight * .5, available, font, label, ppd, Strong, TextAlignment.Center);
            y += titleHeight + lineGap;
            if (line.Width <= (split ? w - 3 : available))
                DrawQuantity(dc, line, cx, y + line.Height * .5, ppd);
            else
                WriteQuantity(dc, split ? amount.Substring(0, unit) : amount, cx, y + line.Height * .5,
                    available, quantity, ink, ppd, Strong);
            if (split)
                Write(dc, amount.Substring(unit + 1), r.Left + inset, y + line.Height + 6, available, 10.5,
                    label, ppd, Body, TextAlignment.Center);
        }
    }
}
