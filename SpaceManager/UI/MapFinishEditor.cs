using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;

namespace SpaceManager
{
    // 个性化页面和调节面板共用一份预览，背景、散射及文字保护均与地图同步。
    internal sealed class FinishPreview : Grid
    {
        private readonly MapBackdrop paper=new MapBackdrop();
        private readonly MapFinishSample sample=new MapFinishSample();
        internal FinishPreview()
        {
            IsHitTestVisible=false;
            sample.Paper=paper;
            Children.Add(paper);
            Children.Add(sample);
            SizeChanged+=(s,e)=>
            {
                double radius=Math.Min(18,ActualHeight*.19);
                Clip=new RectangleGeometry(new Rect(RenderSize),radius,radius);
            };
        }
        internal void Paint(MapFinish finish)
        {
            paper.Apply(finish);
            sample.Draft=finish;
            sample.InvalidateVisual();
        }
    }

    internal sealed class MapFinishSample : FrameworkElement
    {
        internal MapFinish Draft;
        internal MapBackdrop Paper;
        private readonly GlassLens[] lenses={new GlassLens(),new GlassLens(),new GlassLens()};
        protected override void OnRender(DrawingContext dc)
        {
            if(ActualWidth<128 || ActualHeight<36 || Draft==null)return;
            double pad=Math.Min(12,ActualHeight*.105), gap=Math.Min(8,pad*.78);
            double width=(ActualWidth-2*pad-2*gap)/3;
            bool label=ActualHeight>=88;
            double scale=VisualTreeHelper.GetDpi(this).PixelsPerDip;
            string[] kinds={Kind.App,Kind.Game,Kind.Project};
            for(int i=0;i<3;i++)
            {
                var r=new Rect(pad+i*(width+gap),pad,width,ActualHeight-2*pad);
                var glass=CategoryGlass.For(kinds[i],Desk.Dark);
                lenses[i].Draw(dc,r,Math.Min(18,r.Height*.21),scale,glass.Accent,r,Draft.Opaque?null:Paper?.Lighting,true,crystal:glass,finish:Draft);
                double size=Math.Min(34,Math.Min(width*.46,r.Height*(label?.37:.53)));
                CategoryMark.Draw(dc,kinds[i],new Point(r.X+width*.5,r.Y+r.Height*(label?.37:.5)),size,glass.Icon);
                if(label)MapPaint.Write(dc,kinds[i],r.X,r.Y+r.Height*.73,r.Width,13.5,Desk.Ink,scale,MapPaint.Strong,TextAlignment.Center);
            }
        }
    }

