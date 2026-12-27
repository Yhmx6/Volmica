using System;
using System.Windows;
using System.Windows.Media;

namespace SpaceManager
{
    // 滑块与开关复用同一颗透镜。局部折光、上缘亮点、接触阴影只作用于把手。
    public sealed class GlassKnob : FrameworkElement
    {
        public static readonly DependencyProperty HeldProperty=DependencyProperty.Register(
            nameof(Held),typeof(bool),typeof(GlassKnob),new FrameworkPropertyMetadata(false,FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty RingProperty=DependencyProperty.Register(
            nameof(Ring),typeof(Brush),typeof(GlassKnob),new FrameworkPropertyMetadata(null,FrameworkPropertyMetadataOptions.AffectsRender));
        public bool Held { get=>(bool)GetValue(HeldProperty); set=>SetValue(HeldProperty,value); }
        public Brush Ring { get=>(Brush)GetValue(RingProperty); set=>SetValue(RingProperty,value); }

        private static readonly Brush shell=Appearance.Gradient(85,(0,"#F0FFFFFF"),(.15,"#A4FFFFFF"),
            (.42,"#82F3F9FF"),(.66,"#50C1E2FF"),(.89,"#9EDCF1FF"),(1,"#F4FFFFFF"));
        private static readonly Brush drop=Appearance.Gradient(90,(0,"#000F2449"),(.65,"#1D15385B"),(1,"#48122B4C"));
        private static readonly Pen bevel=MakeBevel();
        private static Pen MakeBevel()
        {
            var ramp=new LinearGradientBrush{StartPoint=new Point(0,0),EndPoint=new Point(1,1)};
            void Line(double t,string color)=>ramp.GradientStops.Add(new GradientStop(MapPaint.Brush(color).Color,t));
            Line(0,"#FFFFFFFF");Line(.19,"#FEFFFFFF");Line(.36,"#897FA3C3");Line(.5,"#3AA6BED6");
            Line(.73,"#4D5D799A");Line(.845,"#A3DAFAFF");Line(1,"#FFFFFFFF");
            var pen=new Pen(ramp,1.01);
            pen.Freeze();
            return pen;
        }
        private static readonly Brush shine=MakeLight(),reflection=Reflection();
        private static Brush Reflection()
        {
            var brush=new RadialGradientBrush(MapPaint.Brush("#B4FFFFFF").Color,Color.FromArgb(0,227,248,255));
            brush.Freeze();
            return brush;
        }
        private static Brush MakeLight()
        {
            var spot=new Point(.30,.09);
            var light=new RadialGradientBrush(Colors.White,Color.FromArgb(0,255,255,255)){
                Center=spot,GradientOrigin=spot,RadiusX=.51,RadiusY=.30};
            light.GradientStops.Add(new GradientStop(Color.FromArgb(156,252,255,255),.41));
            light.Freeze();
            return light;
        }

        internal static void Draw(DrawingContext dc,Rect r,bool pressed,bool slider,Brush ring=null)
        {
            double radius=Math.Min(r.Height,r.Width)*.5;
            if(radius<1)return;
            var shadow=r;
            shadow.Offset(0,pressed?.52:1.06);
            shadow.Inflate(.43,.43);
            dc.DrawRoundedRectangle(null,MapPaint.Outline(drop,1.3),shadow,radius+.43,radius+.43);
            if(slider)
            {
                // 透镜内的蓝色轨道从左端逐渐变宽，焦点接近把手底部。
                var c=new Point(r.Left+.37*r.Width,r.Top+r.Height*.52);
                dc.PushClip(new RectangleGeometry(r,radius,radius));
                dc.DrawRoundedRectangle(Desk.Focus,null,new Rect(r.Left-.6,c.Y-r.Height*.16,
                    r.Width*.55,r.Height*.32),r.Height*.15,r.Height*.15);
                GlassArt.Glow(dc,c,radius*.78,Desk.Focus.Color,185);
                dc.Pop();
            }
            else dc.DrawRoundedRectangle(MapPaint.Brush(pressed?"#57FFFFFF":"#AFFFFFFF"),null,r,radius,radius);
            if(ring!=null)dc.DrawRoundedRectangle(null,MapPaint.Outline(ring,pressed?1.7:.8),r,radius,radius);
            dc.PushOpacity(pressed?.66:.92);
            dc.DrawRoundedRectangle(shell,null,r,radius,radius);
            dc.Pop();
            dc.DrawRoundedRectangle(shine,bevel,r,radius,radius);
            var glint=new Rect(r.Left+r.Width*.54,r.Top+r.Height*.78,r.Width*.28,r.Height*.10);
            var point=new Point(glint.X+glint.Width*.5,glint.Y);
            dc.DrawEllipse(reflection,
                null,point,glint.Width*.64,glint.Height*.76);
        }

        protected override void OnRender(DrawingContext dc)
        {
            double r=Math.Min(ActualHeight,ActualWidth)*.5;
            if(r<5)return;
            var box=new Rect(new Point(),RenderSize);
            box.Inflate(Held?-1.4:-2.6,Held?-2:-2.6);
            if(GlassArt.Active)Draw(dc,box,Held,true,Ring);
            else
            {
                var color=SystemParameters.HighContrast?SystemColors.WindowTextBrush:Brushes.White;
                dc.DrawRoundedRectangle(color,MapPaint.Outline(Ring??Desk.Line,Held?2:1),box,r,r);
            }
        }
    }
}
