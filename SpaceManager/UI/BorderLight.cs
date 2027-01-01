using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SpaceManager
{
    // 光画在自己的边框里，保留滚动裁剪和层叠顺序。只在第一次靠近时挂接绘图组。
    public abstract class ReflectiveBorder : Border
    {
        private DrawingGroup reflection;
        protected virtual void RenderSurface(DrawingContext dc) => base.OnRender(dc);
        protected sealed override void OnRender(DrawingContext dc)
        {
            RenderSurface(dc);
            if(reflection!=null)dc.DrawDrawing(reflection);
        }

        internal void ClearLight() => reflection?.Children.Clear();
        internal bool Illuminate(Point point,double strength)
        {
            if(ActualWidth<12 || ActualHeight<12 || CornerRadius.TopLeft<2 ||
               Background==Brushes.Transparent && BorderThickness==default ||
               this is LiquidFace && (Background==null || Background is SolidColorBrush { Color.A:0 }))return false;
            if(this is FrostPanel {Section:true} && (Ui.Parent<GlassSheet>(Parent)!=null || Ui.Parent<FrostPanel>(Parent)!=null))return false;
            var rect=new Rect(.75,.75,ActualWidth-1.5,ActualHeight-1.5);
            if(rect.Contains(point) && Math.Min(Math.Min(point.X,point.Y),
                Math.Min(ActualWidth-point.X,ActualHeight-point.Y))>MapLight.Reach+CornerRadius.TopLeft)return false;
            if(reflection==null){reflection=new DrawingGroup();InvalidateVisual();}
            using var dc=reflection.Open();
            dc.PushTransform(new TranslateTransform(point.X,point.Y));
            dc.PushClip(MapLight.EdgeClip);
            if(strength<1)dc.PushOpacity(strength);
            bool lit=MapLight.DrawEdge(dc,rect,CornerRadius.TopLeft,point,true,true);
            if(strength<1)dc.Pop();
            dc.Pop();dc.Pop();
            return lit;
        }
    }

    public partial class MainWindow
    {
        internal BorderLight BorderLight {get;}
    }

    internal sealed class BorderLight
    {
        private readonly MainWindow host;
        private readonly List<ReflectiveBorder> active=new();
        private readonly List<ReflectiveBorder> nearby=new();
        private bool queued;
        private Point pointer;
        internal int LitCount=>active.Count;
        internal BorderLight(MainWindow window)
        {
            host=window;
            host.PreviewMouseMove+=Move;
            host.MouseLeave+=Stop;
            host.PreviewMouseDown+=Stop;
            host.PreviewKeyDown+=Stop;
            host.PreviewDragEnter+=Stop;
            host.Deactivated+=Stop;
            host.Closed+=Stop;
            host.SizeChanged+=Stop;
            host.ResetToolbar+=Clear;
            host.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler(Stop),true);
            host.Shade.IsVisibleChanged+=(_,_)=>Clear();
            host.WelcomeLayer.IsVisibleChanged+=(_,_)=>Clear();
            host.RelationHost.IsVisibleChanged+=(_,_)=>Clear();
        }

        private bool Enabled=>Desk.Dark && host.GlassMotion && host.MapStyle.Shine>0 &&
            !host.OwnedDialogWash.IsVisible && host.IsEnabled;
        private void Move(object sender,MouseEventArgs e)
        {
            if(!host.IsActive || !Enabled || Mouse.Captured!=null ||
                e.LeftButton!=MouseButtonState.Released || e.RightButton!=MouseButtonState.Released)
            {Clear();return;}
            pointer=e.GetPosition(host);
            if(queued)return;
            queued=true;
            CompositionTarget.Rendering+=Frame;
        }
        private void Frame(object sender,EventArgs e)
        {
            Clear();
            if(host.IsActive && host.IsMouseOver && Mouse.Captured==null && Enabled)Paint();
        }
        private void Stop(object sender,EventArgs e)=>Clear();
        private void Clear()
        {
            if(queued){CompositionTarget.Rendering-=Frame;queued=false;}
            foreach(var border in active)border.ClearLight();
            active.Clear();
        }
        internal void SetPointer(Point? point)
        {
            Clear();
            if(!point.HasValue || !Enabled)return;
            pointer=point.Value;
            Paint();
        }

        private void Paint()
        {
            // 按指针附近的可视范围筛选。地图沿用自身分带索引，弹层仅查询最前一页。
            FrameworkElement root=host.WelcomeLayer.IsVisible?host.WelcomeLayer:
                host.Shade.IsVisible?host.Drawer:host.RelationHost.IsVisible?host.RelationHost:host.Frame;
            if(root==null || !root.IsVisible)return;
            Point here=host.TranslatePoint(pointer,root);
            var zone=new EllipseGeometry(here,MapLight.Reach,MapLight.Reach);
            HitTestFilterBehavior Visit(DependencyObject item)
            {
                if(item is DiskCanvas || item is UIElement el &&
                    (!el.IsVisible || !el.IsEnabled || !el.IsHitTestVisible || el.Opacity<=0))
                    return HitTestFilterBehavior.ContinueSkipSelfAndChildren;
                if(item is ReflectiveBorder border)nearby.Add(border);
                return HitTestFilterBehavior.ContinueSkipSelf;
            }
            VisualTreeHelper.HitTest(root,Visit,_=>HitTestResultBehavior.Continue,new GeometryHitTestParameters(zone));
            foreach(var border in nearby)
                if(border.Illuminate(root.TranslatePoint(here,border),host.MapStyle.Shine*.01))active.Add(border);
            nearby.Clear();
        }
    }
}
