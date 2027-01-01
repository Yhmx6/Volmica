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
        internal static void Frame(DrawingContext dc,Size size,Brush body,Brush border,double dpi,double corner)
        {
            if(size.Width<5 || size.Height<5)return;
            double edge=1/Math.Max(1,dpi);
            var r=new Rect(edge*.5,edge*.5,size.Width-edge,size.Height-edge);
            double radius=Math.Min(corner,Math.Min(r.Width,r.Height)*.5);
            dc.DrawRoundedRectangle(body,border==null?null:MapPaint.Outline(border,edge),r,radius,radius);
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
            double from=Amount,to=over?(press?1.25:.72):0;
            EndMotion();
            face.SetValue(AmountProperty,to);
            if(owner==null){owner=win;win.ResetToolbar+=Release;}
            if(Math.Abs(from-to)<.001){if(to==0)Release();return;}
            var next=clock=LiquidMotion.Spring(from,to,press?126:over?189:218,press?.07:.14);
            next.Completed+=(s,e)=>{
                if(clock!=next)return;
                if(to==0)Release();else EndMotion();
            };
            face.ApplyAnimationClock(AmountProperty,next);
        }
        internal double Draw(DrawingContext dc,double width,double height)
        {
            double value=Amount;
            if(!GlassArt.Active || value<.001 || width<12 || height<12)return 1;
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
            var film=MapPaint.Brush(Desk.Dark?"#38888888":"#63FFFFFF");
            var edge=MapPaint.Brush(Desk.Dark?"#66EEEEEE":"#AFFCFFFF");
            dc.DrawRoundedRectangle(film,MapPaint.Outline(edge,.85),box,radius,radius);
            dc.Pop();
            return 1+Math.Min(.09,value*.069);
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
