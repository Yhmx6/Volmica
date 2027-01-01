using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SpaceManager
{
    public partial class MainWindow
    {
        private readonly Arrival railArrival=new Arrival(), actionArrival=new Arrival(), titleArrival=new Arrival();
        private readonly Arrival paperBlend=new Arrival(), departure=new Arrival(), resultArrival=new Arrival();
        private readonly Arrival menuArrival=new Arrival(), selectionArrival=new Arrival();
        private void PrepareFeedback()
        {
            SystemParameters.StaticPropertyChanged+=SystemMotionChanged;
            AddHandler(ListBox.SelectionChangedEvent,new SelectionChangedEventHandler(SelectionChanged),true);
            AddHandler(ContextMenuOpeningEvent,new ContextMenuEventHandler(MenuOpening),true);
        }

        private void SystemMotionChanged(object sender,PropertyChangedEventArgs e)
        {
            if(e.PropertyName!=nameof(SystemParameters.ClientAreaAnimation) && e.PropertyName!=nameof(SystemParameters.HighContrast))return;
            if(Dispatcher.HasShutdownStarted)return;
            Dispatcher.BeginInvoke(new Action(()=>
            {
                if(shuttingDown || !initialized)return;
                MotionPreferenceChanged();
                RefreshBackdrop();
                Home.Surface.ThemeChanged();
            }));
        }
        private void StopOverlays()
        {
            paperBlend.Stop();
            if(PriorPaper.Visibility==Visibility.Visible)ClearPaper();
            departure.Stop();
            menuArrival.Stop();resultArrival.Stop();selectionArrival.Stop();
        }
        private void StopTransitions()
        {
            EndFade();notice.Stop();StopOverlays();
            if(navigationClock!=null)FitNavigation(false);
            ResetToolbar?.Invoke();
        }
        internal static (double x,double y,int ms) PagePath(PageId from,PageId to)
        {
            if(to==PageId.Home)return (-15,0,176);
            if(to is PageId.Settings or PageId.Personalization)return (0,10,212);
            if(from is PageId.Settings or PageId.Personalization)return (0,-7,174);
            if(to is PageId.Collections or PageId.Jobs or PageId.Stats)return (0,5,180);
            return (to==PageId.Files && from!=PageId.Home?-16:16,0,194);
        }
        private void EnterPage(PageId from,PageId to)
        {
            var tail=pageArrival.Offset;
            bool moving=pageArrival.Playing;
            EndFade();
            if(!MotionEnabled)return;
            var (x,y,ms)=PagePath(from,to);
            // 快速折返只走余下的距离。所有坐标均为 DIP，窗口外框与背景不参与平移。
            if(moving)
            {
                x=x*.66+tail.X*.34;
                y=y*.66+tail.Y*.34;
                ms=Math.Max(160,ms-20);
            }
            pageArrival.Begin(ContentArea,x,y,ms,moving?.91:.81);
            if(PageLocation.Text.Length!=0)titleArrival.Begin(LocationLayer,x*.4,y*.45,ms-20,.73);
            railArrival.Begin(PageBar,x*.34,y*.5,ms,.82);
            if(ActionsTray.Visibility==Visibility.Visible)actionArrival.Begin(ActionsTray,x*.28,y*.5,ms,.82);
        }

        private void PreparePaper()
        {
            if(!MotionEnabled || !IsVisible)return;
            if(Wallpaper.IsVisible)
            {
                // 只保留上一张壁纸的画刷和纹理引用。不要为过渡计算第二份折射场或截取窗口。
                var prior=new MapBackdrop();
            prior.Apply(MapStyle,reading:!immersive);
                PriorPaper.Children.Add(prior);
            }
            else PriorPaper.Background=(Brush)FindResource("WindowLight");
            PriorPaper.Visibility=Visibility.Visible;
        }
        private void ClearPaper()
        {
            PriorPaper.Visibility=Visibility.Collapsed;
            PriorPaper.Children.Clear();
            PriorPaper.Background=null;
        }
        private void BlendPaper(bool theme)
        {
            if(PriorPaper.Visibility!=Visibility.Visible)return;
            paperBlend.Begin(PriorPaper,0,0,theme?292:268,1,outgoing:true,done:ClearPaper);
            if(theme)pageArrival.Begin(ContentArea,0,0,268,.79);
        }

        internal void DismissPanel()
        {
            if(!Shade.IsVisible)return;
            departure.Stop();
            if(RestoreObjectLayer(true))return;
            bool side=Drawer.HorizontalAlignment==HorizontalAlignment.Right;
            // 先释放模态层和旧命令。只让冻结绘图离场，不延迟取消，也不让旧控件再接收输入。
            var position=Drawer.TranslatePoint(new Point(),Shade);
            var prior=MotionEnabled && side?MapFrame.Record(Drawer):null;
            HideDrawer();
            if(prior==null)return;
            PriorPanel.Width=prior.Width;PriorPanel.Height=prior.Height;
            Canvas.SetLeft(PriorPanel,position.X);
            Canvas.SetTop(PriorPanel,position.Y);
            PriorPanel.Source=prior;
            Departure.Visibility=Visibility.Visible;
            departure.Begin(PriorPanel,20,0,172,1,outgoing:true,done:()=>
            {
                Departure.Visibility=Visibility.Collapsed;
                PriorPanel.Source=null;
            });
        }
        internal void ShowResults(UIElement target)
        {
            if(!target.IsVisible || !MotionEnabled || pageArrival.Playing || Shade.IsVisible)return;
            resultArrival.Begin(target,0,3,136,.87);
        }
        private void SelectionChanged(object sender,SelectionChangedEventArgs e)
        {
            if(e.OriginalSource is not ListBox box || !box.IsKeyboardFocusWithin || !box.IsVisible ||
                e.AddedItems.Count!=1 || pageArrival.Playing || !MotionEnabled)return;
            if(box.ItemContainerGenerator.ContainerFromItem(e.AddedItems[0]) is ListBoxItem row && row.IsVisible)
                selectionArrival.Begin(row,0,0,112,.75);
        }
        private void MenuOpening(object sender,ContextMenuEventArgs e)
        {
            if(e.OriginalSource is not FrameworkElement item || !MotionEnabled)return;
            int ticket=visit;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>
            {
                if(ticket!=visit || shuttingDown)return;
                for(DependencyObject next=item;next is FrameworkElement node;next=VisualTreeHelper.GetParent(node))
                    if(node.ContextMenu?.IsOpen==true){MenuFeedback(node.ContextMenu);return;}
            }));
        }
        private void MenuFeedback(ContextMenu menu)
        {
            if(MotionEnabled)menuArrival.Begin(menu,0,3,126,.84);
        }
    }
}
