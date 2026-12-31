using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    // This is in-app glass. The texture behind the pane is a diffused copy
    // of the app's own artwork. It never samples a desktop or another window.
    internal sealed class Frost
    {
        private readonly struct Swatch
        {
            internal readonly double Hue,Sat,Light;
            internal Swatch(double r,double g,double b)
            {
                double hi=Math.Max(r,Math.Max(g,b)),lo=Math.Min(r,Math.Min(g,b)),span=hi-lo;
                Light=(hi+lo)*.5;
                Sat=span==0 ? 0 : span/(1-Math.Abs(2*Light-1));
                double h=span==0 ? 0 : hi==r?(g-b)/span:hi==g?2+(b-r)/span:4+(r-g)/span;
                Hue=(h*60+360)%360;
            }
        }
        internal readonly double Hue,Sat;
        internal readonly Color? IconColor;
        private readonly bool hasPigment;
        internal readonly bool FollowIcon,Compact;
        private readonly bool multicolor;
        private readonly double darkShare, lightShare;
        private Brush darkDye, lightDye, darkRay, lightRay;
        private static readonly Brush Shadow = Surround(Colors.Black, 76);
        private static readonly Brush Daylight = Surround(Colors.White, 153);
        private static readonly Brush Lift = Surround(Colors.White, 42);
        private static readonly Brush Moon = Surround(Color.FromRgb(229,240,255), 112);
        private static readonly Brush Slate = Surround(Color.FromRgb(18,38,70), 91);
        internal Brush IconLight(bool dark)=>!FollowIcon || hasPigment ? null :
            dark && darkShare>.60 ? Moon : !dark && lightShare>.60 ? Slate : null;
        private readonly double[] blur;
        private const int N=24;
        private readonly double brightness;
        private static double Clip(double x)=>x<=0?0:x>=1?1:x;
        private static byte Channel(double n)=>(byte)(.5+255*Clip(n));
        private static double Tone(double t)
        {
            t-=Math.Floor(t);
            return Clip(Math.Min(6*t,4-6*t));
        }
        internal static Color Paint(double h,double s,double l,byte alpha=255)
        {
            double a=s*Math.Min(l,1-l);
            return Color.FromArgb(alpha,Channel(l+a*(2*Tone(h/360+1d/3)-1)),
                Channel(l+a*(2*Tone(h/360)-1)), Channel(l+a*(2*Tone(h/360-1d/3)-1)));
        }
        // 在现有图标样本上分组，取占比高、有识别度的一组。返回组内真实像素，
        // 避免把多色标志平均成灰褐色。单色图标没有彩色候选时仍然使用原来的黑、白或灰。
        internal static Color? DominantColor(byte[] bgra)
        {
            int Bucket(int i)=>(bgra[i]>>5) | ((bgra[i+1]>>5)<<3) | ((bgra[i+2]>>5)<<6);
            var weights=new int[512];
            int best=-1;
            for(int i=0;i<bgra.Length;i+=4)
            {
                int a=bgra[i+3];
                if(a<96)continue;
                int r=bgra[i+2],g=bgra[i+1],b=bgra[i];
                int range=Math.Max(r,Math.Max(g,b))-Math.Min(r,Math.Min(g,b));
                int bin=Bucket(i);
                weights[bin]+=a*(1+range*range/1024);
                if(best<0 || weights[bin]>weights[best])best=bin;
            }
            if(best<0)return null;
            int choice=-1;
            for(int i=0;i<bgra.Length;i+=4)
            {
                if(bgra[i+3]<96 || Bucket(i)!=best)continue;
                if(choice<0 || bgra[i+3]>bgra[choice+3])choice=i;
                if(bgra[i+3]==255)break;
            }
            return Color.FromRgb(bgra[choice+2],bgra[choice+1],bgra[choice]);
        }
        internal static double Luminance(Color c)=>.2126*c.ScR+.7152*c.ScG+.0722*c.ScB;
        // 黑字、白字与底色的对比度在相对亮度约 0.179 时相等。
        internal static bool DarkInk(Color c)=>Luminance(c)>.179;
        internal static Color TileFill(Color target,bool dark,MapFinish finish)
        {
            double solid=finish.Solid*.01, boost=finish.Vibrance*.01;
            // 不透明度只增补底色。浓度拉满直接使用目标颜色，不统一改写图标的色相或明度。
            double dye=.56*boost*(1-solid);
            double cover=solid+dye;
            if(cover==0)return Colors.Transparent;
            double chroma=(solid*(.38*finish.Tint*.01+.62*boost)+dye)/cover;
            var neutral=dark?Color.FromRgb(56,56,56):Color.FromRgb(230,230,230);
            return Glass.Blend(neutral,target,chroma,Channel(cover));
        }
        internal Frost(ImageSource image, Color fallback, bool followIcon = false,bool compact=false)
        {
            FollowIcon = followIcon;
            Compact = compact;
            double covered = 0, nearBlack = 0, nearWhite = 0;
            var offsets = followIcon ? new double[24] : null;
            var baseTone=new Swatch(fallback.R/255d,fallback.G/255d,fallback.B/255d);
            double[] energy=new double[24],saturation=new double[24],value=new double[24];
            int samples=0;
            if(image is BitmapSource bitmap)
            {
                try
                {
                    if(!compact)blur=new double[N*N*3];
                    int extent=compact && !followIcon?10:N;
                    var scaled=new TransformedBitmap(bitmap,new ScaleTransform((double)extent/bitmap.PixelWidth,(double)extent/bitmap.PixelHeight));
                    var small=new FormatConvertedBitmap(scaled,PixelFormats.Bgra32,null,0);
                    int width=small.PixelWidth,height=small.PixelHeight;
                    var pixels=new byte[width*height*4];
                    small.CopyPixels(pixels,width*4,0);
                    if(followIcon)IconColor=DominantColor(pixels);
                    for(int y=0;y<extent;y++)for(int x=0;x<extent;x++)
                    {
                        int i=(Math.Min(y,height-1)*width+Math.Min(x,width-1))*4,j=(y*N+x)*3;
                        double a=pixels[i+3]/255d;
                        double r=pixels[i+2]/255d,g=pixels[i+1]/255d,b=pixels[i]/255d;
                        var sample=new Swatch(r,g,b);
                        int bin=(int)((sample.Hue+7.5)/15)%24;
                        double weight=a*sample.Sat*sample.Sat*Math.Max(0,1-Math.Abs(2*sample.Light-1));
                        if(a>.18)samples++;
                        if (followIcon)
                        {
                            if (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) < .075) weight = 0;
                            covered += a;
                            double luma = .213*r + .715*g + .072*b;
                            if (luma < .25) nearBlack += a;
                            if (luma > .79) nearWhite += a;
                            offsets[bin] += weight * ((sample.Hue - bin*15 + 540) % 360 - 180);
                        }
                        energy[bin]+=weight;
                        saturation[bin]+=weight*sample.Sat;
                        value[bin]+=weight*sample.Light;
                        if(blur!=null)
                        {
                            blur[j]=(r-.44)*a;
                            blur[j+1]=(g-.44)*a;
                            blur[j+2]=(b-.44)*a;
                        }
                    }
                    if (!followIcon && blur!=null) Gaussian(blur,3.35);
                }
                catch(Exception ex) when(ex is ArgumentException||ex is InvalidOperationException||ex is NotSupportedException)
                { samples=0; }
            }
            if (covered > 0)
            {
                darkShare = nearBlack / covered;
                lightShare = nearWhite / covered;
            }
            int best=0;
            double peak=0;
            for(int i=0;i<24;i++)
            {
                double n=energy[i]+.36*(energy[(i+23)%24]+energy[(i+1)%24]);
                if(n>peak){peak=n;best=i;}
            }
            if(peak>Math.Max(.08,samples*.007) && energy[best]>.0001)
            {
                hasPigment=true;
                double sideL=energy[(best+23)%24],sideR=energy[(best+1)%24];
                if (followIcon)
                {
                    double moment = offsets[best] + .36 * (offsets[(best+23)%24] + offsets[(best+1)%24] + 15*(sideR-sideL));
                    Hue = (360 + best*15 + moment/peak) % 360;
                    double other = 0, all = 0;
                    for (int i = 0; i < energy.Length; i++)
                    {
                        int distance = Math.Abs(i - best);
                        if (Math.Min(distance, 24 - distance) >= 3) other += energy[i];
                        all += energy[i];
                    }
                    multicolor = !compact && other > all * .18;
                    if (multicolor) Gaussian(blur, 3.5);
                }
                else Hue = (360 + best*15 + 9*(sideR-sideL)/(sideR+sideL+energy[best])) % 360;
                double ceiling=(Hue>253 && Hue<310)?.66:Hue<45?.73:.81;
                Sat=Math.Min(ceiling,Math.Max(.34,.13+saturation[best]/energy[best]*.76));
                brightness=value[best]/energy[best];
            }
            else
            {
                Hue=baseTone.Sat>.08?baseTone.Hue:219;
                Sat = samples > 0 ? (followIcon ? 0 : .17) : Math.Max(.43, baseTone.Sat);
                brightness=.42;
            }
            if(followIcon && !multicolor)blur=null;
        }
        internal Brush Pigment(bool dark)
        {
            if (!hasPigment && !FollowIcon) return null;
            var cached = dark ? darkDye : lightDye;
            if (cached != null) return cached;
            if (FollowIcon)
            {
                var pane = AppGlass(dark);
                if (dark) darkDye = pane; else lightDye = pane;
                return pane;
            }
            // 两个主色锚点保持原有透光率，色相的变化限制在远离文字的边角。
            double saturation = Math.Min(.995, Sat * 1.48);
            double level = dark ? (Hue >= 44 && Hue <= 182 ? .282 : .381) : .471;
            var first = Paint(Hue - 4, saturation, level + .025, dark ? (byte)50 : (byte)38);
            var last = Paint(Hue, saturation, level, dark ? (byte)67 : (byte)49);
            var dye = new LinearGradientBrush(first, last, new Point(.14, -.03), new Point(.79, 1.04));
            dye.Freeze();
            if (dark) darkDye = dye; else lightDye = dye;
            return dye;
        }

        internal Brush Ray(bool dark)
        {
            if (!hasPigment) return null;
            var cached = dark ? darkRay : lightRay;
            if (cached != null) return cached;
            var point = new Point(.84, 1.12);
            double level = dark && Hue >= 44 && Hue <= 182 ? .44 : .54;
            double rayHue = FollowIcon ? Hue : Hue + (dark ? 14 : -13);
            var color = IconColor ?? Paint(rayHue, Math.Min(.99, Sat * 1.36), level);
            color.A=(byte)(multicolor ? 15 : dark ? 51 : 42);
            var ray = new RadialGradientBrush(color, Color.FromArgb(0, color.R, color.G, color.B))
            {
                Center = point, GradientOrigin = point, RadiusX = .83, RadiusY = .42
            };
            ray.Freeze();
            if (dark) darkRay = ray; else lightRay = ray;
            return ray;
        }

        internal Brush Contrast(bool dark) => !hasPigment ? null : !dark ? Daylight : brightness < .27 ? Lift : Shadow;

        private Brush AppGlass(bool dark)
        {
            Point start = new Point(.19, -.02), end = new Point(.63, 1.04);
            const double axis = .34;
            var tone=IconColor ?? (dark?Color.FromRgb(220,231,250):Color.FromRgb(42,55,78));
            Color Dye(double t)
            {
                var ink=tone;
                ink.A=(byte)(dark ? 40+t*31 : 28+t*28);
                return ink;
            }
            if (!multicolor)
            {
                if(!dark)
                {
                    // 图标的原色不参与透明度变化。仅把底板上的染色向外缘柔和收淡。
                    var center=new Point(.5,.37);
                    var tint=new RadialGradientBrush{Center=center,GradientOrigin=center,RadiusX=.64,RadiusY=.76};
                    Color At(byte alpha)=>Color.FromArgb(alpha,tone.R,tone.G,tone.B);
                    tint.GradientStops.Add(new GradientStop(At(22),0));
                    tint.GradientStops.Add(new GradientStop(At(47),.47));
                    tint.GradientStops.Add(new GradientStop(At(18),.85));
                    tint.GradientStops.Add(new GradientStop(At(6),1));
                    tint.Freeze();
                    return tint;
                }
                var pane = new LinearGradientBrush(Dye(0), Dye(1), start, end);
                pane.GradientStops.Add(new GradientStop(Dye(axis), axis));
                pane.Freeze();
                return pane;
            }

            var field = new double[N*N*3];
            for (int k = 0; k < N*N; k++)
            {
                int i = k * 3;
                // 多色图标在玻璃档保留各区域的原色方向，满档只使用主色。
                var local=Color.FromRgb(Channel(.44+blur[i]),Channel(.44+blur[i+1]),Channel(.44+blur[i+2]));
                double range=Math.Max(local.R,Math.Max(local.G,local.B))-Math.Min(local.R,Math.Min(local.G,local.B));
                var sample=Glass.Blend(tone,local,range/(range+17),255);
                field[i] = sample.B;
                field[i+1] = sample.G;
                field[i+2] = sample.R;
            }
            Gaussian(field, 3.1);
            var pixels = new byte[N*N*4];
            for (int k = 0; k < N*N; k++)
            {
                for (int ch = 0; ch < 3; ch++) pixels[k*4+ch] = (byte)Math.Round(field[k*3+ch]);
                double x=(k%N+.5)/N,y=(k/N+.5)/N;
                double edge=Math.Min(Math.Min(x,1-x),Math.Min(y,1-y));
                double fade=Clip(edge/.24);
                pixels[k*4+3] = (byte)(dark ? 46 + 27 * (k/N) / (N-1) :
                    (36+23*y)*(.22+.78*fade*fade*(3-2*fade)));
            }
            var image = BitmapSource.Create(N, N, 96, 96, PixelFormats.Bgra32, null, pixels, N*4);
            image.Freeze();
            var glass = new ImageBrush(image) { Stretch = Stretch.Fill };
            glass.Freeze();
            return glass;
        }

        private static Brush Surround(Color color, byte alpha)
        {
            Color At(byte a) => Color.FromArgb(a, color.R, color.G, color.B);
            var brush = new RadialGradientBrush(At(alpha), At(0));
            brush.GradientStops.Add(new GradientStop(At((byte)(alpha * .67)), .43));
            brush.GradientStops.Add(new GradientStop(At((byte)(alpha * .18)), .75));
            brush.Freeze();
            return brush;
        }

        private static void Gaussian(double[] field,double sigma)
        {
            var other=new double[field.Length];
            var kernel=new double[21];
            double total=0;
            for(int j=-10;j<=10;j++){kernel[j+10]=Math.Exp(-(j*j)/(2*sigma*sigma));total+=kernel[j+10];}
            for(int pass=0;pass<2;pass++)
            {
                var source=pass==0?field:other;var destination=pass==0?other:field;
                for(int y=0;y<N;y++)for(int x=0;x<N;x++)
                {
                    double r=0,g=0,b=0;
                    int origin=pass==0?y*N*3:x*3;
                    int shift=pass==0?x:y,step=pass==0?3:N*3;
                    for(int j=-10;j<=10;j++)
                    {
                        int at=origin+Math.Clamp(shift+j,0,N-1)*step;
                        double weight=kernel[j+10];
                        r+=source[at]*weight;
                        g+=source[at+1]*weight;
                        b+=source[at+2]*weight;
                    }
                    int index=(y*N+x)*3;
                    destination[index]=r/total;
                    destination[index+1]=g/total;
                    destination[index+2]=b/total;
                }
            }
        }
        private BitmapSource cache;
        private bool night;
        private int oldW,oldH;
        internal BitmapSource Surface(double width,double height,bool dark)
        {
            double scale=Math.Min(1,310/Math.Max(width,height));
            int w=Math.Max(28,(int)Math.Round(width*scale)),h=Math.Max(28,(int)Math.Round(height*scale));
            if(cache!=null && oldW==w && oldH==h && night==dark)return cache;
            var bits=new byte[w*h*4];
            double hue=Hue;
            double hueLight=hue>=205&&hue<307?.453:hue>=27 && hue<68?.43:hue>102&&hue<195?.38:.423;
            // 黄绿色和青色图标的明度较高，为白字保留稳定的局部对比度。
            if(hue>=43 && hue<=102)hueLight=.33;
            double l=Clip(hueLight+Math.Min(.034,Math.Max(-.028,(brightness-.44)*.16))-(dark?.055:0));
            var pale=Paint(hue-2,Sat*.94,Clip(l+.123));
            var center=Paint(hue,Sat,Clip(l+.007));
            var low=Paint(hue+4,Math.Min(.9,Sat+.035),Clip(l-.092));
            uint rng=0x369DEA27;
            for(int y=0;y<h;y++)
            {
                double v=(y+.5)/h;
                for(int x=0;x<w;x++)
                {
                    double u=(x+.5)/w;
                    double edge=Math.Min(Math.Min(x+.5,w-x-.5),Math.Min(y+.5,h-y-.5));
                    double fall=Clip(1-edge/(Math.Min(w,h)*.14+1));
                    double bend=fall*fall;
                    // Refract the defocused colour field only, never the type.
                    double xx=Clip(u+(u-.5)*bend*.35),yy=Clip(v+(v-.5)*bend*.35);
                    double fx=xx*23,fy=yy*23;int ix=Math.Min(22,(int)fx),iy=Math.Min(22,(int)fy);
                    double ax=fx-ix,ay=fy-iy;
                    int at=(iy*N+ix)*3;
                    double dr=Blurred(at,ax,ay),dg=Blurred(at+1,ax,ay),db=Blurred(at+2,ax,ay);
                    double mean=.24*dr+.59*dg+.17*db;
                    double t=Clip(.13*xx+.87*yy-.07);
                    double a=Clip(1-t*1.82),b=Clip((t-.55)/.45),c=1-a-b;
                    double sheen=1.0/(1.0+9*(u*u+v*v));
                    double diagonal=Math.Max(0,1-Math.Abs((v+.5*u)-.31)*3.8);
                    rng=1664525*rng+1013904223;
                    double noise=((rng>>24)/255d-.5)*.017;
                    double light=mean*.066+sheen*.058+.019*diagonal*diagonal+noise+.020*bend;
                    double r=(pale.R*a+center.R*c+low.R*b)/255+light+(dr-mean)*.176;
                    double g=(pale.G*a+center.G*c+low.G*b)/255+light+(dg-mean)*.176;
                    double bl=(pale.B*a+center.B*c+low.B*b)/255+light+(db-mean)*.176;
                    int i=(y*w+x)*4;
                    bits[i]=Channel(bl);bits[i+1]=Channel(g);bits[i+2]=Channel(r);
                    bits[i+3]=(byte)((dark?197:189)+21*Clip(t)+9*bend);
                }
            }
            var image=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bits,w*4);
            image.Freeze();
            oldW=w;oldH=h;night=dark;
            cache=image;
            return cache;
        }
        private double Blurred(int pos,double x,double y)
        {
            if(blur==null)return 0;
            int below=pos+N*3;
            return (1-y)*(blur[pos]*(1-x)+blur[pos+3]*x)+y*(blur[below]*(1-x)+blur[below+3]*x);
        }
    }
}

