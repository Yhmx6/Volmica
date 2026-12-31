using System;
using System.Windows;
using System.Windows.Media;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void GlassOpticsChecks()
        {
            Case("GL14 • 复用同一底片的两处取景，壁纸、尺寸和透明度变化均重新取样",()=>
            {
                var pixels=new byte[64];
                var photo=System.Windows.Media.Imaging.BitmapSource.Create(4,4,96,96,PixelFormats.Pbgra32,null,pixels,16);
                photo.Freeze();
                var board=new Size(1320,854.4);
                var sheet=new GlassField(photo,board,.94,pixels);
                var point=new Point(.8,48.8);
                var initial=sheet.At(point);
                var detail=initial.ShiftDown(49.6,null);
                var origin=detail.OriginAt(new Point(209.4464,0));
                Require(Math.Abs(origin.X+210.2464)<1e-7 && Math.Abs(origin.Y+98.4)<1e-7);
                Require(sheet.At(point,detail,initial)==initial && initial.ShiftDown(49.6,detail)==detail);
                Require(sheet.At(new Point(.8,98.4+1e-9),detail)==detail);
                Require(sheet.At(new Point(.8,98.41),detail)!=detail);
                Require(new GlassField(photo,board,.94).At(point,initial)!=initial);
                Require(new GlassField(photo,new Size(1321,854.4),.94,pixels).At(point,initial)!=initial);
                Require(new GlassField(photo,board,.97,pixels).At(point,initial)!=initial);
            });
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
            Case("GL09 • 方块字号与逐档测量一致，包含混排、临界宽度与窄框",()=>
            {
                foreach(string label in new[]{"备份 2026.zip","照片 E\u0301cran   ","演示 🧭 目录","한글 计划","مجلد 2026","AV.W–1234.txt"})
                foreach(double dpi in new[]{1,1.25,1.5,2})
                foreach(double size in new[]{11.3,13.6,17})
                {
                    double floor=Math.Max(11.2,size*.84);
                    double boundary=new FormattedText(label,Info.Display,FlowDirection.LeftToRight,MapPaint.Strong,
                        Math.Max(floor,size-.7),Brushes.Black,dpi).WidthIncludingTrailingWhitespace;
                    foreach(double width in new[]{1d,Math.BitDecrement(boundary),boundary,Math.BitIncrement(boundary),500})
                    {
                        bool Fits(double value)=>Desk.Fit(label,width,value,MapPaint.Strong,dpi)!=null;
                        double original=size;
                        if(!Fits(size) && Fits(floor))
                            while(original>floor && !Fits(original))original=Math.Max(floor,original-.35);
                        Eq(Desk.FitTitle(label,width,size,dpi),original,$"{label} / {dpi} / {width}");
                    }
                }
            });
            Case("GL10 • 银边只复用同位置同外观的冻结图，按总字节数及数量逐出",()=>
            {
                var image=new DrawingImage();image.Freeze();
                var moved=new DrawingImage();moved.Freeze();
                var key=(new Rect(12,36,52,100),6d,1.25,Colors.CornflowerBlue,true,false);
                var other=key;other.Item1.Offset(.5,0);
                var edges=new EdgeCache(10,2);
                edges.KeepEdge(key,new DrawingImage(),3);
                edges.KeepEdge(key,image,11);
                Require(!edges.TryEdge(key,out _));
                edges.KeepEdge(key,image,7);
                Require(edges.TryEdge(key,out var token) && ReferenceEquals(image,token));
                var scale=key;scale.Item3=1.5;
                var light=key;light.Item5=false;
                var tint=key;tint.Item4=Colors.Teal;
                var category=key;category.Item6=true;
                foreach(var k in new[]{other,scale,light,tint,category})Require(!edges.TryEdge(k,out _));
                edges.KeepEdge(other,moved,5);
                Require(!edges.TryEdge(key,out _) && edges.TryEdge(other,out _));
                edges.KeepEdge(scale,image,1);
                edges.KeepEdge(tint,image,1);
                Require(edges.TryEdge(scale,out _) && !edges.TryEdge(other,out _) && edges.TryEdge(tint,out _));
            });
            Case("GL11 • 静态转场与原控件的画刷、裁切和遮罩互相独立",()=>
            {
                // 离屏排版，无窗口、无输入、无素材文件。
                var clip=new RectangleGeometry(new Rect(1,2,126,70));
                var ink=new SolidColorBrush(Colors.Teal);
                var veil=new SolidColorBrush(Colors.White);
                var board=new System.Windows.Controls.Border { Background=ink,Clip=clip,OpacityMask=veil };
                board.Measure(new Size(140,90));
                board.Arrange(new Rect(0,0,140,90));
                var image=MapFrame.Record(board);
                Require(image!=null && image.IsFrozen && !clip.IsFrozen && !ink.IsFrozen && !veil.IsFrozen);
                var before=image.Drawing.Bounds;
                clip.Rect=new Rect(4,4,10,10);ink.Color=Colors.Red;veil.Opacity=.5;
                Require(image.Drawing.Bounds==before);
                bool HasTeal(Drawing d)
                {
                    if(d is GeometryDrawing { Brush:SolidColorBrush b })return b.Color==Colors.Teal;
                    if(d is DrawingGroup group)
                        foreach(var child in group.Children)if(HasTeal(child))return true;
                    return false;
                }
                Require(HasTeal(image.Drawing));
            });
            Case("GL13 • 单行文字居中与原排版逐像素一致，包含省略号和多种缩放",()=>
            {
                foreach(double dpi in new[]{1d,1.25,1.5,1.75,2})
                {
                    byte[] Paint(bool original)
                    {
                        var visual=new DrawingVisual();
                        var ink=new SolidColorBrush(Color.FromArgb(219,175,197,227));
                        using(var dc=visual.RenderOpen())
                        {
                            int row=0;
                            foreach(string name in new[]{"资料 0123.zip","资料-多语言-很长的中文标签和备份.7z",
                                "E\u0301cran 源文件","مرحبا 2026","テスト 目录","计划 🌊","第一行\n第二行","1.2 G","待核实"})
                            foreach(var face in new[]{MapPaint.Body,MapPaint.Strong})
                            {
                                int column=0;
                                foreach(var align in new[]{TextAlignment.Left,TextAlignment.Center,TextAlignment.Right})
                                {
                                    double x=5.27+141.11*column++,y=14.19+26.35*row;
                                    const double width=117.76,size=13.15;
                                    if(!original)MapPaint.Write(dc,name,x,y,width,size,ink,dpi,face,align);
                                    else
                                    {
                                        var text=new FormattedText(name,Info.Display,FlowDirection.LeftToRight,face,size,ink,dpi)
                                        {
                                            MaxTextWidth=width,MaxLineCount=1,Trimming=TextTrimming.CharacterEllipsis,TextAlignment=align
                                        };
                                        dc.DrawText(text,new Point(x,Math.Round((y-text.Height/2)*dpi)/dpi));
                                    }
                                }
                                row++;
                            }
                        }
                        Require(!ink.IsFrozen);
                        var image=new System.Windows.Media.Imaging.RenderTargetBitmap((int)(430*dpi),(int)(490*dpi),
                            96*dpi,96*dpi,PixelFormats.Pbgra32);
                        image.Render(visual);
                        var pixels=new byte[image.PixelWidth*image.PixelHeight*4];
                        image.CopyPixels(pixels,image.PixelWidth*4,0);
                        Require(Array.Exists(pixels,x=>x!=0));
                        return pixels;
                    }
                    Require(Paint(true).AsSpan().SequenceEqual(Paint(false)),"单行文字位置变化 "+dpi);
                }
            });
            Case("GL12 • 玻璃小图、分组尾部与并行分割线保持每个通道一致",()=>
            {
                var random=new Random(385);
                foreach(int count in new[]{0,1,3,4,255,256,257,258,259,1023,1024,1025,131071,131072,131073,131074,131075,131079})
                foreach(bool dark in new[]{false,true})
                foreach(bool protect in new[]{false,true})
                {
                    var input=new byte[count*4];
                    random.NextBytes(input);
                    var expected=(byte[])input.Clone();
                    var actual=(byte[])input.Clone();
                    Glass.DevelopManaged(expected,dark,protect);
                    Glass.Develop(actual,dark,protect);
                    Require(expected.AsSpan().SequenceEqual(actual));
                    for(int i=3;i<input.Length;i+=4)Require(input[i]==actual[i]);
                }
            });
        }
    }
}