    public partial class MainWindow
    {
        internal void EditMapStyle()
        {
            var f=MapStyle.Copy();
            var body=new FinishLayout(this);
            RadioButton Tab(string label)
            {
                var tab=new RadioButton{Style=Ui.Style("Segment"),Content=label,GroupName="PaperGroup",MinHeight=30}.AddTo(body.Modes);
                AutomationProperties.SetName(tab,label);
                return tab;
            }
            var presetTab=Tab("预设");
            var customTab=Tab("自定义");
            var reset=Ui.Btn("恢复默认",null,"Quiet");
            reset.HorizontalAlignment=HorizontalAlignment.Left;
            reset.MinWidth=92;
            var updateRows=new List<Action>();
            var choicesByMode=new Dictionary<string,(Button button,Border swatch,ToolGlyph check)>();
            var apply=Ui.Btn("应用",()=>Try(()=>{ SaveMapStyle(f); HideDrawer(); }),"Primary");
            apply.MinWidth=88;
            var done=new StackPanel{Orientation=Orientation.Horizontal};
            Ui.Btn("取消",HideDrawer,"Quiet").Gap(0,0,0,10).AddTo(done).MinWidth=74;
            apply.AddTo(done);
            bool updating=false;
            bool loading=false;
            int revision=0;
            void Group(bool custom)
            {
                body.Presets.Visibility=Ui.Show(!custom);
                body.Customs.Visibility=Ui.Show(custom);
                body.ShowBlur(custom && f.HasPicture);
                bool missing=f.Mode=="picture" && !f.HasPicture;
                body.Status.Text=f.Mode switch
                {
                    "picture"=>missing?"图片不可用，请重选":System.IO.Path.GetFileName(f.Path),
                    "color"=>f.Color,
                    _=>Array.Find(MapFinish.Backgrounds,x=>x.Key==f.Mode).Name
                };
                body.Status.SetResourceReference(TextBlock.ForegroundProperty,missing?"Ochre":"Sub");
                body.Status.ToolTip=body.Status.Text;
                body.Notice.Visibility=Visibility.Collapsed;
            }
            void Paint()
            {
                body.Preview.Paint(f);
                apply.IsEnabled=!loading && (f.Mode!="picture" || f.Picture!=null);
            }
            Slider Row(string caption,int maximum,Action<int> change,Func<int> read,string suffix="%",bool background=false)
            {
                var track=body.AddTrack(caption,maximum,suffix,background).Track;
                track.ValueChanged+=(s,e)=>
                {
                    if(updating)return;
                    change((int)track.Value);
                    Paint();
                };
                updateRows.Add(()=>track.Value=read());
                return track;
            }
            Row("背景模糊",48,x=>f.Blur=x,()=>f.Blur,"",background:true);
            Row("磨砂强度",100,x=>f.FrostLevel=x,()=>f.FrostLevel).ToolTip="调节背景的柔化程度和玻璃表面的散射。";
            Row("方块不透明度",100,x=>f.OpacityPercent=x,()=>f.OpacityPercent).ToolTip="向右拖动可减少透出的壁纸。50% 是标准玻璃，100% 完全不透底。";
            Row("色彩浓度",100,x=>f.TintPercent=x,()=>f.TintPercent).ToolTip="50% 是标准染色。两项都拉满时，分类显示实色，应用沿用图标主色。";
            Row("边缘高光",100,x=>f.Shine=x,()=>f.Shine).ToolTip="调整方块的银边和指针反光。调到 0% 可关闭。";
            void Switch(bool custom)
            {
                if(updating)return;
                revision++;loading=false;
                Group(custom);
                Paint();
            }
            presetTab.Checked+=(s,e)=>Switch(false);
            customTab.Checked+=(s,e)=>Switch(true);
            void Sync(bool resetTab=false)
            {
                updating=true;
                if(resetTab)(f.Custom?customTab:presetTab).IsChecked=true;
                foreach(var update in updateRows)update();
                Group(customTab.IsChecked==true);
                foreach(var option in choicesByMode)
                {
                    var (choice,swatch,check)=option.Value;
                    bool selected=option.Key==f.Mode && (f.Mode!="picture" || f.HasPicture);
                    var preset=f.Copy();
                    preset.Mode=option.Key;
                    swatch.Background=preset.Paper();
                    if(option.Key=="picture" && swatch.Child!=null)
                        swatch.Child.Visibility=Ui.Show(f.Picture==null);
                    check.Visibility=selected?Visibility.Visible:Visibility.Hidden;
                    choice.FontWeight=selected?FontWeights.SemiBold:FontWeights.Normal;
                    AutomationProperties.SetItemStatus(choice,selected?"已选择":"");
                }
                updating=false;
                Paint();
            }
            async void Choose(string mode)
            {
                int token=++revision;
                loading=false;
                if(mode=="color")
                {
                    using var dialog=new System.Windows.Forms.ColorDialog{FullOpen=true,Color=System.Drawing.ColorTranslator.FromHtml(f.Color)};
                    if(dialog.ShowDialog(new FormsOwner(this))!=System.Windows.Forms.DialogResult.OK){Sync();return;}
                    f.Color=$"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}";
                }
                if(mode=="picture")
                {
                    var dialog=new OpenFileDialog{Title="选择本机背景图片",Filter="图片|*.jpg;*.jpeg;*.png;*.bmp",CheckFileExists=true};
                    if(dialog.ShowDialog(this)!=true){Sync();return;}
                    body.Status.Text="正在读取图片…";
                    body.Status.SetResourceReference(TextBlock.ForegroundProperty,"Sub");
                    body.Status.ToolTip=null;
                    body.Notice.Visibility=Visibility.Collapsed;
                    loading=true;apply.IsEnabled=false;
                    try
                    {
                        var bitmap=await MapFinish.LoadImage(dialog.FileName);
                        if(token!=revision || PaneContent.Content!=body)return;
                        f.Path=dialog.FileName;
                        f.Picture=bitmap;
                    }
                    catch(Exception ex) when(!FatalPictureError(ex))
                    {
                        if(token!=revision || PaneContent.Content!=body)return;
                        loading=false;
                        Sync();
                        body.Notice.Text=ex is System.IO.InvalidDataException ? ex.Message:"图片无法打开，请重新选择。";
                        body.Notice.Visibility=Visibility.Visible;
                        return;
                    }
                    loading=false;
                }
                f.Mode=mode;
                Sync();
            }
            foreach(var (value,name) in MapFinish.Backgrounds)
            {
                bool custom=value is "picture" or "color";
                var label=value=="picture"?"选择图片":value=="color"?"选择纯色":name;
                var button=Ui.Btn(label,()=>Choose(value),custom?"Flat":"Quiet").AddTo(custom?body.Customs:body.Presets);
                var swatch=new Border{Width=custom?32:22,Height=18,CornerRadius=new CornerRadius(6),
                    BorderThickness=new Thickness(1),BorderBrush=MapPaint.Brush(Desk.Dark?"#9CFFFFFF":"#507287A4")};
                if(value=="picture")swatch.Child=Ui.Glyph(ToolSymbol.Photo,15,"Ink");
                var check=Ui.Glyph(ToolSymbol.Check,14,"Accent");
                check.Margin=new Thickness(4,0,0,0);
                choicesByMode.Add(value,(button,swatch,check));
                button.Content=Ui.Row(swatch.Gap(0,0,0,custom?9:5),new TextBlock{Text=label},check);
                button.ToolTip=value=="picture"?"选择本机 JPG、PNG 或 BMP 图片":value=="color"?"自定义纯色壁纸":name;
                button.Padding=new Thickness(1,4,1,4);
                button.Margin=new Thickness(3,0,3,0);
                button.MinWidth=0;button.MinHeight=34;button.FontSize=custom?14:13;
            }
            reset.Click+=(s,e)=>{revision++;loading=false;f=new MapFinish();Sync(true);};
            Sync(true);
            ShowPanel("壁纸设置",body,Ui.Pair(reset,done),body.SheetWidth,"sheet:finish");
            body.Fit();
        }
        private sealed class FormsOwner : System.Windows.Forms.IWin32Window
        {
            public IntPtr Handle {get;}
            internal FormsOwner(Window owner)=>Handle=new System.Windows.Interop.WindowInteropHelper(owner).Handle;
        }
    }
}
