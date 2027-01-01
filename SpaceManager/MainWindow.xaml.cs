using System;
using System.Collections.Generic;
using System.Linq;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Threading;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Forms = System.Windows.Forms;
using System.Diagnostics;

namespace SpaceManager
{
    internal enum PageId
    {
        Home, Files, Stats, Apps, Jobs, Settings, Collections, Personalization
    }
    public sealed class OverviewTab : RadioButton
    {
        // 默认 OnToggle 先触发 Checked，Click 就无法区分切回总览和再次点击总览。
        // 鼠标和键盘统一由 ShowHome 选中此项，辅助技术直接选中仍走 NavChecked。
        protected override void OnToggle() { }
    }
    public partial class MainWindow : Window
    {
        internal Store Db
        {
            get;
        }
        private Snapshot data;
        internal Snapshot Data
        {
            get=>data;
            private set
            {
                data=value;
                InvalidatePages();
                if(Privacy.Active)Privacy=PrivateSpace.Read(Db.Get(PrivateSpace.Setting),value);
            }
        }
        internal Dictionary<string, Preference> Prefs
        {
            get; private set;
        }
        internal HistoryBook History
        {
            get; private set;
        }
        internal PageId Current
        {
            get; private set;
        }
        internal bool Busy => activity != null;
        internal bool Compact => ActualWidth < 1140;
        internal bool IsTest
        {
            get;
        }
        internal string Scope { get; set; } = "";
        private readonly RadioButton[] nav;
        private PageId beforePersonalization;
        private readonly Dictionary<PageId, ISpaceView> views = new Dictionary<PageId, ISpaceView>();
        private readonly DispatcherTimer toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        private readonly DispatcherTimer volumeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(16) };
        private CancellationTokenSource activity;
        private readonly DispatcherTimer delayedCheck = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
        private bool initialized, closeAfter, shuttingDown, skipTray, refreshing;
        private IInputElement beforeDrawer;
        private string panelKey = "";
        private Forms.NotifyIcon tray;
        private System.Drawing.Icon trayIcon;
        private HwndSource source;
        private bool exiting;
        internal readonly WheelMotion Wheel;
        private StartupVolumes startupVolumes;
        private bool unresolvedAtStartup;
        private Task<StartupState> startupRead;

        // 产品只在完整数据与隐私过滤就绪后显示窗口，后台慢读期间不阻塞调度器。
        internal static async Task<MainWindow> OpenAsync(Store db,StartupVolumes drives)
        {
            var window=new MainWindow(db,false,drives);
            window.ApplyStartup(await window.startupRead);
            return window;
        }

