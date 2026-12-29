using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Automation;
using System.Windows.Threading;

namespace SpaceManager
{
    public partial class VolumeScreen
    {
        private bool fitAll;
        private int firstObject;
        private double rowFraction;
        private int scrollAnchor
        {
            get=>firstObject;
            set{firstObject=value;rowFraction=0;}
        }
        internal bool IsFitAll=>fitAll;
        internal bool IsExpanded=>!fitAll && Kind.Paged(Level) && !Searching && Analysis==null && !Comparing;
        private readonly DispatcherTimer refit=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(95)};
        private bool CanResizeMap=>Host!=null && IsVisible && Analysis==null && !Comparing &&
            !Searching && Kind.Paged(Level) && Host.Shade.IsVisible==false;
        // 正常浏览能看清所有名称时直接铺满画布，更多项目使用虚拟滚动。
        private const double StripHeight=42;
        private Size? FirstViewport()
        {
            if(!Map.Overview || Map.ActualWidth<90 || Board.ActualHeight<100)return null;
            // 总览没有分类路径栏。第一次布局就预留它，避免展开完成后再换成滚动分带。
            double scale=System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleY;
            double Round(double n)=>Math.Round(n*scale)/scale;
            double header=Round(StripHeight)+Round(AddressLine.Margin.Top)+Round(AddressLine.Margin.Bottom);
            double height=Board.ActualHeight-header-Round(Space.Margin.Top)-Round(Space.Margin.Bottom);
            return height>50?new Size(Map.ActualWidth,height):(Size?)null;
        }
        private int ReadableLimit(SpaceNode group=null,Size? viewport=null)
        {
            group??=Map.Group;
            bool files=Kind.ByFile(Level)&&!byLocation;
            var sample=group?.Items.Take(32).ToArray()??Array.Empty<SpaceLeaf>();
            double label=sample.Length==0?0:sample.Average(x=>(x.Name??"").Take(30).Sum(c=>c>255?1d:.56));
            return Map.AutoPage(ActualWidth,ActualHeight,files,Level==Kind.Media||Level==Kind.Project,
                label,files?0:group?.Items.Length??0,Math.Max(1,FontSize/14),viewport);
        }
        private static string RowKey(SpaceLeaf leaf)
        {
            if(leaf==null)return "";
            if(leaf.Product is Installed product)return "app|"+product.Id;
            if(leaf.Source is StoragePart part && part.Entry!=null)return "file|"+part.Entry.Identity;
            if(leaf.App!=null)return "app|"+leaf.App.Id;
            return leaf.Origin+"|"+((leaf.Source as StoragePart)?.Owner??leaf.Id);
        }
        private void SetupDensity()
        {
            Map.SizeChanged+=(s,e)=>QueueRefit();
            Loaded+=(s,e)=>QueueRefit();
            AddressLine.SizeChanged+=(s,e)=>{if(e.WidthChanged && Host!=null)FitPageStrip();};
            IsVisibleChanged+=(s,e)=>{if(IsVisible)QueueRefit();};
            Map.GotKeyboardFocus+=(s,e)=>{if(e.NewFocus is SpaceTile tile)RememberTile(tile);};
            Map.PreviewMouseWheel+=(s,e)=>{
                if(Keyboard.Modifiers!=ModifierKeys.Control || !CanResizeMap || e.Delta==0)return;
                var tile=Ui.Parent<SpaceTile>(e.OriginalSource as DependencyObject);
                if(tile!=null)RememberTile(tile);
                SetMapMode(e.Delta<0,e.GetPosition(Map));e.Handled=true;
            };
            refit.Tick+=(s,e)=>{
                refit.Stop();
                if(!CanResizeMap || waitingForPage || objectCount==0)return;
                FitPageStrip();
                if(HasDrag || Map.Layer?.Playing==true || Slide.Playing || Zoom.Playing || Reveal.Playing){refit.Start();return;}
                RefitMode();
            };
        }
        private void RefitMode()
        {
            // 同一种显示方式内直接调整尺寸，避免每次窗口改变都重新读取文件或销毁方块。
            if(!fitAll && (Map.Expanded!=null)!=(objectCount>ReadableLimit()))Render(false);
            else UpdateDensityUi();
        }
        private void SettleDrivePage()
        {
            if(!CanResizeMap || waitingForPage || objectCount==0)return;
            // 一屏总览的密度已固定，ShowObjects 已同步提交工具栏。随下一帧正常布局即可。
            if(fitAll){refit.Stop();return;}
            Board.UpdateLayout();
            refit.Stop();
            RefitMode();
        }
        internal void QueueRefit()
        {
            if(!CanResizeMap || objectCount==0)return;
            refit.Stop();refit.Start();
        }
        private void RememberTile(SpaceTile tile)
        {
            if(Map.Group?.Name!=Level || Map.Expanded!=null || Map.PageObjects==null || !Kind.Paged(Level))return;
            int i=Map.Tiles.IndexOf(tile);
            if(i>=0 && i<Map.PageObjects.Length && i!=scrollAnchor)scrollAnchor=i;
        }
        private bool DensityKey(KeyEventArgs e)
        {
            if(!CanResizeMap || Keyboard.Modifiers!=ModifierKeys.Control)return false;
            switch(e.Key)
            {
                case Key.OemMinus:case Key.Subtract:SetMapMode(true);break;
                case Key.OemPlus:case Key.Add:case Key.D0:case Key.NumPad0:SetMapMode(false);break;
                default:return false;
            }
            e.Handled=true;return true;
        }
        private void ToggleExpanded(object sender,RoutedEventArgs e)=>SetMapMode(!fitAll);
        private void SetMapMode(bool fit,Point? pivot=null)
        {
            if(!CanResizeMap || fitAll==fit || objectCount==0 || HasDrag)return;
            if(pivot==null && Keyboard.FocusedElement is SpaceTile tile && Map.IsAncestorOf(tile))
                pivot=tile.TranslatePoint(new Point(tile.ActualWidth*.5,tile.ActualHeight*.5),Map);
            var previous=Zoom.Capture();
            refit.Stop();fitAll=fit;
            Render(false);
            Zoom.Begin(previous,fit,pivot);
        }
        private void FitPageStrip()
        {
            if(DensityTools.Visibility!=Visibility.Visible && !Kind.Paged(Level)){PageStrip.MinHeight=0;return;}
            double available=ActualWidth-AddressLine.Margin.Left-AddressLine.Margin.Right;
            double needed=380;
            if(LocationsMode.Visibility==Visibility.Visible)needed+=135;
            if(UsageButton.Visibility==Visibility.Visible && Usage.Visibility==Visibility.Visible)needed+=Usage.MaxWidth;
            bool wrap=available<needed;
            Grid.SetRow(PageStrip,wrap?1:0);
            Grid.SetColumn(PageStrip,wrap?0:1);
            Grid.SetColumnSpan(PageStrip,wrap?3:1);
            PageStrip.HorizontalAlignment=wrap?HorizontalAlignment.Center:HorizontalAlignment.Right;
            PageStrip.MinHeight=StripHeight;
        }
        private void UpdateDensityUi()
        {
            DensityTools.Visibility=Ui.Show(objectCount>0);
            FitPageStrip();
            ExpandAll.Content=fitAll?"滚动浏览":"一屏总览";
            ExpandAll.ToolTip=fitAll?"恢复正常大小并滚动查看全部项目   Ctrl + 0":"等比缩小，在当前窗口看全部方块   Ctrl + −";
            AutomationProperties.SetName(ExpandAll,(string)ExpandAll.Content);
            AutomationProperties.SetHelpText(ExpandAll,(string)ExpandAll.ToolTip);
        }
    }
}
