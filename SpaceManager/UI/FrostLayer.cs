using System.Windows;
using System.Windows.Media;

namespace SpaceManager
{
    // 玻璃只引用程序的底图。
    public sealed class FrostLayer : FrameworkElement
    {
        private GlassField field;
        public FrostLayer()
        {
            IsHitTestVisible=false;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        }
        internal void Sample(DiskCanvas map)
        {
            if(!GlassArt.Active || !IsVisible || ActualWidth<30 || ActualHeight<30)
            {
                field=null;
                map.SetField(null);
                return;
            }
            // 切盘时纹理按终点采样，避免把动画中的临时横向位移写入缓存。
            var origin=map.Sliding && map.Parent is FrameworkElement host
                ? host.TranslatePoint((Point)VisualTreeHelper.GetOffset(map),this)
                : map.TranslatePoint(new Point(),this);
            if(Window.GetWindow(map) is MainWindow owner && owner.Wallpaper.IsVisible && !owner.MapStyle.Opaque)
            {
                var point=TranslatePoint(origin,owner.Wallpaper);
                field=owner.Wallpaper.GetLighting(map.Resizing)?.At(point,map.Field,map.PreviousField);
            }
            else field=null;
            map.SetField(field);
        }
    }
}

