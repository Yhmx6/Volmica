using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Threading.Tasks;
using System.Windows.Media;
using Microsoft.Win32;

namespace SpaceManager
{
    // 直接预览未保存的壁纸和玻璃效果，背景、散射及文字保护均与地图同步。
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

    internal sealed partial class FinishLayout
    {
        private readonly List<Action> updateRows = new List<Action>();
        private readonly Dictionary<string,(Button button, Border swatch, ToolGlyph check)> choices = new();
        private MapFinish saved, draft;
        private bool updating, loading;
        private int revision;

        private void BuildEditor()
        {
            Slider Row(string caption,int maximum,Action<int> change,Func<int> read,string suffix="%",bool background=false)
            {
                var row=new FinishAdjustment(caption,maximum,suffix);
                if(background)blur=row;
                row.AddTo(background?controls:effects);
                var track=row.Track;
                track.ValueChanged+=(s,e)=>
                {
                    if(updating)return;
                    change((int)track.Value);
                    Paint();
                };
                updateRows.Add(()=>track.Value=read());
                return track;
            }
            Row("背景模糊",48,x=>draft.Blur=x,()=>draft.Blur,"",background:true);
            Row("磨砂强度",100,x=>draft.FrostLevel=x,()=>draft.FrostLevel).ToolTip="调节背景的柔化程度和玻璃表面的散射。";
            Row("方块不透明度",100,x=>draft.OpacityPercent=x,()=>draft.OpacityPercent).ToolTip="向右拖动可减少透出的壁纸。50% 是标准玻璃，100% 完全不透底。";
            Row("色彩浓度",100,x=>draft.TintPercent=x,()=>draft.TintPercent).ToolTip="50% 是标准染色。两项都拉满时，分类显示实色，应用沿用图标主色。";
            Row("边缘高光",100,x=>draft.Shine=x,()=>draft.Shine).ToolTip="调整方块的银边和指针反光。调到 0% 可关闭。";

            foreach(var (value,name) in MapFinish.Backgrounds)
            {
                bool custom=value is "picture" or "color";
                var label=value=="picture"?"选择图片":value=="color"?"选择纯色":name;
                var button=Ui.Btn(label,()=>Choose(value)).AddTo(custom?customs:presets);
                var swatch=new Border{CornerRadius=new CornerRadius(6),BorderThickness=new Thickness(1)};
                swatch.SetResourceReference(Border.BorderBrushProperty,"PanelEdge");
                if(value=="picture")swatch.Child=Ui.Glyph(ToolSymbol.Photo,15,"Ink");
                var check=Ui.Glyph(ToolSymbol.Check,13,"Accent");
                check.Margin=new Thickness(0,0,3,0);
                choices.Add(value,(button,swatch,check));
                var caption=Ui.Row(check,new TextBlock{Text=label});
                caption.HorizontalAlignment=HorizontalAlignment.Center;
                button.Content=Ui.Row(swatch,caption);
                button.ToolTip=value=="picture"?"选择本机 JPG、PNG 或 BMP 图片":value=="color"?"自定义纯色壁纸":name;
                button.Margin=new Thickness(4,0,4,0);
                button.FontSize=custom?14:13;
            }
            reset.Click+=(s,e)=>Replace(new MapFinish());
            cancel.Click+=(s,e)=>Discard();
            apply.Click+=(s,e)=>{if(apply.IsEnabled)host.Try(()=>host.SaveMapStyle(draft));};
        }

        // 切换明暗只重绘草稿。只有应用成功或显式放弃时才换回已保存的值。
        internal void Refresh()
        {
            if(saved!=host.MapStyle)Discard();
            else
            {
                if(saved.HasPicture && draft.Mode=="picture" && draft.Picture==null && draft.Path==saved.Path)
                    draft.Picture=saved.Picture;
                Sync();
            }
        }

        internal void Discard()
        {
            saved=host.MapStyle;
            Replace(saved.Copy());
        }

        private void Replace(MapFinish value)
        {
            revision++;
            loading=false;
            draft=value;
            notice.Visibility=Visibility.Collapsed;
            Sync();
        }

