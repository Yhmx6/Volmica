using System;
using System.Windows;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void GlassOpticsChecks()
        {
            Case("GL01 • 透光调节不改变底图，镀色层连续减弱",()=>
            {
                foreach(var preset in MapFinish.Backgrounds)
                foreach(int frost in new[]{0,58,100})
                {
                    var finish=new MapFinish{Mode=preset.Key,FrostLevel=frost};
                    double baseVeil=finish.Veil,prior=1.1;
                    for(int i=0;i<=100;i++)
                    {
                        finish.Transparency=i;
                        Require(finish.Veil==baseVeil && finish.Coating>=0 && finish.Coating<=1 && finish.Coating<prior);
                        prior=finish.Coating;
                    }
                    Require(finish.Coating==0);
                }
            });
            Case("GL02 • 照片明暗保护保持渐变次序，正常亮度不变",()=>
            {
                foreach(bool dark in new[]{true,false})
                {
                    double pivot=dark?0:255,previous=-1;
                    for(int channel=0;channel<256;channel++)
                    {
                        double k=Glass.Exposure(channel,dark);
                        double next=pivot+(channel-pivot)*k;
                        Require(next>=previous && k>=0 && k<=1);
                        Require(dark?next<=105:next>=154);
                        if(Math.Abs(channel-pivot)<=60)Require(next==channel);
                        previous=next;
                    }
                }
            });
            Case("GL03 • 滚动时透镜跟随方块，光轴对应原背景坐标",()=>
            {
                var o=new Point(-18,-97);
                var paper=new Size(1510,970);
                foreach(double z in new[]{GlassField.Magnification,GlassField.Shoulder})
                foreach(double scroll in new[]{0,37.6,302,1100.4,26712812.8})
                {
                    var r=new Rect(321,scroll+46.9,258.2,178.4);
                    var viewport=Glass.Project(r,o,paper,z);
                    var x=r.X+r.Width*.5;
                    var y=r.Y+r.Height*.5;
                    Require(Math.Abs((x-viewport.X)/z-(x-o.X))<.00001);
                    Require(Math.Abs((y-viewport.Y-z*scroll)/z-(y-scroll-o.Y))<.00001);
                    Require(viewport.Width>paper.Width && viewport.Height>paper.Height);
                }
            });
            Case("GL04 • 旧玻璃设置保持原值，新滑杆逐级可逆，满档保存后仍为实色",()=>
            {
                var old=MapFinish.Read("{\"Mode\":\"sky\",\"Transparency\":27,\"Tint\":81}");
                Require(old.Mode=="sky" && old.Transparency==27 && old.Tint==81 && old.Solid==0 && old.Vibrance==0);
                var f=new MapFinish();
                Require(f.OpacityPercent==50 && f.TintPercent==50 && f.Coating==1 && !f.Opaque);
                for(int i=0;i<=100;i++)
                {
                    f.OpacityPercent=i;
                    f.TintPercent=100-i;
                    var copy=MapFinish.Read(Info.Json(f));
                    Require(copy.OpacityPercent==i && copy.TintPercent==100-i && copy.Opaque==(i==100));
                    Require(copy.Transparency==Math.Max(0,100-2*i) && copy.Tint==Math.Min(100,2*(100-i)));
                }
                f.TintPercent=100;
                var saved=MapFinish.Read(Info.Json(f));
                Require(saved.Opaque && saved.TintPercent==100);
                Require(MapFinish.Read("{\"Mode\":\"sky\",\"Solid\":101}").Mode=="default");
                Require(MapFinish.Read("{\"Mode\":\"sky\",\"Tint\":25,\"Vibrance\":50}").Mode=="default");
            });
            Case("GL05 • 深浅模式实色方块不透底，浓度独立控制着色",()=>
            {
                var f=new MapFinish{OpacityPercent=100};
                foreach(bool dark in new[]{false,true})
                foreach(int hue in new[]{0,30,60,120,160,190,210,233,265,300,330})
                {
                    var source=Frost.Paint(hue,.45,.45);
                    int range=-1;
                    foreach(int tint in new[]{0,25,50,75,100})
                    {
                        f.TintPercent=tint;
                        var c=Frost.TileFill(source,dark,f);
                        int span=Math.Max(c.R,Math.Max(c.G,c.B))-Math.Min(c.R,Math.Min(c.G,c.B));
                        Require(c.A==255 && span>range,$"dark={dark}, hue={hue}, tint={tint}, color={c}, previous={range}");
                        range=span;
                    }
                    Require(Frost.TileFill(source,dark,f)==source,$"dark={dark}, hue={hue}, icon color changed");
                }
            });
            Case("GL06 • 图标主色来自可见像素，单色不偏蓝，多色不串色",()=>
            {
                var teal=System.Windows.Media.Color.FromRgb(4,202,155);
                var black=System.Windows.Media.Colors.Black;
                var white=System.Windows.Media.Colors.White;
                var multi=new byte[]{0,0,255,0, 155,202,4,255, 0,0,255,165, 155,202,4,255, 255,255,255,255};
                Require(Frost.DominantColor(multi)==teal);
                Require(Frost.DominantColor(new byte[]{0,0,0,255, 255,255,255,0})==black);
                Require(Frost.DominantColor(new byte[]{255,255,255,255, 80,80,80,10})==white);
                Require(Frost.DominantColor(new byte[]{100,0,0,0})==null);
                Require(Frost.DarkInk(teal) && Frost.DarkInk(white) && !Frost.DarkInk(black));
            });
            Case("GL08 • 透射底图保留中性色，扩展色差且不剪断明暗层次", () =>
            {
                foreach (bool dark in new[] { true, false })
                {
                    var color = new byte[] { 126, 115, 86, 255 };
                    Glass.Develop(color, dark, false);
                    Require(color[0]-color[2]==56 && color[3]==255);
                    var pixels = new byte[256 * 4];
                    for (int i=0; i<256; i++)
                    {
                        pixels[i*4]=pixels[i*4+1]=pixels[i*4+2]=(byte)i;
                        pixels[i*4+3]=255;
                    }
                    Glass.Develop(pixels, dark, true);
                    for (int i=0; i<pixels.Length; i+=4)
                    {
                        Require(pixels[i]==pixels[i+1] && pixels[i]==pixels[i+2] && pixels[i+3]==255);
                        Require(i==0 || pixels[i]>=pixels[i-4]);
                        Require(dark ? pixels[i]<=105 : pixels[i]>=154);
                    }
                }
            });
            Case("GL07 • 八个分类的满档配色独立，深浅模式均保留文字对比度",()=>
            {
                foreach(bool dark in new[]{false,true})
                {
                    var colors=new System.Collections.Generic.HashSet<System.Windows.Media.Color>();
                    foreach(string category in new[]{Kind.Game,Kind.Media,Kind.Project,Kind.App,Kind.Archive,Kind.Downloads,Kind.Docs,Kind.System})
                    {
                        var glass=CategoryGlass.For(category,dark);
                        var c=glass.SolidColor;
                        double l=Frost.Luminance(c),label=Frost.Luminance(glass.Amount.Color);
                        double ratio=(Math.Max(l,label)+.05)/(Math.Min(l,label)+.05);
                        Require(colors.Add(c) && Frost.DarkInk(c)!=dark && ratio>=4.5,$"{category} dark={dark} contrast={ratio}");
                    }
                }
            });
        }
    }
}
