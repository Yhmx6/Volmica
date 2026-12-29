using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace SpaceManager
{
    public partial class MainWindow
    {
        private readonly DispatcherTimer foldDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        private readonly DispatcherTimer expandDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        private bool navigationOpen;
        private bool keyboardNavigation;
        private ClockGroup navigationClock;
        private double animatedWidth;

        private void PrepareNavigation()
        {
            // 三点始终在最右端。直接移到三点时保持收拢，防止按钮在按下前滑走。
            HomeNav.MouseEnter += (s,e) => { if(!navigationOpen && MoreNav.ContextMenu?.IsOpen!=true)expandDelay.Start(); };
            HomeNav.MouseLeave += (s,e) => expandDelay.Stop();
            MoreNav.MouseEnter += (s,e) => expandDelay.Stop();
            expandDelay.Tick += (s,e) =>
            {
                expandDelay.Stop();
                if(MoreNav.ContextMenu?.IsOpen!=true && NavigationIsland.IsVisible)ShowNavigation(true);
            };
            NavigationIsland.MouseLeave += (s,e) => DelayFold();
            NavigationIsland.PreviewMouseDown += (s,e) => keyboardNavigation=false;
            NavigationIsland.PreviewTouchDown += (s,e) =>
            {
                if (navigationOpen || MoreNav.AreAnyTouchesOver) return;
                ShowNavigation(true);
                // 常驻的返回与更多在第一下触摸就可操作，触摸总览时先展开。
                if (HomeNav.AreAnyTouchesOver) e.Handled=true;
            };
            NavigationIsland.PreviewKeyDown += (s,e) =>
            {
                if(e.Key==Key.Escape && navigationOpen)
                {
                    HomeNav.Focus();
                    keyboardNavigation=false;
                    ShowNavigation(false);
                    e.Handled=true;
                    return;
                }
                keyboardNavigation=true;
                if(!MoreNav.IsKeyboardFocusWithin || e.Key==Key.Tab)ShowNavigation(true);
            };
            NavigationIsland.GotKeyboardFocus += (s,e) =>
            {
                keyboardNavigation=InputManager.Current.MostRecentInputDevice is KeyboardDevice;
                if(keyboardNavigation && !MoreNav.IsKeyboardFocusWithin)ShowNavigation(true);
            };
            NavigationIsland.LostKeyboardFocus += (s,e) => DelayFold();
            foldDelay.Tick += (s,e) =>
            {
                foldDelay.Stop();
                if (NavigationIsland.IsMouseOver || MoreNav.ContextMenu?.IsOpen==true ||
                    keyboardNavigation && NavigationIsland.IsKeyboardFocusWithin) return;
                ShowNavigation(false);
            };
            Closed += (s,e) => {foldDelay.Stop();expandDelay.Stop();StopNavigation();};
        }
        private void DelayFold()
        {
            foldDelay.Stop();
            if(navigationOpen)foldDelay.Start();
        }
        internal void ShowNavigation(bool open)
        {
            expandDelay.Stop();
            foldDelay.Stop();
            if(open==navigationOpen)return;
            navigationOpen=open;
            FitNavigation(true);
        }
        private void StopNavigation()
        {
            var old=navigationClock;
            if(old==null)return;
            navigationClock=null;
            NavigationTray.ApplyAnimationClock(WidthProperty,null);
            NavigationTail.ApplyAnimationClock(OpacityProperty,null);
            PageLocation.ApplyAnimationClock(OpacityProperty,null);
            old.Controller?.Remove();
        }
        private void FitNavigation(bool animate)
        {
            // 三点菜单独立于裁切区域。中间导航展开时，它跟随胶囊右端移动，盘签保持固定。
            double full=HomeNav.Width*(Current is PageId.Stats or PageId.Collections or PageId.Jobs?4:3);
            NavigationSlot.Width=full+MoreNav.Width+36+8;
            // 收拢后在预留区域显示当前位置。设置页本身已有标题，磁盘页保留完整的地图空间。
            PageLocation.Text = Current is PageId.Home or PageId.Settings or PageId.Personalization
                ? "" : (string)nav[(int)Current].Content;
            PageLocation.Margin = new Thickness(HomeNav.Width + MoreNav.Width + 58, 0, 0, 0);
            // 盘签按窗口中心定位。先预留展开的导航、换组箭头、右侧命令和系统按钮。
            double left=Rail.Margin.Left+NavigationSlot.Width, right=Rail.Margin.Right+VolumeScreen.ActionWidth(ActualWidth);
            double reserve=VolumeScreen.AllWidth(ActualWidth)+3*VolumeScreen.TabWidth(ActualWidth)+70;
            double room=Math.Max(0,ActualWidth-left-right-reserve-10);
            double center=immersive?Math.Max(-room,Math.Min(room,left-right)):0;
            // 窄窗把页面工具移到标题栏下方，保留导航展开空间及三枚窗口按钮的原生命中区。
            bool secondRow=NarrowHeader;
            Grid.SetRow(PageBar,secondRow?1:0);
            Grid.SetColumn(PageBar,secondRow?0:1);
            Grid.SetColumnSpan(PageBar,secondRow?3:1);
            PageBar.Margin=secondRow?new Thickness(0,0,Rail.Margin.Left-Rail.Margin.Right,0):
                new Thickness(5+Math.Max(0,-center),0,5+Math.Max(0,center),0);
            double target=navigationOpen?full:HomeNav.Width;
            double start=NavigationTray.Width;
            double opacity=NavigationTail.Opacity;
            if(animate && navigationClock!=null && animatedWidth==target)return;
            animatedWidth=target;
            StopNavigation();
            double distance=Math.Abs(start-target);
            bool play=animate && distance>.1 && MotionEnabled;
            NavigationTray.Width=play?start:target;
            NavigationTail.Opacity=play?opacity:navigationOpen?1:0;
            PageLocation.Opacity=play || navigationOpen ? 0 : 1;
            NavigationTail.IsHitTestVisible=navigationOpen;
            KeyboardNavigation.SetTabNavigation(NavigationTail,navigationOpen?KeyboardNavigationMode.Continue:KeyboardNavigationMode.None);
            if(!play)return;
            double portion=Math.Min(1,distance/Math.Max(1,full-HomeNav.Width));
            double ms=(navigationOpen?212:174)*(.46+.54*Math.Sqrt(portion));
            var duration=TimeSpan.FromMilliseconds(ms);
            IEasingFunction ease=navigationOpen
                ? new CubicEase{EasingMode=EasingMode.EaseOut}
                : new CubicEase{EasingMode=EasingMode.EaseInOut};
            // 同一时钟驱动宽度和文字。首帧保留原值，直到完成才把终点写回控件。
            var width=new DoubleAnimation(start,target,duration){EasingFunction=ease};
            var tail=new DoubleAnimation(opacity,navigationOpen?1:0,duration){
                EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}};
            var title=new DoubleAnimation(0,navigationOpen?0:1,TimeSpan.FromMilliseconds(ms*.34)){
                BeginTime=TimeSpan.FromMilliseconds(ms*.66)};
            var pass=new ParallelTimeline{Children={width,tail,title}};
            var clock=navigationClock=pass.CreateClock();
            clock.Completed+=(s,e)=>{if(clock==navigationClock)FitNavigation(false);};
            NavigationTray.ApplyAnimationClock(WidthProperty,(AnimationClock)clock.Children[0]);
            NavigationTail.ApplyAnimationClock(OpacityProperty,(AnimationClock)clock.Children[1]);
            PageLocation.ApplyAnimationClock(OpacityProperty,(AnimationClock)clock.Children[2]);
        }
    }
}
