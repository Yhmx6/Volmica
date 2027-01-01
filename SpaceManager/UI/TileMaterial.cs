using System;
using System.Windows;
using System.Windows.Media;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    internal sealed partial class SpaceTile
    {
        private PressFeedback contact;
        private double iconPlate;
        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs args)
        {
            base.OnPropertyChanged(args);
            if((args.Property!=IsPressedProperty && args.Property!=IsMouseOverProperty) || !IsLoaded || Line)return;
            (contact??=new PressFeedback(this,true)).Aim(IsMouseOver,IsPressed);
        }
        private Color TilePigment(bool plain,bool compact)
        {
            if(plain)return panelTint.Color;
            bool original = OriginalAppArt;
            if (frost == null || frost.FollowIcon != original || frost.Compact!=compact)
                frost = original && logo is System.Windows.Media.Imaging.BitmapSource bitmap && bitmap.CheckAccess() && bitmap.IsFrozen
                    ? MaterialFor(bitmap).Glass(bitmap,panelTint.Color,compact)
                    : new Frost(logo,panelTint.Color,original,compact);
            double hue=frost.Hue;
            double sat=Math.Min(.81,frost.Sat*.92);
            double luminance=sat<.25?.33:hue>=50 && hue<=175?.37:.435;
            return frost.IconColor??Frost.Paint(hue,sat,luminance);
        }
        private void Material(DrawingContext dc,Rect r,double radius,double ppd,bool plain,bool floating,
            out SolidColorBrush primary,out SolidColorBrush secondary,out SolidColorBrush icon)
        {
            iconPlate=0;
            primary=Brushes.White;
            secondary=Brush("#F3F8FF");
            icon=primary;
            if(SystemParameters.HighContrast)
            {
                primary=icon=secondary=SystemColors.WindowTextBrush;
                dc.DrawRoundedRectangle(SystemColors.WindowBrush,Outline(primary),r,radius,radius);
                return;
            }
            bool compact=GlassArt.Active && !Overview && CanvasOwner?.FitAll==true && CanvasOwner.Tiles.Count>=160;
            var crystal=Overview && GlassArt.Active ? CategoryGlass.For(Node.Name,Desk.Dark) : null;
            var pigment=Overview ? crystal.Accent : TilePigment(plain,compact);
            // 以图标的漫射颜色轻染底面，文字不经过纹理或光学位移。
            var finish=MapFinish.For(preparingFace?(FrameworkElement)CanvasOwner:this);
            double strength=finish==null?1:finish.Coating*finish.Tint*.01;
            bool flat=Desk.Dark && finish!=null;
            if (!flat && finish?.Opaque!=true && !Overview && !plain && !compact && logo!=null && frost != null && !frost.FollowIcon)
            {
                dc.PushClip(new RectangleGeometry(r,radius,radius));
                dc.PushOpacity(strength*(Desk.Dark ? .066 : .068));
                dc.DrawImage(frost.Surface(r.Width,r.Height,Desk.Dark),r);
                dc.Pop();
                dc.Pop();
            }
            lens ??= new GlassLens();
            var colorLayer=!flat && GlassArt.Active && finish?.Opaque!=true && !Overview && !plain ? frost?.Pigment(Desk.Dark) : null;
            // 滚动分带已经在视口层折射底图，静态面板使用自己的坐标。密集总览共享不带采样缓存的矢量边缘。
            var lightField=floating || compact || ScrollFace?null:CanvasOwner?.Field;
            var sample=Spot.Square;
            if(CanvasOwner!=null)sample.Offset(CanvasOwner.Region.Left,CanvasOwner.Region.Top);
            lens.Draw(dc,r,radius,ppd,pigment,sample,lightField,Overview,IsPressed,colorLayer,crystal,finish,compact,
                CanvasOwner?.Resizing==true,floating || ProjectedFace,
                softenRim:!Desk.Dark && OriginalAppArt && finish?.Opaque!=true);
            if (colorLayer != null && frost.Ray(Desk.Dark) is Brush ray)
            {
                dc.PushOpacity(strength*(finish?.Shine??100)*.01);
                dc.DrawRoundedRectangle(ray, null, r, radius, radius);
                dc.Pop();
            }
            primary = Desk.Ink;
            secondary = crystal?.Amount ?? (flat || colorLayer != null || finish?.Opaque==true
                ? Brush(Desk.Dark ? "#EFF3FF" : "#1A283D")
                : Brush(Desk.Dark ? "#D1D7E5" : "#374353"));
            icon=crystal?.Icon ?? primary;
            // 保留图标原色，按混合后的板面亮度选择文字颜色。浅色图标可在深色主题中使用黑字。
            if(!Overview && finish!=null && lens.Fill.A>0)
            {
                var paper=Desk.Dark?Color.FromRgb(33,33,33):Color.FromRgb(226,232,244);
                double coverage=finish.Coating*lens.Fill.A/255;
                var face=Glass.Blend(paper,lens.Fill,coverage,255);
                iconPlate=Math.Min(1,coverage*finish.Vibrance*.017);
                primary=secondary=icon=Frost.DarkInk(face)?Brushes.Black:Brushes.White;
            }
        }
    }
}
