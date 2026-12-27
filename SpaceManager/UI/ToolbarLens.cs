using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SpaceManager
{
    // 外框和按钮是两层。外框只画一次，不跟随鼠标或按压缩放。
    internal static class ToolbarGlass
    {
        private static readonly Brush Day=Appearance.Gradient(90,
            (0,"#FEFFFFFF"),(.20,"#C7F5FAFF"),(.55,"#7799B0C6"),(1,"#8693ABC0"));
        private static readonly Brush Night=Appearance.Gradient(90,
            (0,"#B8F5FAFF"),(.27,"#6E96ADC8"),(.68,"#5866809F"),(1,"#8223314B"));
        private static readonly Brush Light=Appearance.Gradient(90,(0,"#55FFFFFF"),(.21,"#0BFFFFFF"),
            (.7,"#00FFFFFF"),(1,"#36FFFFFF"));
        internal static void Frame(DrawingContext dc,Size size,Brush body,double dpi,double corner)
        {
            if(size.Width<5 || size.Height<5)return;
            double edge=1/Math.Max(1,dpi);
            var r=new Rect(edge*.5,edge*.5,size.Width-edge,size.Height-edge);
            double radius=Math.Min(corner,Math.Min(r.Width,r.Height)*.5);
            var contour=new RectangleGeometry(r,radius,radius);
            contour.Freeze();
            dc.DrawGeometry(body,null,contour);
            dc.DrawGeometry(Light,MapPaint.Outline(Desk.Dark?Night:Day,edge),contour);
        }
    }

    // 仅绘制局部折射和等比放大的按钮内容。原生按钮的命中、布局和焦点框保持不变。
    internal sealed class ToolbarFeedback
    {
        private readonly ButtonBase button;
        private readonly FrameworkElement face;
        private static readonly DependencyProperty AmountProperty=DependencyProperty.RegisterAttached(
            "Amount",typeof(double),typeof(ToolbarFeedback),
            new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
        private Brush sample;
        private MainWindow owner;
        private AnimationClock clock;
        private Point at;
        private Size size;
        private GlassField source;
        internal ToolbarFeedback(ButtonBase owner,FrameworkElement element)
        {
            button=owner;face=element;
            button.MouseEnter+=Up;
            button.MouseLeave+=Up;
            button.IsEnabledChanged+=Change;
            button.IsVisibleChanged+=Change;
            button.PreviewMouseLeftButtonDown+=Down;
            button.PreviewMouseLeftButtonUp+=Up;
            button.LostMouseCapture+=Up;
            button.Unloaded+=Reset;
        }
        private void Change(object sender,DependencyPropertyChangedEventArgs args)=>Aim(button.IsMouseOver,button.IsPressed);
        private void Down(object sender,System.Windows.Input.MouseButtonEventArgs args)=>Aim(true,true);
        private void Up(object sender,System.Windows.Input.MouseEventArgs args)=>Aim(button.IsMouseOver,false);
        private void EndMotion()
        {
            var previous=clock;
            clock=null;
            face.ApplyAnimationClock(AmountProperty,null);
            previous?.Controller?.Remove();
        }
        private void Reset(object sender,RoutedEventArgs args)=>Release();
        private void Release()
        {
            EndMotion();
            face.ClearValue(AmountProperty);
            sample=null;source=null;
            if(owner!=null)owner.ResetToolbar-=Release;
            owner=null;
        }
        internal void Detach()
        {
            Reset(null,null);
            button.MouseEnter-=Up;
            button.MouseLeave-=Up;
            button.IsEnabledChanged-=Change;
            button.IsVisibleChanged-=Change;
            button.PreviewMouseLeftButtonDown-=Down;
            button.PreviewMouseLeftButtonUp-=Up;
            button.LostMouseCapture-=Up;
            button.Unloaded-=Reset;
        }
        internal double Amount=>(double)face.GetValue(AmountProperty);
        internal void Aim(bool over,bool press)
        {
            if(!button.IsEnabled || !button.IsVisible || Window.GetWindow(button) is not MainWindow win || !win.GlassMotion)
            {Reset(null,null);return;}
            double from=Amount,to=over?(press?-.54:1):0;
            EndMotion();
            face.SetValue(AmountProperty,to);
            if(owner==null){owner=win;win.ResetToolbar+=Release;}
            if(Math.Abs(from-to)<.001){if(to==0)Release();return;}
            var motion=new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(press?82:over?178:148)){
                EasingFunction=over && !press?(IEasingFunction)new BackEase{Amplitude=.26,EasingMode=EasingMode.EaseOut}
                    :new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop};
            var next=clock=motion.CreateClock();
            next.Completed+=(s,e)=>{
                if(clock!=next)return;
                if(to==0)Release();else EndMotion();
            };
            face.ApplyAnimationClock(AmountProperty,next);
        }
        internal double Draw(DrawingContext dc,double width,double height)
        {
            double value=Amount;
            if(!GlassArt.Active || Math.Abs(value)<.001 || width<12 || height<12)return 1;
            var box=new Rect(2,1.7,width-4,height-3.4);
            double radius=Math.Min(box.Height,box.Width)*.5;
            dc.PushOpacity(Math.Min(1,Math.Abs(value)));
            if(value>0 && Window.GetWindow(face) is MainWindow win && win.Wallpaper.IsVisible &&
               win.Wallpaper.GetLighting(false) is GlassField field)
            {
                Point origin=face.TranslatePoint(new Point(),win.Wallpaper);
                if(field!=source || origin!=at || size!=box.Size)
                {
                    source=field;at=origin;size=box.Size;
                    sample=field.At(origin).Surface(box,1.24);
                }
                dc.PushOpacity(.56);
                dc.DrawRoundedRectangle(sample,null,box,radius,radius);
                dc.Pop();
            }
            var film=MapPaint.Brush(value<0?"#25254C77":Desk.Dark?"#384F81AC":"#63FFFFFF");
            var edge=MapPaint.Brush(Desk.Dark?"#66C4EDFF":"#AFFCFFFF");
            dc.DrawRoundedRectangle(film,MapPaint.Outline(edge,.85),box,radius,radius);
            dc.Pop();
            return 1+Math.Max(-.045,Math.Min(.08,value*.074));
        }
    }

    public sealed class ToolbarLens : Decorator
    {
        private ToolbarFeedback lens;
        private readonly ScaleTransform zoom=new ScaleTransform();
        public ToolbarLens()
        {
            IsHitTestVisible=false;
            Loaded+=(s,e)=>{
                if(Child==null || lens!=null || Ui.Parent<ButtonBase>(this) is not ButtonBase button)return;
                Child.RenderTransformOrigin=new Point(.5,.5);
                Child.RenderTransform=zoom;
                lens=new ToolbarFeedback(button,this);
            };
            Unloaded+=(s,e)=>{lens?.Detach();lens=null;zoom.ScaleX=zoom.ScaleY=1;};
        }
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double factor=lens?.Draw(dc,ActualWidth,ActualHeight)??1;
            zoom.ScaleX=zoom.ScaleY=factor;
        }
    }
}
