using System;
using System.Windows;
using System.Windows.Media;

namespace SpaceManager
{
    // 将当前可见的绘制命令与布局偏移记录成一幅独立的图。不保留控件、事件和动画时钟，
    // 已冻结的图片、字形与笔刷可继续复用。遇到特效或过深的绘制树时使用原有位图路径。
    internal static class MapFrame
    {
        // 转场图只保留绘制命令，原按钮的高质量图标采样不会随它一起复制。
        internal static void Smooth(DependencyObject projection)
        {
            RenderOptions.SetBitmapScalingMode(projection,BitmapScalingMode.HighQuality);
            TextOptions.SetTextHintingMode(projection,TextHintingMode.Animated);
        }

        internal static DrawingImage Record(FrameworkElement root, params FrameworkElement[] layers) =>
            Record(root, layers, null);

        // 离场图只有方块外层变换可动，图像、字形、裁切及画刷仍取当前值的冻结副本。
        internal static DrawingImage Depart(FrameworkElement root, Func<SpaceTile, MatrixTransform> movement) =>
            Record(root, Array.Empty<FrameworkElement>(), movement);

        private static DrawingImage Record(FrameworkElement root, FrameworkElement[] layers, Func<SpaceTile, MatrixTransform> movement)
        {
            if(root.ActualWidth<1 || root.ActualHeight<1 || !root.IsArrangeValid)return null;
            try
            {
                int available=960;
                var area=new Rect(root.RenderSize);
                var group=new DrawingGroup();
                bool ok=true;
                using(var dc=group.Open())
                {
                    // 透明边距也必须计入 DrawingImage 的固有尺寸，否则平移时边缘会被重新拉伸。
                    dc.DrawRectangle(Brushes.Transparent,null,area);
                    dc.PushClip(new RectangleGeometry(area));
                    if(layers.Length==0)ok=Paint(root,dc,true,ref available,movement);
                    else foreach(var layer in layers)
                    {
                        if(VisualTreeHelper.GetParent(layer)!=root || !Paint(layer,dc,false,ref available))
                        {ok=false;break;}
                    }
                    dc.Pop();
                }
                if(!ok || group.Children.Count<2)return null;
                if(movement!=null)return new DrawingImage(group);
                // 直接 Freeze 会把原控件正在使用的可变画刷也锁住。取当前值副本，只冻结离场图。
                var frozen=(DrawingGroup)group.GetCurrentValueAsFrozen();
                var frame=new DrawingImage(frozen);
                frame.Freeze();
                return frame;
            }
            catch(Exception e) when(e is InvalidOperationException or ArgumentException or NotSupportedException or
                System.Runtime.InteropServices.COMException)
            {
                return null;
            }
        }

        private static T Snapshot<T>(T item) where T:Freezable =>
            item.IsFrozen ? item : (T)item.GetCurrentValueAsFrozen();

        private static bool Paint(Visual visual,DrawingContext dc,bool root,ref int available,
            Func<SpaceTile, MatrixTransform> movement=null)
        {
            // 离屏组件没有 PresentationSource，IsVisible 对整棵树恒为 false。
            // 按本层 Visibility 剪枝，隐藏的父级自然会连同子树一起跳过。
            if(visual is UIElement element && element.Visibility!=Visibility.Visible)return true;
            double alpha=VisualTreeHelper.GetOpacity(visual);
            if(alpha<=0)return true;
            if(--available<0 || VisualTreeHelper.GetEffect(visual)!=null)return false;
            int depth=0;
            if(!root)
            {
                var offset=VisualTreeHelper.GetOffset(visual);
                var moving=visual is SpaceTile tile ? movement?.Invoke(tile) : null;
                if(moving!=null)
                {
                    dc.PushTransform(new TranslateTransform(offset.X,offset.Y));
                    dc.PushTransform(moving);
                    depth+=2;
                }
                else
                {
                    var matrix=VisualTreeHelper.GetTransform(visual)?.Value??Matrix.Identity;
                    matrix.Translate(offset.X,offset.Y);
                    if(!matrix.IsIdentity){dc.PushTransform(new MatrixTransform(matrix));depth++;}
                }
            }
            if(VisualTreeHelper.GetClip(visual) is Geometry clip){dc.PushClip(movement==null?clip:Snapshot(clip));depth++;}
            if(alpha<1){dc.PushOpacity(alpha);depth++;}
            if(VisualTreeHelper.GetOpacityMask(visual) is Brush mask){dc.PushOpacityMask(movement==null?mask:Snapshot(mask));depth++;}
            if(VisualTreeHelper.GetDrawing(visual) is DrawingGroup drawing && drawing.Children.Count>0)
                dc.DrawDrawing(movement==null?drawing:Snapshot(drawing));
            bool ok=true;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(visual);i++)
            {
                if(VisualTreeHelper.GetChild(visual,i) is not Visual child || !Paint(child,dc,false,ref available,movement))
                {ok=false;break;}
            }
            while(depth-->0)dc.Pop();
            return ok;
        }
    }
}
