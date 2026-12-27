using System;
using System.Windows;
using System.Windows.Media;

namespace SpaceManager
{
    // 分类与总览共享左下角的容量环。仅上方的分盘摘要交叉淡入淡出。
    internal sealed class CapacityMotion
    {
        internal sealed class Frame
        {
            internal Rect Box,Other,Content;
            internal DrawingImage Panel,Used;
            internal string Disk;
        }

        internal static Frame Capture(VolumeScreen view)
        {
            var map=view.Map;
            var free=map.freeInfo;
            if(map.Compact || map.Data?.Disk==null || !free.IsVisible || free.Parent!=map ||
                free.ActualWidth<24 || free.ActualHeight<24 || map.Free.Width<24)return null;
            Rect Bounds(FrameworkElement e)=>new Rect(e.TranslatePoint(new Point(),view.Board),e.RenderSize);
            var box=Bounds(free);
            var surface=new DrawingGroup();
            using(var dc=surface.Open())
            {
                dc.DrawRectangle(Brushes.Transparent,null,new Rect(box.Size));
                map.PaintFreeSurface(dc,box.Width,box.Height,VisualTreeHelper.GetDpi(free).PixelsPerDip);
            }
            var panel=new DrawingImage((DrawingGroup)surface.GetCurrentValueAsFrozen());
            panel.Freeze();
            var frame=new Frame{Box=box,Panel=panel,Disk=map.Data.Disk.Id,
                Content=new Rect(map.TranslatePoint(map.Region.TopLeft,view.Board),map.Region.Size)};
            var other=map.OtherUsed;
            if(other.Parent==map && other.IsVisible && other.ActualHeight>1)
            {
                frame.Other=Bounds(other);
                frame.Used=MapFrame.Record(other);
            }
            return frame;
        }

        internal static bool Match(Frame a,Frame b)=>a!=null && b!=null && a.Disk==b.Disk &&
            Math.Abs(a.Box.Left-b.Box.Left)<.5 && Math.Abs(a.Box.Width-b.Box.Width)<.5 &&
            Math.Abs(a.Box.Bottom-b.Box.Bottom)<.5;

        private readonly Frame root,detail;
        private readonly DiskCanvas map;
        private readonly double dpi;
        private readonly DrawingGroup reading=new DrawingGroup();
        private double diameter=-1;
        internal readonly DrawingGroup Layer=new DrawingGroup();
        internal Rect Box {get;private set;}

        internal CapacityMotion(DiskCanvas source,Frame overview,Frame expanded)
        {
            map=source;
            dpi=VisualTreeHelper.GetDpi(map).PixelsPerDip;
            root=overview;detail=expanded;
        }

        // 只有极矮窗口的直径受高度限制。其余大小只复用已有字形和矢量圆弧。
        private void Readout(Rect box)
        {
            double next=DiskCanvas.RingDiameter(box.Width,box.Height);
            if(next==diameter && next>=70)return;
            diameter=next;
            using(var dc=reading.Open())
            {
                dc.PushTransform(new TranslateTransform(0,-box.Height*.5));
                map.PaintFreeReading(dc,box.Width,box.Height,dpi);
                dc.Pop();
            }
        }

        internal void Pose(double portion)
        {
            var r=root.Box;
            double y=r.Y+(detail.Box.Y-r.Y)*portion;
            var box=Box=new Rect(r.Left,y,r.Width,r.Bottom-y);
            Readout(box);
            using(var dc=Layer.Open())
            {
                void Summary(Frame frame,double opacity)
                {
                    if(frame.Used==null || opacity<=0 || frame.Other.IsEmpty)return;
                    dc.PushOpacity(opacity);
                    dc.DrawImage(frame.Used,frame.Other);
                    dc.Pop();
                }
                Summary(root,Math.Max(0,1-portion*1.75));
                Summary(detail,Math.Max(0,1-(1-portion)*1.75));
                void Face(ImageSource face,double opacity)
                {
                    if(opacity<=0)return;
                    dc.PushOpacity(opacity);
                    dc.DrawImage(face,box);
                    dc.Pop();
                }
                Face(root.Panel,1-portion);
                Face(detail.Panel,portion);
                dc.PushTransform(new TranslateTransform(box.X,box.Y+box.Height*.5));
                dc.DrawDrawing(reading);
                dc.Pop();
            }
        }
    }
}
