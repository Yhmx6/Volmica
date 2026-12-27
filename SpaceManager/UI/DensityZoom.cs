using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SpaceManager
{
    // 以项目身份衔接两种排版。只投影可见区域，容量环、页头和真实按钮均不移动。
    internal sealed class DensityZoom : FrameworkElement
    {
        internal sealed class Frame
        {
            internal Rect Box;
            internal readonly Dictionary<string,(Rect rect,Brush face,Brush mark,Rect icon)> Tiles=
                new Dictionary<string,(Rect,Brush,Brush,Rect)>(Info.CI);
        }
        private sealed class Path
        {
            internal Rect From,To,First=Rect.Empty,Last=Rect.Empty;
            internal Brush Start,End,Symbol;
            internal Vector Bend;
        }

        private readonly VolumeScreen view;
        private readonly List<Path> paths=new List<Path>();
        private Rect area;
        private DrawingGroup paper;
        private ClockGroup timeline;
        private static readonly DependencyProperty PhaseProperty=DependencyProperty.Register(
            "Phase",typeof(double),typeof(DensityZoom),new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
        internal const int Duration=246;
        internal bool Playing=>timeline!=null;
        internal int Paths=>paths.Count;

        internal DensityZoom(VolumeScreen owner)
        {
            view=owner;
            MapFrame.Smooth(this);
            IsHitTestVisible=false;
            Focusable=false;
            owner.Space.Children.Add(this);
            owner.PreviewMouseWheel+=(s,e)=>Stop();
            Unloaded+=(s,e)=>Stop();
            IsVisibleChanged+=(s,e)=>{if(!IsVisible)Stop();};
            SizeChanged+=(s,e)=>Stop();
        }

        internal Frame Capture()
        {
            Stop();
            view.Slide.Stop();
            view.Reveal.Stop();
            view.Host.Wheel.Stop();
            if(!view.Host.MotionEnabled || !IsVisible || !view.Map.IsVisible)return null;
            view.Host.EndFade();
            view.Map.Light.SetPointer(null);
            return Read(true);
        }
        private Frame Read(bool leaving)
        {
            var map=view.Map;
            if(map.Tiles.Count==0 || map.Region.Width<90 || map.Region.Height<72 ||
                map.FitAll && map.Tiles.Count>160)return null;
            var frame=new Frame{Box=map.Region};
            foreach(var tile in map.Tiles)
            {
                if(!tile.IsVisible || tile.ActualWidth<2 || tile.ActualHeight<2 || !map.IsAncestorOf(tile))continue;
                var rect=new Rect(tile.TranslatePoint(new Point(),map),tile.RenderSize);
                if(!rect.IntersectsWith(frame.Box))continue;
                // 同一个应用跨盘可以有多条记录。遇到无法唯一辨认的条目则直接使用新排版。
                var id=tile.Node.Leaf?.Origin+"|"+tile.Node.Key;
                if(frame.Tiles.ContainsKey(id) || frame.Tiles.Count>=160)return null;
                Brush face;
                if(leaving)
                {
                    var copy=MapFrame.Record(tile);
                    if(copy==null)return null;
                    face=new ImageBrush(copy);
                    face.Freeze();
                }
                else face=new VisualBrush(tile){AutoLayoutContent=false,ViewboxUnits=BrushMappingMode.Absolute,
                    Viewbox=new Rect((Point)VisualTreeHelper.GetOffset(tile),tile.RenderSize)};
                frame.Tiles.Add(id,(rect,face,tile.MovingMark(),tile.MarkBounds));
            }
            return frame.Tiles.Count==0 ? null : frame;
        }

        private void Paper(DrawingContext dc)
        {
            if(view.Host.Wallpaper.IsVisible)
            {
                var wallpaper=view.Host.Wallpaper;
                var bounds=new Rect(wallpaper.TranslatePoint(new Point(),this),wallpaper.RenderSize);
                dc.DrawRectangle(new VisualBrush(wallpaper){AutoLayoutContent=false},null,bounds);
            }
            else dc.DrawRectangle(Desk.Paper,null,area);
            if(GelPane.Active && view.Diffused.IsVisible)
            {
                var offset=view.Diffused.TranslatePoint(new Point(),this);
                dc.DrawRectangle(new VisualBrush(view.Diffused){AutoLayoutContent=false},null,new Rect(offset,view.Diffused.RenderSize));
            }
        }

        private static Point Center(Rect r)=>new Point(r.X+r.Width*.5,r.Y+r.Height*.5);
        internal void Begin(Frame old,bool fit,Point? pivot)
        {
            if(old==null || view.LoadingObjects || !IsVisible || !view.Host.MotionEnabled)return;
            view.Board.UpdateLayout();
            var next=Read(false);
            if(next==null || old.Box!=next.Box)return;
            area=next.Box;
            var center=pivot??Center(area);
            // 只在一种模式下可见的项目在周围收放，原本可见的项目按其原有身份连续移动。
            Rect Ghost(Rect r)
            {
                var delta=Center(r)-center;
                r.Offset(delta*(fit?.14:-.14));
                return r;
            }
            foreach(var pair in old.Tiles)
                if(!next.Tiles.ContainsKey(pair.Key))
                    paths.Add(new Path{From=pair.Value.rect,To=Ghost(pair.Value.rect),Start=pair.Value.face,Symbol=pair.Value.mark,First=pair.Value.icon});
            foreach(var pair in next.Tiles)
                if(!old.Tiles.ContainsKey(pair.Key))
                    paths.Add(new Path{From=Ghost(pair.Value.rect),To=pair.Value.rect,End=pair.Value.face,Symbol=pair.Value.mark,Last=pair.Value.icon});
            foreach(var pair in next.Tiles)
                if(old.Tiles.TryGetValue(pair.Key,out var from))
                    paths.Add(new Path{From=from.rect,To=pair.Value.rect,Start=from.face,End=pair.Value.face,Symbol=from.mark,
                        First=from.icon,Last=pair.Value.icon});
            Separate();
            paper=new DrawingGroup();
            using(var dc=paper.Open())Paper(dc);
            var phase=new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(Duration));
            var pass=new ParallelTimeline{Children={phase}};
            var clock=timeline=pass.CreateClock();
            clock.Completed+=(s,e)=>{if(timeline==clock)Stop();};
            ApplyAnimationClock(PhaseProperty,(AnimationClock)clock.Children[0]);
            InvalidateVisual();
        }
        private static double Ease(double t)
        {
            t=Math.Max(0,Math.Min(1,t));
            return t*t*(3-2*t);
        }
        // 排列换列时相邻轨迹可能相交。启动时求最近点，令两块沿法线轻微错开，无逐帧碰撞检测。
        private void Separate()
        {
            for(int i=0;i<paths.Count;i++)
            {
                var a=paths[i];
                if(a.Start==null || a.End==null)continue;
                for(int j=0;j<i;j++)
                {
                    var b=paths[j];
                    if(b.Start==null || b.End==null)continue;
                    var d=Center(a.From)-Center(b.From);
                    var v=(Center(a.To)-Center(b.To))-d;
                    if(v.LengthSquared<1)continue;
                    double t=-Vector.Multiply(d,v)/v.LengthSquared;
                    if(t<=.03 || t>=.97)continue;
                    var gap=d+t*v;
                    if(gap.Length>=56)continue;
                    var normal=new Vector(-v.Y,v.X);
                    normal.Normalize();
                    if(Vector.Multiply(gap,normal)<0)normal=-normal;
                    var deflection=normal*Math.Min(32,(58-gap.Length)*.63);
                    a.Bend+=deflection;
                    b.Bend-=deflection;
                }
            }
            foreach(var path in paths)
                if(path.Bend.Length>40)path.Bend*=40/path.Bend.Length;
        }
        protected override void OnRender(DrawingContext dc)
        {
            if(!Playing)return;
            double t=(double)GetValue(PhaseProperty);
            double p=Ease((t-.06)/.79);
            double lift=Ease((t-.06)/.21),land=Ease((t-.65)/.26);
            double from=1-Ease((t-.09)/.135),to=Ease((t-.71)/.15);
            dc.PushClip(new RectangleGeometry(area));
            dc.DrawDrawing(paper);
            foreach(var path in paths)
            {
                var a=path.From;
                var b=path.To;
                var start=Center(a);
                var offset=Center(b)-start;
                var anchor=start+offset*p+path.Bend*(4*p*(1-p));
                double width=a.Width+(b.Width-a.Width)*p,height=a.Height+(b.Height-a.Height)*p;
                double factor=.72+.28*(1-lift+land);
                double Scale(Rect size)=>Math.Min(width/size.Width,height/size.Height)*factor;
                void Stamp(Brush brush,Rect size,double opacity)
                {
                    if(brush==null || opacity<=0)return;
                    double k=Scale(size);
                    double w=size.Width*k,h=size.Height*k;
                    if(opacity<1)dc.PushOpacity(opacity);
                    dc.DrawRectangle(brush,null,new Rect(anchor.X-w*.5,anchor.Y-h*.5,w,h));
                    if(opacity<1)dc.Pop();
                }
                Stamp(path.Start,a,from);
                double alpha=Math.Min(1-from,1-to);
                if(path.Start==null)alpha*=Ease((t-.32)/.42);
                if(path.End==null)alpha*=1-Ease((t-.20)/.39);
                if(alpha>0)
                {
                    double side=Math.Min(57,Math.Min(width,height)*.58);
                    var mark=anchor;
                    void Align(Rect box,Rect icon,double weight)
                    {
                        if(icon.IsEmpty || weight<=0)return;
                        double k=Scale(box);
                        mark+=(Center(icon)-new Point(box.Width*.5,box.Height*.5))*(weight*k);
                        side+=(icon.Width*k*55/35-side)*weight;
                    }
                    Align(a,path.First,1-Ease((t-.21)/.20));
                    Align(b,path.Last,Ease((t-.52)/.20));
                    if(alpha<1)dc.PushOpacity(alpha);
                    dc.DrawRectangle(path.Symbol,null,new Rect(mark.X-side*.5,mark.Y-side*.5,side,side));
                    if(alpha<1)dc.Pop();
                }
                Stamp(path.End,b,to);
            }
            dc.Pop();
        }
        internal void Stop()
        {
            if(!Playing)return;
            var prior=timeline;
            timeline=null;
            ApplyAnimationClock(PhaseProperty,null);
            prior.Controller?.Remove();
            paths.Clear();
            paper=null;
            InvalidateVisual();
        }
    }
}
