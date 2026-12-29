using System;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls.Primitives;
using System.Collections.Generic;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void SimpleViews()
        {
            var runtime=IsolatedApp();
            var db=new Store(Dir("精简布局测试库"));var seed=ReferenceData();AttachPreviewIcons(seed);
            db.Toggle("fileMap",true);
            db.SavePreference(new Preference{Id=seed.Apps[0].Id,Keep=true,Tags="设计，常用"});
            db.SaveSnapshot(seed);var win=QAWindow(db);
            try
            {
                var home=win.Home;var view=home.Surface;
                var disks=win.Data.Volumes;
                var items=win.Data.Apps;
                string[] seven={"应用","游戏","项目","文档","照片视频音乐","下载","备份与归档"};
                var first=disks[0];var second=disks[1];
                var history=new HistoryRead{ReadAt=new DateTime(2026,12,24,15,0,0)};
                int ordinal=0;
                foreach(var app in items.Take(10).Concat(items.Where(a=>AppPurpose.Resolve(a).Name==Kind.Game)))
                {
                    var root=app.Roots.FirstOrDefault();
                    if(root==null)continue;
                    bool game=AppPurpose.Resolve(app).Name==Kind.Game;
                    if(game)root.Role="游戏本体";
                    if(game && ordinal%2==0){app.Kind="游戏";app.SteamId="";}
                    string exe=app.Exe=root.Path+@"\Demo"+ordinal+".exe";
                    history.Rows.Add(new HistoryRecord{Identity="exe:"+exe,Program=exe,Label=app.Name,Millis=3981000L*(ordinal+2),
                        Switches=13*(ordinal+1),Stamp=new DateTime(2026,12,23,17,2,19,DateTimeKind.Utc).AddDays(-ordinal)});
                    ordinal++;
                }
                const long gb=1L<<30;
                foreach(var disk in disks)
                {
                    disk.Generation=1;disk.IndexRoot=disk.Root;disk.IndexError=null;disk.NeedsCheck=false;disk.Breakdown.Clear();
                    disk.SweepTime=DateTime.Today.AddHours(15).ToUniversalTime().Ticks;
                    foreach(var a in items.Where(x=>x.On(disk.Id) && x.SizeOn(disk.Id)>0))
                        disk.Breakdown.Add(new StoragePart{Kind=AppPurpose.Resolve(a).Name,Title=a.Name,Owner=a.Id,Role="本体",
                            Bytes=a.SizeOn(disk.Id).Value,Files=45,Path=a.Roots.First(x=>x.VolId==disk.Id).Path});
                    int k=disks.IndexOf(disk);
                    void Add(string kind,string name,int size,string role="")
                    {disk.Breakdown.Add(new StoragePart{Kind=kind,Title=name,Owner="demo-"+k+kind,Path=disk.Root+name,Bytes=gb*size,Files=90,Role=role});}
                    Add(Kind.Project,new[]{"镜头练习","海边的一天","山谷小屋"}[k],17+k*4,"剪辑工程");
                    Add(Kind.Media,new[]{"桌面录制","相册","独立音乐"}[k],16+k);
                    Add(Kind.Docs,"工作文档",4+k);Add(Kind.Downloads,"下载",7+k);
                    Add(Kind.System,"系统文件",9);Add(Kind.Shared,"共享",2);Add(Kind.Archive,"归档",11);Add(Kind.Pending,"待定",3);
                    if(disk==second)
                        disk.Breakdown.Add(new StoragePart{Kind=Kind.Game,Title="林间车站",Path=disk.Root+"林间车站",Role="游戏本体",
                            Owner="product:forest",Bytes=13*gb,Files=345});
                    disk.Measured=disk.Breakdown.Sum(x=>x.Bytes);disk.Available=disk.Free=disk.Total-disk.Measured-2*gb;
                }
                string gameExe=second.Root+@"林间车站\Forest.exe";
                history.Rows.Add(new HistoryRecord{Identity="exe:"+gameExe,Program=gameExe,Label="Forest.exe",Millis=4500000,Switches=15});
                history.Rows.Add(new HistoryRecord{Identity="id:unknown",Label="未归属系统项",Millis=50000000,Switches=90});
                win.History.SetFixture(history,win.Data,win.Prefs);
                win.Width=1366;win.Height=790;view.SelectDrive(VolumeScreen.EveryDisk);Pump(220);
                Case("S01 • 主导航与旧版偏好，移除快捷筛选、清理页和三段选择器",()=>
                {
                    var all=Descendants<RadioButton>(win.Rail).ToArray();
                    Require(all.SequenceEqual(new[]{win.HomeNav,win.FilesNav,win.AppsShortcut,win.CollectionsNav,win.StatsNav,win.JobsNav,win.SetNav,win.PersonalNav}),"页签顺序 "+string.Join(",",all.Select(x=>x.Name)));
                    Require(all.Take(6).Select(x=>x.Content as string).SequenceEqual(new[]{"总览","文件","应用","合集","统计","记录"}));
                    Eq(AutomationProperties.GetName(win.SetNav),"设置");
                    Eq(AutomationProperties.GetName(win.PersonalNav),"个性化");
                    Require(win.NavigationIsland.IsAncestorOf(win.MoreNav) && win.NavigationIsland.IsAncestorOf(view.BackButton));
                    Require(win.MoreNav.IsHitTestVisible && !win.PersonalNav.IsVisible);
                    Require(view.FilesButton.IsVisible && !win.SetNav.IsVisible && !win.NavigationTail.IsHitTestVisible,"收起状态 "+view.FilesButton.IsVisible+" / "+win.SetNav.IsVisible+" / "+win.NavigationTail.IsHitTestVisible);
                    Require(win.ActionsTray.IsVisible && win.ActionsTray.IsAncestorOf(view.CompareButton) &&
                        win.ActionsTray.IsAncestorOf(view.RefreshButton) && view.Actions.Children.Count==2,
                        "右侧工具组只保留比较和扫描");
                    Require(win.FindName("Shortcuts")==null && win.FindName("KeepLink")==null && win.FindName("CleanNav")==null);
                    Require(home.FindName("Split")==null && home.FindName("All")==null && home.FindName("Single")==null);
                    Require(typeof(MainWindow).Assembly.GetType("SpaceManager.CleanView")==null &&
                        typeof(MainWindow).Assembly.GetType("SpaceManager.FileBoard")==null);
                    Require(win.GetPref(items[0].Id).Keep);
                    win.Navigate(PageId.Files);Pump();
                    Require(win.Files.FindName("MapMode")==null && win.Files.FindName("Blocks")==null);
                    Require(win.Files.ListMode.IsChecked==true && win.Files.TileMode.IsVisible);
                    Require(!Descendants<TextBlock>(win.Files).Any(t=>t.Text=="容量图"));
                    win.Navigate(PageId.Home);Pump();
                });
                Case("S11 • 地图外观参数校验、取消与保存，图像不写入首选项",()=>
                {
                    var style=new MapFinish{Mode="dawn",Transparency=55,Shine=25,Tint=60,Blur=18};
                    var restored=MapFinish.Read(Info.Json(style));
                    Require(restored.Mode=="dawn" && restored.Transparency==55 && restored.Tint==60 && restored.Shine==25);
                    Require(MapFinish.Read("{").Mode=="default");
                    style.Transparency=-1;
                    Require(MapFinish.Read(Info.Json(style)).Mode=="default");
                    var original=win.MapStyle;
                    win.EditMapStyle();Pump(100);Require(win.Shade.IsVisible);
                    var controls=Descendants<Slider>(win.PaneContent).ToList();
                    Eq(controls.Count,5);
                    Eq(controls[1].Value,(double)original.FrostLevel);
                    Eq(AutomationProperties.GetName(controls[2]),"方块不透明度");
                    Eq(AutomationProperties.GetName(controls[3]),"色彩浓度");
                    controls[1].Value=44;
                    controls[2].Value=controls[3].Value=100;
                    var draft=Descendants<MapFinishSample>(win.PaneContent).Single().Draft;
                    Require(draft.Opaque && draft.TintPercent==100 && draft!=original);
                    var tabs=Descendants<RadioButton>(win.PaneContent).Where(b=>b.GroupName=="PaperGroup").ToList();
                    Eq(tabs.Count,2);
                    var area=Descendants<FinishPreview>(win.PaneContent).Single();
                    foreach(string tab in new[]{"自定义","预设","自定义"})
                    {
                        tabs.Single(b=>AutomationProperties.GetName(b)==tab).IsChecked=true;
                        Pump(75);
                        var choices=Descendants<Button>(win.PaneContent).Where(b=>b.IsVisible).ToList();
                        if(tab=="自定义")
                            Require(choices.Select(AutomationProperties.GetName).SequenceEqual(new[]{"选择纯色","选择图片"}));
                        else Eq(choices.Count,4);
                        Require(area.IsVisible && area.ActualHeight>=36 && controls[0].IsVisible==(tab=="自定义" && draft.HasPicture));
                        Require(draft.Opaque && draft.TintPercent==100 && win.MapStyle==original);
                        Require(win.PaneFoot.IsVisible && Descendants<Button>(win.PaneFoot).Count(b=>b.IsVisible)==3);
                    }
                    win.HideDrawer();Require(win.MapStyle==original);
                    win.SaveMapStyle(restored);
                    Require(win.Db.Get(MapFinish.Key)==Info.Json(restored));
                    win.SaveMapStyle(original);
                });
                Case("S02 • 全部与各盘展示七类个人内容和只读系统，隐藏分项与卷读数守恒",()=>
                {
                    foreach(var id in disks.Select(v=>v.Id).Concat(new[]{VolumeScreen.EveryDisk}))
                    {
                        view.SelectDrive(id);Pump(110);
                        var data=view.Map.Data;
                        var visible=view.Map.Tiles.Select(t=>Kind.Display(t.Node.Name)).ToArray();
                        Require(visible.Length==8 && seven.All(visible.Contains) && visible.Contains("Windows 系统"));
                        Eq(data.PrimaryBytes+data.AccountingOnly.Sum(x=>x.Bytes??0),data.Disk.Used);
                        Require(!data.AccountingOnly.Any(x=>x.Name==Kind.System)&&data.Primary.Any(x=>x.Name==Kind.Archive) && !data.AccountingOnly.Any(x=>x.Name==Kind.Archive));
                    }
                    Shot(win.Frame,"simple-home");
                });
                Case("S03 • 应用管理七类均有可打开的结果，分类不包含渠道、长驻标记或状态",()=>
                {
                    win.AppsShortcut.IsChecked=true;Pump(220);Eq(win.Current,PageId.Apps);
                    Require(home.FilterBox.Items.Cast<string>().SequenceEqual(seven));
                    foreach(string type in seven)
                    {
                        home.FilterBox.SelectedItem=type;Pump(90);
                        var rows=home.Rows.Items.Cast<AppRow>().ToArray();
                        Require(rows.Length>0,type+" 缺少结果");
                        Require(rows.All(x=>x.TagText==type && !x.Hint.Contains("长期保留")));
                        if(type=="应用"){Require(rows.Any(x=>x.UseMs>0));Shot(win.Frame,"simple-apps");}
                        if(type=="游戏")
                        {
                            Require(rows.Any(x=>x.App?.Kind=="Steam 游戏") && rows.Any(x=>x.App?.Kind=="游戏") &&
                                    rows.Any(x=>x.Location?.Owner=="product:forest"&&x.UseMs==4500000));
                            Shot(win.Frame,"simple-games");
                        }
                        if(type=="项目"){Eq(home.DurationCaption.Text,"文件数");Shot(win.Frame,"simple-projects");}
                        if(type=="照片视频音乐")Shot(win.Frame,"simple-media");
                    }
                    home.ChooseCategory(Kind.App);Pump();
                    Eq(home.DurationCaption.Text,"累计前台时间");
                    Require(home.SortBox.Items.Contains("按使用时长"));
                    home.SortBox.SelectedItem="按使用时长";Pump();
                    Require(home.Rows.Items.Cast<AppRow>().First().UseMs>0);
                    win.InspectApp(items[0]);Pump(130);
                    var words=Descendants<TextBlock>(win.Drawer).Select(x=>x.Text).ToArray();
                    Require(!words.Any(x=>x.Contains("长期保留")||x.Contains("预览网页缓存")||x.Contains("其他缓存规则")));
                    Shot(win.Frame,"simple-info");
                    var choice=Descendants<ComboBox>(win.PaneContent).Single(x=>AutomationProperties.GetName(x)=="分类");
                    Require(choice.Items.Cast<string>().SequenceEqual(new[]{"应用","游戏"}));
                    win.HideDrawer();
                });
                Case("S04 • 三块磁盘宽窄窗口均能直接点击，切回总览保留原盘而非应用筛选盘",()=>
                {
                    foreach(var (width,height) in new[]{(1366,790),(840,545),(1100,660),(1920,1040)})
                    {
                        win.Width=width;win.Height=height;Pump(245);
                        Require(home.DriveScroll.ScrollableWidth<1,"盘符被截断");
                        foreach(var disk in disks)
                        {
                            var b=home.Disks.Children.OfType<Button>().ElementAt(disks.IndexOf(disk)+1);
                            var pt=b.TranslatePoint(new Point(b.ActualWidth/2,b.ActualHeight/2),win);
                            Require(Ui.Parent<Button>(win.InputHitTest(pt) as DependencyObject)==b);
                            Click(b);Pump(60);Eq(win.Scope,disk.Id);
                            Require(home.Rows.Items.Cast<AppRow>().All(row=>row.VolumeId==disk.Id));
                        }
                        if(width==840)Shot(win.Frame,"simple-catalog-narrow");
                        home.ChooseDrive(second.Id);
                        var saved=view.Selected;var level=view.Level;
                        win.HomeNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
                        Require(view.IsVisible && view.Selected==saved && view.Level==level);
                        win.HomeNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
                        Require(view.Map.Overview && view.Selected==saved);
                        win.AppsShortcut.IsChecked=true;Pump();
                        Click(home.Disks.Children.OfType<Button>().First());Pump();Eq(win.Scope,"");
                    }
                });
                Case("S05 • 使用记录口径一致，旧保留偏好不显示，非登记的可靠游戏也能匹配",()=>
                {
                    win.Width=1300;win.Height=791;
                    win.Navigate(PageId.Stats);Pump(190);
                    var page=(StatsView)win.ContentArea.Content;
                    var historyItems=page.Leaders.Items.Cast<HistoryItem>().ToArray();
                    Require(historyItems.Length>4&&historyItems.All(row=>row.Source is Kind.Game or Kind.App && row.Id!=""));
                    Require(historyItems.Any(row=>row.Id=="product:forest"&&row.Source==Kind.Game));
                    Eq(historyItems.Select(x=>x.Id).Distinct().Count(),historyItems.Length);
                    Require(!StatsView.ExportHtml(historyItems).Contains("未归属系统项"));
                    Shot(win.Frame,"simple-history");
                    page.Scope.SelectedIndex=2;Pump();Shot(win.Frame,"simple-history-games");
                    Eq(db.Jobs().Count,0);
                });
                Case("S06 • 五百条模拟记录虚拟化、时间分组、筛选和空结果恢复",()=>
                {
                    win.Navigate(PageId.Jobs);Pump(140);
                    var page=(JobsView)win.ContentArea.Content;
                    Require(page.Empty.IsVisible && !page.Reset.IsVisible && win.IsTest);
                    var now=new DateTime(2026,12,24,16,40,0,DateTimeKind.Local);
                    var batch=Enumerable.Range(0,500).Select(i=>new WorkPlan{Id="demo:"+i,Type=WorkType.Copy,
                        Items={new PlanItem{Source=@"X:\素材 "+i+".mov"}},Started=now.AddMinutes(-i*29).ToUniversalTime().Ticks,
                        State=i==2?"已核对":i==7?"中断待核对":i==10?"已恢复":"已完成",Finished=i!=7}).ToList();
                    foreach(var job in batch)db.SaveJob(job);
                    page.Reload();SpinUntil(()=>page.UpToDate);Pump(185);
                    var list=page.Rows;
                    Eq(list.Items.Count,500);
                    var generated=Descendants<ListBoxItem>(list).Count();
                    Require(generated>0 && generated<80,"虚拟化数量 "+generated);
                    var lines=list.Items.Cast<JobsView.JobLine>().ToArray();
                    Require(lines[0].ShowDay==Visibility.Visible && lines[1].ShowDay==Visibility.Collapsed);
                    Require(lines[7].Warning.Contains("中断") && lines[7].Attention && !lines[2].Attention);
                    var scroll=Ui.FindChild<ScrollViewer>(list);
                    scroll.ScrollToBottom();Pump(280);scroll.ScrollToBottom();Pump(140);
                    Require(list.ItemContainerGenerator.ContainerFromIndex(499)!=null,"最后一条记录不可见");
                    page.Status.SelectedIndex=1;Pump(150);Eq(list.Items.Count,1);Require(scroll.VerticalOffset<1);
                    Require(((JobsView.JobLine)list.Items[0]).ShowDay==Visibility.Visible);
                    page.Status.SelectedIndex=2;Pump(100);Eq(list.Items.Count,498);
                    page.Find.Text="素材 10.";Pump(90);Eq(list.Items.Count,1);
                    page.Find.Text="没有这条记录";Pump(85);Require(page.Reset.IsVisible && !list.IsVisible);
                    Click(page.Reset);SpinUntil(()=>page.UpToDate);Eq(list.Items.Count,500);Eq(page.Find.Text,"");Eq(page.Status.SelectedIndex,0);
                    db.MarkReviewed("demo:7");
                    foreach(var job in batch)db.ForgetJob(job.Id);
                    page.Reload();SpinUntil(()=>page.UpToDate);Eq(db.Jobs().Count,0);
                });
                Case("S07 • 只读任务详情、主题列表、折叠读数与键盘重开",()=>
                {
                    var page=(JobsView)win.ContentArea.Content;
                    var record=new WorkPlan{Id="demo:copy",Type=WorkType.Copy,Finished=true,State="已完成",
                        Destination=@"X:\模拟\展示",DestinationVolume="demo:X",Started=DateTime.UtcNow.Ticks};
                    record.Readings.Add(new VolumeReading{Name="X:",Id="demo:X",Before=350000L,After=344444L});
                    record.Items.Add(new PlanItem{Count=1,Source=@"Y:\模拟\海岸调色.mov",Target=@"X:\模拟\展示\海岸调色.mov",
                        SourceVolume="demo:Y",Length=5556,Submitted=true,Step=ItemStep.Complete});
                    db.SaveJob(record);
                    win.Width=1390;win.Height=850;page.Reload();Pump(195);
                    var first=(ListBoxItem)page.Rows.ItemContainerGenerator.ContainerFromIndex(0);
                    Require(AutomationProperties.GetName(first).Contains("海岸调色.mov"));
                    Click(Ui.FindChild<Button>(first));Pump(175);
                    Require(win.Shade.IsVisible && win.PaneTitle.Text=="操作详情");
                    var list=Ui.FindChild<PlanList>(win.PaneContent);
                    Require(list!=null && list.Style==win.FindResource(typeof(ListBox)) &&
                        list.Background is System.Windows.Media.SolidColorBrush brush && brush.Color.A==0);
                    Require(list.ActualHeight>50 && list.ActualHeight<240,"单项结果高度 "+list.ActualHeight);
                    var fields=Descendants<TextBox>(list).ToArray();
                    Require(fields.Length>=2 && fields.All(b=>b.IsReadOnly) && fields.Any(b=>b.Text.Contains(record.Items[0].Target)));
                    var readings=Descendants<Expander>(win.PaneContent).Single(e=>AutomationProperties.GetName(e)=="操作前后读数");
                    Require(!readings.IsExpanded);
                    readings.IsExpanded=true;Pump(120);
                    Require(Descendants<TextBlock>(readings).Any(t=>t.IsVisible && t.Text.Contains("→")));
                    win.HideDrawer();Pump(115);
                    var key=new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                        PresentationSource.FromVisual(page.Rows),Environment.TickCount,System.Windows.Input.Key.Enter)
                        {RoutedEvent=System.Windows.Input.Keyboard.PreviewKeyDownEvent};
                    first.RaiseEvent(key);Pump(160);
                    Require(key.Handled && win.Shade.IsVisible && win.PaneTitle.Text=="操作详情");
                    win.HideDrawer();Pump();Eq(db.Jobs().Count,1);Eq(db.Job(record.Id).State,"已完成");
                });
                Case("S08 • 合集小窗在两层间切换，滚动和筛选保留选择，离线禁定位",()=>
                {
                    double min=win.MinWidth,height=win.MinHeight;
                    int before=db.Jobs().Count;
                    win.MinWidth=620;win.MinHeight=455;
                    win.Width=620;win.Height=465;
                    db.NameCollection("模拟对照");var id=db.NameCollection("模拟合集");
                    win.Navigate(PageId.Collections);Pump(150);
                    var page=(CollectionsView)win.ContentArea.Content;
                    page.Activate(id);Pump(120);
                    Button Action(string label)=>Descendants<Button>(page).First(b=>b.IsVisible && AutomationProperties.GetName(b)==label);
                    CheckBox[] Members()=>Descendants<CheckBox>(page).Where(c=>c.IsVisible && c.Tag is CollectionMember).ToArray();
                    string Selection()=>Descendants<TextBlock>(page).First(t=>t.IsVisible && t.Text.StartsWith("已选 ")).Text;
                    try
                    {
                        var sample=Enumerable.Range(1,77).Select(i=>new CollectionMember
                        {
                            CollectionId=id,Volume="sample",Key="s"+i,Folder=true,LastPath=@"X:\模拟\片段"+i.ToString("00"),
                            Entry=i==2?null:new CatalogEntry{Folder=true,Volume="sample",Key="s"+i,Path=@"X:\模拟\片段"+i.ToString("00"),Bytes=1024L*i},
                            State=i==2?MemberState.Offline:MemberState.Present
                        }).ToList();
                        page.Selected.Count=77;page.BindMembers(sample);Pump(135);
                        var field=Descendants<TextBox>(page).Single(t=>AutomationProperties.GetName(t).Contains("成员"));
                        var filter=Descendants<TextBox>(page).Single(t=>AutomationProperties.GetName(t)=="搜索合集");
                        Require(field.IsVisible && !filter.IsVisible);
                        var memberList=Descendants<ScrollingRows>(page).Single();
                        Require(Members().Length>=2 && Members().Length<=memberList.Step+5);Require(!Members()[1].IsEnabled);
                        var check=Members()[0];
                        ((IToggleProvider)new CheckBoxAutomationPeer(check).GetPattern(PatternInterface.Toggle)).Toggle();Pump();
                        memberList.Go(36,false);Pump(110);Require(Selection().Contains("1 项在视野外"));
                        Click(Action("合集列表"));Require(!field.IsVisible && filter.IsVisible);
                        win.Width=1190;win.Height=700;Pump(140);Require(field.IsVisible && filter.IsVisible);
                        win.Width=620;win.Height=465;Pump(165);Require(!field.IsVisible && filter.IsVisible);
                        Click(Action("模拟合集"));Require(field.IsVisible && !filter.IsVisible);
                        Eq(memberList.Range.First,36);Require(Members().Any(c=>((CollectionMember)c.Tag).Key=="s37"));memberList.Go(0,false);Pump();
                        Require(Members().Single(c=>((CollectionMember)c.Tag).Key=="s1").IsChecked==true && !Selection().Contains("视野外"));
                        field.Text="片段02";Pump(110);Eq(Members().Length,1);
                        Require(!Action("打开实际位置").IsEnabled && !Action("关联").IsEnabled && Action("从合集移出").IsEnabled);
                        Require(Selection().Contains("1 项在视野外"));field.Clear();Pump();
                        Click(Action("取消选择"));Require(Members().All(m=>m.IsChecked!=true));
                        Require(!page.Loading && db.Collections().All(c=>c.Count==0));Eq(db.Jobs().Count,before);
                    }
                    finally
                    {
                        page.Reload();win.MinWidth=min;win.MinHeight=height;win.Width=1340;win.Height=830;Pump();
                    }
                });
                Case("S09 • 关联画板在紧凑窗口中切换依据、保留勾选并让键盘焦点回到画面内",()=>
                {
                    int before=db.Jobs().Count;
                    double min=win.MinWidth,height=win.MinHeight;
                    win.MinWidth=620;win.MinHeight=455;
                    win.Width=620;win.Height=465;Pump(130);
                    var board=new RelationBoard(win);
                    win.Rail.IsEnabled=win.ContentArea.IsEnabled=false;
                    win.RelationHost.Content=board;win.RelationHost.Visibility=Visibility.Visible;
                    CatalogEntry Folder(string name,string parent="模拟")=>new CatalogEntry
                    {
                        Volume="sample",Key="demo:"+name,Path=Path.Combine(@"X:\",parent,name),
                        Folder=true,Kind=Kind.Project,Bytes=4096
                    };
                    Button Action(string name)=>Descendants<Button>(board).Single(b=>b.IsVisible && AutomationProperties.GetName(b)==name);
                    CheckBox Pick(CatalogEntry entry)=>Descendants<CheckBox>(board.Scene).Single(b=>ReferenceEquals(entry,b.Tag));
                    void Hit(ButtonBase control)
                    {
                        var p=control.TranslatePoint(new Point(control.ActualWidth*.5,control.ActualHeight*.5),win);
                        Require(Ui.Parent<ButtonBase>(win.InputHitTest(p) as DependencyObject)==control,"画板命中 "+AutomationProperties.GetName(control));
                    }
                    try
                    {
                        var data=new RelationRead{Center=Folder("城市夜景"),Missing=2};
                        var clips=Enumerable.Range(0,4).Select(i=>Folder("分镜"+i,"位置"+i)).ToArray();
                        foreach(var entry in clips)data.Items.Add(new RelationHit{Other=entry,Type="工程引用",Reason="模拟记录"});
                        data.Items[2].Missing=true;clips[1].Offline=true;
                        board.Present(data);Pump(150);board.Fit();Pump();
                        Require(board.Scale>.8 && !Pick(clips[2]).IsEnabled);
                        foreach(var control in Descendants<ButtonBase>(board.Scene).Where(c=>c.IsVisible && c.IsEnabled))Hit(control);
                        var toggle=(IToggleProvider)new CheckBoxAutomationPeer(Pick(clips[0])).GetPattern(PatternInterface.Toggle);
                        toggle.Toggle();Pump();Eq(board.SelectedCount,1);Require(Action("集中整理").IsEnabled);
                        toggle.Toggle();Eq(board.SelectedCount,0);Require(!Action("集中整理").IsEnabled);
                        toggle.Toggle();Click(Action("查看依据 分镜1"));
                        Require(!board.Scene.IsVisible && !Action("在文件整理中定位").IsEnabled);
                        var escape=new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                            PresentationSource.FromVisual(board),Environment.TickCount,System.Windows.Input.Key.Escape)
                            {RoutedEvent=System.Windows.Input.Keyboard.PreviewKeyDownEvent};
                        board.RaiseEvent(escape);Pump(130);
                        Require(escape.Handled && board.Scene.IsVisible && win.Board==board && Pick(clips[0]).IsChecked==true);
                        Click(Action("查看依据 分镜2"));Require(!Action("设为中心").IsEnabled);
                        win.Width=1340;win.Height=830;Pump(125);
                        Require(board.Scene.IsVisible && Action("收起关联依据").IsVisible);
                        Click(Action("收起关联依据"));
                        board.ZoomAt(3,new Point(0,0));board.Pan(-1200,-300);
                        var first=Action("查看依据 分镜0");first.Focus();Pump(110);Hit(first);
                        Click(Action("适应窗口"));Click(Action("清除画板选择"));Eq(board.SelectedCount,0);
                        Require(Pick(clips[0]).IsChecked==false);
                        Eq(db.Jobs().Count,before);
                    }
                    finally
                    {
                        win.CloseBoard(false);win.MinWidth=min;win.MinHeight=height;win.Width=1340;win.Height=830;Pump();
                    }
                });
                Case("S10 • 同位置分组滚动、跨组选择和返回原位置",()=>
                {
                    int before=db.Jobs().Count;
                    double min=win.MinWidth,height=win.MinHeight;
                    win.MinWidth=620;win.MinHeight=455;
                    win.Width=620;win.Height=465;Pump();
                    var board=new RelationBoard(win);
                    win.Rail.IsEnabled=win.ContentArea.IsEnabled=false;
                    win.RelationHost.Content=board;win.RelationHost.Visibility=Visibility.Visible;
                    CatalogEntry Folder(int i)=>new CatalogEntry
                    {
                        Volume="sample",Key="folder:"+i,Path=Path.Combine(@"X:\",i>=4?"素材":"独立"+i,"片段"+i),
                        Folder=true,Kind=Kind.Project,Bytes=1024L
                    };
                    Button Action(string name)=>Descendants<Button>(board).Single(b=>b.IsVisible && AutomationProperties.GetName(b)==name);
                    try
                    {
                        var data=new RelationRead{Center=Folder(-1)};
                        for(int i=0;i<24;i++)data.Items.Add(new RelationHit{Other=Folder(i),Type="工程成员",Reason="示例"});
                        board.Present(data);Pump(115);
                        board.ScrollBoard(board.ScrollLimit);Pump();
                        Click(Action(@"展开 X:\素材"));Eq(board.GroupPath,@"X:\素材");Eq(board.ScrollOffset,0d);
                        var target=data.Items[4].Other;
                        CheckBox Pick()=>Descendants<CheckBox>(board.Scene).Single(c=>ReferenceEquals(c.Tag,target));
                        ((IToggleProvider)new CheckBoxAutomationPeer(Pick()).GetPattern(PatternInterface.Toggle)).Toggle();
                        Require(board.ScrollLimit>0);board.ScrollBoard(board.ScrollLimit);Pump();Require(board.ScrollOffset>0);Eq(board.SelectedCount,1);
                        Require(Descendants<TextBlock>(board).Any(t=>t.IsVisible && t.Text.Contains("视野外 1")));
                        Click(Action("全部位置"));Eq(board.GroupPath,"");Eq(board.ScrollOffset,board.ScrollLimit);Eq(board.SelectedCount,1);
                        Click(Action(@"展开 X:\素材"));Require(Pick().IsChecked==true);
                        Click(Action("清除画板选择"));Require(Pick().IsChecked==false);Eq(board.SelectedCount,0);
                        Eq(db.Jobs().Count,before);
                    }
                    finally
                    {
                        win.CloseBoard(false);win.MinWidth=min;win.MinHeight=height;win.Width=1340;win.Height=830;Pump();
                    }
                });
            }
            finally{win.ForceExit();Pump();runtime.Shutdown();}
        }
    }
}
