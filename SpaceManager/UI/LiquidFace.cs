using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SpaceManager
{
    // 在保留式绘制树中只移动两束中性光。指针划过同一控件时不分配新画刷，也不重画控件。
    internal sealed class PointerReflection
    {
        private readonly TranslateTransform halo=new TranslateTransform(), rim=new TranslateTransform();
        private readonly RadialGradientBrush glow;
        private readonly Pen edge;
        private bool moved;

        internal PointerReflection(bool tray=false)
        {
            RadialGradientBrush Beam(int intensity,double w,double h,TranslateTransform center) =>
                new RadialGradientBrush(Color.FromArgb((byte)intensity,255,255,255), Color.FromArgb(0,237,244,255))
                {
                    Center=default, GradientOrigin=default, MappingMode=BrushMappingMode.Absolute,
                    RadiusX=w, RadiusY=h, Transform=center
                };
            glow=Beam(Desk.Dark ? 21 : 46, tray ? 68 : 49, 28, halo);
            edge=new Pen(Beam(tray ? 225 : 196, 35, 26, rim),1.02);
        }
        internal void Move(Point p)
        {
            if(moved && Math.Abs(p.X-halo.X)<1.5 && Math.Abs(p.Y-halo.Y)<1.5)return;
            moved=true;
            halo.X=rim.X=p.X;
            halo.Y=p.Y;
            rim.Y=p.Y*.52;
        }
        internal void Draw(DrawingContext dc,Rect area,double radius) =>
            dc.DrawRoundedRectangle(glow,edge,area,radius,radius);
    }

    // 保留原生 Button 的内容、焦点、自动化和点击区域，只在控件背板上画反射。
    public sealed class LiquidFace : ReflectiveBorder
    {
        private sealed class Finish
        {
            internal readonly Brush Film,Clear,Down;
            internal readonly Pen Lip,Shade,Bevel,Focus;
            internal Finish(bool dark)
            {
                // 反光窗映在上弧，宽中段保持清晰。背光面只有少量银蓝回光。
                Film=Appearance.Gradient(90,(0,dark?"#3DFFFFFF":"#65FFFFFF"),
                    (.095,dark?"#0FF6FCFF":"#17FFFFFF"),(.27,"#01FCFFFF"),
                    (.71,"#0012335A"),(.91,dark?"#08000000":"#05122F59"),
                    (1,dark?"#24EEEEEE":"#40F7FFFF"));
                Clear=Appearance.Gradient(76,(0,dark?"#4B969696":"#8CFFFFFF"),
                    (.5,dark?"#392D2D2D":"#53F2F9FF"),(1,dark?"#47393939":"#5FD7EAFD"));
                Down=Appearance.Gradient(91,(0,"#32153456"),(.48,"#0C172842"),(1,"#34DEFCFF"));
                // 对角线覆盖完整的归一化矩形。高光只扫过两个转角与短边，避免末端停成白色描边。
                var rim=new LinearGradientBrush{StartPoint=default,EndPoint=new Point(1,1)};
                void Seam(double t,string night,string day)=>
                    rim.GradientStops.Add(new GradientStop(MapPaint.Brush(dark?night:day).Color,t));
                Seam(0,"#C4FFFFFF","#F9FFFFFF");
                Seam(.082,"#E8FFFFFF","#FFFFFFFF");
                Seam(.19,"#49E6F5FF","#B1FFFFFF");
                Seam(.32,"#1E93A8C2","#3C7E95AA");
                Seam(.45,"#48DBF3FF","#82FFFFFF");
                Seam(.515,"#0EA2C1DF","#32B5DBEE");
                Seam(.64,"#1B121D3D","#253A5375");
                Seam(.77,"#234A6682","#1C405779");
                Seam(.885,"#70C5E5FF","#8FE3F2FF");
                Seam(.95,"#EDFFFFFF","#FFFFFFFF");
                Seam(1,"#98CAE5FF","#B3F0FDFF");
                rim.Freeze();
                Lip=new Pen(rim,1);
                Bevel=new Pen(Appearance.Gradient(56,(0,"#58374F6B"),(.32,"#081D4051"),
                    (.7,"#36A9C7EE"),(1,"#F4FFFFFF")),.91);
                Shade=new Pen(Appearance.Gradient(88,(0,"#00132447"),(.51,dark?"#13000000":"#0A1B3268"),
                    (1,dark?"#53000000":"#2F1C2B4C")),.91);
                var spark=new RadialGradientBrush{
                    Center=new Point(.10,-.06),GradientOrigin=new Point(.10,-.06),RadiusX=.36,RadiusY=.41};
                spark.GradientStops.Add(new GradientStop(MapPaint.Brush(dark?"#A4EBF9FF":"#FFFFFFFF").Color,0));
                spark.GradientStops.Add(new GradientStop(MapPaint.Brush(dark?"#44B9D1ED":"#51CEEAFF").Color,.38));
                spark.GradientStops.Add(new GradientStop(Color.FromArgb(0,196,218,239),1));
                Focus=new Pen(spark,1.12);
                Lip.Freeze();Shade.Freeze();Bevel.Freeze();Focus.Freeze();
            }
        }
        private static readonly Finish Light=new Finish(false),Dark=new Finish(true);
        public static readonly DependencyProperty PressedProperty=DependencyProperty.Register(
            nameof(Pressed),typeof(bool),typeof(LiquidFace),new FrameworkPropertyMetadata(false,FrameworkPropertyMetadataOptions.AffectsRender));
        public bool Pressed { get=>(bool)GetValue(PressedProperty);set=>SetValue(PressedProperty,value); }
        public static readonly DependencyProperty SharedSurfaceProperty=DependencyProperty.Register(
            nameof(SharedSurface),typeof(bool),typeof(LiquidFace),new FrameworkPropertyMetadata(false,FrameworkPropertyMetadataOptions.AffectsRender));
        public bool SharedSurface { get=>(bool)GetValue(SharedSurfaceProperty);set=>SetValue(SharedSurfaceProperty,value); }
        private PointerReflection light;
        private PressFeedback contact;
        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if(e.Property==PressedProperty && IsLoaded && !SharedSurface && Ui.Parent<GlassTray>(this)==null)
                (contact??=new PressFeedback(this,false)).Aim(false,Pressed);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if(!GlassArt.Active || Desk.Dark && Window.GetWindow(this) is MainWindow)return;
            var next=e.GetPosition(this);
            if(light==null){light=new PointerReflection();InvalidateVisual();}
            light.Move(next);
        }
        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if(light==null)return;
            light=null;
            InvalidateVisual();
        }

        internal static void Draw(DrawingContext dc,Rect r,double radius,bool clear,bool pressed)
        {
            if(!GlassArt.Active || r.Width<9 || r.Height<9)return;
            var material=Desk.Dark?Dark:Light;
            radius=Math.Min(radius,Math.Min(r.Width,r.Height)*.5);
            if(clear)dc.DrawRoundedRectangle(material.Clear,null,r,radius,radius);
            var contact=r;
            contact.Offset(0,pressed?.23:.74);
            if(!pressed)dc.DrawRoundedRectangle(null,material.Shade,contact,radius,radius);
            dc.DrawRoundedRectangle(pressed?material.Down:material.Film,pressed?material.Bevel:material.Lip,r,radius,radius);
            if(!pressed && r.Height>=28)
            {
                r.Inflate(-.82,-.82);
                dc.DrawRoundedRectangle(null,material.Focus,r,Math.Max(0,radius-.82),Math.Max(0,radius-.82));
            }
        }
        protected override void RenderSurface(DrawingContext dc)
        {
            base.RenderSurface(dc);
            if(!GlassArt.Active || !IsEnabled || ActualWidth<10 || ActualHeight<10)return;
            bool clear=Background==null || Background is SolidColorBrush solid && solid.Color.A==0;
            // 透明按钮保留原命中面与键盘焦点框，指向或按下时才出现局部反光。
            if(!Pressed && !IsMouseOver)return;
            var area=new Rect(.65,.65,ActualWidth-1.3,ActualHeight-1.3);
            double radius=Math.Min(CornerRadius.TopLeft,Math.Min(area.Width,area.Height)*.5);
            Draw(dc,area,radius,clear,Pressed);
            if(!Pressed && IsMouseOver)light?.Draw(dc,area,radius);
        }
    }

    // 抽屉与分组内部的普通内容借用外层底色。弹出菜单、提示、强调色仍有独立背景。
    public sealed class FrostPanel : ReflectiveBorder
    {
        internal bool Section { get; set; }
        protected override void RenderSurface(DrawingContext dc)
        {
            if(Section && GlassArt.Active &&
                (Ui.Parent<GlassSheet>(Parent)!=null || Ui.Parent<FrostPanel>(Parent)!=null))
            {
                dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
                return;
            }
            base.RenderSurface(dc);
            if(!GlassArt.Active || ActualWidth<8 || ActualHeight<8)return;
            var area=new Rect(.75,.75,ActualWidth-1.5,ActualHeight-1.5);
            double r=Math.Max(0,CornerRadius.TopLeft-.75);
            if(Desk.Dark && Section && Background!=null && Background!=Brushes.Transparent)
            {
                bool bare=BorderThickness==default || BorderBrush==null || BorderBrush==Brushes.Transparent;
                dc.DrawRoundedRectangle(GlassArt.PanelLight,bare?GlassArt.SectionRim:null,area,r,r);
            }
            dc.PushOpacity(.18);
            dc.DrawRoundedRectangle(FrostedPaper.Grain,null,area,r,r);
            dc.Pop();
        }
    }
}
