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
        internal double Veil=>HasPicture || Mode=="color" ? .08+FrostLevel*.0017:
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
        private readonly Border titleVeil=new Border { Height=156, VerticalAlignment=VerticalAlignment.Top };
        private BitmapSource diffuse;
        private GlassField field;
        private Size sampled;
        private double blurAmount,scatter;
        private bool photoSource;
        private (string mode,string color,BitmapSource source,int blur,int frost,int transmission,bool header,bool dark,bool glass) applied;
        public MapBackdrop()
        {
            IsHitTestVisible=false;
            ClipToBounds=true;
            Children.Add(paper);
            Children.Add(veil);
            Children.Add(grain);
            Children.Add(readingVeil);
            Children.Add(titleVeil);
        }
        internal void Apply(MapFinish finish,bool header=false,bool reading=false)
        {
            bool photo=finish.HasPicture;
            bool glass=GlassArt.Active;
            // 长文本页只增加独立的对比层，切页不重解码、不改变地图的折射底图。
            bool protectText=reading && finish.Custom;
            readingVeil.Visibility=Ui.Show(protectText);
            if(protectText)readingVeil.Background=MapPaint.Brush(Desk.Dark?"#69111B30":"#75F6FAFF");
            // 染色与银边在上层绘制。单独拖动它们时保留背景和折射采样。
            var next=(finish.Mode,finish.Color,finish.Picture,finish.Blur,finish.FrostLevel,finish.Transparency,header,Desk.Dark,glass);
            if(applied==next && paper.Background!=null)return;
            applied=next;
            Background=Desk.Paper;
            grain.Background=glass?FrostedPaper.Grain:null;
            grain.Opacity=finish.FrostLevel*.01;
            paper.Background=finish.Paper();
            int blur=photo?finish.Blur:0;
            blurAmount=blur;
            scatter=finish.FrostLevel*.01*Math.Sqrt(finish.Coating);
            field=null;
            paper.Margin=new Thickness(-blur);
            if(blur==0)paper.Effect=null;
            else if(paper.Effect is not BlurEffect current || current.Radius!=blur)
                paper.Effect=new BlurEffect{ Radius=blur,KernelType=KernelType.Gaussian };
            // 玻璃透明度只减弱板面着色和散射，底图及板间缝隙不跟着增白或变暗。
            veil.Background=FrostedPaper.At(Desk.Dark,100);
            veil.Opacity=finish.Veil;
            // 仅浅色模式保留标题保护。深色壁纸和方块取光都不叠加顶部渐变。
            bool protect=header && !Desk.Dark && (photo || finish.Mode=="color");
            titleVeil.Visibility=Ui.Show(protect);
            titleVeil.Background=protect ? Appearance.Gradient(90,(0,"#E0F6FAFF"),(.55,"#D8F6FAFF"),
                (.66,"#ACF6FAFF"),(1,"#00F6FAFF")) : null;
            photoSource=photo;
            diffuse=null;
        }

        // 独立于控件树的采样，不读取桌面。源图片和渲染器失效时保留已有的矢量玻璃。
        internal GlassField Lighting
        {
            get
            {
                if(!GlassArt.Active || paper.Background==null || ActualWidth<12 || ActualHeight<12)return null;
                if(sampled==RenderSize && field!=null)return field;
                sampled=RenderSize;
                double scale=Math.Min(.58,Math.Min(768/ActualWidth,576/ActualHeight));
                int w=Math.Max(4,(int)Math.Ceiling(ActualWidth*scale)),h=Math.Max(4,(int)Math.Ceiling(ActualHeight*scale));
                var box=new Rect(0,0,w,h);
                try
                {
                    var plate=new DrawingVisual();
                    using(var dc=plate.RenderOpen())
                    {
                        var image=box;
                        image.Inflate(blurAmount*scale,blurAmount*scale);
                        dc.DrawRectangle(Desk.Paper,null,box);
                        dc.DrawRectangle(paper.Background,null,image);
                        if(veil.Opacity>0)
                        {
                            dc.PushOpacity(veil.Opacity);
                            dc.DrawRectangle(veil.Background,null,box);
                            dc.Pop();
                        }
                        if(titleVeil.Visibility==Visibility.Visible && titleVeil.Background!=null)
                            dc.DrawRectangle(titleVeil.Background,null,new Rect(0,0,w,Math.Min(h,titleVeil.Height*scale)));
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
                        using(var dc=fill.RenderOpen())dc.DrawRectangle(paper.Background,null,box);
                        scene.Children.Add(fill);
                        scene.Children.Add(plane);
                        imageMap.Render(scene);
                    }
                    imageMap.Freeze();
                    diffuse=photoSource ? Balance(imageMap,Desk.Dark) : imageMap;
                    return field=new GlassField(diffuse,RenderSize,.86+.10*scatter);
                }
                catch(Exception ex) when(ex is InvalidOperationException or ArgumentException or NotSupportedException or
                    System.Runtime.InteropServices.COMException){field=null;return null;}
            }
        }

        // 照片只在极端明暗处局部压缩动态范围。同色相的阴影和高光保持层次，不覆盖整面灰幕。
        private static BitmapSource Balance(BitmapSource source,bool dark)
        {
            int width=source.PixelWidth,height=source.PixelHeight;
            var pixels=new byte[width*height*4];
            source.CopyPixels(pixels,width*4,0);
            int pivot=dark?0:255;
            for(int i=0;i<pixels.Length;i+=4)
            {
                int y=(pixels[i]*19+pixels[i+1]*183+pixels[i+2]*54+128)>>8;
                double k=Glass.Exposure(y,dark);
                if(k>=1)continue;
                for(int j=i;j<i+3;j++)pixels[j]=(byte)(pivot+(pixels[j]-pivot)*k+.5);
            }
            var photo=BitmapSource.Create(width,height,96,96,PixelFormats.Pbgra32,null,pixels,width*4);
            photo.Freeze();
            return photo;
        }
        internal GlassField GetLighting(bool resizing)=>resizing && field!=null?field:Lighting;
    }

    public partial class MainWindow
    {
        internal MapFinish MapStyle { get; private set; }=new MapFinish();
        private async void RestoreMapStyle()
        {
            var saved=MapFinish.Read(Db.Get(MapFinish.Key));
            MapStyle=saved;
            RefreshBackdrop();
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
        private static bool FatalPictureError(Exception ex)=>ex is OutOfMemoryException or StackOverflowException or AccessViolationException;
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
            // 浅色照片上的白色窗口符号只需一圈局部阴影。
            if(show && Desk.Dark && (MapStyle.HasPicture || MapStyle.Mode=="color"))
                WindowButtons.Effect??=new DropShadowEffect{ShadowDepth=0,BlurRadius=3,Opacity=.95};
            else WindowButtons.Effect=null;
            if(show)Wallpaper.Apply(MapStyle,true,!immersive);
            if(RelationHost.Content is RelationBoard board)board.RefreshPaper();
            if(preview && views.TryGetValue(PageId.Personalization,out var view))
                ((SettingsView)view).SyncFinish();
        }
    }
}
