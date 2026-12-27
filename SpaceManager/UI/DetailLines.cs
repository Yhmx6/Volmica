using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    // 旧快照检索和尾项共享地图中的连续列表。Page 仅为返回时保存的首个可见行号。
    internal sealed class DetailLines : Panel
    {
        private readonly SpaceLeaf[] entries;
        private readonly ScrollingRows list;
        private readonly bool files;
        private const double RowHeight=40;
        internal int Page { get; private set; }
        internal int PageSize=>list.Range.End-list.Range.Start;
        internal DetailLines(SpaceLeaf[] items,List<SpaceTile> tiles,Brush ink,Action<SpaceTile,int> onMake,
            int page=0,Action<int> onPage=null,Action onClear=null,bool isFiltered=false)
        {
            entries=items;
            files=items.FirstOrDefault()?.File!=null;
            Page=page;
            ClipToBounds=true;
            UseLayoutRounding=false;
            list=new ScrollingRows(items.Length,RowHeight,page*RowHeight,i=>{
                var tile=new SpaceTile(SpaceNode.One(items[i]),ink,isFiltered,!items[i].Bytes.HasValue){Line=true};
                onMake(tile,i);
                return (tile,tile);
            });
            list.Changed=()=>{
                if(Parent==null)return;
                if(Page!=list.Range.First)
                {
                    onClear?.Invoke();
                    Page=list.Range.First;onPage?.Invoke(Page);
                }
                tiles.Clear();tiles.AddRange(list.Buttons.Cast<SpaceTile>());
                InvalidateVisual();
            };
            Children.Add(list);
        }
        internal void FocusFirst()=>list.Go(0,true);
        internal void RestoreFocus(string key)
        {
            if(string.IsNullOrEmpty(key))return;
            int index=Array.FindIndex(entries,item=>Info.CI.Equals("id:"+item.Id,key));
            if(index>=0)list.Go(index,true);
        }
        internal void Move(int offset)=>list.Go(RowRange.Target(entries.Length,Page,offset),false);
        internal void Fit(double height)
        {
            // 父画布在测量和排列时调用。只在标题栏下方保留可滚动的视口。
            list.MaxHeight=Math.Max(1,height-27);
        }
        protected override Size MeasureOverride(Size constraint)
        {
            list.Measure(new Size(constraint.Width,Math.Max(1,constraint.Height-27)));
            return new Size();
        }
        protected override Size ArrangeOverride(Size size)
        {
            list.Arrange(new Rect(0,27,size.Width,Math.Max(0,size.Height-27)));
            return size;
        }
        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if(!e.Handled && Keyboard.Modifiers==ModifierKeys.None &&
               e.Key is Key.Home or Key.End or Key.PageDown or Key.PageUp or Key.Up or Key.Down)
            {
                int current=list.RowFocused?list.FocusIndex:Page;
                int delta=e.Key switch{
                    Key.Home=>-entries.Length,Key.End=>entries.Length,
                    Key.PageDown=>list.Step,Key.PageUp=>-list.Step,Key.Up=>-1,_=>1};
                list.Go(RowRange.Target(entries.Length,current,delta),true);
                e.Handled=true;
            }
            base.OnPreviewKeyDown(e);
        }
        protected override void OnRender(DrawingContext dc)
        {
            double w = list.ViewportWidth>0?list.ViewportWidth:ActualWidth, h = ActualHeight;
            if (w < 60 || h < 30) return;
            double px = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var ink = Desk.Dim;
            dc.DrawRoundedRectangle(Desk.Subtle,null,new Rect(0,0,w,26),6,6);
            Write(dc,"名称   " + entries.Length,10,13,w*.55,12,ink,px,Strong);
            if (w>530)
            {
                Write(dc,files?"标签":"所属类型",w*.49,13,w*.16,12,ink,px,Strong);
                Write(dc,files?"修改时间":"安装类型",w*.667,13,w*.16,12,ink,px,Strong);
            }
            Write(dc,files ? "大小" : "本盘占用",w*.6,13,w*.4-9,12,ink,px,Strong,TextAlignment.Right);
        }
    }
}

