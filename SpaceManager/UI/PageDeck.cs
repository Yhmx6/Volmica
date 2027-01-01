using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace SpaceManager
{
    // 每个工作区最多挂载一棵控件树。撤出布局和命中测试时保留虚拟列表的容器与滚动锚点。
    public sealed class PageDeck : Grid
    {
        internal FrameworkElement Content {get;private set;}
        internal void Display(FrameworkElement page)
        {
            if(Content==page)return;
            if(Content!=null)Content.Visibility=Visibility.Collapsed;
            if(page.Parent==null)Children.Add(page);
            Content=page;
            page.Visibility=Visibility.Visible;
        }
    }

    public partial class MainWindow
    {
        private bool checkingPage;
        private DispatcherOperation pendingPage;
        private bool categoryPending;
        private readonly HashSet<PageId> fresh=new HashSet<PageId>();
        private readonly Dictionary<PageId,WeakReference<FrameworkElement>> lastFocus=new Dictionary<PageId,WeakReference<FrameworkElement>>();
        private int visit;

        private void InvalidatePages()
        {
            otherFilesChanged?.Invoke();
            fresh.Clear();
            if(views.TryGetValue(PageId.Home,out var x))
            {
                var home=(HomeView)x;
                home.Surface?.DropDriveCache();
                home.DiscardWarmRows();
                QueuePreparation();
            }
        }

        // 只预建没有标题栏、没有后台任务的外壳。挂载、读数据和恢复焦点仍在真正导航时发生。
        private readonly Dictionary<PageId,ISpaceView> warmViews=new Dictionary<PageId,ISpaceView>();
        private static readonly PageId[] warmOrder={PageId.Files,PageId.Settings,PageId.Personalization,PageId.Collections};
        private int warmStep,previewStep;
        private ISpaceView TakeWarmView(PageId id)
        {
            if(!warmViews.TryGetValue(id,out var page))return null;
            warmViews.Remove(id);
            if(page is FilesView files)files.AttachCommands();
            return page;
        }
        internal bool WarmNextPage()
        {
            if(shuttingDown || !initialized || !views.ContainsKey(PageId.Home))return false;
            if(pendingPage!=null || pageArrival.Playing)return true;
            if(warmStep<warmOrder.Length)
            {
                var id=warmOrder[warmStep++];
                if(!views.ContainsKey(id))
                {
                    var view=warmViews[id]=id==PageId.Files?new FilesView(this,prepareOnly:true):BuildView(id);
                    if(view is CollectionsView library)library.PrepareList();
                }
                return true;
            }
            if(previewStep<1 && warmViews.ContainsKey(PageId.Personalization) && MapStyle.Mode=="default")
            {
                previewStep++;
                SkinPreview.Draw(Desk.Dark,MapStyle);
                return true;
            }
            if(warmViews.TryGetValue(PageId.Personalization,out var appearance) && ((SettingsView)appearance).WarmAppearance())return true;
            if(warmViews.TryGetValue(PageId.Settings,out var settings) && ((SettingsView)settings).WarmGroup())return true;
            return !views.ContainsKey(PageId.Apps) && Home.WarmRows();
        }
        private void CheckPage(PageId id)
        {
            if(nav[(int)id].IsChecked==true)return;
            checkingPage=true;
            try{nav[(int)id].IsChecked=true;}
            finally{checkingPage=false;}
        }
        private void CancelPendingPage()
        {
            if(pendingPage==null)return;
            pendingPage.Abort();
            pendingPage=null;
            if(categoryPending)
            {
                categoryPending=false;
                Home.Surface.Reveal.Stop();
                PageLocation.Text="";
            }
            PagePending.Visibility=Visibility.Collapsed;
        }
        // 先显示目的地，再构建首次使用的控件。即使关闭动画也先允许 WPF 绘制选中态。
        // 快速改选会撤回旧请求，定位参数和目标页一起生效。
        internal void RequestPage(PageId id,Action prepare=null)
        {
            void ShowTarget(){prepare?.Invoke();Navigate(id);}
            CancelPendingPage();
            if(Current==id || fresh.Contains(id)){ShowTarget();return;}
            CheckPage(id);
            if(nav[(int)id].IsVisible)PageSelection.Select(nav[(int)id]);
            AfterSelection(nav[(int)id].Content as string??"",ShowTarget, KeepsPageTab(id));
        }
        internal void FirstCategory(string label,Action render)
        {
            CancelPendingPage();
            CheckPage(PageId.Home);
            categoryPending=true;
            AfterSelection(label,()=>
            {
                categoryPending=false;
                PageLocation.Text="";
                if(Current==PageId.Home)render();
            });
        }
        private void AfterSelection(string label,Action show,bool keepsTab=false)
        {
            PageLocation.Text=keepsTab?"":label;
            System.Windows.Automation.AutomationProperties.SetName(PagePending,"正在打开"+label);
            PagePending.Visibility=Visibility.Visible;
            pendingPage=Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>
            {
                pendingPage=null;
                PagePending.Visibility=Visibility.Collapsed;
                if(shuttingDown)return;
                show();
            }));
        }
        private void LeavePage(PageId page)
        {
            visit++;
            if(!views.TryGetValue(page,out var old))return;
            if(Keyboard.FocusedElement is FrameworkElement focus && ((FrameworkElement)old).IsAncestorOf(focus))
                lastFocus[page]=new WeakReference<FrameworkElement>(focus);
            switch(old)
            {
                case HomeView home: home.Suspend(); break;
                case FilesView files: files.Suspend(); break;
                case CollectionsView library: library.Stop(); break;
                case StatsView stats: stats.Suspend(); break;
                case JobsView jobs: jobs.Suspend(); break;
                case SettingsView settings when page==PageId.Personalization: settings.LeaveAppearance(); break;
            }
        }
        private void RestorePageFocus(PageId page)
        {
            if(!IsActive || !lastFocus.TryGetValue(page,out var prior))return;
            int token=visit;
            var control=Keyboard.FocusedElement;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>
            {
                if(token!=visit || !IsActive || shuttingDown || Shade.IsVisible || RelationHost.IsVisible ||
                    Keyboard.FocusedElement!=control || NavigationIsland.IsKeyboardFocusWithin ||
                    !prior.TryGetTarget(out var target) || !target.IsVisible || !target.IsEnabled ||
                    !target.Focusable || !ContentArea.Content.IsAncestorOf(target))return;
                target.Focus();
            }));
        }
        private void PresentPage(PageId id,ISpaceView view,bool changed)
        {
            bool reuse=changed && fresh.Contains(id);
            fresh.Remove(id);
            switch(view)
            {
                case HomeView home when reuse && home.Resume():break;
                case FilesView files when reuse && files.Resume():break;
                case StatsView stats when reuse && History.Loaded && !History.Loading && stats.Refresh.IsEnabled:break;
                case SettingsView _ when reuse:break;
                case JobsView jobs when reuse && jobs.UpToDate:break;
                case CollectionsView library:
                    if(!reuse || !library.CanResume())library.OpenPage();
                    break;
                default:view.Reload();break;
            }
            fresh.Add(id);
        }
    }
}