        private void Paint()
        {
            preview.Paint(draft);
            if(draft.HasPicture)overviewPaper.Apply(draft);
            else if(overviewPaper.Visibility==Visibility.Visible)overviewPaper.Apply(new MapFinish());
            overviewPaper.Visibility=Ui.Show(draft.HasPicture);
            overview.Source=SkinPreview.Draw(Desk.Dark,draft);
            bool changed=draft.Mode!=saved.Mode || draft.Color!=saved.Color || draft.Blur!=saved.Blur ||
                draft.FrostLevel!=saved.FrostLevel || draft.Transparency!=saved.Transparency ||
                draft.Tint!=saved.Tint || draft.Solid!=saved.Solid || draft.Vibrance!=saved.Vibrance ||
                draft.Shine!=saved.Shine || draft.Mode=="picture" && (draft.Path!=saved.Path || draft.Picture!=saved.Picture);
            apply.IsEnabled=changed && !loading && (draft.Mode!="picture" || draft.HasPicture);
            cancel.IsEnabled=changed || loading || notice.IsVisible;
        }

        private void Sync()
        {
            updating=true;
            try
            {
                foreach(var update in updateRows)update();
                blur.Visibility=Ui.Show(draft.HasPicture);
                bool missing=draft.Mode=="picture" && !draft.HasPicture;
                status.Text=loading?"正在读取图片…":draft.Mode switch
                {
                    "picture"=>missing?"图片不可用，请重选":System.IO.Path.GetFileName(draft.Path),
                    "color"=>draft.Color,
                    _=>Array.Find(MapFinish.Backgrounds,x=>x.Key==draft.Mode).Name
                };
                status.SetResourceReference(TextBlock.ForegroundProperty,!loading && missing?"Ochre":"Sub");
                status.ToolTip=status.Text;
                foreach(var option in choices)
                {
                    var (button,swatch,check)=option.Value;
                    bool selected=option.Key==draft.Mode && !missing;
                    var preset=draft.Copy();
                    preset.Mode=option.Key;
                    swatch.Background=option.Key=="picture" && draft.Picture==null?null:preset.Paper();
                    if(swatch.Child!=null)swatch.Child.Visibility=Ui.Show(draft.Picture==null);
                    check.Visibility=Ui.Show(selected);
                    button.SetResourceReference(Button.BorderBrushProperty,selected?"SelectionEdge":"Edge");
                    button.SetResourceReference(Button.BackgroundProperty,selected?"Mint":"ControlSurface");
                    AutomationProperties.SetItemStatus(button,selected?"已选择":"");
                }
            }
            finally {updating=false;}
            Paint();
        }

        private async void Choose(string mode)
        {
            if(mode=="color")
            {
                using var dialog=new System.Windows.Forms.ColorDialog{FullOpen=true,Color=System.Drawing.ColorTranslator.FromHtml(draft.Color)};
                if(dialog.ShowDialog(new FormsOwner(host))==System.Windows.Forms.DialogResult.OK)SelectColor(dialog.Color);
                return;
            }
            if(mode=="picture")
            {
                var dialog=new OpenFileDialog{Title="选择本机背景图片",Filter="图片|*.jpg;*.jpeg;*.png;*.bmp",CheckFileExists=true};
                if(dialog.ShowDialog(host)==true)await LoadPicture(dialog.FileName);
                return;
            }
            draft.Mode=mode;
            Replace(draft);
        }

        internal void SelectColor(System.Drawing.Color color)
        {
            draft.Color=$"#{color.R:X2}{color.G:X2}{color.B:X2}";
            draft.Mode="color";
            Replace(draft);
        }

        internal async Task LoadPicture(string path)
        {
            int token=++revision;
            loading=true;
            notice.Visibility=Visibility.Collapsed;
            Sync();
            try
            {
                var bitmap=await MapFinish.LoadImage(path);
                if(token!=revision || host.Current!=PageId.Personalization)return;
                draft.Path=path;
                draft.Picture=bitmap;
                draft.Mode="picture";
            }
            catch(Exception ex) when(!MainWindow.FatalPictureError(ex))
            {
                if(token!=revision || host.Current!=PageId.Personalization)return;
                notice.Text=ex is System.IO.InvalidDataException ? ex.Message:"图片无法打开，请重新选择。";
                notice.Visibility=Visibility.Visible;
            }
            loading=false;
            Sync();
        }

        private sealed class FormsOwner : System.Windows.Forms.IWin32Window
        {
            public IntPtr Handle {get;}
            internal FormsOwner(Window owner)=>Handle=new System.Windows.Interop.WindowInteropHelper(owner).Handle;
        }
    }
}
