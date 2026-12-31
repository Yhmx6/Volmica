using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    internal sealed partial class DriveData
    {
        // 比较使用每盘独立的视图。缺少当前分类时也保留该层，防止 Bind / Patch 退回整盘。
        internal string PrepareComparison(string level)
        {
            if(!Kind.Paged(level))return "";
            var group=Group(level);
            if(group?.Items.Length>0)return "";
            if(group==null)Groups.Add(SpaceNode.Group("section:"+level,level,Array.Empty<SpaceLeaf>()));
            if(!Disk.Online)return "磁盘已离线";
            if(!Disk.Supported)return "暂不支持扫描";
            if(Disk.IndexError!=null || Disk.NeedsCheck)return "索引待核对";
            if(!Classified)return "尚未扫描";
            return "暂无已计量的"+Kind.Display(level);
        }
        internal static (int count,long? bytes,bool partial) ComparisonTotal(IEnumerable<DriveData> page,string level)
        {
            var online=page.Where(v=>v.Disk.Online && v.Disk.Total>0 && !string.IsNullOrEmpty(v.Disk.Id))
                .GroupBy(v=>v.Disk.Id,Info.CI).Select(g=>g.OrderByDescending(v=>v.Disk.Generation).First()).ToArray();
            long? bytes=null;
            bool partial=false;
            foreach(var view in online)
            {
                var group=view.Group(level);
                bool uncertain=!view.Classified || view.Stale || view.Disk.Legacy || !view.Disk.Supported;
                partial|=uncertain || group?.Partial==true;
                if(group?.Bytes==null && uncertain)continue;
                long value=group?.Bytes??0,total=bytes??0;
                if(value>long.MaxValue-total)return (online.Length,null,true);
                bytes=total+value;
            }
            return (online.Length,bytes,partial);
        }

        // 盘内方块分别归一化。盘间只比较同一品类、同一组可核实的在线读数。
        internal static long? ComparisonPart(Volume disk,SpaceNode group,long? knownTotal)
        {
            if(group==null || group.Partial || !knownTotal.HasValue || knownTotal<=0 ||
                !disk.Online || disk.Total<=0 || string.IsNullOrEmpty(disk.Id) || !disk.Supported ||
                disk.Generation<=0 || disk.Legacy || disk.NeedsCheck || disk.IndexError!=null)return null;
            long? part=group.Bytes??(group.Items.Length==0 ? 0L : (long?)null);
            return part>=0 && part<=knownTotal ? part : null;
        }
    }

    public partial class VolumeScreen
    {
        private readonly UniformGrid comparison=new UniformGrid{Visibility=Visibility.Collapsed};
        private readonly List<DiskCanvas> compareMaps=new List<DiskCanvas>();
        internal bool Comparing=>comparison.IsVisible;
        internal bool Columns {get;private set;}
        internal IReadOnlyList<DiskCanvas> Views=>compareMaps;
        private string comparisonCategory="";
        private long? comparisonSum;
        private string ComparisonLevel=>comparison.Visibility==Visibility.Visible?comparisonCategory:Kind.Paged(Level)?Level:"";
        private string ComparisonLabel=>ComparisonLevel==""?"分盘比较":Kind.Display(ComparisonLevel)+" · 分盘比较";
        internal void ShowComparison(bool columns)
        {
            Zoom.Stop();
            if(Searching) DismissSearch(false);
            ReadingArea.Visibility=Visibility.Collapsed;
            BackButton.Visibility=Visibility.Visible;
            Space.Visibility=Visibility.Visible;
            SpaceTools.Visibility=Visibility.Collapsed;
            bool opening=comparison.Visibility!=Visibility.Visible;
            if(opening)
            {
                comparisonCategory=ComparisonLevel;
                StopObjectPage();
                Reveal.Stop();
            }
            Columns=columns;
            comparison.Visibility=Visibility.Visible;
            if(comparison.Parent==null)Space.Children.Add(comparison);
            Map.Visibility=Visibility.Collapsed;
            Host.Db.Toggle("compareVertical",columns);
            if(opening)ComparisonTools();
            RefreshComparison();
            Host.FadeView(comparison);
        }
        private RadioButton compareColumns,compareRows;
        private void ComparisonTools()
        {
            Trail.Children.Clear();
            var label=Ui.Text(ComparisonLabel,"SectionTitle","Ink",14);
            label.Margin=new Thickness(5,0,14,0);
            Trail.Children.Add(label);
            var strip=new UniformGrid{Rows=1};
            KeyboardNavigation.SetDirectionalNavigation(strip,KeyboardNavigationMode.Cycle);
            RadioButton Mode(bool columns,string name,ToolSymbol symbol)
            {
                var choice=new RadioButton{
                    Style=Ui.Style("Segment"),ToolTip=name,IsChecked=Columns==columns,
                    Content=new ToolGlyph{Symbol=symbol,Width=17,Height=17},
                    Width=36,Height=27,Padding=new Thickness(0)
                };
                AutomationProperties.SetName(choice,name);
                choice.Checked+=(s,e)=>{if(Comparing && Columns!=columns)ShowComparison(columns);};
                strip.Children.Add(choice);
                return choice;
            }
            compareColumns=Mode(true,"竖排比较",ToolSymbol.Columns);
            compareRows=Mode(false,"横排比较",ToolSymbol.Rows);
            Trail.Children.Add(new Border{Style=Ui.Style("SegmentBox"),Padding=new Thickness(2),Child=SelectionRail.Group(strip)});
            Host.QueuePaperInk();
        }
        private double ComparisonHeading=>Math.Max(134,Math.Min(184,ActualWidth*.165));
        private void FitComparison()
        {
            if(Columns || !Comparing)return;
            foreach(var plot in compareMaps)
                if(plot.Parent is Grid grid && grid.ColumnDefinitions.Count>0)
                    grid.ColumnDefinitions[0].Width=new GridLength(ComparisonHeading);
        }
        private static bool ComparisonKnown(Volume d)=>d.Online && d.WholeVolumeKnown && d.Total>0 && d.Free>=0 && d.Free<=d.Total;
        private static string ComparisonAmount(Volume d)
        {
            if(!d.Online)return d.Generation>0?"上次索引":"暂无索引";
            if(d.Total<=0 || d.WholeVolumeKnown && !ComparisonKnown(d))return "容量待核实";
            if(!d.WholeVolumeKnown)return "账户可用 "+Desk.Amount(d.Available);
            return Desk.Amount(d.Used)+" / "+Desk.Amount(d.Total);
        }
        private static string ComparisonValue(Volume d)
        {
            if(!d.Online)return "离线";
            return ComparisonKnown(d)?Desk.Percent(d.Used,d.Total):"待核实";
        }
        private static (string value,string caption) CategoryMetric(Volume d,SpaceNode group)
        {
            string value=group.Bytes.HasValue?(group.Partial?"≥ ":"")+Desk.Amount(group.Bytes):
                d.Online && d.Supported && d.Generation>0 && !d.NeedsCheck && d.IndexError==null?"0 B":"—";
            string caption=!d.Online?"离线 · 上次结果":d.IndexError!=null || d.NeedsCheck?"待核对":
                d.Legacy?"旧版汇总":!d.Supported?"不支持扫描":d.Generation==0?"尚未扫描":Kind.Display(group.Name);
            return (value,caption);
        }
        private void DescribeComparison(MapButton title,Volume d,SpaceNode group)
        {
            string name=d.Name+"  "+Desk.Label(d);
            if(group!=null)
            {
                var (value,caption)=CategoryMetric(d,group);
                string category=Kind.Display(group.Name);
                string text=name+"，"+category+" "+value+(caption==category?"":" · "+caption);
                if(DriveData.ComparisonPart(d,group,comparisonSum) is long part)
                    text+="，占本组"+category+"的 "+Desk.Percent(part,comparisonSum);
                title.Describe(text,text+"\n打开"+d.Name+"的"+category);
                title.InvalidateVisual();
                return;
            }
            string metric=ComparisonKnown(d)?"已用 "+ComparisonAmount(d)+"   "+ComparisonValue(d):
                !d.Online?"离线 · "+ComparisonAmount(d):ComparisonAmount(d);
            title.Describe(name+"，"+metric,name+"\n"+metric+"\n打开"+d.Name+"存储概览");
            title.InvalidateVisual();
        }
        private void DrawComparison(MapButton title,Volume d,SpaceNode group,bool columns,DrawingContext dc,double w,double h,double p)
        {
            if(w<40 || h<25)return;
            if(title.IsMouseOver || title.IsKeyboardFocused)
                dc.DrawRoundedRectangle(Desk.Subtle,title.IsKeyboardFocused?Outline(Desk.Focus,1.6):null,
                    new Rect(1,1,w-2,h-2),9,9);
            double x=10,mid=h*.5;
            string name=d.Name+"  "+Desk.Label(d);
            var (value,amount)=group==null?(ComparisonValue(d),ComparisonAmount(d)):CategoryMetric(d,group);
            bool? Light(double at,double y)=>title.IsMouseOver || title.IsKeyboardFocused ? null :
                Host.Wallpaper.BrightBehind(title,new Point(at,y));
            SolidColorBrush Text(double at,double y,bool quiet=false)=>Light(at,y) switch {
                true=>Brush(quiet?"#213548":"#0C192A"),
                false=>Brush(quiet?"#F1F7FF":"#FFFFFF"),
                _=>quiet?Desk.Dim:title.IsMouseOver?Desk.Focus:Desk.Ink
            };
            bool icon=columns?w>=245:w>=160;
            double leading=icon?34:x;
            double top=columns?mid-11:mid-Math.Min(40,h*.274);
            var ink=Text(Math.Min(w*.5,leading+46),top);
            if(icon)Icon(dc,Desk.Drive,18,top,19,Text(18,top,true));
            double sizeValue=w<240?14:16;
            double readWidth=columns?Math.Ceiling(new FormattedText(value,Info.Display,FlowDirection.LeftToRight,Strong,sizeValue,ink,p).Width)+3:0;
            Write(dc,name,leading,top,w-leading-readWidth-x-(columns?7:0),columns && w>=240?15:14,ink,p,Strong);
            if(columns)
            {
                Write(dc,value,w-x-readWidth,top,readWidth,sizeValue,Text(w-x-readWidth*.5,top),p,Strong,TextAlignment.Right);
                if(group==null && ComparisonKnown(d) && Desk.Fit("已用 "+amount,w-2*x,12,Body,p)!=null)
                    amount="已用 "+amount;
            }
            else Write(dc,value,x,mid,w-2*x,Math.Min(24,h*.20),Text(w*.5,mid),p,Strong);
            double info=columns?mid+12:mid+Math.Min(30,h*.25);
            if(w>=112 && h>=51 && DriveData.ComparisonPart(d,group,comparisonSum) is long part)
            {
                // 数字列等宽，三条标尺有相同的有效长度。名称和精确容量独立显示。
                const double label=47;
                double width=w-2*x-label-6;
                double length=width*part/comparisonSum.Value;
                bool light=Light(x+width*.5,info)??!Desk.Dark;
                var track=Brush(light?"#37213854":"#40A9CCE8");
                var fill=GlassArt.Active ? Brush(light?"#087D91":"#62E0DE") : (Brush)title.FindResource("MeterFill");
                double radius=Appearance.Skin==SkinKind.Gilt?0:2.5;
                dc.DrawRoundedRectangle(track,null,new Rect(x,info-2.5,width,5),radius,radius);
                if(length>0)dc.DrawRoundedRectangle(fill,null,new Rect(x,info-2.5,length,5),radius,radius);
                Write(dc,Desk.Percent(part,comparisonSum),w-label-x,info,label,12.5,Text(w-x-label*.5,info,true),p,Strong,TextAlignment.Right);
                return;
            }
            double size=columns?12.5:12;
            while(size>10.5 && Desk.Fit(amount,w-2*x,size,Body,p)==null)size-=.5;
            Write(dc,amount,x,info,w-2*x,size,Text(Math.Min(65,w*.5),info,true),p);
        }
        private void BindComparison(DiskCanvas chart,Volume disk,bool patch)
        {
            var data=new DriveData(disk,Host.Data,Host.Prefs).VisibleTo(Host.Privacy);
            chart.PageNote=data.PrepareComparison(comparisonCategory);
            if(patch)chart.Patch(data,comparisonCategory);
            else chart.Bind(data,comparisonCategory,false,null,"",false);
        }
        private void RefreshComparison()
        {
            comparison.Children.Clear();
            compareMaps.Clear();
            comparison.Columns=Columns?0:1;
            comparison.Rows=Columns?1:0;
            foreach(var disk in Host.Data.Volumes.Skip(first).Take(3))
            {
                Volume Current()=>Host.Data.Drive(disk.Id)??disk;
                var summary=new Grid();
                var title=new MapButton();
                string category=comparisonCategory;
                var chart=new DiskCanvas{Compact=Columns,CategoryOnly=category!=""};
                title.Draw=(dc,w,h,p)=>DrawComparison(title,Current(),chart.Group,Columns,dc,w,h,p);
                InstallDiskMenu(title,disk.Id,false);
                title.Click+=(s,e)=>SelectDriveCore(disk.Id,category);
                chart.Reconcile=()=>Host.ShowBalance(Current());
                chart.BrowseOther=()=>Host.ShowBalance(Current(),showFiles:true);
                chart.Connect=tile=>PrivacyMenu(tile,disk.Id);
                chart.Open=n=>
                {
                    if(Host.Data.Drive(disk.Id)==null)return;
                    SelectDriveCore(disk.Id,category);
                    if(category=="" && n.IsGroup)Open(n);
                    else if(category!="" && n.Leaf!=null)Host.ShowObject(n.Leaf,disk.Id);
                };
                BindComparison(chart,disk,false);
                if(Columns)
                {
                    summary.RowDefinitions.Add(new RowDefinition{Height=new GridLength(63)});
                    summary.RowDefinitions.Add(new RowDefinition());
                    Grid.SetRow(chart,1);
                }
                else
                {
                    summary.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(ComparisonHeading)});
                    summary.ColumnDefinitions.Add(new ColumnDefinition());
                    Grid.SetColumn(chart,1);
                }
                summary.Children.Add(title);
                summary.Children.Add(chart);
                compareMaps.Add(chart);
                // 只在相邻磁盘之间画一条分隔线，图块与整张地图共享壁纸。
                // 两侧总留白保持 8 DIP，横排、竖排切换不改变内容可用面积。
                bool firstDisk=compareMaps.Count==1;
                var edge=firstDisk?new Thickness(0):Columns?new Thickness(1,0,0,0):new Thickness(0,1,0,0);
                var section=new Border{Child=summary,BorderThickness=edge,
                    Padding=new Thickness(8-edge.Left,8-edge.Top,8,8)};
                section.SetResourceReference(Border.BorderBrushProperty,"Edge");
                comparison.Children.Add(section);
            }
            var active=Columns?compareColumns:compareRows;
            if(active!=null)active.IsChecked=true;
            ComparisonUsage();
        }
        private void EndComparison(bool refresh=true)
        {
            comparison.Visibility=Visibility.Collapsed;
            comparisonCategory="";
            comparisonSum=null;
            compareMaps.Clear();
            compareColumns=compareRows=null;
            comparison.Children.Clear();
            Map.Visibility=Visibility.Visible;
            if(refresh){Render(false);Host.FadeView(Space);}
        }
    }
}

