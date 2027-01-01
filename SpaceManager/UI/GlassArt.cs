using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Collections.Generic;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    // 文字与图标单独绘制，背景的磨砂和高光只影响它们下方的材质。
    internal static class GlassArt
    {
        internal static bool Active => Appearance.Skin == SkinKind.Glass && !SystemParameters.HighContrast;
        internal static double Corner(Rect r) => Math.Min(27, Math.Max(5, Math.Min(r.Width, r.Height) * .168));

        // 用小范围的径向渐变模拟霓光，始终留在自己的控件上。
        internal static void Glow(DrawingContext dc,Point center,double radius,Color color,byte alpha)
        {
            if(radius<=0)return;
            var glow=new RadialGradientBrush(Color.FromArgb(alpha,color.R,color.G,color.B),
                Color.FromArgb(0,color.R,color.G,color.B));
            glow.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(alpha*.27),color.R,color.G,color.B),.48));
            dc.DrawEllipse(glow,null,center,radius,radius);
        }

        // 让最亮的两个端点恰好落在对角上，避免斜向渐变在下沿提前截成一条亮带。
        internal static Brush Silver(double across,params (double offset,byte alpha)[] stops)
        {
            double down=1-across, length=across*across+down*down;
            var brush=new LinearGradientBrush{StartPoint=default,EndPoint=new Point(across/length,down/length)};
            foreach(var (offset,alpha) in stops)
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(alpha,255,255,255),offset));
            brush.Freeze();
            return brush;
        }
        internal static readonly Pen PanelRim=Outline(Silver(.5,
            (0,136),(.18,50),(.48,20),(.77,40),(1,114)),.88);
        internal static readonly Brush PanelLight=Silver(.10,
            (0,16),(.16,5),(.50,1),(.86,2),(1,8));
        internal static readonly Pen SectionRim=Outline(Silver(.5,
            (0,56),(.20,28),(.50,12),(.85,19),(1,40)),.82);

        // 正文只铺一层低对比底色。输入与浮层单独保留轮廓。
        internal static void Apply(ResourceDictionary colors, bool dark)
        {
            void Set(string key, string night, string day) => colors[key] = Brush(dark ? night : day);
            Set("PanelSurface","#8A303030","#89F8FBFF");
            colors["PanelEdge"]=dark?PanelRim.Brush:Brush("#47526C89");
            Set("ControlSurface","#435F5F5F","#83F4F9FF");
            colors["DialogSurface"]=Appearance.Gradient(60,
                (0,dark?"#DE444444":"#DCFFFFFF"),(.45,dark?"#DC292929":"#D5F9FBFF"),
                (1,dark?"#DC343434":"#CFEAF1FC"));
            colors["MenuSurface"]=Appearance.Gradient(67,
                (0,dark?"#F1393939":"#F4FFFFFF"),(.44,dark?"#F1272727":"#F5F9FCFF"),
                (1,dark?"#F12F2F2F":"#F0EAF3FE"));
            colors["ActionSurface"]=Appearance.Gradient(90,(0,"#0C70DD"),(1,"#0760CD"));
            colors["ActionEdge"]=Brushes.Transparent;
            colors["ActionStripe"] = Brushes.Transparent;
            Set("MeterFill","#62E0DE","#087D91");
            colors["StepFill"]=colors["ActionSurface"];
            colors["StepEdge"]=colors["ActionEdge"];
            colors["StepInk"]=Brushes.White;
            Set("Accent","#9ECAFF","#0959B9");
            Set("Trim","#78ACFF","#1169CA");
            Set("Action","#116CE1","#0863D4");
            Set("ActionHover","#0759B9","#0457BA");
            Set("Pale","#292929","#E6EDF8");
            Set("Hover","#91646464","#AAE8F3FF");
            Set("Mint","#494949","#DFECFF");
            Set("Edge","#23FFFFFF","#202C405A");
            Set("Hairline","#19FFFFFF","#20383848");
            Set("Field","#C6161616","#A8F9FCFF");
            Set("Sheet","#2C2C2C","#F4F8FF");
            Set("FocusFill","#474747","#D8E8FF");
            Set("ModalWash","#77000000","#44142F4F");
            Set("WelcomeWash","#A9000000","#60142F4F");
            Set("ModalShadow","#60000000","#230B1C36");
            colors["ShadowColor"] = Colors.Black;
            Set("Thumb","#787878","#9FA1A6");
            Set("ToastSurface","#F0353535","#EB172841");
            colors["ButtonRadius"] = new CornerRadius(18);
            colors["PanelRadius"] = new CornerRadius(18);
            colors["TagRadius"] = new CornerRadius(10);
        }
    }

    // 核对原图时只调整背板，图标本身始终使用源图。
    internal static class IconContrast
    {
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BitmapSource,Levels> cache
            =new System.Runtime.CompilerServices.ConditionalWeakTable<BitmapSource,Levels>();
        private sealed class Levels
        {
            internal readonly bool dark,pale,needsLight,needsShade;
            internal Levels(BitmapSource source)
            {
                try
                {
                    if(source.PixelWidth<1 || source.PixelHeight<1)return;
                    var tiny=new TransformedBitmap(source,new ScaleTransform(18d/source.PixelWidth,18d/source.PixelHeight));
                    var bitmap=new FormatConvertedBitmap(tiny,PixelFormats.Bgra32,null,0);
                    var pixels=new byte[bitmap.PixelWidth*bitmap.PixelHeight*4];
                    bitmap.CopyPixels(pixels,bitmap.PixelWidth*4,0);
                    int weight=0,low=0,high=0,shadow=0,light=0;
                    for(int i=0;i<pixels.Length;i+=4)
                    {
                        int alpha=pixels[i+3];
                        if(alpha<70)continue;
                        weight+=alpha;
                        int lo=Math.Min(pixels[i],Math.Min(pixels[i+1],pixels[i+2]));
                        int hi=Math.Max(pixels[i],Math.Max(pixels[i+1],pixels[i+2]));
                        if(hi<74)low+=alpha;
                        if(lo>204)high+=alpha;
                        double y=.213*pixels[i+2]+.715*pixels[i+1]+.072*pixels[i];
                        if(y<91)shadow+=alpha;
                        if(y>190)light+=alpha;
                    }
                    dark=low>weight*.79;pale=high>weight*.79;
                    // 已有完整底板的标识保留原有边界，只有透明轮廓与底色冲突时才补光。
                    bool cutout=weight>0 && weight<pixels.Length*.25*255*.91;
                    needsLight=cutout && shadow>weight*.68;
                    needsShade=cutout && light>weight*.72;
                }
                catch(Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is NotSupportedException) { }
            }
        }
        // 只有尚可变化的本线程图片需要询问下载状态。冻结帧的解码器仍可能属于图标线程。
        private static bool Ready(BitmapSource bitmap) =>
            bitmap.CheckAccess() && (bitmap.IsFrozen || !bitmap.IsDownloading);
        internal static Brush OriginalBacking(ImageSource image)
        {
            if (image is not BitmapSource bitmap || !Ready(bitmap)) return Brushes.Transparent;
            var levels = cache.GetValue(bitmap, key => new Levels(key));
            return levels.dark ? Brushes.WhiteSmoke : levels.pale ? Brushes.Black : Brushes.Transparent;
        }
        private static Brush Diffuse(Color color)
        {
            var brush=new RadialGradientBrush();
            brush.GradientStops.Add(new GradientStop(color,0));
            color.A=(byte)(color.A*.66);
            brush.GradientStops.Add(new GradientStop(color,.44));
            color.A=(byte)(color.A*.24);
            brush.GradientStops.Add(new GradientStop(color,.78));
            color.A=0;
            brush.GradientStops.Add(new GradientStop(color,1));
            brush.Freeze();
            return brush;
        }
        private static readonly Brush Bright=Diffuse(Color.FromArgb(132,225,239,255));
        private static readonly Brush Soft=Diffuse(Color.FromArgb(56,223,237,255));
        private static readonly Brush Shade=Diffuse(Color.FromArgb(122,25,44,74));
        internal static Brush Support(ImageSource source,bool dark)
        {
            if(source is not BitmapSource bitmap || !Ready(bitmap))return null;
            var value=cache.GetValue(bitmap,key=>new Levels(key));
            if(dark && value.needsLight)return value.dark ? Bright : Soft;
            return !dark && value.needsShade ? Shade : null;
        }
    }

    // 操作层与地图使用同一套光学边缘。移动指针时只重画本组细小的反射，不重建边缘纹理。
    public sealed class GlassTray : ReflectiveBorder
    {
        private Window owner;
        private static bool Reflective => GlassArt.Active;
        public GlassTray()
        {
            // 窗口缩放可能只改变控件位置，不触发自身的 SizeChanged。
            // 光源使用窗口坐标，移位后即使鼠标未动也要重新对齐。
            Loaded+=(s,e)=>
            {
                owner=Window.GetWindow(this);
                if(owner!=null)owner.SizeChanged+=Reposition;
                if(Reflective)InvalidateVisual();
            };
            Unloaded+=(s,e)=>
            {
                if(owner!=null)owner.SizeChanged-=Reposition;
                owner=null;
            };
        }
        private void Reposition(object sender,SizeChangedEventArgs e)
        {
            if(IsVisible && Reflective)InvalidateVisual();
        }
        protected override void RenderSurface(DrawingContext dc)
        {
            if(GlassArt.Active)
            {
                ToolbarGlass.Frame(dc,RenderSize,Background,BorderBrush,VisualTreeHelper.GetDpi(this).PixelsPerDip,CornerRadius.TopLeft);
                return;
            }
            base.RenderSurface(dc);
        }
    }

    // 弹层只在打开时采样当前工作区。先缩小并散焦，再叠加着色层，保证文字不会穿透。
    // 遇到尚未布局、挂起或高对比度窗口，直接用不透明的对话框材质。
    public sealed class GlassSheet : ReflectiveBorder
    {
        private ImageSource scene;
        private GlassLens lens;
        private FrameworkElement backgroundView;
        private readonly DispatcherTimer settle;

        public GlassSheet()
        {
            settle=new DispatcherTimer(DispatcherPriority.Background,Dispatcher){Interval=TimeSpan.FromMilliseconds(140)};
            settle.Tick+=(s,e)=>
            {
                settle.Stop();
                if(IsVisible && backgroundView!=null)Capture(backgroundView);
            };
            Unloaded+=(s,e)=>Release();
        }

        private void SourceResized(object sender,SizeChangedEventArgs e)
        {
            // WPF 完成本次布局后父级尺寸才可靠。拖动时只更新投影，停止后再读取一次背景。
            InvalidateVisual();
            settle.Stop();
            if(IsVisible && GlassArt.Active)settle.Start();
        }

        internal void Capture(FrameworkElement content)
        {
            settle.Stop();
            if(backgroundView!=null)backgroundView.SizeChanged-=SourceResized;
            backgroundView=null;
            scene=null;
            InvalidateVisual();
            if(!GlassArt.Active || content?.IsVisible!=true || content.ActualWidth<80 || content.ActualHeight<80)return;
            backgroundView=content;
            backgroundView.SizeChanged+=SourceResized;
            int w=Math.Min(390,(int)Math.Ceiling(content.ActualWidth/5));
            int h=Math.Min(240,(int)Math.Ceiling(content.ActualHeight/5));
            try
            {
                var box=new Rect(0,0,w,h);
                var layer=new DrawingVisual();
                using(var dc=layer.RenderOpen())
                {
                    if(Window.GetWindow(content) is MainWindow win && win.Wallpaper.IsVisible)
                    {
                        var paper=new VisualBrush(win.Wallpaper){AutoLayoutContent=false,ViewboxUnits=BrushMappingMode.Absolute,
                            Viewbox=new Rect(content.TranslatePoint(new Point(),win.Wallpaper),content.RenderSize)};
                        dc.DrawRectangle(paper,null,box);
                    }
                    else dc.DrawRectangle((Brush)content.FindResource("WindowLight"),null,box);
                    var view=new VisualBrush(content){AutoLayoutContent=false,ViewboxUnits=BrushMappingMode.Absolute,
                        Viewbox=new Rect((Point)VisualTreeHelper.GetOffset(content),content.RenderSize)};
                    dc.DrawRectangle(view,null,box);
                }
                var frost=new ContainerVisual{Effect=new System.Windows.Media.Effects.BlurEffect{
                    KernelType=System.Windows.Media.Effects.KernelType.Gaussian,Radius=15}};
                frost.Children.Add(layer);
                var image=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
                image.Render(frost);image.Freeze();
                scene=image;
            }
            catch(InvalidOperationException){scene=null;}
        }

        internal void Release()
        {
            settle.Stop();
            if(backgroundView!=null)backgroundView.SizeChanged-=SourceResized;
            backgroundView=null;
            scene=null;lens=null;
            InvalidateVisual();
        }

        protected override void RenderSurface(DrawingContext dc)
        {
            base.RenderSurface(dc);
            if(!GlassArt.Active || ActualWidth<20 || ActualHeight<20 || Parent is not FrameworkElement owner)return;
            var inner=new Rect(.6,.6,ActualWidth-1.2,ActualHeight-1.2);
            var offset=TranslatePoint(new Point(),owner);
            var radius=CornerRadius.TopLeft;
            var geom=new RectangleGeometry(inner,radius,radius);
            // 弹窗只能透过采样后的散焦画面，不能让下面的可读文字从半透明色层中露出来。
            dc.PushClip(geom);
            dc.DrawRectangle(Desk.Paper,null,inner);
            if(scene!=null && owner.ActualWidth>1 && owner.ActualHeight>1)
            {
                dc.DrawImage(scene,new Rect(-offset.X,-offset.Y,owner.ActualWidth,owner.ActualHeight));
                dc.PushOpacity(Desk.Dark?.70:.47);
                dc.DrawRectangle(Background,null,inner);
                dc.Pop();
            }
            else dc.DrawRectangle(Background,null,inner);
            dc.Pop();
            lens??=new GlassLens();
            lens.Draw(dc,inner,radius,VisualTreeHelper.GetDpi(this).PixelsPerDip,
                Color.FromRgb(129,131,136),new Rect(offset,inner.Size),null,true);
        }
    }

    // 一个窗口只取样自己的背景一次。所有视图从同一张底片按屏内位置取光，色块不会反复给自身染色。
    // 只存冻结纹理。逐条退出避免密集切盘时整表失效。
    internal sealed class EdgeCache(int budget,int limit)
    {
        private readonly Dictionary<(Rect,double,double,Color,bool,bool),(ImageSource Image,int Bytes)> items=new();
        private readonly Queue<(Rect,double,double,Color,bool,bool)> order=new();
        private int used;
        internal bool TryEdge((Rect,double,double,Color,bool,bool) key,out ImageSource image)
        {
            bool found=items.TryGetValue(key,out var entry);
            image=entry.Image;
            return found;
        }
        internal void KeepEdge((Rect,double,double,Color,bool,bool) key,ImageSource image,int bytes)
        {
            if(bytes<=0 || bytes>budget || !image.IsFrozen || items.ContainsKey(key))return;
            while(items.Count>=limit || used+bytes>budget)
            {
                var first=order.Dequeue();
                used-=items[first].Bytes;
                items.Remove(first);
            }
            items.Add(key,(image,bytes));
            order.Enqueue(key);
            used+=bytes;
        }
    }

    internal sealed class GlassField
    {
        private readonly byte[] pixels;
        private readonly int width,height;
        private readonly double sx,sy;
        private readonly Point offset;
        private readonly BitmapSource photo;
        private readonly Size size;
        private readonly double softness;
        // 同一底片、同一取样原点下复用已冻结的边缘纹理。随底片释放，不跨壁纸取样。
        internal readonly EdgeCache Edges=new(4*1024*1024,48);

        internal GlassField(BitmapSource bitmap,Size board,double opacity,byte[] developed=null)
        {
            size=board;
            photo=bitmap;
            width=bitmap.PixelWidth;
            height=bitmap.PixelHeight;
            pixels=developed??new byte[width*height*4];
            if(developed==null)bitmap.CopyPixels(pixels,width*4,0);
            sx=width/board.Width;
            sy=height/board.Height;
            softness=opacity;
        }
        private GlassField(GlassField field,Point origin)
        {
            offset=origin;
            pixels=field.pixels;
            width=field.width;height=field.height;
            sx=field.sx;sy=field.sy;
            photo=field.photo;size=field.size;softness=field.softness;
        }

        // 总览和明细共用底边。提前按标题栏让出的高度校正采样原点，
        // 布局完成后仍按实际坐标核实，避免先为旧位置生成一次边缘。
        internal GlassField ShiftDown(double delta,GlassField prior)=>delta==0?this:At(new Point(offset.X,offset.Y+delta),prior);
        internal bool SamePhoto(GlassField value)=>value!=null && value.photo==photo && value.pixels==pixels &&
            value.size==size && value.softness==softness;
        internal Point OriginAt(Point local)=>new(-offset.X-local.X,-offset.Y-local.Y);
        private bool Matches(GlassField value,Point point)=>SamePhoto(value) &&
            value.offset.X==point.X && Math.Abs(value.offset.Y-point.Y)<1e-7;
        internal GlassField At(Point origin,GlassField current=null,GlassField prior=null)
        {
            if(Matches(current,origin))return current;
            if(Matches(prior,origin))return prior;
            return origin==default ? this:new GlassField(this,origin);
        }
        internal Rect Region(Rect area)=>new Rect((area.X+offset.X)/size.Width,(area.Y+offset.Y)/size.Height,
            area.Width/size.Width,area.Height/size.Height);
        // 同一位置的底图透过玻璃后有轻微放大，临近边缘再叠加曲面折射。
        internal const double Magnification=1.018,Shoulder=1.185;
        internal Brush Surface(Rect area,double magnification=Magnification)
        {
            var box=area;
            box.Inflate(-area.Width*.5*(1-1/magnification),-area.Height*.5*(1-1/magnification));
            var slice=new ImageBrush(photo){Viewbox=Region(box),Stretch=Stretch.Fill,Opacity=softness};
            slice.Freeze();
            return slice;
        }
        internal void Project(DrawingContext dc,Rect r,Point origin,TranslateTransform body,TranslateTransform edge,double shine,bool lifted=false)
        {
            if(r.Width<5 || r.Height<5)return;
            Brush Image(TranslateTransform move,double scale,double alpha)
            {
                // 以方块中心为光轴。所有块共享同一对平移，使滚动时被折射的背景仍在原位置。
                var rect=Glass.Project(r,origin,size,scale);
                return new ImageBrush(photo){ViewportUnits=BrushMappingMode.Absolute,Viewport=rect,
                    Stretch=Stretch.Fill,Transform=move,Opacity=alpha};
            }
            double radius=GlassArt.Corner(r);
            // 浮起时透过的是底图，避免邻居的字形与拿起的名称叠在一起。
            dc.DrawRoundedRectangle(Image(body,Magnification,lifted?1:softness),null,r,radius,radius);
            if(Desk.Dark || r.Width<28 || r.Height<28 || shine==0)return;
            double inset=Math.Min(2,Math.Min(r.Height,r.Width)*.033);
            r.Inflate(-inset,-inset);
            var rim=new Pen(Image(edge,Shoulder,.65*shine),inset*1.75);
            dc.DrawRoundedRectangle(null,rim,r,radius-inset,radius-inset);
        }

        // 双线性取样。相邻像素在同一条弧边上连续变化，避免低分辨率取色时出现竖纹。
        internal void Sample(double x,double y,out double b,out double g,out double r)
        {
            double u=Math.Max(0,Math.Min(width-1.001,(x+offset.X)*sx-.5));
            double v=Math.Max(0,Math.Min(height-1.001,(y+offset.Y)*sy-.5));
            int ix=(int)u,iy=(int)v,i=(iy*width+ix)*4,j=i+width*4;
            u-=ix;v-=iy;
            double a=(1-u)*(1-v),c=(1-u)*v,d=u*v;
            double e=u*(1-v);
            b=pixels[i]*a+pixels[i+4]*e+pixels[j]*c+pixels[j+4]*d;
            g=pixels[i+1]*a+pixels[i+5]*e+pixels[j+1]*c+pixels[j+5]*d;
            r=pixels[i+2]*a+pixels[i+6]*e+pixels[j+2]*c+pixels[j+6]*d;
        }
    }

    // 圆角矩形的内侧窄带有折射率差异。仅按轮廓计算法线，正文、图标和命中区域完全独立。
    internal sealed partial class GlassLens
    {
        // 多块玻璃共用磨砂、天空光与接触阴影。面内渐变只保留低频明暗，
        // 细小的镜面亮点留给轮廓与鼠标光源。滚动时不对每块重新采样背景。
        // 颜色相同的玻璃共用画刷。滑块变化仅首次创建相应浓度，避免每块单独开透明层。
        private sealed class Strength
        {
            private readonly Brush brush;
            private readonly Brush[] levels=new Brush[101];
            internal Strength(Brush source)
            {
                brush=source;
                levels[0]=Brushes.Transparent;
                levels[100]=brush;
            }
            internal Brush At(double amount)
            {
                int index=(int)(Sat(amount)*100+.5);
                if(levels[index]!=null)return levels[index];
                Brush value=brush is ImageBrush image
                    ? new ImageBrush(image.ImageSource){Viewport=image.Viewport,ViewportUnits=image.ViewportUnits,
                        TileMode=image.TileMode,Stretch=image.Stretch}
                    : brush.Clone();
                value.Opacity=index*.01;
                value.Freeze();
                return levels[index]=value;
            }
        }
        private static readonly Strength Grain=new Strength(FrostedPaper.Grain);
        private sealed class Finish
        {
            internal readonly Strength Scatter,Sky,Guard;
            internal readonly Pen Contact,SmallRim,Mirror,Contour;
            internal Finish(bool dark)
            {
                Scatter=new Strength(Appearance.Gradient(77,
                    (0,dark?"#4D888888":"#A6FFFFFF"),
                    (.38,dark?"#47212121":"#88F8FBFF"),
                    (.75,dark?"#53121212":"#85DEE9FB"),
                    (1,dark?"#50383838":"#8CFAFDFF")));
                var pole=new Point(.18,-.21);
                var bounce=new RadialGradientBrush{Center=pole,GradientOrigin=pole,RadiusX=.87,RadiusY=.80};
                void Stop(double t,string day,string night)=>bounce.GradientStops.Add(new GradientStop(Brush(dark?night:day).Color,t));
                Stop(0,"#70FFFFFF","#3EFFFFFF");
                Stop(.54,"#29FFFFFF","#10F7FAFF");
                Stop(.68,"#07FFFFFF","#04FFFFFF");
                Stop(1,"#00FFFFFF","#00FFFFFF");
                bounce.Freeze();
                Sky=new Strength(bounce);
                var paper=dark?Colors.Black:Color.FromRgb(250,252,255);
                var clear=Color.FromArgb(0,paper.R,paper.G,paper.B);
                var middle=new Point(.5,.61);
                var guard=new RadialGradientBrush(paper,clear){Center=middle,GradientOrigin=middle,RadiusX=.88,RadiusY=.90};
                guard.GradientStops.Add(new GradientStop(paper,.67));
                guard.Freeze();
                // 深色的透明保护层必须覆盖整块。径向衰减会在浅色壁纸上露出四个白角。
                Guard=new Strength(dark ? Brush("#090909") : guard);
                Contact=new Pen(Appearance.Gradient(90,(0,"#00061327"),(.46,"#00061327"),
                    (.90,dark?"#1C000000":"#0C202F48"),(1,dark?"#2A000000":"#1B102C48")),1.56);
                Contact.Freeze();
                // 银边直接画圆角矢量。高光沿周界的变化独立于折射采样分辨率。
                Pen Metal(double width,params (double stop,string night,string day)[] steps)
                {
                    var stripe=new LinearGradientBrush{StartPoint=new Point(.04,-.035),EndPoint=new Point(.94,1.04)};
                    foreach(var s in steps)
                        stripe.GradientStops.Add(new GradientStop(Brush(dark?s.night:s.day).Color,s.stop));
                    var pen=new Pen(stripe,width);
                    pen.Freeze();
                    return pen;
                }
                Mirror=Metal(.79,
                    (0,"#B7E6FCFF","#C8F8FFFF"),(.043,"#FCFFFFFF","#FFFFFFFF"),
                    (.09,"#D7FDFFFF","#F3FFFFFF"),(.19,"#5BDAE9FE","#A9FFFFFF"),
                    (.28,"#38678CAA","#3B587288"),(.36,"#21ABBDD4","#292E526F"),
                    (.50,"#5DE1F4FF","#C8FFFFFF"),(.58,"#157592B2","#20597592"),
                    (.72,"#1D415572","#21194C7A"),(.80,"#38ACC2DF","#6C89A2C7"),
                    (.94,"#B5FEFFFF","#F4FFFFFF"),(1,"#E9FFFFFF","#FFFFFFFF"));
                Contour=Metal(.64,(0,"#47214460","#54456987"),(.13,"#22102337","#21506986"),
                    (.28,"#060E1F41","#0944617D"),(.54,"#18030E1F","#1D3C4D61"),
                    (.71,"#0F07142B","#0B193259"),(.88,"#2F091021","#2828405A"),
                    (1,"#380B1424","#3921445D"));
                SmallRim=new Pen(Appearance.Gradient(51,(0,dark?"#A5FFFFFF":"#F2FFFFFF"),
                    (.19,dark?"#4ABDDAFF":"#8EFFFFFF"),(.51,dark?"#0FD4E4F8":"#23435B89"),
                    (.71,dark?"#10132035":"#19435884"),(1,dark?"#69F0F7FF":"#CDFFFFFF")),.79);
                SmallRim.Freeze();
            }
        }
        private static readonly Finish Day=new Finish(false),Night=new Finish(true);
        // 自选底图可能与文字同色。深色统一保护整个底板，浅色保留中心柔化。
        private static double GuardFor(MapFinish finish,bool dark,bool balanced)
        {
            if(finish==null || finish.Mode is not ("color" or "picture"))return 0;
            double exposure=1;
            if(finish.Mode=="color")
            {
                var c=finish.Swatch.Color;
                double y=(.213*c.R+.715*c.G+.072*c.B)/255;
                // 灰度相近的高饱和色也可能覆盖白字。在线性亮度上估算安全的透射上限。
                if(dark)
                {
                    double light=Math.Sqrt(Frost.Luminance(c))*(1-finish.Veil);
                    return light<=.31?0:1-.31/light;
                }
                exposure=Sat((.69-y)/.69);
            }
            else if(finish.Picture==null)return 0;
            double opacity=(dark?.73:.70)-finish.FrostLevel*.0015;
            // 图片底片已由 Glass.Develop 压低高亮。未就绪、纯色和无底片的预览仍要完整保护白字。
            if(balanced && finish.HasPicture)opacity*=dark?.46:.14+.04*finish.Coating;
            return opacity*exposure;
        }
        private ImageSource rim;
        private Brush surface,reflection,wash;
        private SolidColorBrush tileFill;
        private static readonly Strength DarkFrost=new Strength(Brush("#272727"));
        // 默认近黑底没有可投影的明暗变化。给玻璃保留一层中性反射，
        // 在不透明度很低、甚至关闭边缘高光时仍可分辨卡片。图片和自选色不叠加。
        internal static readonly Brush NightSurface=Brush("#11FFFFFF");
        internal static readonly Pen DarkEdge=Outline(GlassArt.Silver(.48,
            (0,144),(.12,72),(.32,33),(.55,22),(.80,42),(.96,93),(1,121)),.90);
        internal static readonly Brush DarkFilm=GlassArt.Silver(.07,
            (0,35),(.07,17),(.24,6),(.53,1),(.78,1),(.94,5),(1,13));
        internal static Color DarkTint(Color tint,bool category,bool large) =>
            Glass.Blend(tint,Color.FromRgb(38,38,38),category?.24:.44,(byte)(category?45:large?48:36));
        internal static Brush DarkProtection(MapFinish finish) =>
            Night.Guard.At(GuardFor(finish,true,false));
        private SolidColorBrush flatTint;
        internal Color Fill=>tileFill?.Color??Colors.Transparent;
        private (Rect area,GlassField field,CategoryGlass crystal) face;
        private (Color tint, bool dark, bool large, bool layered) washKey;
        private (Rect area, double radius, double scale, Color tint, bool night, GlassField field, CategoryGlass crystal) cache;
        internal void Draw(DrawingContext dc, Rect r, double radius, double scale, Color tint,
            Rect area, GlassField field, bool large, bool pressed = false, Brush pigment = null, CategoryGlass crystal = null,
            MapFinish finish = null,bool compact=false,bool resizing=false,bool projected=false,bool softenRim=false)
        {
            if (r.Width < 2 || r.Height < 2) return;
            bool dark = Desk.Dark;
            var finishLight=dark?Night:Day;
            double frost=(finish?.FrostLevel??58)*.01;
            double shine=(finish?.Shine??100)*.01;
            double side=Math.Min(r.Width,r.Height);
            bool optical=side>=36;
            bool opaque=finish?.Opaque==true;
            if(opaque)field=null;
            bool changed=face.field!=field || face.crystal!=crystal || !resizing && face.area!=area;
            bool filter=finish!=null && finish.Transparency!=0;
            bool fadeImage=filter && !finish.HasPicture;
            // 玻璃的投影层与外缘共享同一份取光图。
            if(field!=null)
            {
                if(surface==null || changed)surface=field.Surface(area);
                if(fadeImage)dc.PushOpacity(finish.Coating);
                dc.DrawRoundedRectangle(surface,null,r,radius,radius);
                if(fadeImage)dc.Pop();
            }
            else surface=null;
            if(dark && !opaque && finish?.Mode=="default")
                dc.DrawRoundedRectangle(NightSurface,null,r,radius,radius);
            double protection=opaque?0:GuardFor(finish,dark,field!=null || projected);
            if(protection>0)dc.DrawRoundedRectangle(finishLight.Guard.At(protection),null,r,radius,radius);
            if(filter)dc.PushOpacity(finish.Coating);
            // 深色共用一层透射色和单道矢量高光，不为每个方块生成边缘位图。
            bool flat=dark && finish!=null;
            if(!flat && optical && r.Left>=1.55 && r.Top>=1.55 && !pressed)
            {
                var contact=r;
                contact.Offset(0,Math.Min(.93,r.Top-.62));
                dc.DrawRoundedRectangle(null,finishLight.Contact,contact,radius,radius);
            }
            // 磨砂程度与染色分开。减少色彩浓度时，背景的柔光仍能透过。
            if(!opaque && optical && frost>0)
            {
                var fog=flat ? DarkFrost.At(frost*frost*.23)
                    : finishLight.Scatter.At(frost*frost*(crystal!=null?.29:large?.36:.44));
                dc.DrawRoundedRectangle(fog,null,r,radius,radius);
            }
            bool dye=!opaque && finish!=null && finish.Tint!=100;
            if(dye)dc.PushOpacity(finish.Tint*.01);
            if(!opaque && flat)
            {
                var color=DarkTint(tint,crystal!=null,large);
                if(flatTint==null || flatTint.Color!=color)
                {
                    flatTint=new SolidColorBrush(color);
                    flatTint.Freeze();
                }
                dc.DrawRoundedRectangle(flatTint,null,r,radius,radius);
            }
            else if(!opaque && crystal!=null)
            {
                // 分类使用独立的透射色，不叠加给工具条和中性方块准备的灰阶层。
                dc.DrawRoundedRectangle(crystal.Body,null,r,radius,radius);
                dc.DrawRoundedRectangle(crystal.Bloom,null,r,radius,radius);
                if(field!=null)
                {
                    if(reflection==null || changed)
                        reflection=crystal.Reflection(field.Region(area));
                    dc.DrawRoundedRectangle(reflection,null,r,radius,radius);
                }
            }
            else if(!opaque)
            {
                var kind = (tint, dark, large, field != null);
                if (wash == null || washKey != kind)
                {
                    var sky = dark ? Color.FromRgb(104,104,104) : Colors.White;
                    var shade = dark ? Color.FromRgb(12,12,12) : Color.FromRgb(193,212,242);
                    var a = Glass.Blend(tint,sky,dark ? .76 : .94,(byte)(dark ? (large ? 61 : 45) : 92));
                    var b = Glass.Blend(tint,shade,.87,(byte)(dark ? 80 : 59));
                    var veil = new LinearGradientBrush(a,b,new Point(.12,0),new Point(.67,1));
                    veil.GradientStops.Add(new GradientStop(Glass.Blend(tint,shade,dark ? .85 : .84,
                        (byte)(dark ? 55 : 35)), .56));
                    veil.Opacity = field==null?.45:.32;
                    veil.Freeze();
                    wash = veil;
                    washKey = kind;
                }
                dc.DrawRoundedRectangle(wash, null, r, radius, radius);
                if(pigment!=null)
                {
                    if(finish?.HasPicture==true)dc.PushOpacity(.55);
                    dc.DrawRoundedRectangle(pigment,null,r,radius,radius);
                    if(finish?.HasPicture==true)dc.Pop();
                }
            }
            if(changed)face=(area,field,crystal);
            if(dye)dc.Pop();
            if(finish!=null && (finish.Solid>0 || finish.Vibrance>0))
            {
                var fill=Frost.TileFill(crystal?.SolidColor??tint,dark,finish);
                if(tileFill==null || tileFill.Color!=fill)
                {
                    tileFill=new SolidColorBrush(fill);
                    tileFill.Freeze();
                }
                dc.DrawRoundedRectangle(tileFill,null,r,radius,radius);
            }
            else tileFill=null;
            if(optical && !flat)
            {
                if(frost>0)dc.DrawRoundedRectangle(Grain.At(frost*frost*.32),null,r,radius,radius);
                if(shine>0)dc.DrawRoundedRectangle(finishLight.Sky.At(shine*(pressed?.26:.79)),null,r,radius,radius);
            }
            if(filter)dc.Pop();
            if (pressed)
            {
                dc.DrawRoundedRectangle(Brush(dark ? "#20000000" : "#22FFFFFF"), null, r, radius, radius);
                dc.DrawRoundedRectangle(null, Outline(Desk.SelectionEdge, 1.35), r, radius, radius);
            }
            if(flat)
            {
                rim=null;
                reflection=null;
                cache=default;
                if(shine>0 && !pressed && side>=12)
                {
                    var inner=r;
                    inner.Inflate(-.45,-.45);
                    if(shine<1)dc.PushOpacity(shine);
                    dc.DrawRoundedRectangle(optical && !opaque && !compact ? DarkFilm : null,DarkEdge,
                        inner,Math.Max(0,radius-.45),Math.Max(0,radius-.45));
                    if(shine<1)dc.Pop();
                }
                return;
            }
            if(compact || side<16)
            {
                // 密集的一屏总览共用矢量高光，不为每个图块保留像素缓存。
                if(compact && side>=12 && shine>0)
                {
                    var inner=r;
                    inner.Inflate(-.45,-.45);
                    if(shine<1)dc.PushOpacity(shine);
                    dc.DrawRoundedRectangle(null,finishLight.SmallRim,inner,radius,radius);
                    if(shine<1)dc.Pop();
                }
                face=default;
                surface=reflection=null;
                rim = null;
                cache = default;
                return;
            }
            // 上限防止超大屏或异常长条分配整屏大小的边缘纹理。
            scale=EdgeScale(r,scale);
            if(shine==0){rim=null;cache=default;return;}
            var key = (area,radius,scale,tint,dark,field,crystal);
            if (!resizing && (rim==null || cache!=key))
            {
                rim = Rasterize(area,radius,scale,tint,dark,field,crystal!=null);
                cache = key;
            }
            // 浅色应用底板在边缘已经淡出，减弱银边，保留高光方向和独立的焦点描边。
            if(softenRim)shine*=.68;
            if(shine<1)dc.PushOpacity(shine);
            // 改变窗口大小时仅复用尺寸相近的折射图。矢量反光始终跟随真实外形。
            if(rim!=null && (!opaque || cache.field==null) && (!resizing || cache.night==dark && cache.crystal==crystal &&
                r.Width>cache.area.Width*.80 && r.Width<cache.area.Width*1.25 &&
                r.Height>cache.area.Height*.80 && r.Height<cache.area.Height*1.25))dc.DrawImage(rim,r);
            var silver=r;
            silver.Inflate(-.53,-.53);
            dc.DrawRoundedRectangle(null,finishLight.Contour,r,radius,radius);
            dc.DrawRoundedRectangle(null,finishLight.Mirror,silver,Math.Max(0,radius-.53),Math.Max(0,radius-.53));
            if(shine<1)dc.Pop();
        }

        private static double Sat(double x)=>x<0?0:x>1?1:x;
        private static double Peak(double x)=>1/(1+x*x);
        private static byte Byte(double value)=>(byte)Math.Min(255,Math.Max(0,value+.5));

        // 直边的光源位置在同一条法线上近似不变，剖面也与位置无关。
        // 两者分开计算，让昂贵的高光方向和截面函数只随周长增长。
        private readonly struct Light
        {
            internal readonly double mirror,shade,caustic,corner,spark,prism;
            internal Light(double x,double y,double nx,double ny)
            {
                // 迎光角和背面的反光窗朝向相反，镜面亮点在圆角处收成银白色细线。
                double face=-nx*.56-ny*.8285;
                double slant=x*.0045+y*.0031;
                double window=.49+.30*Math.Cos(slant-.56)+.21*Math.Cos(x*.0126-y*.0082+.27);
                double horizon=.5+.5*Math.Cos(x*.0088+y*.0039-1.76);
                double c=Sat(Math.Abs(nx*ny)*2);
                corner=c;
                double front=Peak((face-.965)*7.4);
                double back=Peak((face+.982)*11);
                double stripe=Peak((face-.48)*17)+.82*Peak((face+.62)*19);
                spark=Sat((front+back*.89+stripe*.61)*c+.72*window*window*(.42+.58*Math.Abs(ny)));
                mirror=Sat(.045+.52*front+.24*back+.43*window*Math.Max(0,face)+
                    .31*(1-horizon)*Math.Max(0,-face)+.61*spark);
                shade=Sat(.19+.51*(1-mirror)+.19*horizon);
                caustic=Sat(.07+.45*back+.18*window+.35*spark);
                prism=(nx-ny)*c;
            }
        }

        private readonly struct Profile
        {
            internal readonly double ray,outer,contrast,bend,focus,prism,edge;
            internal Profile(double depth,double band,double scale,double displacement,double corner)
            {
                double t=Sat(depth/band),turn=1-t;
                // 抛光弧面法线在贴近边缘时迅速旋转，转入平面后偏移连续归零。
                double slope=turn*turn*(1+1.05*t);
                ray=displacement*slope*(1+.12*corner);
                double aa=Math.Max(.82,.94/scale);
                outer=Peak((depth-.50)*2.08/aa);
                contrast=Peak((depth-1.20)*2.7/aa)*turn;
                bend=Sat(turn*turn*(.44+4.9*t));
                focus=Peak((t-.49-.06*corner)*10.4)*turn;
                prism=Peak((depth-1.66)*2.33)-Peak((depth-.91)*2.52);
                edge=Sat(depth*scale+.52)*Sat((band-depth)*scale);
            }
        }

        // 无底片时只包含数学光照、几何和颜色，没有用户图像。
        // 屏幕位置影响高光，必须包含在键里。隐私切换与关闭窗口时主动释放。
        [ThreadStatic] private static EdgeCache plainEdges;
        internal static void ClearEdges()=>plainEdges=null;
        private static double EdgeScale(Rect r,double scale)=>Math.Min(Math.Min(scale,2),
            Math.Min(3072/Math.Max(r.Width,r.Height),Math.Sqrt(1350000/(r.Width*r.Height))));

        internal static void PreparePanelEdge(Rect area,double scale,Color tint,GlassField field)
        {
            if(field!=null && !Desk.Dark && Math.Min(area.Width,area.Height)>=16)
                Rasterize(area,GlassArt.Corner(area),EdgeScale(area,scale),tint,false,field,false);
        }

        private static ImageSource Rasterize(Rect rect, double radius, double scale, Color tint,
            bool dark, GlassField field, bool crystal)
        {
            var key=(rect,radius,scale,tint,dark,crystal);
            var edges=field?.Edges??(plainEdges??=new EdgeCache(3*1024*1024,192));
            if(edges.TryEdge(key,out var cached))return cached;
            var image=CreateEdge(rect,radius,scale,tint,dark,field,crystal,out int bytes);
            edges.KeepEdge(key,image,bytes);
            return image;
        }
        private static ImageSource CreateEdge(Rect rect,double radius,double scale,Color tint,
            bool dark,GlassField field,bool crystal,out int bytes)
        {
            int w = Math.Max(1,(int)Math.Round(rect.Width*scale));
            int h = Math.Max(1,(int)Math.Round(rect.Height*scale));
            double pixel = 1/scale, shortSide = Math.Min(w,h)*pixel;
            double band = Math.Min(4.1,1.82+shortSide*.016);
            double curvature = Math.Min(radius*scale,.5*Math.Min(w,h));
            double cx = w*.5, cy = h*.5;
            int depthCount = Math.Min(Math.Min(w, h) / 2, (int)Math.Ceiling(band * scale));
            int inset = (int)Math.Ceiling(Math.Max(curvature, depthCount));
            using var pixels = new EdgeTexture(w,h,inset,depthCount);
            double displacement=Math.Min(32,shortSide*.18);
            double strength=(.45+.55*Sat((shortSide-14)/69))*(dark?1:1.08);
            double u0=rect.Left+pixel*.5,v0=rect.Top+pixel*.5;
            void Pixel(int x,int y,double nx,double ny,in Light light,in Profile p)
            {
                double red=0,green=0,blue=0;
                double through=field==null?0:p.bend*(.98+.14*light.corner);
                if(through>.005)
                {
                    double u=u0+x*pixel+(cx-x-.5)*pixel*(1-1/GlassField.Magnification)-nx*p.ray;
                    double v=v0+y*pixel+(cy-y-.5)*pixel*(1-1/GlassField.Magnification)-ny*p.ray;
                    field.Sample(u,v,out blue,out green,out red);
                    // 色散只在有折射的薄边分离采样，中央与图标文字完全不拆色。
                    double shift=Math.Min(1.05,p.ray*.055);
                    if(shift>.12 && through>.2)
                    {
                        field.Sample(u+nx*shift,v+ny*shift,out blue,out _,out _);
                        field.Sample(u-nx*shift,v-ny*shift,out _,out _,out red);
                    }
                }
                else through=0;
                double mirror=p.outer*(.026+.40*light.mirror)+p.focus*(.07+.47*light.caustic+.51*light.spark);
                double silver=p.outer*(1-light.mirror)*(dark?.11:.065);
                double shade=(p.outer*.04+p.contrast*(dark?.27:.21))*light.shade;
                double caustic=p.focus*(.09+.25*light.caustic)*(crystal?.71:.43);
                double reflected=mirror+silver+shade+caustic;
                through*=1-.83*Sat(reflected);
                double power=through+reflected;
                if(power<=.001)return;
                double split=7*p.prism*light.prism*light.spark;
                double white=255*mirror;
                double alpha=p.edge*Sat(strength*power);
                pixels.Set(x,y,
                    Byte((white+blue*through+230*silver+55*shade+tint.B*caustic)/power+split),
                    Byte((white+green*through+209*silver+29*shade+tint.G*caustic)/power),
                    Byte((white+red*through+191*silver+16*shade+tint.R*caustic)/power-split),
                    Byte(255*alpha));
            }
            // 胶囊按钮只有一对直边，也能复用同一组剖面。
            bool across = w > 2 * inset && depthCount > 0;
            bool down = h > 2 * inset && depthCount > 0;
            if (across || down)
            {
                var profile=new Profile[depthCount];
                for(int i=0;i<depthCount;i++)profile[i]=new Profile((i+.5)*pixel,band,scale,displacement,0);
                for(int x=inset;x<w-inset;x++)
                {
                    double u=u0+x*pixel;
                    var top=new Light(u,rect.Top,0,-1);
                    var bottom=new Light(u,rect.Bottom,0,1);
                    for(int i=0;i<depthCount;i++)
                    {
                        Pixel(x,i,0,-1,top,profile[i]);
                        Pixel(x,h-1-i,0,1,bottom,profile[i]);
                    }
                }
                for(int y=inset;y<h-inset;y++)
                {
                    double v=v0+y*pixel;
                    var left=new Light(rect.Left,v,-1,0);
                    var right=new Light(rect.Right,v,1,0);
                    for(int i=0;i<depthCount;i++)
                    {
                        Pixel(i,y,-1,0,left,profile[i]);
                        Pixel(w-1-i,y,1,0,right,profile[i]);
                    }
                }
            }
            // 四个圆角和特别小的控件使用精确距离场，法线在弧线上连续旋转。
            for(int y=0;y<h;y++)
            {
                if(down && y==inset)y=h-inset;
                double qy=Math.Abs(y+.5-cy)-cy+curvature,dy=Math.Max(0,qy);
                for(int x=0;x<w;x++)
                {
                    if(across && x==inset)x=w-inset;
                    double qx=Math.Abs(x+.5-cx)-cx+curvature,dx=Math.Max(0,qx);
                    double norm=Math.Sqrt(dx*dx+dy*dy);
                    double dist=curvature-norm-Math.Min(0,Math.Max(qx,qy));
                    double depth=dist*pixel;
                    if(dist<-.5 || depth>=band)continue;
                    double nx=(x<cx?-1:1)*(norm>.001?dx/norm:qx>qy?1:0);
                    double ny=(y<cy?-1:1)*(norm>.001?dy/norm:qx>qy?0:1);
                    var lamp=new Light(u0+x*pixel,v0+y*pixel,nx,ny);
                    var p=new Profile(depth,band,scale,displacement,lamp.corner);
                    Pixel(x,y,nx,ny,lamp,p);
                }
            }
            bytes=pixels.ByteCount;
            return pixels.Freeze();
        }
    }
}
