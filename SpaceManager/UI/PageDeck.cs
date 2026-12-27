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
        private readonly HashSet<PageId> fresh=new HashSet<PageId>();
        private readonly Dictionary<PageId,WeakReference<FrameworkElement>> lastFocus=new Dictionary<PageId,WeakReference<FrameworkElement>>();
        private int visit;

        private void InvalidatePages()=>fresh.Clear();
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
            PagePending.Visibility=Visibility.Collapsed;
        }
        // 仅交互式首次打开先给导航一帧。代码定位、启动及无动画模式仍可立即操作目标页。
        internal void RequestPage(PageId id,Action prepare=null)
        {
            void ShowTarget(){prepare?.Invoke();Navigate(id);}
            CancelPendingPage();
            if(Current==id || views.ContainsKey(id) || !MotionEnabled){ShowTarget();return;}
            CheckPage(id);
            PagePending.Visibility=Visibility.Visible;
            if(nav[(int)id].IsVisible)PageSelection.Select(nav[(int)id]);
            pendingPage=Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>
            {
                pendingPage=null;
                PagePending.Visibility=Visibility.Collapsed;
                if(shuttingDown)return;
                ShowTarget();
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
                case CollectionsView library when reuse && library.CanResume():break;
                default:view.Reload();break;
            }
            fresh.Add(id);
        }
    }
}
