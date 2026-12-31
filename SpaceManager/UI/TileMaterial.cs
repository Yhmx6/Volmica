using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    // 纹理仅用于绘制底材。图标、数字、命中范围和所有命令仍属于原生方块。
    internal static class GiltPaper
    {
        private static readonly Lazy<BitmapSource[]> atlas = new Lazy<BitmapSource[]>(Read);
        private static BitmapSource[] Read()
        {
            using var stream = typeof(GiltPaper).Assembly.GetManifestResourceStream("SpaceManager.Gilt.png");
            var bitmap = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            int w = bitmap.PixelWidth / 2, h = bitmap.PixelHeight / 2;
            var set = new BitmapSource[4];
            for (int i=0;i<4;i++)
            {
                var tile = new CroppedBitmap(bitmap,new Int32Rect(i%2*w+3,i/2*h+3,w-6,h-6));
                tile.Freeze();
                set[i] = tile;
            }
            return set;
        }
        internal static int Page(string category, bool dark) => category switch
        {
            DiskBreakdown.Games => 0,
            DiskBreakdown.Media => 1,
            Kind.Project or Kind.Downloads => 3,
            DiskBreakdown.Apps or Kind.Archive or DiskBreakdown.Documents or DiskBreakdown.SystemFiles => 2,
            _ => dark ? 2 : 3
        };

        internal static void Paint(DrawingContext dc, Rect box, int panel, bool large,string category=null)
        {
            var source=atlas.Value[panel];
            bool night=panel%2==0;
            var dest=box;
            dc.DrawRectangle(Brush(night?"#172849":"#F4EDDF"),null,box);
            // 长栏不拉长伦敦建筑。对短边限定裁切范围，细小方块保留墨色纸纹。
            if ((large && Math.Min(box.Width, box.Height) < 138) || (!large && Math.Min(box.Width, box.Height) < 160))
            {
                var grain = new ImageBrush(atlas.Value[night ? 2 : 3]) { Viewbox = new Rect(.26,.15,.53,.55) };
                dc.DrawRectangle(grain, null, box);
            }
            else if(large && category is DiskBreakdown.SystemFiles or DiskBreakdown.Documents or Kind.Downloads or "其他已用")
            {
                var ink=atlas.Value[night?2:3];
                var body=new ImageBrush(ink){Viewbox=new Rect(.26,.15,.53,.55)};
                dc.DrawRectangle(body,null,box);
                var gold=Appearance.Gradient(42,(0,"#A17A25"),(.5,"#F2D071"),(1,"#B79442"));
                double side=Math.Min(box.Width,box.Height);
                dc.PushClip(new RectangleGeometry(box));
                if(category==DiskBreakdown.SystemFiles)
                {
                    for(int i=0;i<3;i++)
                    {
                        double x=box.Left+side*(.046+i*.027);
                        dc.DrawLine(Outline(gold,i==0?2:1),new Point(x,box.Top),new Point(x,box.Top+box.Height*(.55-i*.083)));
                    }
                }
                else if(category==Kind.Downloads)
                {
                    dc.DrawEllipse(null,Outline(gold,1.3),new Point(box.Left+box.Width*.5,box.Top+side*.636),side*.59,side*.59);
                }
                else
                {
                    double scale=category=="其他已用"?.36:.49;
                    dc.DrawEllipse(null,Outline(gold,1.35),box.TopRight,side*scale,side*scale);
                }
                for(int i=0;i<3;i++)
                {
                    double d=side*.057;
                    var block=new Rect(box.Right-d*(i+1),box.Bottom-d*(i+1),d,d);
                    dc.DrawRectangle(i==2?gold:Brush(night?"#814A6AB0":"#503D5784"),null,block);
                }
                dc.Pop();
            }
            else if (large && box.Width > 100 && box.Height > 126)
            {
                if (panel is 0 or 1 && box.Height > box.Width*1.26)
                {
                    // 顶部、无图案的纸纹及底部地标分别绘制，避免长栏重复出现同一道金弧。
                    var middle=new ImageBrush(source){Viewbox=new Rect(.16,.18,.56,.39)};
                    dc.DrawRectangle(middle,null,box);
                    if(panel==1)
                    {
                        double band=box.Width*.099;
                        var foil=new ImageBrush(source){Viewbox=new Rect(.901,.012,.099,.969)};
                        dc.DrawRectangle(foil,null,new Rect(box.Right-band,box.Top,band,box.Height));
                    }
                    dest.Height=box.Width*1.15;
                    dest.Y=box.Bottom-dest.Height;
                    var fade=Appearance.Gradient(90,(0,"#00FFFFFF"),(.245,"#00FFFFFF"),(.398,"#FFFFFFFF"),(1,"#FFFFFFFF"));
                    dc.PushOpacityMask(fade);
                    dc.DrawImage(source,dest);
                    dc.Pop();
                    dc.PushOpacityMask(Appearance.Gradient(90,(0,"#FFFFFFFF"),(.23,"#FFFFFFFF"),(.39,"#00FFFFFF"),(1,"#00FFFFFF")));
                    dc.DrawImage(source,new Rect(box.X,box.Y,box.Width,box.Width));
                    dc.Pop();
                }
                else dc.DrawImage(source,box);
            }
            else
            {
                dc.PushOpacity(.51);
                dc.DrawImage(source,box);
                dc.Pop();
            }
            dc.DrawRectangle(null,Outline(Brush(night?"#86978056":"#6E8F7950"),.9),box);
        }
    }

    internal sealed partial class SpaceTile
    {
        private GelSurface gel;
        private PressFeedback contact;
        private MainWindow pressureHost;
        private void EndPressure()
        {
            if(pressureHost==null)return;
            pressureHost.ResetToolbar-=EndPressure;
            pressureHost=null;
            Unloaded-=ReleasePressure;
            BeginAnimation(PressDepthProperty,null);
            ClearValue(PressDepthProperty);
        }
        private void ReleasePressure(object sender,RoutedEventArgs e)=>EndPressure();
        private double iconPlate;
        private static readonly DependencyProperty PressDepthProperty = DependencyProperty.Register(
            "PressDepth", typeof(double), typeof(SpaceTile), new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs args)
        {
            base.OnPropertyChanged(args);
            if((args.Property!=IsPressedProperty && args.Property!=IsMouseOverProperty) || !IsLoaded || Line)return;
            if(Appearance.Skin!=SkinKind.Gel)
            {
                (contact??=new PressFeedback(this,true)).Aim(IsMouseOver,IsPressed);
                return;
            }
            if(args.Property!=IsPressedProperty || Window.GetWindow(this) is not MainWindow window || !window.MotionEnabled)return;
            bool down=(bool)args.NewValue;
            if(pressureHost==null)
            {
                pressureHost=window;
                window.ResetToolbar+=EndPressure;
                Unloaded+=ReleasePressure;
            }
            var anim=new DoubleAnimationUsingKeyFrames {FillBehavior=FillBehavior.Stop};
            void Frame(double target, int time) => anim.KeyFrames.Add(new EasingDoubleKeyFrame(target,
                KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(time)),new QuadraticEase{EasingMode=EasingMode.EaseOut}));
            Frame((double)GetValue(PressDepthProperty),0);
            if(down) Frame(1,74);
            else { Frame(-.36,81); Frame(.09,145); Frame(0,206); }
            if(!down)anim.Completed+=(s,e)=>{if(!IsPressed)EndPressure();};
            SetValue(PressDepthProperty,down?1.0:0.0);
            BeginAnimation(PressDepthProperty,anim,HandoffBehavior.SnapshotAndReplace);
        }
        internal static Color GelColor(string kind) => Brush(kind switch
        {
            DiskBreakdown.Games=>"#2385D3",
            DiskBreakdown.Media=>"#579D22",
            Kind.Project=>"#0F978D",
            DiskBreakdown.Apps=>"#BB345C",
            Kind.Downloads=>"#37A13A",
            Kind.Archive=>"#C47C16",
            DiskBreakdown.SystemFiles=>"#0985A2",
            DiskBreakdown.Documents=>"#697C93",
            _=>"#667DAB"
        }).Color;
        private int Paper()
        {
            if (Overview) return GiltPaper.Page(Node.Name, Desk.Dark);
            uint id=0;
            foreach(char ch in Node.Key??Node.Name)id=unchecked(id*31+ch);
            // 图标已提供识别，应用块只使用少量金线作为分组节奏。
            if (Desk.Dark) return id%5==0?3:2;
            return (id%5) switch {0=>1,1 or 2=>2,_=>3};
        }
        private Color TilePigment(bool plain,bool compact,bool soft)
        {
            if(plain)return panelTint.Color;
            bool original = OriginalAppArt;
            if (frost == null || frost.FollowIcon != original || frost.Compact!=compact)
                frost = original && logo is System.Windows.Media.Imaging.BitmapSource bitmap && bitmap.CheckAccess() && bitmap.IsFrozen
                    ? MaterialFor(bitmap).Glass(bitmap,panelTint.Color,compact)
                    : new Frost(logo,panelTint.Color,original,compact);
            double hue=frost.Hue;
            double sat=Math.Min(.81,frost.Sat*(soft?1.04:.92));
            double luminance=sat<.25?.33:hue>=50 && hue<=175?.37:.435;
            return frost.IconColor??Frost.Paint(hue,sat,luminance+(soft?.04:0));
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
            if(Appearance.Skin==SkinKind.Gilt)
            {
                int paper=Paper();
                bool dark=paper%2==0;
                primary=icon=secondary=Brush(dark?"#FFF9EB":"#122345");
                if(Overview && Node.Name==Kind.Project)icon=Brush("#996D16");
                GiltPaper.Paint(dc,r,paper,Overview,Node.Name);
                return;
            }
            bool soft=Appearance.Skin==SkinKind.Gel;
            bool compact=GlassArt.Active && !Overview && CanvasOwner?.FitAll==true && CanvasOwner.Tiles.Count>=160;
            var crystal=Overview && GlassArt.Active ? CategoryGlass.For(Node.Name,Desk.Dark) : null;
            var pigment=Overview ? crystal?.Accent ?? GelColor(Node.Name) : TilePigment(plain,compact,soft);
            if(soft)
            {
                double pressure=(double)GetValue(PressDepthProperty);
                double travel=Math.Min(3,Math.Min(r.Width,r.Height)*.02);
                double shrink = pressure * travel;
                var press = Matrix.Identity;
                press.ScaleAt(1 - 2 * shrink / r.Width, 1 - 1.1 * shrink / r.Height, r.X + r.Width / 2, r.Y + r.Height / 2);
                press.Translate(0, shrink * .48);
                shell ??= new MatrixTransform();
                dc.PushTransform(shell);
                dc.PushTransform(new MatrixTransform(press));
                gel??=new GelSurface();
                primary = secondary = icon = GelSurface.Ink;
                gel.Draw(dc,r,radius,pigment,IsPressed,ppd,Spot.Square.TopLeft);
                dc.Pop();
                dc.Pop();
                return;
            }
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
                var paper=Desk.Dark?Color.FromRgb(45,54,70):Color.FromRgb(226,232,244);
                double coverage=finish.Coating*lens.Fill.A/255;
                var face=Glass.Blend(paper,lens.Fill,coverage,255);
                iconPlate=Math.Min(1,coverage*finish.Vibrance*.017);
                primary=secondary=icon=Frost.DarkInk(face)?Brushes.Black:Brushes.White;
            }
        }
    }
}
