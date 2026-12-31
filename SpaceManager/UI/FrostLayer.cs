using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace SpaceManager
{
    // 玻璃只引用程序的底图。果冻保留自身的环境光与色散。
    public sealed class FrostLayer : FrameworkElement
    {
        private ImageSource backing;
        private GlassField field;
        private readonly List<(Rect area, Color light)> tiles = new List<(Rect, Color)>();
        private (SkinKind skin, bool dark, Point origin, Size size, Rect region, double free) layout;

        // 直接比较会参与绘制的几何和颜色，不在每次鼠标移动或布局事件中拼接整张地图的描述。
        private bool SameTiles(DiskCanvas map)
        {
            if (tiles.Count != map.Tiles.Count) return false;
            for (int i = 0; i < tiles.Count; i++)
            {
                var tile = map.Tiles[i];
                if (tiles[i].area != tile.Spot.Square || tiles[i].light != tile.GlowColor) return false;
            }
            return true;
        }
        public FrostLayer()
        {
            IsHitTestVisible=false;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        }
        internal void Sample(DiskCanvas map)
        {
            if(SystemParameters.HighContrast || Appearance.Skin==SkinKind.Gilt || !IsVisible ||
                !GlassArt.Active && (map.Layer==null || map.Tiles.Count==0) || ActualWidth<30 || ActualHeight<30)
            {
                field=null;
                map.SetField(null);
                tiles.Clear();
                if(backing!=null){backing=null;InvalidateVisual();}
                return;
            }
            double w=ActualWidth,h=ActualHeight;
            // 切盘时纹理按终点采样，避免把动画中的临时横向位移写入缓存。
            var origin=map.Sliding && map.Parent is FrameworkElement host
                ? host.TranslatePoint((Point)VisualTreeHelper.GetOffset(map),this)
                : map.TranslatePoint(new Point(),this);
            if(GlassArt.Active)
            {
                if(backing!=null){backing=null;InvalidateVisual();}
                tiles.Clear();
                if(Window.GetWindow(map) is MainWindow owner && owner.Wallpaper.IsVisible && !owner.MapStyle.Opaque)
                {
                    var point=TranslatePoint(origin,owner.Wallpaper);
                    field=owner.Wallpaper.GetLighting(map.Resizing)?.At(point,map.Field,map.PreviousField);
                }
                else field=null;
                map.SetField(field);
                return;
            }
            var current = (Appearance.Skin, Desk.Dark, origin, RenderSize, map.Region, map.Free.Width);
            if (layout == current && SameTiles(map))
            { map.SetField(field); return; }
            layout = current;
            tiles.Clear();
            const double factor=.22;
            var scene=new DrawingVisual();
            using(var dc=scene.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(factor,factor));
                foreach(var tile in map.Tiles)
                {
                    var r=tile.Spot.Square;
                    var c = tile.GlowColor;
                    tiles.Add((r, c));
                    if(r.Width<=1 || r.Height<=1)continue;
                    r.Offset(origin.X+map.Region.Left,origin.Y+map.Region.Top);
                    if(r.Top<origin.Y+10)
                    {
                        var reflection=new SolidColorBrush(Color.FromArgb(Desk.Dark?(byte)25:(byte)21,c.R,c.G,c.B));
                        dc.DrawEllipse(reflection,null,new Point(r.Left+r.Width*.47,origin.Y-37),r.Width*.82,45);
                    }
                    if(r.Left<origin.X+map.Region.Left+15)
                    {
                        var sideLight=new SolidColorBrush(Color.FromArgb(Desk.Dark?(byte)32:(byte)26,c.R,c.G,c.B));
                        dc.DrawEllipse(sideLight,null,new Point(r.Left-12,r.Y+r.Height*.5),Math.Min(145,map.Free.Width*.89),r.Height*.67);
                    }
                    byte opacity=(byte)(Desk.Dark?148:132);
                    var color=new SolidColorBrush(Color.FromArgb(opacity,c.R,c.G,c.B));
                    dc.DrawRoundedRectangle(color,null,r,12,12);
                }
                dc.Pop();
            }
            const double radius=14;
            var dim=new ContainerVisual{Effect=new BlurEffect {Radius=radius,RenderingBias=RenderingBias.Quality, KernelType=KernelType.Gaussian}};
            dim.Children.Add(scene);
            var bmp=new RenderTargetBitmap((int)Math.Ceiling(w*factor),(int)Math.Ceiling(h*factor),96,96,PixelFormats.Pbgra32);
            bmp.Render(dim);bmp.Freeze();
            backing=bmp;
            field=null;
            map.SetField(field);
            InvalidateVisual();
        }
        protected override void OnRender(DrawingContext dc)
        {
            if (SystemParameters.HighContrast || Appearance.Skin==SkinKind.Gilt) return;
            if (Appearance.Skin==SkinKind.Gel && !Desk.Dark)
            {
                dc.DrawRectangle(new LinearGradientBrush(Desk.Paper.Color, Color.FromRgb(239, 235, 249), 75), null, new Rect(RenderSize));
                dc.PushOpacity(.24);
                if(backing!=null)dc.DrawImage(backing,new Rect(RenderSize));
                dc.Pop();
            }
            else if (Appearance.Skin == SkinKind.Gel && backing != null)
            {
                dc.PushOpacity(.72);
                dc.DrawImage(backing, new Rect(RenderSize));
                dc.Pop();
            }
        }
    }
}

