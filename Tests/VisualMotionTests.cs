using System;
using System.Linq;
using System.Windows;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void VisualMotionChecks()
        {
            static SpaceNode Item(long? bytes,int i)=>SpaceNode.One(new SpaceLeaf{
                Id="item"+i,Name="应用 "+i,Category=Kind.App,Bytes=bytes
            });
            static double Area(Rect box)=>box.Width*box.Height;
            static void CheckLayout(TileSpot[] tiles,SpaceNode[] nodes,double w,double h)
            {
                Eq(tiles.Length,nodes.Length);
                double total=0;
                for(int i=0;i<tiles.Length;i++)
                {
                    var box=tiles[i].Square;
                    Require(box.Width>0 && box.Height>0 && tiles[i].Slot.Contains(box));
                    Require(box.Left>=0 && box.Top>=0 && box.Right<=w+.001 && box.Bottom<=h+.001);
                    total+=Area(tiles[i].Slot);
                    for(int j=0;j<i;j++)
                    {
                        var a=tiles[j].Square;
                        Require(!a.IntersectsWith(box),"重叠 "+i+" / "+j);
                        long x=nodes[i].Bytes??0,y=nodes[j].Bytes??0;
                        double delta=Area(box)-Area(a);
                        Require(x==y ? Math.Abs(delta)<.002 : delta*Math.Sign(x.CompareTo(y))>=-.002,
                            $"净面积与占用倒挂 {i} {j} · {w}×{h} · {x} {y} · {delta}");
                    }
                }
                Require(Math.Abs(total-w*h)<.002,"总面积");
            }
            Case("VM08 • 同级切换方向、抬升与回程时长",()=>{
                foreach(PageId id in Enum.GetValues(typeof(PageId)))
                {
                    var (x,y,ms)=MainWindow.PagePath(PageId.Home,id);
                    Require(Math.Abs(x)<=20 && Math.Abs(y)<=10 && ms>=160 && ms<=220);
                }
                Require(MainWindow.PagePath(PageId.Files,PageId.Apps).x>0);
                Require(MainWindow.PagePath(PageId.Apps,PageId.Files).x<0);
                Require(MainWindow.PagePath(PageId.Files,PageId.Home).x<0);
                Require(MainWindow.PagePath(PageId.Home,PageId.Settings).y>0);
                Require(MainWindow.PagePath(PageId.Personalization,PageId.Apps).y<0);
            });
            Case("VM09 • 应用开关、系统减少动画和高对比度分别独立生效",()=>{
                for(int i=0;i<8;i++)
                    Require(MainWindow.CanAnimate((i&1)!=0,(i&2)!=0,(i&4)!=0)==(i==3));
            });
            Case("VM01 • 总览各类保留净面积次序，连续缩放不换走最大项",()=>{
                var nodes=new long?[]{1064,541,295,288,170,77,64,31}.Select(Item).ToArray();
                var layout=new OverviewLayout();
                foreach(var (w,h) in new[]{(488,366),(765,490),(970,567),(1199,782),(1946,840),(319,516),(925,175)})
                {
                    var a=layout.Arrange(nodes,w,h,6);
                    CheckLayout(a,nodes,w,h);
                    Require(a[0].Slot.Left==0 && a[0].Slot.Top==0);
                    for(int i=1;i<nodes.Length;i++)Require(Area(a[i-1].Square)>Area(a[i].Square));
                    var b=layout.Arrange(nodes,w,h,6);
                    for(int i=0;i<a.Length;i++)Eq(a[i].Square,b[i].Square);
                }
                TileSpot[] before=null;
                int jumps=0;
                for(int width=490;width<=1680;width+=2)
                {
                    var a=layout.Arrange(nodes,width,577,6);
                    if(before!=null && a.Where((t,j)=>Math.Abs(t.Slot.X-before[j].Slot.X)>42 ||
                        Math.Abs(t.Slot.Y-before[j].Slot.Y)>42).Any())jumps++;
                    before=a;
                }
                Require(jumps<=9,"连续缩放换位过多 "+jumps);
            });
            Case("VM02 • 横竖分盘、极端分布、不等长序列和末尾汇总均计入面积",()=>{
                var random=new Random(257881);
                var layout=new OverviewLayout();
                for(int frame=0;frame<440;frame++)
                {
                    int n=1+frame%OverviewLayout.Limit;
                    var nodes=Enumerable.Range(0,n).Select(i=>Item(frame%7==0?null:frame%5==0?1:
                        i==n-1 && frame%2==0?1L<<48:random.Next(0,1000000),i)).ToArray();
                    int w=frame%2==0?random.Next(177,487):random.Next(331,1150);
                    int h=frame%2==0?random.Next(229,785):random.Next(91,265);
                    var tiles=layout.Arrange(nodes,w,h,frame%3==0?8:5);
                    CheckLayout(tiles,nodes,w,h);
                }
            });
            Case("VM03 • 只对在线、已核实的同一品类给出本组占比",()=>{
                var disk=new Volume{Id="demo:v",Online=true,Format="NTFS",Root=@"Q:\",Generation=1,Total=900,Free=400};
                var leaf=new SpaceLeaf{Id="known",Name="演示",Category=Kind.Game,Bytes=50};
                var one=SpaceNode.Group("k",Kind.Game,new[]{leaf});
                var empty=SpaceNode.Group("e",Kind.Game,Array.Empty<SpaceLeaf>());
                Require(DriveData.ComparisonPart(disk,one,200)==50 && DriveData.ComparisonPart(disk,empty,200)==0);
                Require(DriveData.ComparisonPart(disk,one,null)==null && DriveData.ComparisonPart(disk,one,20)==null);
                leaf.Partial=true;
                Require(DriveData.ComparisonPart(disk,SpaceNode.Group("p",Kind.Game,new[]{leaf}),200)==null);
                disk.Online=false;Require(DriveData.ComparisonPart(disk,one,200)==null);
                disk.Online=true;disk.Generation=0;Require(DriveData.ComparisonPart(disk,empty,200)==null);
                disk.Generation=1;disk.IndexError="演示";Require(DriveData.ComparisonPart(disk,one,200)==null);
            });
            Case("VM11 • 松手带速度、停住卸力、反向和长距离回程", () =>
            {
                var flick = new Flick(new Point(0, 0), 0);
                flick.Track(new Point(30, 0), 20);
                var quick = flick.Velocity(26);
                var still = flick.Velocity(125);
                Require(quick.X > 1000 && still.Length == 0);
                var drag = new Vector(50, 0);
                Require(Flick.Return(drag, quick, 16).X > 50 && Flick.Return(drag, still, 16).X < 50);
                flick.Track(new Point(5, 0), 37);
                Require(flick.Velocity(40).X < 0);
                foreach (var offset in new[] { drag, new Vector(-55, 42), new Vector(1730, -680) })
                foreach (var speed in new[] { quick, still, new Vector(-2100, 780) })
                {
                    Require(Flick.Return(offset, speed, 0) == offset);
                    for (int ms = 0; ms < TileCarry.DurationMs; ms++)
                    {
                        var p = Flick.Return(offset, speed, ms);
                        Require(Vector.Multiply(p, offset) / offset.Length >= -7.001);
                    }
                    Require(Flick.Return(offset, speed, TileCarry.DurationMs - 1).Length < .25);
                    Require(Flick.Return(offset, speed, TileCarry.DurationMs).Length == 0);
                }
            });
            Case("VM12 • 左右扫过与擦肩判定，邻块轻压后回弹复位", () =>
            {
                var a = new Rect(50, 5, 80, 50);
                var right = new Rect(136, 5, 25, 48);
                var left = new Rect(8, 5, 37, 48);
                var forward = new Vector(1, 0);
                var next = new Rect(190, 5, 80, 50);
                Require(TileImpulse.Crossing(a, next, right, forward) == 1);
                Require(TileImpulse.Crossing(a, next, left, forward) == 0);
                Require(TileImpulse.Crossing(a, new Rect(14, 5, 80, 50), left, -forward) == 1);
                Require(TileImpulse.Crossing(a, next, new Rect(136, 54, 30, 51), forward) == 0);
                Require(TileImpulse.Crossing(a, new Rect(53, 5, 80, 50), right, forward) == 0);
                foreach (var size in new[] { new Size(22, 22), new Size(80, 49), new Size(600, 330) })
                foreach (var direction in new[] { forward, -forward, new Vector(0, 1), new Vector(0, -1) })
                {
                    var p = new Point(direction.X < 0 ? size.Width : 0, direction.Y < 0 ? size.Height : 0);
                    double Movement(int ms) => Vector.Multiply(TileImpulse.Deform(size, direction, 1, ms).Transform(p) - p, direction);
                    Require(Movement(0)==0 && Movement(36)>0 && Movement(112)<0 && Movement(305)==0);
                    for (int ms = 0; ms <= 305; ms++) Require(Math.Abs(Movement(ms)) < 4.1);
                }
            });
            Case("VM13 • 选中透镜支持中途折返，边缘保持在轨道内", () =>
            {
                var start = new Rect(.6, .55, 83.8, 30.9);
                var end = new Rect(189, .55, 49, 30.9);
                var turn = SelectionRail.Lens(start, end, .4, 239, true);
                Require(SelectionRail.Lens(turn, start, 0, 239, true)==turn);
                Require(SelectionRail.Lens(turn, start, 1, 239, true)==start);
                for (int i = 0; i <= 100; i++)
                {
                    var p = SelectionRail.Lens(start, end, i/100d, 239, true);
                    Require(p.Left>=0 && p.Right<=239.001 && p.Top>=0 && p.Bottom<32);
                }
            });
            Case("VM14 • 设置侧栏纵向滑动有延展，折返和收尾保持在分类区域内", () =>
            {
                var first = new Rect(.65, .55, 190.7, 42.9);
                var last = new Rect(.65, 220.55, 190.7, 42.9);
                Rect Move(Rect a, Rect b, double t) => SelectionRail.Lens(a, b, t, 192, true, 264);
                var turn = Move(first, last, .48);
                Require(turn.Height > 50 && turn.Width < first.Width);
                Require(Move(turn, first, 0) == turn && Move(turn, first, 1) == first);
                for (int i = 0; i <= 100; i++)
                {
                    foreach (var r in new[] { Move(first, last, i / 100d), Move(turn, first, i / 100d) })
                        Require(r.Left >= 0 && r.Right <= 192.001 && r.Top >= 0 && r.Bottom <= 264.001);
                }
            });
            Case("VM04 • 切盘与选中底色同步，短距离折返不超出整段行程",()=>{
                double prior=0;
                for(int i=0;i<=500;i++)
                {
                    double t=i/500d;
                    double duration=DriveSlide.ForDistance(t);
                    Require(duration>=prior && duration>0 && duration<=DriveSlide.Travel);
                    Require(Math.Abs(DriveSlide.Ease.Ease(t)-DriveSlide.Progress(t*DriveSlide.Travel))<1e-10);
                    prior=duration;
                }
                Eq(DriveSlide.ForDistance(1),DriveSlide.Travel);
                Eq(DriveSlide.ForDistance(.25),DriveSlide.Travel*.5);
            });
            Case("VM05 • 分类进退同心等比，不剪掉详情边缘",()=>{
                foreach(var s in new[]{new Size(630,384),new Size(1334,784),new Size(1940,802)})
                foreach(var box in new[]{new Rect(0,0,38,76),new Rect(47,39,308,172),new Rect(359,81,103,242)})
                {
                    var r=GlassTransition.FitWithin(box,s);
                    Require(Math.Abs(r.Width/r.Height-s.Width/s.Height)<1e-8);
                    Require(Math.Abs(r.X+r.Width*.5-box.X-box.Width*.5)<.0001 &&
                        Math.Abs(r.Y+r.Height*.5-box.Y-box.Height*.5)<.0001);
                    Require(r.Width<=box.Width+.001 && r.Height<=box.Height+.001);
                }
            });
            Case("VM06 • 滚轮支持细分、系统行数和整屏滚动，反向后速度不再指向旧终点",()=>{
                Eq(WheelStep.Delta(-120,3,392),48d);
                Eq(WheelStep.Delta(30,3,392),-12d);
                Eq(WheelStep.Delta(120,0,392),0d);
                Eq(WheelStep.Delta(-120,-1,400),360d);
                foreach(double delta in new[]{-.75,1,48,-96,640,9772})
                foreach(double v in new[]{-33d,-.18,0,.12,36})
                {
                    var wave=new WheelStep(200,200+delta,v,true);
                    double previous=wave.Start;
                    for(int i=0;i<200;i++)
                    {
                        double t=i*wave.Duration/199;
                        Require((wave.At(t)-previous)*Math.Sign(delta)>=-1e-7);
                        Require(wave.Velocity(t)*Math.Sign(delta)>=-1e-7);
                        previous=wave.At(t);
                    }
                    Eq(wave.At(wave.Duration),200+delta);Eq(wave.Velocity(wave.Duration+1),0d);
                }
            });
            Case("VM07 • 切换密度保留首行内进度，包括部分露出的首行和按需加载的文件",()=>{
                var nodes=Enumerable.Range(0,242).Select(i=>new SpaceLeaf{Bytes=(250-i)*176L}).ToArray();
                foreach(var layout in new[]{new ExpandedLayout(700,nodes.Length,nodes),new ExpandedLayout(632,100000,null)})
                foreach(double y in new[]{0,157.35,355.993,568.25,2291.46})
                {
                    int index=layout.FirstAt(y);
                    double height=layout.RowHeight(index),top=layout.RowTop(index);
                    double fraction=(y-top)/height;
                    Require(fraction>=0 && fraction<=1 && Math.Abs(y-(top+height*fraction))<.00001);
                }
            });
        }
    }
}
