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
            var body=new StackPanel();
            var demo=new FinishPreview().AddTo(body);
            var modes=new UniformGrid{Columns=2,Rows=1,Width=186};
            var switcher=new Border{Style=Ui.Style("SegmentBox"),Child=modes};
            var wallpaper=Ui.Text("壁纸","Hint","Ink",14);
            wallpaper.FontWeight=FontWeights.SemiBold;
            wallpaper.VerticalAlignment=VerticalAlignment.Center;
            var heading=Ui.Pair(wallpaper,switcher).AddTo(body);
            var presets=new UniformGrid{Columns=4,Rows=1}.AddTo(body);
            var customs=new UniformGrid{Columns=2,Rows=1}.AddTo(body);
            var presetTab=new RadioButton{Style=Ui.Style("Segment"),Content="预设",GroupName="PaperGroup",MinHeight=30}.AddTo(modes);
            var customTab=new RadioButton{Style=Ui.Style("Segment"),Content="自定义",GroupName="PaperGroup",MinHeight=30}.AddTo(modes);
            AutomationProperties.SetName(presetTab,"预设");
            AutomationProperties.SetName(customTab,"自定义");
            var status=Ui.Text("","Hint","Sub",13).Gap(4,4).AddTo(body);
            status.TextTrimming=TextTrimming.CharacterEllipsis;
            status.TextWrapping=TextWrapping.NoWrap;
            var glassTitle=Ui.Text("玻璃效果","Hint","Ink",14).AddTo(body);
            glassTitle.FontWeight=FontWeights.SemiBold;
            var sliders=new StackPanel().AddTo(body);
            var reset=Ui.Btn("恢复默认",null,"Quiet");
            reset.HorizontalAlignment=HorizontalAlignment.Left;
            reset.MinWidth=92;
            var updateRows=new List<Action>();
            var choicesByMode=new Dictionary<string,Button>();
            var apply=Ui.Btn("应用",()=>Try(()=>{ SaveMapStyle(f); HideDrawer(); }),"Primary");
            apply.MinWidth=88;
            var done=new StackPanel{Orientation=Orientation.Horizontal};
            Ui.Btn("取消",HideDrawer,"Quiet").Gap(0,0,0,10).AddTo(done).MinWidth=74;
            apply.AddTo(done);
            bool updating=false;
            bool loading=false;
            int revision=0;
            Slider blur=null;
            void Group(bool custom)
            {
                presets.Visibility=Ui.Show(!custom);
                customs.Visibility=Ui.Show(custom);
                status.Visibility=Ui.Show(custom && f.Custom);
                ((Grid)blur.Parent).Visibility=Ui.Show(custom && f.Mode=="picture");
                Fit(this,null);
            }
            void Paint()
            {
                demo.Paint(f);
                apply.IsEnabled=!loading && (f.Mode!="picture" || f.Picture!=null);
            }
            Slider Row(string caption,int maximum,Action<int> change,Func<int> read,string suffix="%")
            {
                var name=Ui.Text(caption,"Hint","Ink",14);
                var number=Ui.Text("","Hint","Sub",13);
                name.VerticalAlignment=number.VerticalAlignment=VerticalAlignment.Center;
                number.TextAlignment=TextAlignment.Right;
                var track=new Slider{Style=Ui.Style("FinishSlider"),Minimum=0,Maximum=maximum,IsMoveToPointEnabled=true,
                    TickFrequency=1,SmallChange=1,LargeChange=5,IsSnapToTickEnabled=true,
                    VerticalAlignment=VerticalAlignment.Center,MinHeight=25};
                AutomationProperties.SetName(track,caption);
                var row=new Grid{Margin=new Thickness(0,8,0,6)};
                foreach(int units in new[]{100,0,56})row.ColumnDefinitions.Add(new ColumnDefinition{
                    Width=units==0?new GridLength(1,GridUnitType.Star):new GridLength(units)});
                Grid.SetColumn(track,1);Grid.SetColumn(number,2);
                name.AddTo(row);track.AddTo(row);number.AddTo(row);row.AddTo(sliders);
                track.ValueChanged+=(s,e)=>
                {
                    number.Text=(int)track.Value+suffix;
                    if(updating)return;
                    change((int)track.Value);
                    Paint();
                };
                updateRows.Add(()=>{track.Value=read();number.Text=(int)track.Value+suffix;});
                return track;
            }
            blur=Row("背景模糊",48,x=>f.Blur=x,()=>f.Blur,"");
            Row("磨砂强度",100,x=>f.FrostLevel=x,()=>f.FrostLevel).ToolTip="调节背景的柔化程度和玻璃表面的散射。";
            Row("方块不透明度",100,x=>f.OpacityPercent=x,()=>f.OpacityPercent).ToolTip="向右拖动可减少透出的壁纸。50% 是标准玻璃，100% 完全不透底。";
            Row("色彩浓度",100,x=>f.TintPercent=x,()=>f.TintPercent).ToolTip="50% 是标准染色。两项都拉满时，分类显示实色，应用沿用图标主色。";
            Row("边缘高光",100,x=>f.Shine=x,()=>f.Shine).ToolTip="调整方块的银边和指针反光。调到 0% 可关闭。";
            void Switch(bool custom)
            {
                if(updating)return;
                revision++;loading=false;
                Group(custom);
                status.Text=f.Mode=="color"?f.Color:f.Picture==null?"图片不可用，请重新选择。":System.IO.Path.GetFileName(f.Path);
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
                    var choice=option.Value;
                    bool selected=option.Key==f.Mode;
                    if(choice.Content is StackPanel face && face.Children[0] is Border swatch)
                    {
                        var preset=f.Copy();
                        preset.Mode=option.Key;
                        swatch.Background=preset.Paper();
                    }
                    choice.Style=Ui.Style(selected?"Primary":"Quiet");
                    choice.FontWeight=selected?FontWeights.SemiBold:FontWeights.Normal;
                    AutomationProperties.SetItemStatus(choice,selected?"已选择":"");
                }
                status.Text=f.Mode=="color"?f.Color:f.Picture==null?"图片不可用，请重新选择。":System.IO.Path.GetFileName(f.Path);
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
                    status.Text="正在读取图片…";status.Visibility=Visibility.Visible;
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
                        status.Text=ex is System.IO.InvalidDataException ? ex.Message:"图片无法打开，请重新选择。";
                        status.Visibility=Visibility.Visible;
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
                var button=Ui.Btn(label,()=>Choose(value),"Quiet").AddTo(custom?customs:presets);
                choicesByMode.Add(value,button);
                var swatch=new Border{Width=custom?34:25,Height=18,CornerRadius=new CornerRadius(6),
                    BorderThickness=new Thickness(1),BorderBrush=MapPaint.Brush(Desk.Dark?"#9CFFFFFF":"#507287A4")};
                button.Content=Ui.Row(swatch.Gap(0,0,0,7),new TextBlock{Text=label});
                button.ToolTip=value=="picture"?"选择本机 JPG、PNG 或 BMP 图片":value=="color"?"自定义纯色壁纸":name;
                button.Padding=new Thickness(2,5,2,5);
                button.Margin=new Thickness(2,0,2,0);
                button.MinWidth=0;button.FontSize=13;
            }
            void Fit(object sender, SizeChangedEventArgs e)
            {
                bool picture=customTab.IsChecked==true && f.Mode=="picture";
                bool compact=ActualHeight<(picture?726:666);
                double room=ActualHeight-(picture?489:432);
                demo.Visibility=Ui.Show(!compact || room>=30);
                demo.Height=compact ? Math.Max(38,Math.Min(room,86)) : 128;
                glassTitle.Visibility=Ui.Show(!compact);
                if(!loading && picture && f.HasPicture)status.Visibility=Ui.Show(!compact || room>=24);
                heading.Margin=compact ? new Thickness(2,3,0,2) : new Thickness(4,14,0,10);
                presets.Margin=customs.Margin=new Thickness(-2,0,-2,0);
                glassTitle.Margin=compact ? new Thickness(2,4,0,1) : new Thickness(4,18,0,4);
                foreach(Grid row in sliders.Children)
                    row.Margin=compact ? new Thickness(0) : new Thickness(0,7,0,5);
            }
            Fit(this,null);
            body.Loaded+=(s,e)=>{SizeChanged+=Fit;Fit(this,null);};
            body.Unloaded+=(s,e)=>SizeChanged-=Fit;
            reset.Click+=(s,e)=>{revision++;loading=false;f=new MapFinish();Sync(true);};
            Sync(true);
            ShowPanel("壁纸设置",body,Ui.Pair(reset,done),520,"sheet:finish");
        }
        private sealed class FormsOwner : System.Windows.Forms.IWin32Window
        {
            public IntPtr Handle {get;}
            internal FormsOwner(Window owner)=>Handle=new System.Windows.Interop.WindowInteropHelper(owner).Handle;
        }
    }
}
