using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    public partial class VolumeScreen
    {
        internal MapButton CompareButton;
        private MapButton Tool(Panel bar,string label,ToolSymbol symbol,Action action,double size=36)
        {
            var b=new MapButton{Width=size,Height=size,Margin=new Thickness(2,0,2,0)};
            b.UseLens();
            b.Describe(label,label);
            b.Draw=(dc,w,h,px)=>
            {
                bool scan=b==RefreshButton;
                bool compare=b==CompareButton;
                // 同一组工具共享一片玻璃，悬停、焦点或比较模式才显出当前按钮。
                bool chosen=compare && Comparing;
                if(chosen || b.IsKeyboardFocused || b.IsMouseOver || b.IsPressed)
                {
                    var fill=b.IsPressed?Ui.Color("Mint"):chosen?(Brush)Host.FindResource("NavSelected"):Ui.Color("Hover");
                    double radius=Appearance.Skin==SkinKind.Gilt?0:h*.5;
                    dc.DrawRoundedRectangle(fill,b.IsKeyboardFocused?Outline(Desk.Focus,1.5):null,
                        new Rect(1,1,w-2,h-2),radius,radius);
                }
                bool raised=b.Magnify(dc,w,h);
                var color=b.IsMouseOver?Desk.Focus:Desk.Ink;
                if(scan && (GlassArt.Active || GelPane.Active) && scanPending || compare && Comparing)color=Desk.Focus;
                double edge = Math.Min(scan || compare ? 18 : 20, w * .68);
                if(compare && w>=64)
                {
                    if(Comparing)Write(dc,"退出比较",1,h/2,w-2,13,color,px,Body,TextAlignment.Center);
                    else
                    {
                        ToolGlyph.Draw(dc, symbol, 18, h/2, b.IsPressed && !raised?15:17, color);
                        Write(dc,"比较",32,h/2,w-36,13,color,px,Body);
                    }
                }
                else ToolGlyph.Draw(dc, symbol, w / 2, h / 2, b.IsPressed && !raised ? edge * .88 : edge, color);
                if(raised)dc.Pop();
                if(scan && scanPending)
                {
                    var center=new Point(w-4.5,4.5);
                    var dot=SystemParameters.HighContrast?SystemColors.WindowTextBrush:
                        Brush(Desk.Dark?"#FFC776":"#A74905");
                    if(GlassArt.Active)GlassArt.Glow(dc,center,7,dot.Color,96);
                    dc.DrawEllipse(dot,Outline(SystemParameters.HighContrast?SystemColors.WindowBrush:Desk.Paper,1),center,2.7,2.7);
                }
            };
            b.Click+=(s,e)=>action();
            bar.Children.Add(b);
            return b;
        }
        internal void OpenFileList()
        {
            if(IsCombined){ShowDisks(true);return;}
            var disk=Drive;
            if(disk?.Supported==true)
            {
                Host.RequestPage(PageId.Files,()=>Host.PendingFolder=(disk.Root,true,disk.Id,true,null,null,null,null));
                return;
            }
            Host.RequestPage(PageId.Files,()=>Host.PendingFolder=("",true,null,true,null,null,null,null));
            Host.Toast("当前盘不可浏览，已打开文件整理。请选择在线 NTFS 磁盘。");
        }
        private void BuildControls()
        {
            // 首页的文件入口与 Ctrl+2 共用一个操作。切换其他工作区后改由普通文件导航接管。
            FilesButton=new MapButton { Height=32,VerticalAlignment=VerticalAlignment.Center };
            FilesButton.UseLens();
            FilesButton.Draw=(dc,w,h,p)=>DrawFiles(dc,w,h,p);
            FilesButton.Click+=(s,e)=>OpenFileList();
            Host.FileAccessBar.Children.Add(FilesButton);
            TitleStrip.Children.Remove(BackButton);
            Host.MapBackSlot.Children.Add(BackButton);
            CompareButton=Tool(Actions,"分盘比较",ToolSymbol.Columns,ToggleComparison,34);
            RefreshButton=Tool(Actions,"扫描磁盘   F5",ToolSymbol.Scan,RefreshScope,34);
            Host.Header(PageId.Home, Actions, true);
            var scanMenu=RefreshButton.ContextMenu=new ContextMenu();
            scanMenu.Opened+=(s,e)=>{
                scanMenu.Items.Clear();
                bool all=IsCombined || Comparing;
                var disk=all?null:Drive;
                string scope=all?"全部磁盘":disk?.Name;
                void Request(bool full)
                {
                    if(all){Host.RequestScan(full,null);return;}
                    var online=disk==null?null:Host.Data.Drive(disk.Id);
                    if(online?.Supported!=true || string.IsNullOrEmpty(online.Id) || !Ntfs.Same(online.Root,disk.Root))
                    {
                        Host.Toast("磁盘已断开或盘符已变化，请重新确认。",true);
                        return;
                    }
                    if(full)Host.RequestScan(true,online.Id);
                    else _=Host.RefreshDisk(online);
                }
                Entry(scanMenu,"刷新"+scope,()=>Request(false));
                Entry(scanMenu,"完整重扫"+scope,()=>Request(true));
            };
            RefreshButton.GotKeyboardFocus+=(s,e)=>
            {
                if(!scanPending || InputManager.Current.MostRecentInputDevice is not KeyboardDevice)return;
                scanTip=new ToolTip{PlacementTarget=RefreshButton,Placement=PlacementMode.Bottom,
                    Content=RefreshButton.ToolTip,IsOpen=true};
            };
            RefreshButton.LostKeyboardFocus+=(s,e)=>CloseScanTip();
            RefreshButton.PreviewMouseDown+=(s,e)=>CloseScanTip();
            RefreshButton.PreviewKeyDown+=(s,e)=>CloseScanTip();
            RefreshButton.IsVisibleChanged+=(s,e)=>{if(!RefreshButton.IsVisible)CloseScanTip();};
            RefreshButton.Unloaded+=(s,e)=>CloseScanTip();
            AllDisks=new MapButton();
            AllDisks.UseLens();
            AllDisks.Click+=OpenComputer;
            AllDisks.Draw=(dc,w,h,p)=>DrawDisk(dc,AllDisks,null,w,h,p);
            AllSlot.Children.Add(AllDisks);
            DiskContainer.DiskAt = point =>
            {
                bool Hit(MapButton button) => button.IsVisible && button.IsEnabled &&
                    new Rect(button.TranslatePoint(new Point(), DiskContainer), button.RenderSize).Contains(point);
                return Hit(AllDisks) ? AllDisks : DiskTabs.Children.OfType<MapButton>().FirstOrDefault(Hit);
            };
            InstallDiskMenu(AllDisks,EveryDisk);
            Map.ContextMenu=new ContextMenu();
            Map.ContextMenuOpening+=(s,e)=>{
                if(e.Handled)return;
                var menu=Map.ContextMenu;
                menu.Items.Clear();
                FillViewMenu(menu);
            };
            Tool(PriorGroup,"上一组磁盘",ToolSymbol.Previous,()=>{first=Math.Max(0,first-3);BuildTabs();if(Comparing)RefreshComparison();},26);
            Tool(NextGroup,"下一组磁盘",ToolSymbol.Next,()=>{first+=3;BuildTabs();if(Comparing)RefreshComparison();},26);
            SetupDrop();
        }
        private static readonly Typeface Serif=new Typeface(new FontFamily("Cambria, SimSun, Microsoft YaHei UI"),FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal);
        private void DrawFiles(DrawingContext dc,double w,double h,double p)
        {
            bool gilt=Appearance.Skin==SkinKind.Gilt;
            if(FilesButton.IsKeyboardFocused || FilesButton.IsMouseOver)
                dc.DrawRoundedRectangle(Ui.Color("Hover"),FilesButton.IsKeyboardFocused?Outline(Desk.Focus):null,
                    new Rect(1,1,w-2,h-2),gilt?0:15,gilt?0:15);
            bool raised=FilesButton.Magnify(dc,w,h);
            Write(dc,"文件",0,h/2,w,14,(Brush)Host.FindResource("NavRest"),p,gilt?Serif:Body,TextAlignment.Center);
            if(raised)dc.Pop();
        }
        internal void ResizeTabs()
        {
            if(Host==null || AllDisks==null)return;
            int n=DiskTabs.Children.Count;
            double width=Host.ActualWidth;
            // 在最小工作区仍让三块盘、两侧换组键、返回和扫描都保留完整命中区。
            bool tight=width<700;
            double unit=TabWidth(width);
            AllDisks.Width=AllWidth(width);
            foreach(var arrow in PriorGroup.Children.OfType<MapButton>().Concat(NextGroup.Children.OfType<MapButton>()))
            {
                arrow.Width=tight?23:26;
                arrow.Margin=tight?new Thickness():new Thickness(2,0,2,0);
            }
            CompareButton.Width=CompareWidth(width);
            RefreshButton.Width=36;
            CompareButton.Margin=RefreshButton.Margin=new Thickness();
            Segment.Width=n*unit;
            Segment.Visibility=Ui.Show(n>0);
        }
        private static double CompareWidth(double width)=>width>=880?68:36;
        internal static double ActionWidth(double width)=>CompareWidth(width)+36+8;
        internal static double TabWidth(double width)=>width<700?28:width<820?35:width<880?40:width<1120?46:51;
        internal static double AllWidth(double width)=>width<700?42:width<820?50:width<880?72:85;
        private long allTotal,allAvailable,allUsed;
        private void UpdateAllDisks()
        {
            var online=DriveData.Online(Host.Data);
            allTotal=online.Sum(v=>v.Total);
            allAvailable=online.Sum(v=>v.Available);
            allUsed=online.Sum(v=>v.Used);
            AllDisks.Describe("全部磁盘","合计 "+Desk.Amount(allTotal)+"   可用 "+Desk.Amount(allAvailable)+
                (allTotal>0?"   已用 "+Desk.Percent(allUsed,allTotal):"")+"\n右键查看空间变化、大文件和磁盘比较");
            AllDisks.InvalidateVisual();
        }
        private Volume[] displayedVolumes = Array.Empty<Volume>();
        private void BuildTabs()
        {
            UpdateAllDisks();
            FilesButton.Describe(IsCombined?"文件，浏览磁盘":"文件，浏览根目录",IsCombined?"选择要浏览的磁盘   Ctrl+2":"打开 "+Drive?.Name+" 根目录   Ctrl+2");
            DescribeScan();
            PriorGroup.Visibility = Ui.Show(first > 0);
            NextGroup.Visibility = Ui.Show(first + 3 < Host.Data.Volumes.Count);
            var volumes = Host.Data.Volumes.Skip(first).Take(3).ToArray();
            // 同组切盘时保留控件与键盘焦点。卷对象发生替换时重新绑定菜单及拖放事件。
            if (volumes.Length != displayedVolumes.Length ||
                volumes.Where((v, i) => !ReferenceEquals(displayedVolumes[i], v)).Any())
            {
                DiskTabs.Children.Clear();
                displayedVolumes = volumes;
            }
            for (int i = 0; i < volumes.Length; i++)
            {
                var saved = volumes[i];
                if (i < DiskTabs.Children.Count)
                {
                    var existing = (MapButton)DiskTabs.Children[i];
                    existing.Tag = saved;
                    DescribeTab(existing, saved);
                    existing.InvalidateVisual();
                    continue;
                }
                var b=new MapButton{AllowDrop=true,Tag=saved};
                b.UseLens();
                DescribeTab(b,saved);
                b.Click+=(s,e)=>SwitchTab(saved.Id);
                b.Draw=(dc,w,h,p)=>DrawDisk(dc,b,Host.Data.Drive(saved.Id)??saved,w,h,p);
                InstallDiskMenu(b,saved.Id);
                ConnectDrop(b,saved);
                DiskTabs.Children.Add(b);
            }
            ResizeTabs();
            SelectDiskButton();
        }
        private void SelectDiskButton()
        {
            DiskContainer.Select(Comparing || IsCombined ? AllDisks :
                DiskTabs.Children.OfType<MapButton>().FirstOrDefault(t => (t.Tag as Volume)?.Id == Selected),Slide.TravelTime);
        }
        private static void DescribeTab(MapButton button,Volume disk)
        {
            string caption=disk.Name+" "+Desk.Label(disk);
            string usage=disk.Online?"已用 "+Desk.Amount(disk.Used)+" / "+Desk.Amount(disk.Total)+"   可用 "+Desk.Amount(disk.Available)
                :"已离线，保留上次扫描结果";
            button.Describe(caption,caption+"\n"+usage+"\n右键查看空间变化、大文件和可迁移资料");
        }
        private bool scanPending;
        private ToolTip scanTip;
        private void CloseScanTip()
        {
            if(scanTip!=null)scanTip.IsOpen=false;
            scanTip=null;
        }
        private void ToggleComparison()
        {
            if(Comparing)EndComparison();else ShowComparison(Host.Db.Flag("compareVertical",true));
        }
        private void DescribeScan()
        {
            CompareButton.Describe(Comparing?"退出分盘比较":"分盘比较",Comparing?"返回当前磁盘":ComparisonLabel+" · 横排或竖排查看");
            CompareButton.InvalidateVisual();
            bool all=IsCombined || Comparing;
            bool available=all?Host.Data.Volumes.Any(v=>v.Supported):Drive?.Supported==true;
            RefreshButton.Opacity=available?1:.46;
            RefreshButton.IsEnabled=available;
            ToolTipService.SetShowOnDisabled(RefreshButton,true);
            int pending=all?Host.Data.Volumes.Count(v=>v.Supported && v.Generation==0):
                available && Drive?.Generation==0?1:0;
            var tip=!available?"请选择在线的 NTFS 磁盘":all?
                "扫描全部磁盘   F5\n涉及多块磁盘时先确认范围":"扫描 "+Drive?.Name+"   F5";
            if(pending>0)tip+="\n"+(all?pending+" 块磁盘尚未扫描，当前仅显示已有读数。":"当前磁盘尚未扫描。");
            if(available)tip+="\n优先刷新变化，右键可完整重扫";
            RefreshButton.Describe(all?"扫描全部磁盘":"扫描当前磁盘",tip);
            if(scanPending!=(pending>0))
            {
                scanPending=pending>0;
                RefreshButton.InvalidateVisual();
                if(!scanPending)CloseScanTip();
            }
            if(scanTip!=null)scanTip.Content=tip;
        }
        internal void DrawDisk(DrawingContext dc,MapButton button,Volume d,double w,double h,double p,bool? catalogSelection=null)
        {
            if(w<24 || h<20)return;
            bool selected=catalogSelection ?? (Comparing ? d==null : d==null ? IsCombined : d.Id==Selected);
            bool hover=ReferenceEquals(hoverTab,button), focus=button.IsKeyboardFocused;
            bool candidate=d!=null && CanDrop(MovingSelection,d);
            bool gilt=Appearance.Skin==SkinKind.Gilt;
            var box=new Rect(1,.5,w-2,h-1);
            double radius=gilt?0:GlassArt.Active?16:15;
            bool on=hover || selected;
            Brush ink = d?.Online == false && !(on && gilt) ? Desk.Dim :
                on && !SystemParameters.HighContrast ? (Brush)Host.FindResource("NavInk") : Desk.Ink;
            bool drawSelection = hover || catalogSelection == true;
            Brush fill = drawSelection ? (Brush)Host.FindResource("NavSelected") :
                !selected && button.IsMouseOver ? Ui.Color("Hover") : null;
            var line = focus || candidate ? Outline(Desk.Focus, 1.6) :
                drawSelection ? Outline((Brush)Host.FindResource("NavEdge")) : null;
            dc.DrawRoundedRectangle(fill,line,box,radius,radius);
            long total=d?.Total??allTotal, used=d?.Used??allUsed;
            string title=d?.Name??(w<64?"全部":"全部磁盘");
            bool meter=d?.Online!=false && total>0;
            bool raised=button.Magnify(dc,w,h);
            Write(dc,title,1,meter?h*.418:h*.5,w-2,13,ink,p,gilt?Serif:on?Strong:Body,TextAlignment.Center);
            if(raised)dc.Pop();
            double trackWidth=Math.Min(w-16,d==null?46:23);
            var track=new Rect((w-trackWidth)/2,h-7,trackWidth,2);
            if(!meter)
            {
                if(d?.Online==false)dc.DrawEllipse(Desk.Dim,null,new Point(w/2,h-5),1.5,1.5);
                return;
            }
            var rail = gilt && on ? Brush("#5EFFFFFF") : GlassArt.Active ?
                Brush(Desk.Dark ? "#4C8B95A5" : "#4565748D") : Brush(Desk.Dark?"#505E9BB3":"#503B6783");
            dc.DrawRoundedRectangle(rail,null,track,1,1);
            track.Width*=Math.Max(0,Math.Min(1,(double)used/total));
            if(track.Width>0)
            {
                if(GlassArt.Active && on)
                {
                    dc.DrawRoundedRectangle(Brush(Desk.Dark?"#88D9FF":"#0865CA"),null,track,1,1);
                }
                else if (GelPane.Active)
                {
                    var usedInk = on ? Brush(Desk.Dark ? "#68E2FF" : "#047EAD") : Brush(Desk.Dark ? "#AEC7DD" : "#587690");
                    dc.DrawRoundedRectangle(usedInk, null, track, 1, 1);
                }
                else
                {
                    Brush usedInk = GlassArt.Active ? Brush(Desk.Dark ? "#A3B5C9" : "#5F738E") :
                        gilt && on ? Brushes.White : Ui.Color("Trim");
                    dc.DrawRoundedRectangle(usedInk,null,track,1,1);
                }
            }
        }
        internal void ToggleNight()
        {
            Host.SetAppearance(!Desk.Dark);
        }
        // 上下文命令捕获右击卷的稳定标识。打开菜单或查看其他卷的结果不改变总览选中盘。
        private static MenuItem Entry(ItemsControl parent,string text,Action action=null,bool enabled=true)
        {
            var item=new MenuItem{Header=text,IsEnabled=enabled};
            if(action!=null)item.Click+=(s,e)=>action();
            parent.Items.Add(item);
            return item;
        }
        // 新版 WPF 允许用键盘聚焦显示工具提示；在 .NET Framework 4.8 的基础引用上保留读屏说明。
        private static readonly DependencyProperty focusTip=typeof(ToolTipService)
            .GetField("ShowsToolTipOnKeyboardFocusProperty")?.GetValue(null) as DependencyProperty;
        internal void InstallDiskMenu(MapButton tab,string id,bool map=true)
        {
            if(focusTip!=null)tab.SetValue(focusTip,true);
            var menu=new ContextMenu();
            tab.ContextMenu=menu;
            void Fill()
            {
                menu.Items.Clear();
                bool all=id==EveryDisk;
                var disk=Host.Data.Drive(id);
                void Query(ItemsControl parent,string label,string mode)=>
                    Entry(parent,label,()=>Host.ShowSpaceTool(mode,id),all || disk?.Online==true);
                Query(menu,"空间变化","growth");
                Query(menu,"大文件","large");
                Query(menu,"可迁移资料","move");
                menu.Items.Add(new Separator());
                var usage=Entry(menu,"查看占用");
                Query(usage,"大文件夹","folders");
                Query(usage,"安装包和归档","archives");
                Query(usage,"项目与依赖","projects");
                var verify=Entry(menu,"核对资料");
                Query(verify,"重复内容核对","duplicates");
                Query(verify,"归属待核实","pending");
                Query(verify,"旧安装目录核对","former");
                menu.Items.Add(new Separator());
                if(map && id==Selected && !Comparing)
                    Entry(menu,"按比例看",ShowProportions,all?allTotal>0:disk?.Total>0);
                Entry(menu,"用量与核对状态",()=>{
                    if(all)ShowDisks(false);
                    else if(Host.Data.Drive(id) is Volume current)Host.ShowBalance(current);
                },all || disk!=null);
                if(map && all)Entry(menu,Comparing?"返回当前磁盘":ComparisonLevel==""?"比较全部磁盘":ComparisonLabel,ToggleComparison);
                if(map && id==Selected && CanResizeMap)DensityMenu(menu);
            }
            Fill();
            menu.Opened+=(s,e)=>Fill();
        }
        private void FillViewMenu(ContextMenu menu)
        {
            Entry(menu,"按比例看",ShowProportions,IsCombined?allTotal>0:Drive?.Total>0);
            Entry(menu,"用量与核对状态",()=>OpenStatus(this,new RoutedEventArgs()));
            if(CanResizeMap)DensityMenu(menu);
        }
        private void DensityMenu(ContextMenu menu)
        {
            var layout=Entry(menu,"方块布局");
            Entry(layout,"滚动浏览",()=>SetMapMode(false)).IsChecked=!fitAll;
            Entry(layout,"一屏总览",()=>SetMapMode(true)).IsChecked=fitAll;
        }
    }
}
