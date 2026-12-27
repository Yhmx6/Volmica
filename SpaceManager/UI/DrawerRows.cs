using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SpaceManager
{
    // 抽屉只承担表头和页脚之间的剩余高度。列表到达首尾后交回外层，窄窗下仍能滚动到后面的表单。
    internal static class DrawerRows
    {
        internal static ScrollingRows Attach(MainWindow owner,ScrollingRows list,int count,
            double reserved,double min,double max)=>Attach(owner,list,()=>count,reserved,min,max);

        internal static ScrollingRows Attach(MainWindow owner,ScrollingRows list,Func<int> count,
            double reserved,double min,double max)
        {
            Ui.FitListHeight(owner,list,reserved,min,max);
            list.PreviewMouseWheel+=(s,e)=>
            {
                if(e.Handled || e.Delta==0)return;
                bool CanScroll(ScrollViewer v)=>e.Delta<0?v.VerticalOffset<v.ScrollableHeight-.5:v.VerticalOffset>.5;
                if(CanScroll(list))return;
                var outer=Ui.Parent<ScrollViewer>(VisualTreeHelper.GetParent(list));
                if(outer==null || !CanScroll(outer))return;
                if(Keyboard.Modifiers==ModifierKeys.None && Mouse.Captured==null &&
                    owner.Wheel.Move(outer,e.Delta,SystemParameters.WheelScrollLines))
                {e.Handled=true;return;}
                var wheel=new MouseWheelEventArgs(e.MouseDevice,e.Timestamp,e.Delta){RoutedEvent=Mouse.MouseWheelEvent};
                outer.RaiseEvent(wheel);e.Handled=wheel.Handled;
            };
            list.PreviewKeyDown+=(s,e)=>
            {
                if(e.Handled || Keyboard.Modifiers!=ModifierKeys.None || !list.IsKeyboardFocusWithin)return;
                int n=count();
                if(n<=0)return;
                int delta=e.Key switch
                {
                    Key.Home=>-n,Key.End=>n,Key.Up=>-1,Key.Down=>1,
                    Key.PageUp=>-list.Step,Key.PageDown=>list.Step,_=>0
                };
                if(delta==0)return;
                int start=list.RowFocused?list.FocusIndex:list.Range.First;
                list.Go(RowRange.Target(n,start,delta),true);
                e.Handled=true;
            };
            return list;
        }
    }
}
