using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    public partial class VolumeScreen : UserControl
    {
        internal readonly DiskCanvas Map=new DiskCanvas();
        internal MainWindow Host;
        internal HomeView Home;
        internal readonly GlassTransition Reveal;
        internal readonly DriveSlide Slide;
        internal readonly DensityZoom Zoom;
        internal string Selected="";
        internal string Level="";
        private bool tail,rendered;
        private bool categoryOpened;
        private int first;
        private string priorFingerprint="";
        private readonly DispatcherTimer delay=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(145) };
        internal Volume Drive=>Host?.Data.Drive(Selected);
        internal bool Searching=>SearchPanel.Visibility==Visibility.Visible;
        internal MapButton AllDisks,FilesButton,RefreshButton;
        public VolumeScreen()
        {
            InitializeComponent();
            Space.Children.Add(Map);
            Slide=new DriveSlide(this);
            Reveal=new GlassTransition(this);
            Zoom=new DensityZoom(this);
            AddressLine.SizeChanged+=(s,e)=>Host?.QueuePaperInk();
            Trail.SizeChanged+=(s,e)=>Host?.QueuePaperInk();
            PageStrip.SizeChanged+=(s,e)=>Host?.QueuePaperInk();
            UsageButton.SizeChanged+=(s,e)=>Host?.QueuePaperInk();
            comparison.IsVisibleChanged+=(s,e)=>{
                Slide.Stop();
                AddressLine.Tag=Comparing?"compare":null;
                if(Comparing)UsageButton.Visibility=Usage.Visibility=Visibility.Visible;
                FitUsageWidth();
                foreach(var tab in DiskTabs.Children.OfType<MapButton>())tab.InvalidateVisual();
                AllDisks?.InvalidateVisual();
                SelectDiskButton();
                if(RefreshButton!=null)DescribeScan();
            };
            SetupDensity();
            IsVisibleChanged+=(s,e)=>{
                if(!IsVisible)Map.DiscardPreview();
                else if(IsCombined && Map.Overview)Host?.QueueAppBands();
            };
            Map.SizeChanged+=(s,e)=>{
                Map.DiscardPreview();
                if(IsCombined && Map.Overview)Host?.QueueAppBands();
            };
            SearchPanel.IsVisibleChanged+=(s,e)=>{Breadcrumbs.Visibility=Ui.Show(!Searching);};
            Map.LayoutUpdated+=OnFrostLayout;
            Map.ArtChanged+=()=>{frostTimer.Stop();frostTimer.Start();};
            Unloaded+=(s,e)=>{frostTimer.Stop();refit.Stop();EndResize();StopObjectPage();};
            frostTimer.Tick+=(s,e)=>{frostTimer.Stop();EndResize();UpdateGlass();};
            delay.Tick+=(s,e)=>{delay.Stop();if(Searching && IsVisible)Render(false);};
        }
        private readonly DispatcherTimer frostTimer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(116)};
        private (PileLayer layer,ExpandedMap scroll,Size size,bool comparing,bool dark,SkinKind skin) currentFrame;
        private Size arranged;
        protected override Size ArrangeOverride(Size size)
        {
            // 在子元素排版前标记连续缩放。文字和边界立即重排，昂贵的取光等最后一次尺寸变化完成。
            if(arranged.Width>0 && arranged.Height>0 && size!=arranged && IsLoaded && IsVisible && GlassArt.Active)
            {
                Map.Resizing=true;
                foreach(var chart in compareMaps)chart.Resizing=true;
                frostTimer.Stop();frostTimer.Start();
            }
            arranged=size;
            return base.ArrangeOverride(size);
        }
        private void EndResize()
        {
            Map.SettleSurface();
            foreach(var chart in compareMaps)chart.SettleSurface();
        }
        private void OnFrostLayout(object sender,EventArgs e)
        {
            if(!IsVisible)return;
            var id=(Map.Layer,Map.Expanded,RenderSize,Comparing,Desk.Dark,Appearance.Skin);
            if(id!=currentFrame)
            {
                currentFrame=id;
                if(!Map.Resizing)UpdateGlass();
                // 首次 Arrange 时父级的偏移尚未发布。按实际取景核对预估值，
                // 仅当两者不一致时才再次重画滚动层。
                if(Map.Expanded?.OpeningApps==true)Map.Expanded.VerifyProjection(Host.Wallpaper);
                frostTimer.Stop();frostTimer.Start();
            }
            Reveal.AppLayoutReady();
        }
        private void UpdateGlass()
        {
            Diffused.Visibility=Ui.Show(!Comparing && !SystemParameters.HighContrast);
            Diffused.Opacity=Analysis==null?1:(Desk.Dark?.15:.095);
            if(Analysis==null && IsVisible && Map.IsVisible && Diffused.IsVisible)Diffused.Sample(Map);
        }
        internal void Attach(MainWindow host,HomeView home)
        {
            Host=host;Home=home;
            Selected=host.Db.Get("activeVolume");
            // 盘签只创建一次，随总览借用标题栏的中央区域。留白仍交给 WindowChrome 拖动窗口。
            Board.Children.Remove(TitleStrip);
            host.PageBar.Children.Add(TitleStrip);
            host.PreviewMouseDown+=(s,e)=>{Reveal.Stop();Zoom.Stop();};
            host.PreviewKeyDown+=(s,e)=>{Reveal.Stop();Zoom.Stop();};
            host.Deactivated+=(s,e)=>{Slide.Stop();Reveal.Stop();Zoom.Stop();};
            BuildControls();
            Map.Connect=Connect;
            Map.Open=Open;
            Map.Reconcile=()=>OpenStatus(this,new RoutedEventArgs());
            Map.BrowseOther=()=>{
                if(IsCombined)ShowDisks(false,showFiles:true);
                else if(Drive!=null)Host.ShowBalance(Drive,showFiles:true);
            };
            Map.CompareGroup=()=>ShowComparison(true);
            Host.Shade.IsVisibleChanged+=(s,e)=>{if(!Host.Shade.IsVisible)QueueRefit();};
            ThemeChanged();
        }
        internal void ThemeChanged()
        {
            Map.DropDriveLayers();
            if(IsCombined && Map.Overview)Host?.QueueAppBands();
            EndResize();
            Zoom.Stop();
            EndCarry(Carry);
            DiskContainer.Refresh();
            Slide.Stop();
            Reveal.Stop();
            Board.Background=Host?.Wallpaper.Visibility==Visibility.Visible ? Brushes.Transparent : Desk.Paper;
            Host?.QueuePaperInk();
            SearchPanel.Background=Brushes.Transparent;
            SearchHint.Foreground=Loupe.Foreground=Desk.Dim;
            Usage.SetResourceReference(TextBlock.ForegroundProperty,"Dim");
            Find.SetResourceReference(Control.BackgroundProperty,"Field");
            Find.Foreground=Find.CaretBrush=Desk.Ink;
            // 只重绘已创建的地图、行和按钮。重新加载会读取目录，并使滚动视图回到分带起点。
            currentFrame=default;
            Map.Expanded?.InvalidateVisual();
            FilesButton.InvalidateVisual();
            RefreshButton.InvalidateVisual();
            Map.SetField(null);
            RedrawTheme(Board);
            RedrawTheme(TitleStrip);
        }
        internal void RefreshPaperInk()
        {
            foreach(FrameworkElement part in Trail.Children)
                if(part is not Border)Host.PaperInk(part);
            Host.PaperInk(MapCaption);
            Host.PaperInk(PageStrip);
            Host.PaperInk(UsageButton);
            foreach(var section in comparison.Children.OfType<Border>())
                if(section.Child is Grid group && group.Children.Count>0)group.Children[0].InvalidateVisual();
        }
        private void RedrawTheme(DependencyObject visual)
        {
            if(visual is MapButton button)
            {
                button.InvalidateVisual();
                return;
            }
            if(visual is DiskCanvas canvas)
            {
                canvas.Light?.SetPointer(null);
                canvas.InvalidateVisual();
            }
            else if(visual is DetailLines lines)lines.InvalidateVisual();
            else if(visual==ReadingArea)
            {
                // 目录页的本地画刷会覆盖动态样式，直接更新现有行，保留焦点和查询。
                foreach(var layout in ReadingArea.Children.OfType<DockPanel>())
                foreach(var card in layout.Children.OfType<Border>())
                {
                    card.SetResourceReference(Border.BackgroundProperty,"PanelSurface");
                    if(card.Child is StackPanel rows)
                        foreach(var rule in rows.Children.OfType<Border>())
                            rule.SetResourceReference(Border.BackgroundProperty,"Edge");
                }
            }
            else if(visual is System.Windows.Shapes.Path symbol && ReadingArea.IsAncestorOf(symbol) &&
                symbol.Parent is Panel &&
                symbol.ReadLocalValue(System.Windows.Shapes.Shape.StrokeProperty) is SolidColorBrush)
                symbol.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,"Accent");
            int count=VisualTreeHelper.GetChildrenCount(visual);
            for(int i=0;i<count;i++)RedrawTheme(VisualTreeHelper.GetChild(visual,i));
        }
        internal void Suspend()
        {
            Map.DiscardPreview();
            Slide.Stop();Reveal.Stop();Zoom.Stop();EndCarry(Carry);
            delay.Stop();refit.Stop();frostTimer.Stop();EndResize();
            readingDirectory?.Cancel();CancelChunk();StopObjectPage();
        }
        internal void Reload()=>ReloadMap(true);
        private void ReloadMap(bool animate)
        {
            if (Host==null) return;
            if(Searching)delay.Stop();
            var data=Host.Data;
            if (!IsCombined && (Drive==null || !rendered && !Drive.Online))
                Selected=data.Volumes.FirstOrDefault(d=>d.Online && d.Name=="C:")?.Id ?? data.Volumes.FirstOrDefault(d=>d.Online)?.Id??data.Volumes.FirstOrDefault()?.Id??"";
            int pos=data.Volumes.FindIndex(d=>d.Id==Selected);
            if(pos>=0&&(pos<first||pos>=first+3))first=pos/3*3;
            first=Math.Min(first,Math.Max(0,(data.Volumes.Count-1)/3*3));
            BuildTabs();
            if(comparison.Visibility==Visibility.Visible){RefreshComparison();return;}
            string fingerprint=data.Saved+"|"+data.Apps.Count+"|"+Selected;
            Render(animate && priorFingerprint!=fingerprint);
            priorFingerprint=fingerprint;
            rendered=true;
        }
        internal void SelectDrive(string id)=>SelectDriveCore(id,"");
        private void SelectDriveCore(string id,string category,bool fromTab=false)
        {
            if(id!=EveryDisk && Host.Data.Drive(id)==null)return;
            Zoom.Stop();
            bool returning=id==Selected && Level!="" && comparison.Visibility!=Visibility.Visible && Analysis==null && !Searching;
            if(!fromTab || HasDrag)Slide.Stop();
            if(returning)Reveal.Prepare(Level,true);
            else Reveal.Stop();
            if(comparison.Visibility==Visibility.Visible)EndComparison(false);
            // 程序显式定位、再按当前盘签时回到根。跨盘点击的恢复由 SwitchTab 负责。
            CloseAnalysis();
            Find.Clear();delay.Stop();
            savedDisk=mapFocus=null;mapPage=0;
            refit.Stop();
            bool slide=fromTab && !HasDrag && Slide.Prepare(id);
            try
            {
                Selected=id;Level=category;tail=false;
                ReloadMap(category=="" && !slide);
                if(category!="")SettleDrivePage();
                Host.RememberVolume(id);
                if(slide)Slide.Start();
                else if(!returning && !fromTab)Host.FadeView(Space);
            }
            catch { Slide.Stop();throw; }
        }
        internal void RefreshNumbers()
        {
            if(Host==null)return;
            UpdateAllDisks();
            foreach(var tab in DiskTabs.Children.OfType<MapButton>())tab.InvalidateVisual();
            if (comparison.Visibility==Visibility.Visible)
            {
                foreach(var canvas in compareMaps)
                {
                    var disk=Host.Data.Drive(canvas.Data.Disk.Id);
                    if(disk!=null)BindComparison(canvas,disk,true);
                }
                ComparisonUsage();
                return;
            }
            if(IsCombined && !Searching && Analysis==null && Map.Data!=null)
            {
                // 周期容量刷新只更新总数。增量发布或用户扫描后再合并一次分类。
                var volumes=DriveData.Online(Host.Data);
                var virtualDisk=Map.Data.Disk;
                if(virtualDisk.Id==EveryDisk)
                {
                    virtualDisk.Total=volumes.Sum(x=>x.Total);
                    virtualDisk.Free=volumes.Sum(x=>x.WholeVolumeKnown?x.Free:x.Available);
                    virtualDisk.Available=volumes.Sum(x=>x.Available);
                }
            }
            // 预留量来自卷读数，未发生文件事件时也可能变化。分类图与左下角用量必须同时更新。
            if(!Comparing && !Searching && Analysis==null && Map.Data!=null)
            {
                if((Level=="" || Level==Kind.System) && Map.Data.ReserveChanged())
                {Render(false);return;}
            }
            Map.RefreshValues();UpdateUsage();
        }
        internal void Render(bool animate)
        {
            Zoom.Stop();
            EndCarry(Carry);
            if(Host==null)return;
            if(Searching && Host.Data.Volumes.Any(x=>x.Generation>0))
            {
                if(Analysis?.Mode!="search")Browse(new NavFrame{Mode="search",Label="搜索结果",Query=Find.Text,Volume=Selected});
                else
                {
                    if(Analysis.Query!=Find.Text){Analysis.Page=0;Analysis.ScrollY=0;Analysis.Focus="";Analysis.Query=Find.Text;}
                    RefreshAnalysis();
                }
                return;
            }
            if(Analysis!=null && !Searching) { RefreshAnalysis();return; }
            var data=ScopeData();
            if(!Searching && data!=null && Kind.Paged(Level))
            {
                ShowObjects(data,animate);return;
            }
            StopObjectPage();
            Map.PageObjects=null;Map.PageNote="";PageStrip.MinHeight=0;PageStrip.Margin=new Thickness();
            Map.FitAll=false;
            LocationsMode.Visibility=DensityTools.Visibility=Visibility.Collapsed;
            if(data?.Group(Level)==null){Level="";tail=false;}
            string key=Find.Text.Trim();
            List<SpaceLeaf> matches=null;
            if(Searching && key.Length>0)
            {
                string normalized=SearchText.Key(key);
                matches=Host.Data.Apps.Where(a=>!Host.Privacy.Owner(a.Id)).Select(a=>new AppRow(a,Host.Data,Host.Prefs.TryGetValue(a.Id,out var p)?p:null,null,null,false))
                    .Where(r=>SearchText.Contains(r.FullText,normalized))
                    .OrderByDescending(r=>r.Bytes).ThenBy(r=>r.Name).Select(r=>SpaceLeaf.FromApp(r,true)).ToList();
            }
            Map.Bind(data,Level,tail,matches,key,animate && !GlassArt.Active && !Host.IsTest && Host.MotionEnabled);
            if(IsCombined && Map.Overview)Host.QueueAppBands();
            tail=Map.Remainder!=null;
            if(Diffused.Opacity!=1)UpdateGlass();
            UpdateTrail();
            if (!Searching) Focusable=true;
        }
        internal void Open(SpaceNode n)
        {
            if(n.Leaf?.Source is OneScreenLayout.Overflow more)
            {
                if(CanResizeMap && fitAll){scrollAnchor=more.First;SetMapMode(false);}
                return;
            }
            if(n.Leaf!=null && Map.Group!=null && !Searching && Kind.Paged(n.Leaf.Category))
            {
                var tile=Map.Tiles.FirstOrDefault(t=>t.Node==n);
                if(tile!=null)RememberTile(tile);
                Host.ShowObject(n.Leaf,Selected);
                return;
            }
            if(n.Leaf?.App is AppRow r){Host.InspectApp(r.App);return;}
            if(n.Leaf?.Source is StoragePart location)
            {
                string source=IsCombined?n.Leaf.Origin:Selected;
                var actual=Host.Data.Drive(source);
                if(actual?.Online!=true && IsCombined){Host.Toast("原磁盘已离线，请重新查看汇总。");return;}
                if(actual?.Generation>0)
                {
                    Browse(new NavFrame{Volume=source,Path=location.Path,Category=location.Kind,Owner=location.Owner,
                        Mode=location.Path==""?"places":"folder",Bytes=location.Bytes,Label=location.Title});
                    return;
                }
                if(actual==null || string.IsNullOrEmpty(location.Path)) {Host.ScanReport();return;}
                Browse(new NavFrame { Volume=source, Path=location.Path, Category=location.Kind, Bytes=location.Bytes });
                return;
            }
            if(n.Key=="tail"){tail=true;Render(false);return;}
            if(IsCombined && (n.Name==Kind.Residual || n.Leaf!=null)){ShowDisks(false);return;}
            if(Drive?.Legacy==true && (n.Name==DiskBreakdown.Other || n.Leaf?.Id=="legacy:other")){Host.ShowBalance(Drive);return;}
            if(n.Name==Kind.Residual && Map.Overview)
            {
                if(Drive?.Generation>0 || Drive?.Legacy==true || Drive?.Supported!=true)Host.ShowBalance(Drive);else ShowPendingScan();
                return;
            }
            if(n.IsGroup && Map.Overview)
            {
                // 首次打开全部磁盘的应用滚动页，先交给标题栏显示目标。
                // 在仍处于原总览时再截取离场画面，避免提前复制和重画一份相同的总览。
                bool first=!categoryOpened && IsVisible && Host.Current==PageId.Home;
                bool deferred=first && n.Name==Kind.App && IsCombined && !fitAll && Host.GlassMotion &&
                    FirstViewport() is Size view && n.Items.Length>ReadableLimit(n,view);
                if(!deferred)Reveal.Prepare(n.Name,false);
                if(first)
                {
                    string disk=Selected,category=n.Name;
                    Host.FirstCategory(Kind.Display(category),()=>
                    {
                        if(Selected!=disk || !Map.Overview || Searching || Comparing || Analysis!=null)
                        {Reveal.Stop();return;}
                        if(deferred)Reveal.Prepare(category,false);
                        categoryOpened=true;
                        Level=category;tail=false;Render(true);
                    });
                }
                else{Level=n.Name;tail=false;Render(true);}
                return;
            }
            Host.ScanReport();
        }
        internal void OfferScan()
        {
            if(Host.Current==PageId.Home && Host.Data.Volumes.Any(x=>x.Supported))ShowPendingScan();
        }
        internal bool Back()
        {
            if(comparison.Visibility==Visibility.Visible){EndComparison();return true;}
            if(Searching){DismissSearch();return true;}
            if(Analysis!=null){PopAnalysis();return true;}
            if(tail){tail=false;Render(true);return true;}
            if(Level!=""){Reveal.Prepare(Level,true);Level="";Render(true);return true;}
            return false;
        }
        private void UpdateTrail()
        {
            BackButton.Visibility=Ui.Show(Analysis!=null || Level!="" || tail);
            AddressLine.Tag=Comparing?"compare":Analysis!=null || tail?"detail":null;
            Trail.Children.Clear();
            string disk=IsCombined?"全部磁盘":Drive?.Name??"磁盘";
            void Add(string label,Action jump)
            {
                double width=Math.Min(260,new FormattedText(label,Info.Display,FlowDirection.LeftToRight,Strong,13,Desk.Ink,VisualTreeHelper.GetDpi(this).PixelsPerDip).Width+7);
                var b=new MapButton{Width=width,Height=25,Cursor=jump==null?Cursors.Arrow:Cursors.Hand,IsTabStop=jump!=null};
                b.Describe(label,jump==null?label:"返回 "+label);
                b.SetResourceReference(Control.ForegroundProperty,jump==null?"Ink":"Dim");
                b.Draw=(dc,w,h,p)=>Write(dc,label,1,h/2,w-1,13,jump!=null && b.IsMouseOver?Desk.Focus:b.Foreground,p,jump==null?Strong:Body);
                if(jump!=null)b.Click+=(s,e)=>jump();
                Trail.Children.Add(b);
            }
            void Chevron()
            {
                var t=Ui.Glyph(ToolSymbol.Next,10,"Dim").Gap(0,0,4,10);
                Trail.Children.Add(t);
            }
            Add(disk,Level!=""?(Action)(()=>{Reveal.Prepare(Level,true);Level="";tail=false;Render(true);}):null);
            Chevron();
            Add(Level==""?"空间概览":Kind.Display(Level),tail?(Action)(()=>Back()):null);
            if(tail){Chevron();Add(Map.Remainder?.Name??"其他",null);}
            UpdateUsage();
            if(!waitingForPage)Reveal.Ready();
        }
        private void UpdateUsage()
        {
            Host?.QueuePaperInk();
            var d=Drive;
            void ShowUsage(bool attention)
            {
                Usage.Visibility=Ui.Show(attention || Analysis!=null || Map.Group==null);
                UsageButton.Visibility=Ui.Show(!Searching && (Analysis!=null || Comparing));
                Usage.ToolTip=Usage.Text+"\n"+Usage.ToolTip+"\n查看构成与原始字节";
                if(SpaceTools.Visibility==Visibility.Visible)FitPageStrip();
            }
            if(IsCombined)
            {
                var totals=Map.Data?.Disk.Id==EveryDisk?Map.Data:DriveData.Summary(Host.Data);
                Usage.Text=Host.Data.Volumes.Any(v=>v.ConnectionPending)?"上次结果  ·  正在核对磁盘连接":
                    totals.Included+" 块在线"+(totals.Missing>0?"  ·  未计入 "+totals.Missing+" 块":"")+
                    (totals.Unindexed+totals.Old>0?"  ·  "+(totals.Unindexed+totals.Old)+" 块待扫描":totals.Limited>0?"  ·  部分待核对":"  ·  合计用量");
                if(Host.Calculating(EveryDisk))Usage.Text=totals.Included+" 块在线  ·  空间分类计算中";
                Usage.ToolTip="按卷去重，离线和容量未知的磁盘不计入。点击查看各盘状态。";
                UpdateCaption(totals.Disk);
                ShowUsage(totals.Missing+totals.Unindexed+totals.Old+totals.Limited>0);
                return;
            }
            UpdateCaption(d);
            Usage.Text=d==null?"暂无磁盘":!d.Online?"离线  ·  上次扫描 "+Info.Time(d.LastScan):
                d.Total<=0?"容量未知":"已用 "+Desk.Amount(d.Used)+" / "+Desk.Amount(d.Total);
            if(d?.Legacy==true) Usage.Text=(d.Online?"":"离线  ·  ")+"旧版汇总  ·  "+(d.SummaryTime?.ToLocalTime().ToString("MM-dd HH:mm")??"日期未知")+"  ·  等待建立索引";
            else if(d?.Online==true && d.Generation==0 && d.IndexError!=null)
                Usage.Text=d.Name+" 索引未完成  ·  按 F5 补齐";
            if(d?.Online==true && d.Generation>0)
            {
                if (!d.WholeVolumeKnown) Usage.Text="当前账户可用 "+Desk.Amount(d.Available);
                string status=d.Difference<(UsageSplit.ReserveOf(d)??0)?"计量不一致":d.IndexError!=null?"读不到上次结果":!string.IsNullOrEmpty(d.CheckNote)?d.CheckNote:d.NeedsCheck?"数据可能已过时":d.LastScan?.ToLocalTime().ToString("HH:mm")+" 核对";
                Usage.Text=(!d.WholeVolumeKnown?Usage.Text+"  ·  ":"用量详情  ·  ")+status;
            }
            if(d?.Generation==0 && Host.Calculating(d.Id))Usage.Text="可用 "+Desk.Amount(d.Available)+"  ·  分类计算中";
            if(d?.ConnectionPending==true)Usage.Text="上次结果  ·  正在核对磁盘连接";
            Usage.ToolTip=(Map.Group?.Bytes!=null?Kind.Display(Level)+"合计 "+Desk.Amount(Map.Group.Bytes)+"\n":"")+
                (Map.Data?.Stale==true?"读数已变化，请重新扫描。\n":"")+
                (d?.IndexError??(d?.Whole==true?"已细分本盘":"选择扫描本盘以建立索引"))+
                (d?.LastSeen>0?"\n卷空间更新 "+new DateTime(d.LastSeen,DateTimeKind.Utc).ToLocalTime().ToString("HH:mm:ss"):"")+
                "\n"+(d?.LastScan==null?"尚未核算":"上次扫描 "+Info.Time(d.LastScan));
            ShowUsage(d==null || !d.Online || d.Legacy || !d.WholeVolumeKnown || d.Generation==0 ||
                d.IndexError!=null || d.NeedsCheck || !string.IsNullOrEmpty(d.CheckNote) || d.Difference<(UsageSplit.ReserveOf(d)??0));
        }
        internal void ShowSearch()
        {
            if(Comparing)EndComparison();
            if(Analysis?.Mode=="search"){Find.Focus();Find.SelectAll();return;}
            if(Analysis!=null) { ReadingArea.Visibility=Visibility.Collapsed;Space.Visibility=Visibility.Visible; }
            bool indexed=Host.Data.Volumes.Any(x=>x.Generation>0);
            SearchHint.Text=indexed?"搜索全部磁盘":"搜索应用和游戏";
            if(indexed)Find.Clear();
            SearchPanel.Visibility=Visibility.Visible;
            Host.FadeView(Board);
            SpaceTools.Visibility=Visibility.Collapsed;
            if(indexed)Render(false);
            Find.Focus();Find.SelectAll();
        }
        private void DismissSearch(bool render=true)
        {
            SearchPanel.Visibility=Visibility.Collapsed;
            delay.Stop();Find.Clear();
            if(Analysis?.Mode=="search")
            {
                if(render)PopAnalysis();else CloseAnalysis();
            }
            else if(render){Render(false);Host.FadeView(Board);}
            AllDisks.Focus();
        }
        private void ClearSearch(object sender,RoutedEventArgs e)
        {
            Find.Clear();Find.Focus();delay.Stop();
            if(Searching)Render(false);
        }
        private void CloseQuery(object sender,RoutedEventArgs e)=>DismissSearch();
        private void SearchEdited(object sender,TextChangedEventArgs e)
        {
            if(SearchHint==null || ClearQuery==null)return;
            SearchHint.Visibility=Ui.Show(Find.Text.Length==0);
            ClearQuery.Visibility=Ui.Show(Find.Text.Length>0);
            delay.Stop();
            if(!Searching)return;
            if(Analysis?.Mode=="search" && Analysis.Query!=Find.Text)
            {
                readingDirectory?.Cancel();CancelChunk();
                ReadingArea.IsEnabled=false;
            }
            delay.Start();
        }
        private void SearchKey(object s,KeyEventArgs e)
        {
            if(e.Key!=Key.Enter)return;
            delay.Stop();
            if(Analysis?.Mode=="search")
            {
                if(Analysis.Query!=Find.Text)Render(false);
                else if(VisiblePage?.Total==1)OpenRow(VisiblePage.Items[0]);
                else if(VisiblePage!=null)results?.Go(0,true);
                e.Handled=true;return;
            }
            Render(false);
            if(Map.Results?.Count==1) Host.InspectApp(Map.Results[0].App.App);
            else if(Map.Lines!=null)Map.Lines.FocusFirst();
            else Map.Tiles.FirstOrDefault()?.Focus();
            e.Handled=true;
        }
        private void OnKeys(object s,KeyEventArgs e)
        {
            if(Host?.Shade.IsVisible==true || e.Handled) return;
            if(Analysis!=null && NavigateResults(e)){e.Handled=true;return;}
            if(DensityKey(e))return;
            if(Map.Expanded!=null && Analysis==null && !Searching && !Comparing && Map.Expanded.OnNavigation(e.Key))
            { e.Handled=true;return; }
            if(Analysis!=null && (e.Key==Key.PageDown||e.Key==Key.PageUp))
            {PageOffset(e.Key==Key.PageDown?1:-1);e.Handled=true;return;}
            if(e.Key==Key.Escape)e.Handled=Back();
        }
        private void BackClicked(object sender,RoutedEventArgs e)=>Host.TryBack();
        private void FitUsageWidth()=>Usage.MaxWidth=Comparing?Math.Min(320,Math.Max(220,ActualWidth*.4)):
            ActualWidth<960?186:ActualWidth<1140?240:310;
        private void LayoutChanged(object sender,SizeChangedEventArgs e)
        {
            EndCarry(Carry);
            Reveal?.Stop();
            Slide?.Stop();
            Zoom?.Stop();
            double gap=ActualWidth<760?8:Host?.ActualWidth>=1100?16:12;
            Space.Margin=new Thickness(gap,5,gap,gap);
            ReadingArea.Margin=new Thickness(gap,4,gap,gap);
            AddressLine.Margin=new Thickness(gap,0,gap,0);
            FitUsageWidth();
            if(Host!=null)
            {
                ResizeTabs();ResizeAnalysis();FitComparison();
                QueueRefit();
            }
        }
    }
}

