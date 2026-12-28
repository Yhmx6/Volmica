using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace SpaceManager
{
    // 目录、搜索结果和旧快照列表共用固定行高的连续视口。只创建当前可见行及两侧少量缓冲。
    internal sealed class ScrollingRows : ScrollViewer
    {
        private int total;
        private readonly double pitch;
        private readonly Canvas surface=new Canvas();
        private readonly SortedDictionary<int,(FrameworkElement element,ButtonBase button)> rows=
            new SortedDictionary<int,(FrameworkElement,ButtonBase)>();
        private readonly Func<int,(FrameworkElement,ButtonBase)> build;
        private int pendingFocus=-1;
        private double wanted;
        private bool ready;
        private FrameworkElement message;
        private int missing=-1;
        internal RowRange Range { get;private set; }
        internal Action Changed;
        internal IEnumerable<Button> Buttons=>rows.Values.Select(r=>r.button).OfType<Button>();
        internal int FocusIndex=>rows.FirstOrDefault(k=>k.Value.element.IsKeyboardFocusWithin).Key;
        internal bool RowFocused=>rows.Values.Any(r=>r.element.IsKeyboardFocusWithin);
        internal int Step=>Math.Max(1,(int)Math.Floor(ViewportHeight/pitch));
        internal ScrollingRows(int count,double height,double offset,Func<int,(FrameworkElement,ButtonBase)> factory)
        {
            total=count;pitch=height;build=factory;wanted=offset;
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;
            CanContentScroll=false;PanningMode=PanningMode.VerticalOnly;
            Background=Brushes.Transparent;
            Content=surface;surface.Height=count*pitch;
            AutomationProperties.SetName(this,"连续列表，共 "+count.ToString("N0")+" 项");
            Loaded+=(s,e)=>{ready=true;ScrollToVerticalOffset(wanted);UpdateRows(wanted);};
            ScrollChanged+=(s,e)=>{
                if(e.OriginalSource!=this || !ready)return;
                UpdateRows(VerticalOffset);
            };
            PreviewMouseDown+=(s,e)=>pendingFocus=-1;
            PreviewMouseWheel+=(s,e)=>pendingFocus=-1;
            WheelMotion.Attach(this);
            Unloaded+=(s,e)=>{ready=false;pendingFocus=-1;};
        }
        internal void ResizeCount(int count)
        {
            if(count<0)throw new ArgumentOutOfRangeException(nameof(count));
            total=count;surface.Height=total*pitch;
            AutomationProperties.SetName(this,"连续列表，共 "+count.ToString("N0")+" 项");
            UpdateRows();
        }
        internal void ResetRows()
        {
            rows.Clear();surface.Children.Clear();message=null;
            UpdateRows();
        }
        internal void UpdateRows()=>UpdateRows(wanted);
        private void UpdateRows(double offset)
        {
            if(ViewportHeight<1 || ViewportWidth<1)return;
            Range=new RowRange(total,pitch,ViewportHeight,offset);wanted=Range.Offset;
            foreach(int i in rows.Keys.Where(n=>n<Range.Start || n>=Range.End).ToArray())
            {
                surface.Children.Remove(rows[i].element);
                rows.Remove(i);
            }
            missing=-1;
            for(int i=Range.Start;i<Range.End;i++)
            {
                if(!rows.TryGetValue(i,out var row))
                {
                    row=build(i);
                    if(row.element==null)
                    {
                        if(missing<0 || i==Range.First)missing=i;
                        continue;
                    }
                    rows.Add(i,row);
                    row.element.Height=pitch;
                    Canvas.SetTop(row.element,i*pitch);
                    if(row.button!=null)KeyboardNavigation.SetTabIndex(row.button,i);
                    surface.Children.Add(row.element);
                }
                row.element.Width=ViewportWidth;
            }
            if(message!=null){surface.Children.Remove(message);message=null;}
            Changed?.Invoke();
            if(pendingFocus>=0 && rows.TryGetValue(pendingFocus,out var next) && next.button!=null)
            {
                int index=pendingFocus;
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                    if(index!=pendingFocus || !next.button.IsVisible || !next.button.IsEnabled ||
                       !rows.TryGetValue(index,out var attached) || attached.button!=next.button)return;
                    pendingFocus=-1;
                    next.button.Focus();
                }));
            }
        }
        internal void Notice(string text,Action retry=null)
        {
            if(missing<0)return;
            if(message!=null)surface.Children.Remove(message);
            message=retry==null?(FrameworkElement)Ui.Text(text,"Hint"):Ui.Btn(text,retry,"Quiet");
            message.Width=Math.Max(1,ViewportWidth-20);message.Height=pitch;
            Canvas.SetLeft(message,10);Canvas.SetTop(message,missing*pitch);
            surface.Children.Add(message);
        }
        internal void Go(int index,bool focus)
        {
            (Window.GetWindow(this) as MainWindow)?.Wheel.Cancel(this);
            if(total==0)return;
            index=RowRange.Target(total,index,0);
            pendingFocus=focus?index:-1;
            double top=index*pitch,bottom=top+pitch;
            double y=!focus || ViewportHeight<1 || top<wanted?top:bottom>wanted+ViewportHeight?bottom-ViewportHeight:wanted;
            wanted=Math.Min(Math.Max(0,total*pitch-ViewportHeight),Math.Max(0,y));
            ScrollToVerticalOffset(wanted);
            UpdateRows(wanted);
        }
    }
}
