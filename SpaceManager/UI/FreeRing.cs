using System;
using System.Windows;
using System.Windows.Media;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    // 彩色弧为已用，底轨为剩余。渐变固定在整圈，读数变化时只改弧长。
    internal static class FreeRing
    {
        internal static void Draw(DrawingContext dc,Point center,double radius,double used)
        {
            // 仅镜像环及其渐变、端点。圆心文字和按钮命中区保持正向。
            dc.PushTransform(new ScaleTransform(-1,1,center.X,center.Y));
            try { DrawRing(dc,center,radius,used); }
            finally { dc.Pop(); }
        }
        private static void DrawRing(DrawingContext dc,Point center,double radius,double used)
        {
            double fraction=Math.Min(1,Math.Max(0,used));
            bool gel=Appearance.Skin==SkinKind.Gel, gilt=Appearance.Skin==SkinKind.Gilt;
            bool dark=Desk.Dark;
            double width=gel?Math.Max(5,radius*.105):gilt?2.8:GlassArt.Active?Math.Max(3.75,radius*.083):Math.Max(4.2,radius*.102);
            var track=new EllipseGeometry(center,radius,radius);
            Geometry arc=track;
            if(fraction<1)
            {
                double angle=2*Math.PI*fraction;
                var segment=new StreamGeometry();
                using(var path=segment.Open())
                {
                    path.BeginFigure(new Point(center.X,center.Y-radius),false,false);
                    path.ArcTo(new Point(center.X+radius*Math.Sin(angle),center.Y-radius*Math.Cos(angle)),
                        new Size(radius,radius),0,fraction>.5,SweepDirection.Clockwise,true,false);
                }
                segment.Freeze();
                arc=segment;
            }
            void Line(Geometry shape,Brush b,double thickness) =>
                dc.DrawGeometry(null,Outline(b,thickness),shape);
            if(SystemParameters.HighContrast)
            {
                Line(track,SystemColors.WindowTextBrush,1);
                if(fraction>0)Line(arc,SystemColors.HighlightBrush,width);
                return;
            }
            if(gel)
            {
                Line(track, Brush(dark ? "#525C7192" : "#475A7DA4"), width);
                if (fraction <= 0) return;
                var arcBrush = new LinearGradientBrush
                {
                    MappingMode = BrushMappingMode.Absolute,
                    StartPoint = new Point(center.X - radius * .45, center.Y - radius * 1.08),
                    EndPoint = new Point(center.X + radius, center.Y - radius * .32)
                };
                arcBrush.GradientStops.Add(new GradientStop(Brush(dark ? "#FF80C2" : "#C62E88").Color, 0));
                arcBrush.GradientStops.Add(new GradientStop(Brush(dark ? "#CE8BFF" : "#8F44D3").Color, .55));
                arcBrush.GradientStops.Add(new GradientStop(Brush(dark ? "#799EFF" : "#484DDD").Color, 1));
                arcBrush.Freeze();
                Line(arc, Brush(dark ? "#24D485FF" : "#159638D9"), width * 1.68);
                Line(arc, arcBrush, width);
                if (fraction < 1 && fraction * 2 * Math.PI * radius > width)
                {
                    double t = 2 * Math.PI * fraction;
                    var end = new Point(center.X + radius * Math.Sin(t), center.Y - radius * Math.Cos(t));
                    dc.DrawEllipse(Brush("#EEFFFFFF"), null, end, width * .23, width * .23);
                }
            }
            else
            {
                Line(track,Brush(gilt?"#568E774A":dark?"#40C4DEEF":"#403C5674"),gilt?1.4:width*.88);
                if(fraction<=0)return;
                if(GlassArt.Active)
                {
                    var glow = Brush(dark ? "#204FA9FF" : "#1856C1FF");
                    Line(arc, glow, width * 1.62);
                    var sweep = new LinearGradientBrush
                    {
                        MappingMode = BrushMappingMode.Absolute,
                        StartPoint = new Point(center.X - radius * .52, center.Y - radius * 1.05),
                        EndPoint = new Point(center.X + radius, center.Y - radius * .28)
                    };
                    sweep.GradientStops.Add(new GradientStop(Brush(dark ? "#6782FF" : "#305CCC").Color, 0));
                    sweep.GradientStops.Add(new GradientStop(Brush(dark ? "#45C2FF" : "#0077D8").Color, .46));
                    sweep.GradientStops.Add(new GradientStop(Brush(dark ? "#55EACE" : "#008775").Color, 1));
                    sweep.Freeze();
                    Line(arc, sweep, width);
                    if (fraction < 1 && fraction * 2 * Math.PI * radius > width)
                    {
                        double angle = 2 * Math.PI * fraction;
                        var tip = new Point(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle));
                        GlassArt.Glow(dc, tip, width * 1.9, Brush(dark ? "#7DE8FF" : "#1694FF").Color, 90);
                        dc.DrawEllipse(Brushes.White, null, tip, width * .24, width * .24);
                    }
                    return;
                }
                var color=Fade(Brush("#BD862A"),Brush("#F3C86B"),42);
                Line(arc,color,width);
            }
        }
    }
}