        // 既有离屏探针在构造返回时即检查数据，与真实入口复用同一条读取和校验路径。
        internal MainWindow(Store db, bool testMode = false)
            :this(db,testMode,testMode?null:new StartupVolumes(Ntfs.Drives))
        {
            ApplyStartup(startupRead.GetAwaiter().GetResult());
        }
        private MainWindow(Store db,bool testMode,StartupVolumes drives)
        {
            Db = db;
            IsTest=testMode;
            PrepareSession();
            FirstView.Prepare();
            startupVolumes=drives;
            Index = new FileIndex(db);
            Icons.UseProfile(db);
            bool prepare=Environment.ProcessorCount>=4;
            // 在主库交给后台前读完主题设置。构造画刷不再串在读快照和解码之前。
            var (skin,dark)=Appearance.ReadTheme(db);
            var paper=prepare && !dark && skin==SkinKind.Glass ? Task.Run(FrostedPaper.PrepareDay) : null;
            startupRead=Task.Run(()=>new StartupState(db,Index,drives));
            Appearance.Apply(skin,dark,deferPaper:paper!=null);
            using(var warm=FirstView.PrepareGraphics())
            {
                // 仅在加载 BAML 时暂缓样式对字形渲染的首次请求，布局前恢复原样式。
                if(warm!=null)TextOptions.SetTextRenderingMode(this,TextRenderingMode.Auto);
                InitializeComponent();
                if(warm!=null)ClearValue(TextOptions.TextRenderingModeProperty);
            }
            Wheel=new WheelMotion(this);
            StyleNavigation();
            PrepareNavigation();
            BorderLight=new BorderLight(this);
            PreviewMouseDown+=(s,e)=>{
                if(e.ChangedButton==MouseButton.XButton1 && !e.Handled)e.Handled=TryBack();
                if(e.ChangedButton==MouseButton.XButton2 && !e.Handled && Current==PageId.Files && !Shade.IsVisible)e.Handled=Files.ForwardOne();
            };
            // 导航不使用底图。先构造控件，在挂到窗口背景前再等待冻结的图像。
            if(paper!=null)
            {
                paper.GetAwaiter().GetResult();
                Application.Current.Resources["WindowLight"]=FrostedPaper.Get(dark);
            }
            Frame.SetResourceReference(Border.BackgroundProperty, "WindowLight");
            Background=Desk.Paper;
            nav = new[] { HomeNav, FilesNav, StatsNav, AppsShortcut, JobsNav, SetNav, CollectionsNav, PersonalNav };
            var max = SystemParameters.WorkArea;
            var minimum = DesktopWindows.Minimum(max.Size);
            MinWidth = minimum.Width;
            MinHeight = minimum.Height;
            Width = Math.Max(MinWidth, Math.Min(1320, max.Width * .92));
            Height = Math.Max(MinHeight, Math.Min(854, max.Height * .92));
            void PlaceToast()=>ToastBox.Margin=new Thickness(24,0,24,
                ProgressArea.IsVisible?ProgressArea.ActualHeight+18:30);
            ProgressArea.SizeChanged+=(_,_)=>PlaceToast();
            ProgressArea.IsVisibleChanged+=(_,_)=>PlaceToast();
            toastTimer.Tick += (s, e) => HideToast();
            volumeTimer.Tick += async (s, e) => await RefreshVolumes();
            delayedCheck.Tick += async (s, e) => { delayedCheck.Stop(); await RefreshVolumes(); };
        }
        private void ApplyStartup(StartupState initial)
        {
            startupRead=null;
            Data=initial.Data;
            Privacy=initial.Privacy;
            Prefs=initial.Preferences;
            unresolvedAtStartup=initial.UnresolvedJobs;
            if(initial.DrivesApplied || startupVolumes?.ApplyOrDefer(Data)==true)startupVolumes=null;
        }
        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            source = (HwndSource)PresentationSource.FromVisual(this);
            Icons.SetScale(VisualTreeHelper.GetDpi(this).PixelsPerDip);
            // 子 Image 初次布局也会冒泡 DpiChanged，不能在该事件中再次创建图标。
            DpiChanged += (s, e) =>
            {
                if(!ReferenceEquals(e.OriginalSource,this) || e.NewDpi.PixelsPerDip==e.OldDpi.PixelsPerDip)return;
                Icons.SetScale(e.NewDpi.PixelsPerDip);
                if(initialized)RefreshArtwork(null);
                CheckWorkArea();
            };
            ConfigureDesktopFrame();
            if (DesktopWindows.ModernFrame)
            {
                Maxi.PreviewMouseMove += CaptionMove;
                Maxi.PreviewMouseLeftButtonUp += CaptionRelease;
                Maxi.LostMouseCapture += (_, _) => CancelCaptionPress();
            }
            source?.AddHook(Notifications);
            Icons.Invalidated+=OnArtworkInvalidated;
        }
        private IntPtr Notifications(IntPtr hwnd, int message, IntPtr w, IntPtr l, ref bool handled)
        {
            if (DesktopWindows.ModernFrame && !shuttingDown)
            {
                var result = CaptionMessage(hwnd, message, w, l, ref handled);
                if (handled) return result;
            }
            if (message == 0x0024 && l != IntPtr.Zero) // WM_GETMINMAXINFO
                WorkArea.SetMaximum(hwnd,l);
            if (message is 0x001A or 0x007E or 0x02E0 or 0x0047) // 工作区、显示器、DPI 或窗口位置
                CheckWorkArea();
            if (message == 0x219 && initialized && !IsTest)
            {
                delayedCheck.Stop();
                delayedCheck.Start();
            }
            return IntPtr.Zero;
        }
        private async void WindowLoaded(object sender, RoutedEventArgs e)
        {
            if (initialized)
                return;
            PrepareFeedback();
            RestoreMapStyle();
            History = new HistoryBook(IsTest);
            if(Db.HasUnknownPreferenceOwner)History.PauseForUnknownOwner();
            initialized = true;
            Adapt();
            // 建窗和布局期间卷枚举可能已完成。首次地图直接使用新状态，避开紧接着又 Reload。
            if(startupVolumes?.Reading.Status==TaskStatus.RanToCompletion && startupVolumes.ApplyOrDefer(Data))
                startupVolumes=null;
            Navigate(PageId.Home);
            if(Privacy.Damaged)Toast("隐私空间清单无法读取，隐藏可能未生效。原记录已保留。",true);
            else if(History.Paused)Toast(History.Issue,true);
            else if(Db.HasDamagedPreferences)Toast("部分应用偏好异常。已保留原记录并暂停显示相关使用历史，请在设置中查看。",true);
            if (!IsTest)
            {
                if(startupVolumes!=null)
                {
                    IList<Volume> actual;
                    try{actual=await startupVolumes.Reading;}
                    catch(Exception ex) when(Discovery.Recoverable(ex))
                    {
                        actual=Array.Empty<Volume>();
                        if(!shuttingDown)Toast("未能核对磁盘连接，保留上次结果。",true);
                    }
                    if(shuttingDown || closeAfter)return;
                    Data.RefreshOnline(actual);
                    startupVolumes=null;
                    Reload();
                }
                volumeTimer.Start();
                SyncFeeds();
                changeTimer.Tick+=ChangeTick;
                changeTimer.Start();
                MonitorUpdated();
                if(Db.UpgradeSource!="")Toast("升级前的主库已备份，可在设置查看位置。");
                if (Data.Warnings.Any(w => w.Contains("已恢复上一份")))
                    Toast("已回退到上一次完整扫描，请查看报告并重扫。", true);
                if (unresolvedAtStartup)
                    Toast("检测到待核对的操作。可在“操作记录”查看，不会自动处理源文件。", true);
                if(!OfferWelcome())await ContinueStartup();
            }
            else
                MonitorUpdated();
        }
        internal async Task RefreshVolumes(bool notify = false)
        {
            if (Busy || silentIndex != null || refreshing || shuttingDown || IsTest || startupVolumes!=null)
                return;
            refreshing = true;
            try
            {
                var now = await Task.Run(() => Ntfs.Drives());
                if (shuttingDown || Busy || silentIndex != null)
                    return;
                bool changed = Data.Volumes.Count(x => x.Online) != now.Count || now.Any(v => Data.Drive(v.Id)?.Online != true || !Info.CI.Equals(Data.Drive(v.Id)?.Root, v.Root));
                Data.RefreshOnline(now);
                if(changed){SyncFeeds();_ = ResumeIndexed();}
                if (changed)
                {
                    if(RelationHost.Content is RelationBoard graph)graph.Refresh();
                    History?.Bind(Data, Prefs);
                    Reload();
                    if (Shade.IsVisible)
                        HideDrawer();
                    Toast("磁盘连接已变化。已保留历史读数，重新扫描可核实位置。");
                }
                else if (notify)
                    Reload();
                else if (Current==PageId.Home && views.TryGetValue(Current, out var x))
                    ((HomeView)x).RefreshDriveNumbers();
            }
            catch (Exception ex)
            {
                if(notify)Alert("无法更新磁盘",ex);
                else SupportSummary.Record(ex,LogArea.Refresh);
            }
            finally { refreshing = false; }
        }
        internal Preference GetPref(string id) => Prefs.TryGetValue(id, out var p) ? p.Copy() : new Preference { Id = id };
        internal void WritePref(Preference p, bool refresh = true)
        {
            var old = GetPref(p.Id);
            Db.SavePreference(p);
            Prefs[p.Id] = p.Copy();
            InvalidatePages();
            History.Bind(Data,Prefs);
            PublishHistory();
            if (refresh)
                Reload();
            if(!IsTest && old.Tags!=p.Tags && Data.Apps.Any(a=>a.Id==p.Id && a.Roots.Any(r=>Data.Drive(r.VolId)?.Generation>0)))
                _ = Scan(false,true);
        }
        private void MonitorUpdated()
        {
            if (!initialized || shuttingDown)
                return;
            if (tray != null) tray.Text=Info.Title;
            if (views.TryGetValue(Current, out var view))
                view.Tick();
        }
        internal async Task LoadHistory(bool force=false)
        {
            if(shuttingDown || History==null)return;
            var read=History.Acquire(force);
            if(History.Loading && initialized && Current==PageId.Apps)Home.UpdateHistoryStatus();
            var trace=History.Loading?SupportSummary.Begin(LogArea.Usage):default;
            bool updated;
            try{updated=await read;trace.End();}
            catch(Exception ex){trace.End(LogResult.Failed,ex);throw;}
            if(!updated || shuttingDown)return;
            History.Bind(Data,Prefs);
            PublishHistory();
        }
        private void PublishHistory()
        {
            fresh.Remove(PageId.Stats);
            if(views.TryGetValue(PageId.Home,out var home))((HomeView)home).HistoryUpdated();
            if(Current==PageId.Stats && views.TryGetValue(PageId.Stats,out var stats))((StatsView)stats).UpdateAmounts();
        }
        private ISpaceView BuildView(PageId id) => id switch
        {
            PageId.Files => new FilesView(this),
            PageId.Stats => new StatsView(this),
            PageId.Apps => Home,
            PageId.Collections => new CollectionsView(this),
            PageId.Jobs => new JobsView(this),
            PageId.Settings => new SettingsView(this),
            PageId.Personalization => new SettingsView(this,personalization:true),
            _ => new HomeView(this)
        };
        internal HomeView Home => (HomeView)views[PageId.Home];
        internal FilesView Files => (FilesView)views[PageId.Files];
        internal void Navigate(PageId page)
        {
            if (!initialized)
                return;
            CancelPendingPage();
            Wheel.Stop();
            if(RelationHost.Content!=null)CloseBoard(false);
            HideDrawer();
            CheckPage(page);
            var from=Current;
            bool changed=from!=page;
            if(changed){StopOverlays();LeavePage(from);}
            if(changed && page==PageId.Personalization)beforePersonalization=Current;
            Current = page;
            PageBack.Visibility=Ui.Show(page!=PageId.Home);
            CollectionsNav.Visibility=Ui.Show(page==PageId.Collections);
            StatsNav.Visibility=Ui.Show(page==PageId.Stats);
            JobsNav.Visibility=Ui.Show(page==PageId.Jobs);
            FitNavigation(changed);
            PageSelection.Select(page is PageId.Settings or PageId.Personalization ? null : nav[(int)page]);
            if (page != PageId.Home) UseCanvas(false);
            if (!views.TryGetValue(page, out var view))
                views[page] = view = TakeWarmView(page) ?? BuildView(page);
            foreach(var pair in headers)pair.Key.Visibility=Ui.Show(pair.Value==page);
            ActionsTray.Visibility=Ui.Show(PageActions.Children.OfType<FrameworkElement>().Any(item=>item.Visibility==Visibility.Visible));
            ContentArea.Display((FrameworkElement)view);
            PresentPage(page,view,changed);
            if(changed)
            {
                EnterPage(from,page);
                RestorePageFocus(page);
            }
        }
        private void NavChecked(object sender, RoutedEventArgs e)
        {
            if (!initialized || checkingPage)
                return;
            int index = Array.IndexOf(nav, (RadioButton)sender);
            if (index >= 0)
                RequestPage((PageId)index);
        }
        internal void Reload()
        {
            InvalidatePages();
            if (views.TryGetValue(Current, out var view))
                PresentPage(Current,view,false);
        }
        internal (string Path,bool List,string Volume,bool FromHome,string Target,string Key,string Scope,string ParentKey)? PendingFolder;
        internal void OpenFiles(string folder,bool asList=false,string volumeId=null,string target=null,string key=null,string scope=null,string parentKey=null)
        {
            bool fromHome=Current==PageId.Home;
            RequestPage(PageId.Files,()=>PendingFolder=(folder,asList,volumeId,fromHome,target,key,scope,parentKey));
        }
        internal void StatsFor(string id)
        {
            Navigate(PageId.Stats);
            ((StatsView)views[PageId.Stats]).OpenApp(id);
        }
        // 部分页面在打开侧栏之前就用 Content 比较请求归属，因此容器始终可读。
        internal ContentControl PaneContent=NewPane();
        private static ContentControl NewPane()=>new ContentControl
            {Name="PaneContent",Focusable=false,HorizontalContentAlignment=HorizontalAlignment.Stretch};
        private Grid drawerRoot;
        internal GlassSheet Drawer;
        internal Border SheetShadow,PaneFoot;
        internal Button Dismiss;
        internal ScrollViewer PaneScroll;
        internal TextBlock PaneTitle;
        private void EnsureDrawer()
        {
            if(Drawer!=null)return;
            var root=(Grid)((DataTemplate)FindResource("DrawerContent")).LoadContent();
            T Get<T>(string name) where T:FrameworkElement=>
                root.FindName(name) as T??throw new InvalidOperationException(name);
            SheetShadow=Get<Border>(nameof(SheetShadow));
            PaneFoot=Get<Border>(nameof(PaneFoot));
            Dismiss=Get<Button>(nameof(Dismiss));
            PaneTitle=Get<TextBlock>(nameof(PaneTitle));
            PaneScroll=Get<ScrollViewer>(nameof(PaneScroll));
            PaneScroll.Content=PaneContent;
            WheelMotion.Attach(PaneScroll);
            Drawer=Get<GlassSheet>(nameof(Drawer));
            drawerRoot=root;
            Shade.Children.Add(root);
        }
        internal void ShowPanel(string title, FrameworkElement content, UIElement footer = null, double width = 453, string key = "")
        {
            Wheel.Stop();
            departure.Stop();
            CancelQuestion();StopSpaceTool();StopSheet();
            EnsureDrawer();
            bool opening=!Shade.IsVisible;
            bool sheet=key.StartsWith("sheet:",StringComparison.Ordinal);
            bool changedMode=sheet!=(Drawer.HorizontalAlignment==HorizontalAlignment.Center);
            if(opening)
            {
                EndFade();
                if(Current==PageId.Home)
                {
                    Home.Surface.Reveal.Stop();
                    Home.Surface.Slide.Stop();
                    Home.Surface.Zoom.Stop();
                }
                beforeDrawer=Keyboard.FocusedElement;
                Drawer.Capture(RelationHost.IsVisible?RelationHost:ContentArea);
            }
            bool rounded=sheet || GlassArt.Active;
            Drawer.HorizontalAlignment=sheet?HorizontalAlignment.Center:HorizontalAlignment.Right;
            Drawer.VerticalAlignment=sheet?VerticalAlignment.Center:VerticalAlignment.Stretch;
            if(rounded)Drawer.SetResourceReference(Border.CornerRadiusProperty,"PanelRadius");
            else Drawer.CornerRadius=new CornerRadius(0);
            Drawer.Margin=sheet?new Thickness(16,12,16,20):rounded?new Thickness(8,4,8,8):new Thickness(0);
            Drawer.BorderThickness=rounded?new Thickness(1):new Thickness(1,0,0,0);
            SheetShadow.Visibility=Ui.Show(sheet);
            PaneScroll.Padding=sheet?new Thickness(20,12,20,16):new Thickness(20,16,20,24);
            Drawer.Width = width;
            Drawer.MaxWidth = DrawerLimit;
            System.Windows.Automation.AutomationProperties.SetName(Dismiss,sheet?"关闭弹窗":"关闭侧栏");
            if(sheet)sheetToken=new CancellationTokenSource();
            panelKey = key;
            PaneTitle.Text = title;
            PaneContent.Content = content;
            PaneFoot.Child = footer;
            PaneFoot.Visibility = Ui.Show(footer != null);
            Shade.Visibility = Visibility.Visible;
            LayoutObjectLayer();
            if(opening || changedMode)FadeView(Drawer);
            PaneScroll.ScrollToTop();
            if(IsActive)Dismiss.Focus();
        }
        internal void HideDrawer()
        {
            if (Shade.Visibility != Visibility.Visible)
                return;
            RestoreObjectLayer(false);
            Wheel.Stop();
            CancelQuestion();StopSpaceTool();StopSheet();
            if (panelKey.StartsWith("verify:",StringComparison.Ordinal)) checkingCapacity?.Cancel();
            Shade.Visibility = Visibility.Collapsed;
            Drawer.Release();
            if(Current==PageId.Home)Home.Surface.QueueRefit();
            panelKey = "";
            PaneContent.Content = null;
            PaneFoot.Child = null;
            if (beforeDrawer is UIElement el && el.IsVisible)
                el.Focus();
            beforeDrawer = null;
        }
        private void CloseShade(object s, MouseButtonEventArgs e) => DismissPanel();
        private void ClosePanel(object s, RoutedEventArgs e) => DismissPanel();

        internal void Toast(string text, bool warning = false)
        {
            if (shuttingDown)
                return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(()=>Toast(text,warning)));
                return;
            }
            if (ToastBox.IsVisible && ToastLabel.Text == text && warning == warningToast) return;
            bool arriving=ToastBox.Visibility!=Visibility.Visible;
            warningToast = warning;
            ToastLabel.Text = text;
            ToastBox.SetResourceReference(Border.BackgroundProperty, warning ? "ToastWarning" : "ToastSurface");
            ToastBox.Visibility = Visibility.Visible;
            if(MotionEnabled)notice.Begin(ToastBox,0,arriving?8:3,arriving?172:122,arriving?.75:.88);
            toastTimer.Stop();
            toastTimer.Interval = TimeSpan.FromSeconds(warning ? 8 : 4.3);
            toastTimer.Start();
        }
        private bool warningToast;
        private string dismissedAlert;
        private long dismissedTick;
        private void DismissToast(object s, RoutedEventArgs e)
        {
            e.Handled = true;
            if(warningToast)
            {
                dismissedAlert = ToastLabel.Text;
                dismissedTick = System.Diagnostics.Stopwatch.GetTimestamp();
            }
            HideToast();
        }
        private void HideToast()
        {
            toastTimer.Stop();
            notice.Stop();
            ToastBox.Visibility = Visibility.Collapsed;
        }
        internal void Alert(string title, Exception ex)=>ShowAlert(title,ex,false);
        private void ShowAlert(string title,Exception ex,bool recorded)
        {
            if (shuttingDown)
                return;
            if (IsTest)
                throw new InvalidOperationException(title, ex);
            if(!recorded)SupportSummary.Record(ex);
            string detail = title + "。" + (title=="当前操作未完成"?SupportSummary.Latest:Info.ShortError(ex));
            if(title=="当前操作未完成" && detail==dismissedAlert &&
                System.Diagnostics.Stopwatch.GetTimestamp()-dismissedTick < 4L*System.Diagnostics.Stopwatch.Frequency)return;
            Toast(detail, true);
        }
        internal void Try(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex) { Alert("未能完成操作", ex); }
        }
        internal bool Idle()
        {
            if(startupVolumes!=null)
            {
                Toast("正在核对磁盘连接，当前显示上次结果。");
                return false;
            }
            if (Busy)
            {
                Toast("有任务正在运行，请等待完成或先取消。");
                return false;
            }
            return true;
        }
        private void CancelClicked(object s, RoutedEventArgs e)
        {
            if(scanReceipt){ClearScanDisplay();return;}
            activity?.Cancel();
            CancelWork.IsEnabled = false;
            if(scanRows.Length>0)DrawScan();
            ProgressStage.Text = "正在安全停止";
            ProgressPercent.Visibility = Visibility.Collapsed;
            DescribeProgress();
        }
        private void DescribeProgress()
        {
            var description = string.Join(" · ",new[]{ ProgressDetail.Text, ProgressCount.Text }
                .Where(t=>!string.IsNullOrWhiteSpace(t)));
            System.Windows.Automation.AutomationProperties.SetHelpText(Bar, description);
            Bar.ToolTip = string.IsNullOrEmpty(description) ? ProgressStage.Text : ProgressStage.Text+"\n"+description;
        }
        private void ReportProgress(ProgressInfo info)
        {
            ProgressStage.Text = info.Stage;
            ProgressDetail.Text = info.Detail;
            ProgressCount.Text = info.Caption ?? (info.Count == 0 && info.Bytes == 0 ? "" : info.Count.ToString("N0", Info.Display) + " 项   " + Info.Bytes(info.Bytes));
            double fraction=info.Progress ?? double.NaN;
            Bar.IsIndeterminate = double.IsNaN(fraction) || double.IsInfinity(fraction);
            Bar.Value = Bar.IsIndeterminate ? 0 : Math.Max(0, Math.Min(1, fraction));
            bool known = !Bar.IsIndeterminate && !ProgressCount.Text.Contains("%");
            int percent=Bar.Value>=1 ? 100 : Math.Min(99,(int)(100*Bar.Value+1e-9));
            ProgressPercent.Text = known ? percent.ToString(Info.Display) + "%" : "";
            ProgressPercent.Visibility = Ui.Show(known);
            DescribeProgress();
            if (!IsTest && TaskbarItemInfo != null)
            {
                TaskbarItemInfo.ProgressValue = Bar.Value;
                TaskbarItemInfo.ProgressState = Bar.IsIndeterminate ? System.Windows.Shell.TaskbarItemProgressState.Indeterminate : System.Windows.Shell.TaskbarItemProgressState.Normal;
            }
        }
        internal async Task<T> Run<T>(string title, Func<CancellationToken, IProgress<ProgressInfo>, T> execute,
            bool sta = false, int delayMs = 0, RefreshRequest refresh=null) where T : class
        {
            if (!Idle() || shuttingDown || closeAfter)
                return null;
            var ct = new CancellationTokenSource();
            int jobVersion=Db.JobVersion;
            if(scanReceipt)ClearScanDisplay();
            if(refresh!=null)StartScanDisplay(refresh);
            activity = ct;
            bool shown = false;
            var last = new ProgressInfo { Stage = title, Detail = "正在准备…" };
            void Show()
            {
                if (activity != ct || ct.IsCancellationRequested || shuttingDown || closeAfter) return;
                if (!IsTest && TaskbarItemInfo == null)
                    TaskbarItemInfo = new System.Windows.Shell.TaskbarItemInfo();
                shown = true;
                CancelWork.IsEnabled = true;
                HideToast();
                ProgressArea.Visibility = Visibility.Visible;
                if(scanRows.Length>0)DrawScan();else ReportProgress(last);
            }
            async Task ShowIfStillRunning()
            {
                await Task.Delay(delayMs);
                Show();
            }
            if (delayMs > 0) _ = ShowIfStillRunning();
            else Show();
            var progress = new Progress<ProgressInfo>(info =>
            {
                if (activity != ct || ct.IsCancellationRequested) return;
                last = info;
                if(scanRows.Length>0)
                {
                    AdvanceScan(info);
                    if(shown)DrawScan();
                }
                else if (shown) ReportProgress(info);
            });
            var trace=SupportSummary.Begin(SupportSummary.Classify(title));
            try
            {
                await WaitForSilent();
                ct.Token.ThrowIfCancellationRequested();
                var value=sta?await StaThread.Run(() => execute(ct.Token, progress)):
                    await Task.Run(() => execute(ct.Token, progress));
                trace.End(SupportSummary.Outcome(refresh,value));
                return value;
            }
            catch (OperationCanceledException)
            {
                trace.End(LogResult.Cancelled);
                Toast("已取消，未提交未完成的结果。");
                return null;
            }
            catch (Exception ex)
            {
                trace.End(LogResult.Failed,ex);
                ShowAlert(title+"未完成",ex,true);
                return null;
            }
            finally
            {
                if (shown)
                {
                    if(scanRows.Length==0)ProgressArea.Visibility = Visibility.Collapsed;
                    Bar.IsIndeterminate = false;
                    if (TaskbarItemInfo != null)
                        TaskbarItemInfo.ProgressState = System.Windows.Shell.TaskbarItemProgressState.None;
                }
                if(scanRows.Length>0)EndScanDisplay(refresh,shown);
                activity = null;
                ct.Dispose();
                FinishExit();
                // 移动或改名已落库，不能依赖下次索引刷新成功才切换隐藏身份。
                if(jobVersion!=Db.JobVersion)Try(RefreshMappedPrivacy);
            }
        }
        internal void SetAppearance(bool dark) => ChangeAppearance(Appearance.Skin, dark);

        internal void SetSkin(SkinKind skin)
        {
            if (!Enum.IsDefined(typeof(SkinKind), skin)) throw new ArgumentOutOfRangeException(nameof(skin));
            if (Appearance.Skin != skin) ChangeAppearance(skin, Appearance.PreferredDark(Db, skin));
        }

        private void ChangeAppearance(SkinKind skin, bool dark)
        {
            var previous = Appearance.Skin;
            bool wasDark = Desk.Dark;
            Db.SaveAppearance(skin, dark);
            try { ApplyAppearance(skin, dark); }
            catch
            {
                // 故障时让重开后的首选项与当前窗口恢复到同一组颜色。
                try { Db.SaveAppearance(previous, wasDark); }
                finally { ApplyAppearance(previous, wasDark); }
                throw;
            }
        }
        private void ApplyAppearance(SkinKind skin, bool dark)
        {
            Wheel.Stop();
            StopTransitions();
            PreparePaper();
            InvalidatePages();
            Appearance.Apply(skin, dark);
            RefreshFrameColor();
            RefreshBackdrop(false);
            StyleNavigation();
            Background = Desk.Paper;
            if (views.TryGetValue(PageId.Home, out var home)) ((HomeView)home).Surface?.ThemeChanged();
            if (views.TryGetValue(PageId.Personalization, out var settings)) ((SettingsView)settings).SyncAppearance();
            if (initialized) RefreshArtwork(null);
            BlendPaper(true);
        }
        private void WindowSized(object sender, SizeChangedEventArgs e)
        {
            if(WindowState==WindowState.Maximized)CheckWorkArea();
            if (initialized)
            {
                StopTransitions();
                if(Drawer!=null)Drawer.MaxWidth = DrawerLimit;
                LayoutObjectLayer();
                Adapt();
                QueuePaperInk();
            }
        }
        // 每页只挂载自己的一组上下文工具。未使用的标题栏区域继续响应 Windows 拖动和双击。
        private readonly Dictionary<FrameworkElement,PageId> headers=new Dictionary<FrameworkElement,PageId>();
        internal void Header(PageId page,FrameworkElement element,bool actions=false)
        {
            if(element.Parent is Panel old)old.Children.Remove(element);
            FrameworkElement shown=element;
            if(!actions)
                shown=new GlassTray{Style=(Style)FindResource("RailGroup"),Child=element,HorizontalAlignment=HorizontalAlignment.Center};
            System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(shown,true);
            headers.Add(shown,page);
            shown.Visibility=Ui.Show(Current==page);
            if(actions)PageActions.Children.Add(shown);else PageBar.Children.Add(shown);
        }
        private bool immersive;
        internal void UseCanvas(bool active)
        {
            if (immersive == active) return;
            immersive = active;
            RefreshBackdrop(false);
            MapBackSlot.Visibility = FileAccessBar.Visibility = Home.Surface.TitleStrip.Visibility = Ui.Show(active);
            FilesNav.Visibility = Ui.Show(!active);
            Adapt(true);
        }
        private bool NarrowHeader => ActualWidth < 620;
        private double DrawerLimit => Math.Max(360, ActualWidth - (NarrowHeader ? 16 : 64));
        private void Adapt(bool moving=false)
        {
            bool compact=ActualWidth<760;
            bool wide=ActualWidth>=1100;
            // 地图继续使用原来的盘签和导航尺寸。其他页在中等宽度渐进放宽导航，
            // 为三段筛选留下整窗居中的空间。展开时宽度不变，不推挤筛选按钮。
            double navWidth=immersive ? (compact?41:wide?62:54) : WorkspaceLayout.NavigationWidth(ActualWidth);
            double gap=WorkspaceLayout.Inset(ActualWidth);
            Rail.Margin=new Thickness(gap,0,compact?111:149,0);
            Mini.Width=Maxi.Width=Quit.Width=compact?35:46;
            MoreNav.Width=wide?40:immersive?(compact?31:35):compact?32:36;
            CollectionsNav.Width=StatsNav.Width=JobsNav.Width=navWidth;
            HomeNav.Width=AppsShortcut.Width=FilesNav.Width=((Grid)FilesNav.Parent).Width=navWidth;
            if(views.TryGetValue(PageId.Home,out var overview))((HomeView)overview).Surface.ResizeTabs();
            FitNavigation(moving);
            ProgressArea.Margin = new Thickness(gap,0,gap,compact?4:8);
            ProgressDetail.Visibility = Ui.Show(scanRows.Length==0 && ActualWidth>=900);
            ProgressDetail.MaxWidth = Math.Min(284,4*Math.Floor(ActualWidth*.23/4));
            ProgressStage.MaxWidth = NarrowHeader?88:compact?120:176;
            if(scanRows.Length>0)DrawScan();
            ProgressCount.MaxWidth = NarrowHeader?104:compact?156:232;
            ContentArea.Margin=immersive?new Thickness(0):new Thickness(gap,ActualHeight<670?8:12,gap,gap);
        }
        private void StyleNavigation()
        {
            bool glass=GlassArt.Active, dark=Desk.Dark;
            Resources["NavInk"] = glass ? MapPaint.Brush(dark ? "#FAFAFA" : "#0959B9") :
                Desk.Ink;
            Resources["NavRest"] = glass ? MapPaint.Brush(dark ? "#DFDFDF" : "#33363D") : Desk.Ink;
            // 选中块用中灰透色，避免半透明白色在亮壁纸上反复提亮，掩盖小号标题。
            Resources["NavSelected"] = glass ? MapPaint.Brush(dark?"#66929292":"#B8FFFFFF") : FindResource("Mint");
            Resources["OptionPill"] = glass && dark ? MapPaint.Brush("#F0585858") : Resources["NavSelected"];
            Resources["NavEdge"] = glass ? Brushes.Transparent : FindResource("Trim");
            Resources["BarSurface"] = !glass ? FindResource("PanelSurface") : dark
                ? Appearance.Gradient(90,(0,"#D8434343"),(.25,"#D5323232"),(.72,"#D52A2A2A"),(1,"#D4353535"))
                : MapPaint.Brush("#D6F3F8FF");
            Resources["RailEdge"] = glass && !dark ? MapPaint.Brush("#30556C8B") : FindResource("PanelEdge");
            Resources["IslandSurface"]=Resources["BarSurface"];
            Resources["IslandEdge"]=Resources["RailEdge"];
            Resources["IslandShadow"]=Brushes.Transparent;
            // 与盘签同色系，任务条在明亮图片前仍有独立、均匀的文字对比度。
            Resources["TaskSurface"] = glass ? MapPaint.Brush(dark?"#E0282828":"#E8F3F9FF") : Resources["BarSurface"];
            Resources["TaskInk"] = glass ? MapPaint.Brush(dark?"#FAFAFA":"#153F5B") : FindResource("Accent");
            Resources["TaskDetail"] = glass ? MapPaint.Brush(dark?"#D9D9D9":"#354E64") : FindResource("Sub");
            Resources["TaskTrack"] = MapPaint.Brush(dark?"#40BEBEBE":"#37618BAA");
            if(glass)Bar.Template=(ControlTemplate)FindResource("GlassProgress");
            else Bar.ClearValue(Control.TemplateProperty);
            Bar.Height=glass?18:5;
            UpdateProgressMotion();
            Resources["BarRadius"]=new CornerRadius(19);
            Resources["RailInset"]=new CornerRadius(16);
            PageSelection.Refresh();
        }
        internal void UpdateProgressMotion()
        {
            foreach(var row in scanRows)row.Beam.Refresh();
            if(!Bar.IsVisible)return;
            Bar.ApplyTemplate();
            if(Bar.Template?.FindName("PART_Indicator",Bar) is ProgressBeam beam)
                beam.Refresh();
        }
        private void OpenWorkspaces(object sender,RoutedEventArgs e)
        {
            foldDelay.Stop();
            var menu=new ContextMenu{PlacementTarget=MoreNav,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
            foreach(var id in new[]{PageId.Collections,PageId.Stats,PageId.Jobs,PageId.Personalization,PageId.Settings})
            {
                if(id==PageId.Personalization)menu.Items.Add(new Separator());
                var item=new MenuItem{Header=nav[(int)id].Content,IsChecked=Current==id};
                if(id!=PageId.Personalization)item.InputGestureText="Ctrl+"+((int)id+1);
                item.Click+=(s,args)=>RequestPage(id);
                menu.Items.Add(item);
            }
            MoreNav.ContextMenu=menu;
            menu.Closed+=(o,args)=>{if(ReferenceEquals(MoreNav.ContextMenu,menu))MoreNav.ContextMenu=null;DelayFold();};
            menu.IsOpen=true;
            MenuFeedback(menu);
        }
        private void ShowHome()
        {
            if(Current!=PageId.Home || pendingPage!=null){Navigate(PageId.Home);return;}
            Home.Surface.SelectDrive(Home.Surface.Selected);
        }
        private void GoHomeClick(object sender,RoutedEventArgs e)=>ShowHome();
        private void PageBackClicked(object sender,RoutedEventArgs e)
        {
            if(!TryBack())Navigate(PageId.Home);
        }
        internal bool TryBack()
        {
            if(!initialized || WelcomeLayer.IsVisible)return false;
            if(pendingPage!=null){Navigate(Current);return true;}
            if(Shade.IsVisible){DismissPanel();return true;}
            if(RelationHost.Content is RelationBoard board){board.Back();return true;}
            if(Current==PageId.Personalization){Navigate(beforePersonalization);return true;}
            if(Current==PageId.Home)return Home.Surface.Back();
            return Current==PageId.Files && Files.BackOne();
        }
        private void KeyPressed(object sender, KeyEventArgs e)
        {
            if (!initialized)
                return;
            if (Current == PageId.Home && views.TryGetValue(PageId.Home, out var overview) &&
                ((HomeView)overview).Surface.CancelGestureKey(e)) return;
            if((e.Key==Key.System && e.SystemKey==Key.Left) || (e.Key==Key.Back && Keyboard.Modifiers==ModifierKeys.None &&
               !(Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox or ComboBox)))
            {
                e.Handled=TryBack();
                return;
            }
            if(WelcomeLayer.IsVisible)
            {
                if(e.Key==Key.Escape && !WelcomeDisk.IsDropDownOpen){SkipWelcome(null,null);e.Handled=true;}
                return;
            }
            if (e.Key == Key.F1)
            {
                Try(Shell.OpenGuide);
                e.Handled = true;
                return;
            }
            if(!Shade.IsVisible && RelationHost.Content is RelationBoard board)
            {
                if(e.Key==Key.Escape){if(!board.Dismiss())CloseBoard();e.Handled=true;}
                else if(e.Key==Key.F5){board.Refresh();e.Handled=true;}
                else if((Keyboard.Modifiers&ModifierKeys.Control)!=0)board.Shortcut(e);
                return;
            }
            if (e.Key == Key.Escape)
            {
                if(pendingPage!=null){Navigate(Current);e.Handled=true;return;}
                if (Shade.IsVisible)
                {
                    DismissPanel();
                    e.Handled = true;
                    return;
                }
                if (ToastBox.IsVisible)
                {
                    DismissToast(this, e);
                    return;
                }
            }
            if (Shade.IsVisible)
                return;
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                if (e.Key >= Key.D1 && e.Key <= Key.D7)
                {
                    if(e.Key==Key.D1)ShowHome();
                    else if(e.Key==Key.D2 && Current==PageId.Home) Home.Surface.OpenFileList();
                    else RequestPage((PageId)((int)e.Key - (int)Key.D1));
                    e.Handled = true;
                }
                else if (e.Key == Key.F)
                {
                    views[Current].FocusSearch();
                    e.Handled = true;
                }
            }
            if(e.Key==Key.R && Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Shift))
            {
                e.Handled = true;
                RequestScan();
            }
            if(e.Key==Key.F5 && Current==PageId.Stats && views.TryGetValue(PageId.Stats,out var stats))
            { e.Handled=true; ((StatsView)stats).RefreshSystem();return; }
            if(e.Key==Key.F5 && Current==PageId.Collections){Reload();e.Handled=true;return;}
            if (e.Key == Key.F5 && Current == PageId.Apps)
            {
                e.Handled = true;Home.RefreshList();return;
            }
            if (e.Key == Key.F5 && Current == PageId.Home)
            {
                e.Handled = true;
                Home.Surface.RefreshScope();
            }
        }
        private void MinimizeClick(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void MaximizeClick(object s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        private void CloseClick(object s, RoutedEventArgs e) { if(!confirmingExit && !closeAfter && !shuttingDown)Close(); }
        private void ShellState(object s, EventArgs e)
        {
            if (Frame == null)
                return;
            bool max = WindowState == WindowState.Maximized;
            if (max) CheckWorkArea();
            else Frame.Margin=default;
            Maxi.Content = max ? "\uE923" : "\uE922";
            Maxi.ToolTip = max ? "还原" : "最大化";
            System.Windows.Automation.AutomationProperties.SetName(Maxi,Maxi.ToolTip.ToString());
        }
        internal void Reveal()
        {
            if (shuttingDown)
                return;
            Show();
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            Activate();
            Focus();
            if (tray != null)
                tray.Visible = false;
        }
        private void HideToTray()
        {
            if (tray == null)
            {
                trayIcon = (System.IO.File.Exists(LocalProgram.Executable)
                    ? System.Drawing.Icon.ExtractAssociatedIcon(LocalProgram.Executable) : null)
                    ?? (System.Drawing.Icon)System.Drawing.SystemIcons.Application.Clone();
                tray = new Forms.NotifyIcon { Icon = trayIcon, Text = Info.Title };
                tray.DoubleClick += (s, e) => Dispatcher.Invoke(Reveal);
                var menu = new Forms.ContextMenuStrip();
                menu.Items.Add("打开 "+Info.Title, null, (s, e) => Dispatcher.Invoke(Reveal));
                menu.Items.Add(new Forms.ToolStripSeparator());
                menu.Items.Add("退出程序", null, (s, e) => Dispatcher.Invoke(ForceExit));
                tray.ContextMenuStrip = menu;
            }
            tray.Visible = true;
            MonitorUpdated();
            Hide();
        }
        private bool confirmingExit,closeQueued,savingChanges;
        internal void ForceExit()
        {
            if(confirmingExit || closeAfter || shuttingDown)return;
            skipTray=true;
            try{Close();}
            finally{skipTray=false;}
        }
        private void FinishExit()
        {
            if(!closeAfter || shuttingDown || closeQueued || Busy || Synchronizing)return;
            closeQueued=true;
            Dispatcher.BeginInvoke(new Action(()=>
            {
                closeQueued=false;
                if(!shuttingDown && closeAfter && !Busy && !Synchronizing)Close();
            }),DispatcherPriority.Background);
        }
        internal static bool ConfirmStop(CancellationTokenSource original,Func<bool> confirm,
            Func<CancellationTokenSource> current)
        {
            if(!confirm())return false;
            var remaining=current();
            return remaining==null || ReferenceEquals(original,remaining);
        }
        internal Func<bool> TestConfirmExit {get;set;}
        private void WindowClosing(object sender, CancelEventArgs e)
        {
            if(confirmingExit || savingChanges){e.Cancel=true;return;}
            if(shuttingDown)return;
            if (!skipTray && !IsTest && !closeAfter && Db.TrayOnClose)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            if (Busy || Synchronizing)
            {
                e.Cancel=true;
                if(closeAfter)return;
                var original=activity;
                var quiet=silentIndex;
                if(original!=null)
                {
                    confirmingExit=true;
                    try
                    {
                        // ShowDialog 的嵌套消息循环可能已经运行了旧任务的 finally。
                        bool Ask()=>IsTest && TestConfirmExit!=null ? TestConfirmExit() :
                            Ui.Confirm(this,"仍有任务在运行","将安全停止当前任务，保留已提交的结果和待核对的副本。","停止后退出");
                        if(!ConfirmStop(original,Ask,()=>activity) || shuttingDown ||
                            (silentIndex!=null && silentIndex!=quiet))return;
                    }
                    finally{confirmingExit=false;}
                }
                closeAfter=true;
                if(activity==original)activity?.Cancel();
                if(silentIndex==quiet)silentIndex?.Cancel();
                if(Busy && !IsVisible && !IsTest)Reveal();
                FinishExit();
                return;
            }
            RestoreObjectLayer(false);
            CancelQuestion();StopSpaceTool();StopSheet();CloseBoard(false);
            shuttingDown = true;
            StopPreparation();
            CancelCaptionPress();
            Icons.Invalidated-=OnArtworkInvalidated;
            checkingCapacity?.Cancel();

            CancelPendingPage();
            LeavePage(Current);
            delayedCheck.Stop();
            volumeTimer.Stop();
            changeTimer.Stop();
            var pending=new Dictionary<string,string[]>(Info.CI);
            foreach(var feed in feeds.Values)
            {
                var paths=feed.StopAndCapture();
                if(paths.Length>0)pending[feed.Volume]=paths;
            }
            feeds.Clear();
            toastTimer.Stop();
            if (source != null && !source.IsDisposed)
                source.RemoveHook(Notifications);
            if (tray != null)
            {
                tray.Visible = false;
                tray.ContextMenuStrip?.Dispose();
                tray.Dispose();
                trayIcon?.Dispose();
            }
            foreach (var view in views.Values.Distinct())
                if (view is IDisposable d)
                    d.Dispose();
            if(pending.Count>0 || volumeToSave!=null || folderToSave.path!=null || !volumeWrite.IsCompleted || !lightingCache.Saved.IsCompleted)
            {
                e.Cancel=true;
                savingChanges=true;
                IsEnabled=false;
                SaveChangesAndExit(pending);
            }
        }
        // 关闭监听后只交出独立的路径数组。等待写锁时继续处理界面消息，完成后再释放数据库。
        private async void SaveChangesAndExit(Dictionary<string,string[]> pending)
        {
            try
            {
                var prefs=SaveLastVolume();
                var changes=pending.Count==0?Task.CompletedTask:Task.Run(()=>Index.MarkDirty(pending,DateTime.UtcNow.Ticks));
                var lighting=lightingCache.Saved;
                await Task.WhenAll(changes,prefs,Task.WhenAny(lighting,Task.Delay(650)));
            }
            catch(Exception error) when(Discovery.Recoverable(error) || error is Microsoft.Data.Sqlite.SqliteException)
            {
                // 重开时不沿用本次监听的连续性。写入失败仍走启动补查。
                SupportSummary.Record(error,LogArea.BackgroundIndex);
            }
            finally
            {
                // 即使保存同步完成，也必须先让当前 Closing 返回。第二次关闭不重复拆除视图。
                _=Dispatcher.BeginInvoke(new Action(()=>{savingChanges=false;Close();}));
            }
        }
        private void WindowClosed(object s, EventArgs e)
        {
            SystemParameters.StaticPropertyChanged-=SystemMotionChanged;
            StopTransitions();
            RestoreObjectLayer(false);
            StopSheet();
            if (exiting)
                return;
            exiting = true;
            Index?.ClearSearchCache();
            GlassLens.ClearEdges();
            Db.Dispose();
            if (!IsTest)
                Application.Current.Shutdown();
        }
    }
}
