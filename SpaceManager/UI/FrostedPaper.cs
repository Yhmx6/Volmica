using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace SpaceManager
{
    // 将同一幅底画做成清透与磨砂两张固定光照图。滑动强度只改变二者的混合比例。
    // 纹理与文字分层，滚动时不实时模糊视觉树，也不读取系统壁纸或窗口外画面。
    internal static class FrostedPaper
    {
        private const int Width=880, Height=550;
        private static readonly Rect Sheet=new Rect(0,0,Width,Height);
        private static readonly Lazy<Surfaces> Day=new Lazy<Surfaces>(()=>new Surfaces(false));
        private static readonly Lazy<Surfaces> Night=new Lazy<Surfaces>(()=>new Surfaces(true));
        internal static readonly Brush Grain=MakeGrain();
        // 只预读内置位图。位图及颗粒纹理均已冻结，分级画刷仍由 UI 线程创建和复用。
        internal static void Prepare(bool dark)=>_=(dark?Night:Day).Value;
        internal static Brush Get(bool dark)=>At(dark,58);
        internal static Brush At(bool dark,int level)=>(dark?Night:Day).Value.At(level);

        private sealed class Surfaces
        {
            private readonly bool night;
            private BitmapSource clear, diffuse;
            private readonly Brush[] steps=new Brush[101];
            internal Surfaces(bool dark)
            {
                // 内嵌图由下方原算法生成，尺寸及每个 Pbgra32 像素与原图相同。
                // 无缓存的开发构建仍可使用原路径。只加载当前明暗组合。
                string name=dark?"PaperNight":"PaperDay";
                night=dark;
                clear=Load(name+"-clear");
                diffuse=Load(name+"-diffuse");
            }
            private static BitmapSource Load(string name)
            {
                try
                {
                    using var stream=typeof(FrostedPaper).Assembly.GetManifestResourceStream("SpaceManager."+name+".png");
                    if(stream==null)return null;
                    // OnLoad 结束后释放流。跨线程的画刷不再引用原线程拥有的 BitmapFrame 解码器。
                    var image=new BitmapImage();
                    image.BeginInit();
                    image.StreamSource=stream;
                    image.CacheOption=BitmapCacheOption.OnLoad;
                    image.CreateOptions=BitmapCreateOptions.PreservePixelFormat;
                    image.EndInit();
                    if(image.PixelWidth!=Width || image.PixelHeight!=Height)return null;
                    image.Freeze();
                    var source=new FormatConvertedBitmap(image,PixelFormats.Pbgra32,null,0);
                    source.Freeze();
                    return source;
                }
                catch(Exception ex) when(ex is System.IO.IOException or FormatException or NotSupportedException or
                    ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
                {
                    return null;
                }
            }
            internal Brush At(int level)
            {
                level=Math.Max(0,Math.Min(100,level));
                if(steps[level]!=null)return steps[level];
                // 无资源或解码失败时，原始绘图及模糊操作仍在 UI 线程执行。
                clear??=Artwork(night);
                diffuse??=Defocus(clear,44);
                var layers=new DrawingGroup();
                using(var dc=layers.Open())
                {
                    if(level!=100)dc.DrawImage(clear,Sheet);
                    if(level!=0)
                    {
                        dc.PushOpacity(level*level*.0001);
                        dc.DrawImage(diffuse,Sheet);
                        dc.Pop();
                    }
                }
                var paper=new DrawingBrush(layers){Stretch=Stretch.Fill};
                paper.Freeze();
                return steps[level]=paper;
            }
        }

        private static Brush MakeGrain()
        {
            const int side=160;
            var data=new byte[side*side*4];
            var random=new Random(911);
            for(int i=0;i<data.Length;i+=4)
            {
                byte v=(byte)(random.Next(2)*255);
                data[i]=data[i+1]=data[i+2]=v;
                data[i+3]=(byte)(random.Next(3)+random.Next(2));
            }
            var texture=BitmapSource.Create(side,side,96,96,PixelFormats.Bgra32,null,data,side*4);
            texture.Freeze();
            var brush=new ImageBrush(texture){TileMode=TileMode.Tile,ViewportUnits=BrushMappingMode.Absolute,
                Viewport=new Rect(0,0,side,side)};
            brush.Freeze();
            return brush;
        }

        private static BitmapSource Defocus(BitmapSource art,double radius)
        {
            var drawing=new DrawingVisual();
            using(var dc=drawing.RenderOpen())
            {
                var extend=new ImageBrush(art){Viewport=Sheet,ViewportUnits=BrushMappingMode.Absolute,TileMode=TileMode.FlipXY};
                var padded=Sheet;
                padded.Inflate(radius+2,radius+2);
                dc.DrawRectangle(extend,null,padded);
            }
            var surface=new ContainerVisual{Effect=new BlurEffect{
                KernelType=KernelType.Gaussian,Radius=radius,RenderingBias=RenderingBias.Quality}};
            surface.Children.Add(drawing);
            var image=new RenderTargetBitmap(Width,Height,96,96,PixelFormats.Pbgra32);
            image.Render(surface);
            image.Freeze();
            return image;
        }

        // 连续的曲面光场。宽阔明暗顺着弧面变化，靠近折面才聚成窄亮带，避免直线横穿文字。
        private static BitmapSource Artwork(bool dark)
        {
            var pixels=new byte[Width*Height*4];
            static double Pool(double d)=>1/(1+d*d);
            static double Unit(double v)=>v>1?1:v<0?0:v;
            static byte Channel(double x)=>x<0?(byte)0:x>=255?(byte)255:(byte)(x+.5);
            for(int i=0;i<Width;i++)
            {
                double x=(i+.5)/Width;
                double a=.335+.164*Math.Sin(x*6.12-1.70)-.48*(x-.48);
                double b=.602+.116*Math.Sin(7.32*(x-.455))-.52*(x-.52);
                double c=.935+.119*Math.Cos(x*6.18+2.23)-.346*x;
                double peak=Pool((x-.17)*3.0);
                double bounce=Pool((x-.62)*5.5);
                double violet=Pool((x-.81)*3.8);
                double atm=Pool((x-.94)*3.9);
                double gleam=.26+.74*Pool((x-.68)*5.2);
                double glint=.19+.81*Pool((x-.18)*6.1);
                for(int j=0;j<Height;j++)
                {
                    double y=(j+.5)/Height;
                    double u=y-a,v=y-b,w=y-c;
                    double sky=peak*Pool((y-.24)*3.1);
                    double lilac=violet*Pool((y-.38)*2.1);
                    double blush=atm*Pool((y-.21)*3.4);
                    double sea=peak*Pool((y-.91)*2.8);
                    // 有界的透射和高光，与上一张、下一张面板没有依赖。
                    double roll=Pool((u+.035)*6.1)*(.46+bounce*.57);
                    double cold=Pool((v-.017)*9.6)*(.28+peak*.62);
                    double baseFold=Pool((w+.015)*8.0)*(.73+.26*violet);
                    double below=Unit(.5+u*286);
                    double arc=Pool(u*59)*(.22+.68*gleam)+Pool(u*285)*(.23+1.41*gleam);
                    double light=roll*.82+arc*.89-below*.92*Pool(u*10.2);
                    double blade=Pool(v*31)*.42+Pool(v*240)*(.20+glint*1.21);
                    double edge=blade+.5*Pool((v+.037)*8)-Unit(.5+v*265)*Pool((v-.02)*13.8)*.68;
                    double satin=Pool(w*256)*(.33+.76*bounce)+.62*Pool((w+.019)*15);
                    double bottom=satin-Unit(.5+w*312)*Pool(w*9.2)*.62;
                    double r,g,blue;
                    if(dark)
                    {
                        double noon=1-.32*y;
                        double fill=light*22+edge*24+bottom*17;
                        r=9+13*sky+19*lilac+24*blush+7*roll+10*baseFold+fill;
                        g=15+40*sky+8*lilac+9*blush+37*sea+21*cold+11*baseFold+fill*1.23;
                        blue=24+54*sky+32*lilac+22*blush+35*sea+34*cold+29*baseFold+fill*1.45;
                        r*=noon;g*=noon;blue*=noon;
                    }
                    else
                    {
                        double fill=light*23+edge*26+bottom*20;
                        r=226-43*sky-60*sea+4*roll+30*blush-14*lilac-23*cold+fill;
                        g=237-18*sky-10*sea-21*lilac-15*blush-5*cold-19*baseFold+fill*.74;
                        blue=246+6*sky-9*sea+7*lilac-38*blush+4*cold-7*baseFold+fill*.55;
                    }
                    int offset=(j*Width+i)*4;
                    pixels[offset]=Channel(blue);pixels[offset+1]=Channel(g);
                    pixels[offset+2]=Channel(r);pixels[offset+3]=255;
                }
            }
            var image=BitmapSource.Create(Width,Height,96,96,PixelFormats.Pbgra32,null,pixels,Width*4);
            image.Freeze();
            return image;
        }
    }
}
