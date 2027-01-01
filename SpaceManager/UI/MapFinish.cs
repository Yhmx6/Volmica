using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace SpaceManager
{
    internal sealed class MapFinish
    {
        internal const string Key="glass.map.v1";
        public string Mode="default";
        public string Color="#A4C9F6";
        private string parsed;
        private SolidColorBrush swatch;
        // 自选颜色随当前配置保留一份，不把历史颜色放入全局主题画刷表。
        internal SolidColorBrush Swatch
        {
            get
            {
                if(swatch==null || parsed!=Color)
                {
                    swatch=Appearance.Raw(Color);
                    parsed=Color;
                }
                return swatch;
            }
        }
        public string Path="";
        public int Blur=16;
        public int FrostLevel=58;
        public int Transparency;
        public int Tint=100;
        public int Shine=100;
        // 两条滑杆的前半程沿用旧配方，未调节时精确保留历史配置（含奇数百分比）。
        // 后半程只增加实色底和饱和度，旧版读到的仍是它支持的玻璃参数。
        public int Solid;
        public int Vibrance;
        internal int OpacityPercent
        {
            get=>(100-Transparency+Solid+1)/2;
            set { Transparency=Math.Max(0,100-2*value); Solid=Math.Max(0,2*value-100); }
        }
        internal int TintPercent
        {
            get=>(Tint+Vibrance+1)/2;
            set { Tint=Math.Min(100,2*value); Vibrance=Math.Max(0,2*value-100); }
        }
        internal bool Opaque=>Solid==100;
        internal BitmapSource Picture;
        internal bool HasPicture=>Mode=="picture" && Picture!=null;
        internal double Coating=>(100-Transparency)*.01;
        internal double Veil=>HasPicture || Mode=="color" ? .025+FrostLevel*.0012:
            Mode is "sky" or "dawn" or "forest" ? FrostLevel*.0018:0;
        internal MapFinish Copy()=>(MapFinish)MemberwiseClone();
        internal static readonly (string Key,string Name)[] Backgrounds={
            ("default","默认"), ("color","纯色"), ("sky","晴空"), ("dawn","晨曦"), ("forest","青屿"), ("picture","图片")
        };
        internal bool Custom => Mode is "picture" or "color";
        internal string Description => Mode=="picture" && Picture==null ? "图片不可用，已用默认背景" :
            (Custom?"自定义":"预设")+"  ·  "+Array.Find(Backgrounds,x=>x.Key==Mode).Name;

        internal static MapFinish Read(string value)
        {
            if(string.IsNullOrWhiteSpace(value) || value.Length>36000)return new MapFinish();
            try
            {
                var f=Info.Read<MapFinish>(value);
                if(f==null || f.Mode is not ("default" or "color" or "sky" or "dawn" or "forest" or "picture") ||
                   f.Color==null || !System.Text.RegularExpressions.Regex.IsMatch(f.Color,@"\A#[0-9a-fA-F]{6}\z") ||
                   f.Blur<0 || f.Blur>48 || f.FrostLevel<0 || f.FrostLevel>100 || f.Transparency<0 || f.Transparency>100 ||
                   f.Tint<0 || f.Tint>100 || f.Shine<0 || f.Shine>100 ||
                   f.Solid<0 || f.Solid>100 || f.Solid>0 && f.Transparency!=0 ||
                   f.Vibrance<0 || f.Vibrance>100 || f.Vibrance>0 && f.Tint!=100)return new MapFinish();
                if(f.Mode!="picture")f.Path="";
                return f;
            }
            catch(Exception e) when(e is ArgumentException or InvalidOperationException or FormatException or OverflowException)
            { return new MapFinish(); }
        }
        internal static MapFinish For(FrameworkElement element) =>
            GlassArt.Active && Window.GetWindow(element) is MainWindow w ? w.MapStyle : null;

        internal static BitmapSource Decode(Stream stream)
        {
            if(stream.Length>48L*1024*1024)throw new InvalidDataException("图片请控制在 48 MB 内。");
            var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
            if(decoder is not (JpegBitmapDecoder or PngBitmapDecoder or BmpBitmapDecoder))
                throw new InvalidDataException("支持 JPG、PNG 和 BMP 图片。");
            var frame=decoder.Frames[0];
            int w=frame.PixelWidth,h=frame.PixelHeight;
            if(w<1 || h<1 || w*(long)h>100000000 || Math.Max(w,h)>32768)
                throw new InvalidDataException("图片尺寸过大，请选择较小的图片。");
            stream.Position=0;
            var image=new BitmapImage();
            image.BeginInit();
            image.CacheOption=BitmapCacheOption.OnLoad;
            image.StreamSource=stream;
            if(Math.Max(w,h)>2560)
            {
                if(w>=h)image.DecodePixelWidth=2560;
                else image.DecodePixelHeight=2560;
            }
            image.EndInit();
            image.Freeze();
            return image;
        }
        internal static Task<BitmapSource> LoadImage(string path)=>Task.Run(()=>
        {
            if(string.IsNullOrEmpty(path) || path.Length<4 || path[1]!=':' || path[2]!='\\' ||
               path.IndexOf(':',2)>=0 || !string.Equals(System.IO.Path.GetFullPath(path),path,StringComparison.OrdinalIgnoreCase) ||
               new DriveInfo(path.Substring(0,3)).DriveType is not (DriveType.Fixed or DriveType.Removable))
                throw new InvalidDataException("请选择本机上的图片。");
            for(string check=path;check!=null;check=System.IO.Path.GetDirectoryName(check))
            {
                var attributes=File.GetAttributes(check);
                if((attributes & (FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
                    throw new InvalidDataException("请使用已保存在本机的图片。");
            }
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            return Decode(file);
        });

        internal Brush Paper(bool? dark=null)
        {
            bool night=dark??Desk.Dark;
            switch(Mode)
            {
                case "picture":return Picture==null?FrostedPaper.At(night,FrostLevel):new ImageBrush(Picture){Stretch=Stretch.UniformToFill};
                case "color":return Swatch;
                case "sky":return Appearance.Gradient(36,(0,night?"#13264A":"#C2DEFD"),(.52,night?"#344271":"#DFEAFF"),(1,night?"#472E56":"#DBC8F3"));
                case "dawn":return Appearance.Gradient(55,(0,night?"#241E46":"#CEC7F4"),(.52,night?"#6F3349":"#F6C8CF"),(1,night?"#814D2F":"#FFE2B0"));
                case "forest":return Appearance.Gradient(37,(0,night?"#102825":"#8ECBC0"),(.52,night?"#13505A":"#C1E8DB"),(1,night?"#172F49":"#ABD9F2"));
                default:return FrostedPaper.At(night,FrostLevel);
            }
        }
    }

    public sealed class MapBackdrop : Grid
    {
        private readonly Border paper=new Border();
        private readonly Border veil=new Border();
        private readonly Border grain=new Border();
        private readonly Border readingVeil=new Border();
        private BitmapSource diffuse;
        private GlassField field;
        private GlassField captionSample;
        private bool captionUnavailable;
        private Size sampled;
        private double blurAmount,scatter;
        private bool photoSource;
        internal LightingCache Cache;
        private (string mode,string color,BitmapSource source,int blur,int frost,int transmission,bool dark,bool glass) applied;
        public MapBackdrop()
        {
            IsHitTestVisible=false;
            ClipToBounds=true;
            Children.Add(paper);
            Children.Add(veil);
            Children.Add(grain);
            Children.Add(readingVeil);
        }
        internal void Apply(MapFinish finish,bool reading=false)
        {
            bool photo=finish.HasPicture;
            bool glass=GlassArt.Active;
            // 染色与银边在上层绘制。单独拖动它们时保留背景和折射采样。
            var next=(finish.Mode,finish.Color,finish.Picture,finish.Blur,finish.FrostLevel,finish.Transparency,Desk.Dark,glass);
            if(applied==next && paper.Background!=null)
            {
                ReadingLayer(finish,reading);
                return;
            }
            if(applied.source!=finish.Picture || applied.dark!=Desk.Dark)
            {
                captionSample=null;
                photoShade=null;
                captionUnavailable=false;
            }
            applied=next;
            opening=null;
            Background=Desk.Paper;
            paper.Background=finish.Paper();
            // 默认深色和明确选取的纯黑不叠噪点，避免把纯色选择染成默认灰。
            bool plainDark=Desk.Dark && (paper.Background==FrostedPaper.Night ||
                paper.Background is SolidColorBrush solid && solid.Color==Colors.Black);
            grain.Background=glass && !plainDark?FrostedPaper.Grain:null;
            grain.Opacity=finish.FrostLevel*.01;
            int blur=photo?finish.Blur:0;
            blurAmount=blur;
            scatter=finish.FrostLevel*.01*Math.Sqrt(finish.Coating);
            field=null;
            paper.Margin=new Thickness(-blur);
            if(blur==0)paper.Effect=null;
            else if(paper.Effect is not BlurEffect current || current.Radius!=blur)
                paper.Effect=new BlurEffect{ Radius=blur,KernelType=KernelType.Gaussian };
            // 玻璃透明度只减弱板面着色和散射，底图及板间缝隙不跟着增白或变暗。
            veil.Background=Desk.Dark?Brushes.Black:FrostedPaper.At(false,100);
            veil.Opacity=finish.Veil;
            photoSource=photo;
            ReadingLayer(finish,reading);
            diffuse=null;
        }

        private LightSample opening;
        private (int width,int height,double scale,string key) SampleSize(Size view)
        {
            double scale=Math.Min(.58,Math.Min(768/view.Width,576/view.Height));
            int w=Math.Max(4,(int)Math.Ceiling(view.Width*scale)),h=Math.Max(4,(int)Math.Ceiling(view.Height*scale));
            // 缓存键只允许内置底图。照片、用户自选色和外部画面均不能进入。
            string key=Cache==null || photoSource ? null : LightingCache.Key(applied.mode,applied.dark,
                applied.frost,applied.transmission,w,h,scale);
            return (w,h,scale,key);
        }

        private LightSample Capture(int w,int h,double scale,string key)=>new LightSample(key,w,h,scale,
            Desk.Paper,paper.Background,veil.Background,veil.Opacity,blurAmount,scatter);

        // 仅第一次建窗且未命中已有缓存时，趁地图建树并行生成固定内置底片。
        // 只交给工作线程冻结后的画刷。尺寸或主题变化、失败或晚到都按原路径即时计算。
        internal void PrepareLighting(Size view)
        {
            if(Environment.ProcessorCount<4 || Cache==null || !GlassArt.Active || view.Width<12 || view.Height<12 ||
                !Cache.Loaded.IsCompletedSuccessfully || paper.Background==null)return;
            var (w,h,scale,key)=SampleSize(view);
            if(key==null || Cache.Contains(key,w*h*4))return;
            var sample=Capture(w,h,scale,key);
            if(sample.Start())opening=sample;
        }

        private sealed class LightSample(string key,int w,int h,double scale,Brush underlay,Brush surface,Brush tint,
            double opacity,double blurAmount,double scatter)
        {
            internal readonly string Key=key;
            internal volatile BitmapSource Image;
            internal bool Start()
            {
                if(!underlay.IsFrozen || !surface.IsFrozen || tint?.IsFrozen!=true)return false;
                try
                {
                    var worker=new System.Threading.Thread(Prepare){IsBackground=true,Name="Volmica.Lighting"};
                    worker.SetApartmentState(System.Threading.ApartmentState.STA);
                    worker.Start();
                    return true;
                }
                catch(Exception ex) when(ex is System.Threading.ThreadStateException or System.Security.SecurityException or
                    InvalidOperationException or NotSupportedException){return false;}
            }
            private void Prepare()
            {
                try
                {
                    try{Image=Draw();}
                    finally
                    {
                        System.Windows.Threading.Dispatcher.FromThread(System.Threading.Thread.CurrentThread)?.InvokeShutdown();
                    }
                }
                catch(Exception ex) when(ex is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
                {
                    // 不在后台发布或写盘。主线程只接收已冻结且与本次布局匹配的底片。
                }
            }
            internal BitmapSource Draw()
            {
                var box=new Rect(0,0,w,h);
                var plate=new DrawingVisual();
                using(var dc=plate.RenderOpen())
                {
                    var image=box;
                    image.Inflate(blurAmount*scale,blurAmount*scale);
                    dc.DrawRectangle(underlay,null,box);
                    dc.DrawRectangle(surface,null,image);
                    if(opacity>0)
                    {
                        dc.PushOpacity(opacity);
                        dc.DrawRectangle(tint,null,box);
                        dc.Pop();
                    }
                }
                var imageMap=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
                var spread=Math.Sqrt(blurAmount*blurAmount+Math.Pow(scatter,4)*324)*scale;
                if(spread<.95)imageMap.Render(plate);
                else
                {
                    var plane=new ContainerVisual{Effect=new BlurEffect{Radius=spread,KernelType=KernelType.Gaussian}};
                    plane.Children.Add(plate);
                    // 边缘的背景始终铺满，避免模糊采样卷入透明黑。
                    var scene=new ContainerVisual();
                    var fill=new DrawingVisual();
                    using(var dc=fill.RenderOpen())dc.DrawRectangle(surface,null,box);
                    scene.Children.Add(fill);
                    scene.Children.Add(plane);
                    imageMap.Render(scene);
                }
                imageMap.Freeze();
                return imageMap;
            }
        }

        // 独立于控件树的采样，不读取桌面。源图片和渲染器失效时保留已有的矢量玻璃。
        internal GlassField Lighting
        {
            get
            {
                if(!GlassArt.Active || paper.Background==null || ActualWidth<12 || ActualHeight<12)return null;
                if(sampled==RenderSize && field!=null)return field;
                sampled=RenderSize;
                var (w,h,scale,key)=SampleSize(RenderSize);
                var pending=opening;
                opening=null;
                GlassField Use(byte[] data)
                {
                    diffuse=BitmapSource.Create(w,h,96,96,PixelFormats.Pbgra32,null,data,w*4);
                    diffuse.Freeze();
                    return field=new GlassField(diffuse,RenderSize,.94+.055*scatter,data);
                }
                try
                {
                    if(key!=null && Cache.TryGet(key,w*h*4,out var cached))return Use(cached);
                    // 后台只做离屏渲染，像素转换由本次使用者执行一次。晚到的底片不会覆盖已显示的结果。
                    var imageMap=pending!=null && pending.Key==key ? pending.Image : null;
                    var pixels=new byte[w*h*4];
                    if(imageMap!=null)
                    {
                        try{imageMap.CopyPixels(pixels,w*4,0);}
                        catch(Exception ex) when(RenderFailure(ex)){imageMap=null;}
                    }
                    if(imageMap==null)
                    {
                        imageMap=Capture(w,h,scale,key).Draw();
                        imageMap.CopyPixels(pixels,w*4,0);
                    }
                    Glass.Develop(pixels,Desk.Dark,photoSource,imageMap);
                    if(key!=null)Cache.Remember(key,pixels);
                    return Use(pixels);
                }
                catch(Exception ex) when(RenderFailure(ex)){field=null;return null;}
            }
        }

        private static bool RenderFailure(Exception ex)=>ex is InvalidOperationException or ArgumentException or
            NotSupportedException or System.Runtime.InteropServices.COMException;

        internal GlassField GetLighting(bool resizing)=>resizing && field!=null?field:Lighting;

        // 阅读页只调节壁纸上的黑色遮罩。较暗处保留色彩，亮处为正文留出对比度。
        // 缩略图与标题栏取色共用，限制在内存内，不写入光照缓存。
        private ImageBrush photoShade;
        private static double ReadingAlpha(Color c)
        {
            double level=Math.Sqrt(Frost.Luminance(c));
            return Math.Clamp(1-.25/Math.Max(.01,level),.30,.76);
        }
        private void ReadingLayer(MapFinish finish,bool reading)
        {
            bool protect=reading && finish.Custom;
            readingVeil.Visibility=Ui.Show(protect);
            if(!protect){readingVeil.Background=null;return;}
            readingVeil.Margin=default;
            readingVeil.Opacity=1;
            if(!Desk.Dark)
            {
                readingVeil.Background=MapPaint.Brush("#A6F6FAFF");
                return;
            }
            readingVeil.Background=Brushes.Black;
            if(finish.Mode=="color")
            {
                readingVeil.Opacity=ReadingAlpha(finish.Swatch.Color);
                return;
            }
            if(!finish.HasPicture){readingVeil.Opacity=0;return;}
            if(!captionUnavailable)
            {
                try
                {
                    readingVeil.Margin=paper.Margin;
                    readingVeil.Background=ReadingShade(finish.Picture);
                    return;
                }
                catch(Exception ex)when(RenderFailure(ex))
                {
                    captionUnavailable=true;
                }
            }
            readingVeil.Opacity=.74;
        }

        private ImageBrush ReadingShade(BitmapSource picture)
        {
            if(photoShade!=null)return photoShade;
            var field=CaptionSample(picture);
            const int n=SampleSide;
            var alpha=new byte[n*n];
            for(int y=0;y<n;y++)
            for(int x=0;x<n;x++)
            {
                field.Sample((x+.5)/n,(y+.5)/n,out var b,out var g,out var r);
                double amount=ReadingAlpha(Color.FromRgb((byte)r,(byte)g,(byte)b));
                alpha[y*n+x]=(byte)Math.Round(255*Math.Max(.52,amount));
            }
            // 先扩展亮区再平滑。降低缩略图台阶和明暗交界的亮圈，只在换图时处理。
            var peak=new byte[n*n];
            var pixels=new byte[n*n*4];
            const int radius=3;
            for(int y=0;y<n;y++)
            for(int x=0;x<n;x++)
            {
                byte value=0;
                for(int j=Math.Max(0,y-radius);j<=Math.Min(n-1,y+radius);j++)
                for(int i=Math.Max(0,x-radius);i<=Math.Min(n-1,x+radius);i++)
                    value=Math.Max(value,alpha[j*n+i]);
                peak[y*n+x]=value;
            }
            for(int y=0;y<n;y++)
            for(int x=0;x<n;x++)
            {
                int sum=0,total=0;
                for(int j=Math.Max(0,y-radius);j<=Math.Min(n-1,y+radius);j++)
                for(int i=Math.Max(0,x-radius);i<=Math.Min(n-1,x+radius);i++)
                {
                    int weight=(radius+1-Math.Abs(i-x))*(radius+1-Math.Abs(j-y));
                    sum+=weight*peak[j*n+i];total+=weight;
                }
                pixels[(y*n+x)*4+3]=(byte)((sum+total/2)/total);
            }
            // 保持原图逻辑宽高，和底图按同一 UniformToFill 裁切；窗口变化不重建遮罩。
            var mask=BitmapSource.Create(n,n,96*n/picture.Width,96*n/picture.Height,
                PixelFormats.Pbgra32,null,pixels,n*4);
            mask.Freeze();
            photoShade=new ImageBrush(mask){Stretch=Stretch.UniformToFill};
            photoShade.Freeze();
            return photoShade;
        }

        private const int SampleSide=96;
        private GlassField CaptionSample(BitmapSource picture)
        {
            if(captionSample!=null)return captionSample;
            var scene=new DrawingVisual();
            var square=new Rect(0,0,SampleSide,SampleSide);
            using(var dc=scene.RenderOpen())
            {
                dc.DrawRectangle(Desk.Paper,null,square);
                dc.DrawImage(picture,square);
            }
            var thumb=new RenderTargetBitmap(SampleSide,SampleSide,96,96,PixelFormats.Pbgra32);
            thumb.Render(scene);
            thumb.Freeze();
            return captionSample=new GlassField(thumb,new Size(1,1),1);
        }

        // 取色依据是应用自己的底图。只保留一张内存缩略图，按 UniformToFill 的裁切坐标
        // 取样，窗口缩放不重复解码。地图的折射底片已压暗，不能直接用来判断文字反差。
        internal bool? BrightBehind(FrameworkElement label, Point at)
        {
            if(!IsVisible || !label.IsVisible || SystemParameters.HighContrast ||
               readingVeil.Visibility==Visibility.Visible || ActualWidth<1 || ActualHeight<1)return null;
            if(applied.mode=="color" && paper.Background is SolidColorBrush solid)
                return Frost.DarkInk(solid.Color);
            var picture=applied.source;
            if(!photoSource || picture==null || captionUnavailable ||
               PresentationSource.FromVisual(label)!=PresentationSource.FromVisual(this))return null;
            try
            {
                var point=label.TranslatePoint(at,this);
                double w=ActualWidth,h=ActualHeight;
                double zoom=Math.Max((w+2*blurAmount)/picture.Width,(h+2*blurAmount)/picture.Height);
                double x=.5+(point.X-w*.5)/(picture.Width*zoom);
                double y=.5+(point.Y-h*.5)/(picture.Height*zoom);
                CaptionSample(picture).Sample(x,y,out var b,out var g,out var r);
                return Frost.DarkInk(Color.FromRgb((byte)Math.Round(r),(byte)Math.Round(g),(byte)Math.Round(b)));
            }
            catch(Exception ex)when(RenderFailure(ex))
            {
                captionUnavailable=true;
                return null;
            }
        }
    }

    public partial class MainWindow
    {
        internal MapFinish MapStyle { get; private set; }=new MapFinish();
        private async void RestoreMapStyle()
        {
            Wallpaper.Cache=lightingCache;
            var saved=MapFinish.Read(Db.Get(MapFinish.Key));
            MapStyle=saved;
            RefreshBackdrop();
            if(!saved.Opaque && WindowState!=WindowState.Minimized && Frame.Child is FrameworkElement panel)
                Wallpaper.PrepareLighting(panel.RenderSize);
            if(saved.Mode!="picture" || IsTest)return;
            try
            {
                var picture=await MapFinish.LoadImage(saved.Path);
                if(shuttingDown || MapStyle!=saved)return;
                saved.Picture=picture;
                RefreshBackdrop();
                if(views.TryGetValue(PageId.Home,out var home))((HomeView)home).Surface?.ThemeChanged();
            }
            catch(Exception ex) when(!FatalPictureError(ex))
            {
                if(!shuttingDown && MapStyle==saved)Toast("背景图片暂时不可用，已显示主题背景。",true);
            }
        }
        internal static bool FatalPictureError(Exception ex)=>ex is OutOfMemoryException or StackOverflowException or AccessViolationException;
        internal void SaveMapStyle(MapFinish finish)
        {
            var value=finish.Copy();
            if(value.Mode!="picture"){value.Path="";value.Picture=null;}
            Db.Set(MapFinish.Key,Info.Json(value));
            StopTransitions();
            PreparePaper();
            MapStyle=value;
            RefreshBackdrop();
            if(views.TryGetValue(PageId.Home,out var view))((HomeView)view).Surface.ThemeChanged();
            BlendPaper(false);
        }
        private void RefreshBackdrop(bool preview=true)
        {
            bool show=!SystemParameters.HighContrast && (GlassArt.Active || MapStyle.Mode!="default");
            Wallpaper.Visibility=Ui.Show(show);
            if(show)Wallpaper.Apply(MapStyle,reading:!immersive);
            QueuePaperInk();
            if(RelationHost.Content is RelationBoard board)board.RefreshPaper();
            if(preview && views.TryGetValue(PageId.Personalization,out var view))
                ((SettingsView)view).SyncFinish();
        }

        private bool inkQueued,customInk;
        // 控件排版完毕后按实际位置选择前景，不改变壁纸、主题全局资源或命中区。
        internal void QueuePaperInk()
        {
            if(inkQueued || shuttingDown || !customInk && !MapStyle.Custom)return;
            inkQueued=true;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(()=>
            {
                inkQueued=false;
                if(shuttingDown)return;
                customInk=MapStyle.Custom;
                PaperInk(Mini);PaperInk(Maxi);PaperInk(Quit);
                if(views.TryGetValue(PageId.Home,out var home))((HomeView)home).Surface?.RefreshPaperInk();
            }));
        }
        internal void PaperInk(FrameworkElement label)
        {
            double width=label is TextBlock ? Math.Min(label.ActualWidth,label.DesiredSize.Width) : label.ActualWidth;
            var bright=Wallpaper.BrightBehind(label,new Point(width*.5,label.ActualHeight*.5));
            var colors=label.Resources;
            void Set(string key,string light,string dark)
            {
                if(bright==null){if(colors.Contains(key))colors.Remove(key);return;}
                var value=MapPaint.Brush(bright.Value?light:dark);
                if(!ReferenceEquals(colors[key],value))colors[key]=value;
            }
            Set("Ink","#0C192A","#FFFFFF");
            Set("QuietInk","#0C192A","#FFFFFF");
            Set("Dim","#213548","#F1F7FF");
            Set("Sub","#213548","#F1F7FF");
            Set("Red","#921E23","#FFE1DC");
            Set("Hover","#240D4269","#38BEE6FF");
        }
    }
}
