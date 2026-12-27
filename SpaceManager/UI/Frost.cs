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
                    int extent=compact?10:N;
                    var scaled=new TransformedBitmap(bitmap,new ScaleTransform((double)extent/bitmap.PixelWidth,(double)extent/bitmap.PixelHeight));
                    var small=new FormatConvertedBitmap(scaled,PixelFormats.Bgra32,null,0);
                    int width=small.PixelWidth,height=small.PixelHeight;
                    var pixels=new byte[width*height*4];
                    small.CopyPixels(pixels,width*4,0);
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
            var color = Paint(rayHue, Math.Min(.99, Sat * 1.36), level, (byte)(multicolor ? 15 : dark ? 51 : 42));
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
            if (!hasPigment)
            {
                bool separate = dark ? darkShare > .58 : lightShare > .58;
                Color Neutral(byte a) => dark ? Color.FromArgb(a, 220, 231, 250) : Color.FromArgb(a, 42, 55, 78);
                var pane = new LinearGradientBrush(Neutral(separate ? (byte)41 : (byte)6), Neutral(14), start, end);
                pane.GradientStops.Add(new GradientStop(Neutral(separate ? (byte)63 : (byte)10), axis));
                pane.GradientStops.Add(new GradientStop(Neutral(separate ? (byte)28 : (byte)11), .66));
                pane.Freeze();
                return pane;
            }

            double chroma = Math.Min(.99, Sat * 1.43);
            Color Dye(double hue, double t)
            {
                double light = dark ? (hue >= 44 && hue <= 182 ? .286 : .38) : .467;
                double glint = Clip(1 - Math.Abs(axis - t) * 2.55);
                light += dark ? .024 * (1 - t) + (darkShare > .68 ? .08 : .012) * glint : .043 * glint;
                return Paint(hue, chroma, light, (byte)(dark ? 40 + t * 31 : 28 + t * 28));
            }
            if (!multicolor)
            {
                var pane = new LinearGradientBrush(Dye(Hue, 0), Dye(Hue, 1), start, end);
                pane.GradientStops.Add(new GradientStop(Dye(Hue, axis), axis));
                pane.Freeze();
                return pane;
            }

            var field = new double[N*N*3];
            for (int k = 0; k < N*N; k++)
            {
                int i = k * 3;
                var spot = new Swatch(Clip(.44 + blur[i]), Clip(.44 + blur[i+1]), Clip(.44 + blur[i+2]));
                double strength = spot.Sat * (1 - Math.Abs(2 * spot.Light - 1));
                double t = (.2 * (k % N) + .8 * (k / N) + .5) / N;
                var baseColor = Dye(Hue, t);
                var sample = Glass.Blend(baseColor, Dye(spot.Hue, t), .95 * strength / (.074 + strength), 255);
                field[i] = sample.B;
                field[i+1] = sample.G;
                field[i+2] = sample.R;
            }
            Gaussian(field, 3.1);
            var pixels = new byte[N*N*4];
            for (int k = 0; k < N*N; k++)
            {
                for (int ch = 0; ch < 3; ch++) pixels[k*4+ch] = (byte)Math.Round(field[k*3+ch]);
                pixels[k*4+3] = (byte)(dark ? 46 + 27 * (k/N) / (N-1) : 36 + 23 * (k/N) / (N-1));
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
                for(int y=0;y<N;y++)for(int x=0;x<N;x++)for(int ch=0;ch<3;ch++)
                {
                    double sum=0;
                    for(int j=-10;j<=10;j++)
                    {
                        int sx=pass==0?Math.Max(0,Math.Min(23,x+j)):x;
                        int sy=pass==1?Math.Max(0,Math.Min(23,y+j)):y;
                        sum+=source[(sy*N+sx)*3+ch]*kernel[j+10];
                    }
                    destination[(y*N+x)*3+ch]=sum/total;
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
            oldW=w;oldH=h;night=dark;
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

