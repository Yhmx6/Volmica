using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Controls.Primitives;

namespace SpaceManager
{
    internal sealed class FileRow
    {
        public string Path
        {
            get; set;
        }
        public string Name
        {
            get; set;
        }
        public string Tags
        {
            get; set;
        }
        internal CatalogEntry Preview;
        public string Marker { get; set; } = "";
        public long Length
        {
            get; set;
        }
        public DateTime Stamp
        {
            get; set;
        }
        public bool Folder
        {
            get; set;
        }
        public bool Link
        {
            get; set;
        }
        public bool Highlight {get;set;}
        public bool Protected
        {
            get; set;
        }
        public string Identity
        {
            get; set;
        }
        public long? Allocation
        {
            get; set;
        }
        public bool Measured
        {
            get; set;
        }
        public bool Partial
        {
            get; set;
        }
        public long Members
        {
            get; set;
        }
        public double Ratio
        {
            get; set;
        }
        public Visibility HasSize => Ui.Show(Measured && Allocation.HasValue);
        public string MeasureHint => Measured && Allocation.HasValue ?
            "占此目录已扫描量的 " + Ratio.ToString("P1", System.Globalization.CultureInfo.CurrentCulture) +
            (Folder ? "，" + Members.ToString("N0", System.Globalization.CultureInfo.CurrentCulture) + " 个文件" : "") +
            (Partial ? "（有未读取项）" : "") : "";
        public string Chip => Marker != "" ? Marker : Tags;
        public string Day => Stamp.Year > 1900 ? Stamp.ToString("yyyy-MM-dd", Info.Display) : "";
        public string Size => Measured ? (Allocation == null ? "未核实" : (Partial ? "≥ " : "") + Info.Bytes(Allocation)) : Folder ? "文件夹" : Info.Bytes(Length);
        public string DisplaySize => Folder && !Measured ? "" : Size;
        public string When => Stamp.Year > 1900 ? Stamp.ToString("yyyy-MM-dd HH:mm", Info.Display) : "—";
        public string Tip => Path + (Marker == "" ? "" : "\n" + Marker) + (Tags == "" ? "" : "\n" + Tags) + (MeasureHint == "" ? "" : "\n" + MeasureHint);
        public ToolSymbol Symbol
        {
            get
            {
                if (Link) return ToolSymbol.Link;
                if (Folder) return ToolSymbol.Folder;
                return System.IO.Path.GetExtension(Name)?.ToLowerInvariant() switch
                {
                    ".jpg" or ".jpeg" or ".png" or ".heic" or ".webp" or ".gif" or ".tif" or ".tiff" or ".bmp" or ".raw" or ".avif" or ".cr3" or ".cr2" or ".arw" or ".nef" or ".dng" => ToolSymbol.Photo,
                    ".mp4" or ".mov" or ".avi" or ".mkv" or ".m4v" or ".wmv" or ".webm" or ".r3d" or ".mxf" => ToolSymbol.Video,
                    ".mp3" or ".wav" or ".aac" or ".flac" or ".m4a" or ".ogg" => ToolSymbol.Sound,
                    ".zip" or ".rar" or ".7z" or ".gz" or ".tar" => ToolSymbol.Archive,
                    ".cs" or ".cpp" or ".py" or ".js" or ".ts" or ".html" or ".css" or ".xml" or ".xmp" => ToolSymbol.Code,
                    _ => ToolSymbol.Document
                };
            }
        }
    }
    public partial class FilesView : UserControl, ISpaceView, IDisposable
    {
        public static readonly DependencyProperty RowHeightProperty=DependencyProperty.Register(nameof(RowHeight),typeof(double),typeof(FilesView),new PropertyMetadata(42d));
        public double RowHeight {get=>(double)GetValue(RowHeightProperty);set=>SetValue(RowHeightProperty,value);}
        public static readonly DependencyProperty ShortDateProperty=DependencyProperty.Register(nameof(ShortDate),typeof(bool),typeof(FilesView),new PropertyMetadata(false));
        public bool ShortDate {get=>(bool)GetValue(ShortDateProperty);set=>SetValue(ShortDateProperty,value);}
        private int folderDepth;
        private readonly MainWindow host;
        private readonly ItemsPanelTemplate lines;
        private readonly DataTemplate lineTemplate;
        internal Func<Window, string, string, string> PickFolder { get; set; } = (owner, title, path) => Shell.SelectFolder(owner, title, path);
        private string current = "", currentId = "", currentKey = "";
        private bool unavailable;
        private Action restoreTool;
        internal Action ReturnToTool {get=>restoreTool; set{restoreTool=value;ReturnAnalysis.Content=value==null?"← 返回分析":"← 返回分析结果";}}
        private void BackToAnalysis(object sender, RoutedEventArgs e)
        {
            var open=restoreTool;ReturnToTool=null;
            host.Navigate(PageId.Home);open?.Invoke();
        }
        private readonly Stack<FileSpot> history = new Stack<FileSpot>();
        private readonly Stack<FileSpot> future = new Stack<FileSpot>();
        private readonly DispatcherTimer searchDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        private CancellationTokenSource loading;
        private List<FileRow> source = new List<FileRow>();
        private List<FileRow> dragging;
        private Point down;
        private bool armed, draggingNow, initialized, reading;
        private List<FileRow> Selected() => Listing.SelectedItems.Cast<FileRow>().ToList();
        internal string DirectoryPath => current;
        internal FilesView(MainWindow owner,bool prepareOnly=false)
        {
            host = owner;
            InitializeComponent();
            WheelMotion.Attach(Listing);
            SetupSelection();
            Ui.AlignHeader(Listing, FileColumns);
            Listing.SizeChanged+=(s,e)=>QueueCardFit();
            lines = Listing.ItemsPanel;
            lineTemplate = Listing.ItemTemplate;
            Order.ItemsSource = new[] { "文件夹优先", "大小降序", "最近修改", "名称升序", "名称降序", "大小升序", "最早修改", "按扩展名" };
            Order.SelectedIndex = 0;
            searchDelay.Tick += (s, e) => { searchDelay.Stop(); FilterFiles(); if(!reading)host.ShowResults(Listing); };
            if(!prepareOnly)AttachCommands();
        }
        internal void AttachCommands()
        {
            if(initialized)return;
            host.Header(PageId.Files,ViewStrip);
            host.Header(PageId.Files,FileActions,true);
            // 旧版 fileMap 不再作为可选布局，已有卡片偏好仍会保留。
            if (host.Db.Flag("tiles",false))
                TileMode.IsChecked = true;
            else ListMode.IsChecked = true;
            initialized=true;
            ApplyViewMode(false);
        }
        private void ViewMode(object sender, RoutedEventArgs e)
        {
            if (!initialized)
                return;
            ApplyViewMode(true);
        }
        private void ApplyViewMode(bool save)
        {
            FinishPick(true);
            bool tile = TileMode.IsChecked == true;
            FileColumns.Visibility = Ui.Show(!tile);
            if(!reading)Listing.Visibility=Visibility.Visible;
            Listing.ItemTemplate = tile ? (DataTemplate)FindResource("TileTemplate") : lineTemplate;
            Listing.ItemsPanel = tile ? (ItemsPanelTemplate)FindResource("TilePanel") : lines;
            Listing.Padding = tile ? new Thickness(7, 7, 6, 4) : new Thickness(0);
            if(save)host.Db.Toggle("tiles", tile);
            if(IsVisible && !reading && Listing.Items.Count>0)host.FadeView(Listing);
            if(tile)QueueCardFit();
            if (Listing.SelectedItem != null)
                Listing.ScrollIntoView(Listing.SelectedItem);
        }
        private bool fittingCards;
        private void QueueCardFit()
        {
            if(fittingCards || TileMode.IsChecked!=true)return;
            fittingCards=true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                fittingCards=false;
                if(TileMode.IsChecked!=true || !Listing.IsVisible ||
                    Ui.FindChild<WpfToolkit.Controls.VirtualizingWrapPanel>(Listing) is not WpfToolkit.Controls.VirtualizingWrapPanel wrap)return;
                // 留出勾选和文件名宽度，纵向空间可多容纳一行时收紧卡片间距。
                double width=Math.Max(1,Listing.ActualWidth-34),height=Math.Max(1,Listing.ActualHeight-12);
                double scale=Math.Max(1,FontSize/14);
                int columns=Math.Max(1,(int)Math.Floor(width/(166*scale)));
                int rows=Math.Max(1,(int)Math.Floor(height/(139*scale)));
                var size=new Size(Math.Max(145,Math.Min(195*scale,Math.Floor(width/columns))),
                    Math.Max(139*scale,Math.Min(148*scale,Math.Floor(height/rows))));
                if(wrap.ItemSize==size)return;
                wrap.ItemSize=size;
                if(Listing.SelectedItem!=null && Listing.IsKeyboardFocusWithin)Listing.ScrollIntoView(Listing.SelectedItem);
            }));
        }
        private async Task MeasureAsync(bool restoring)
        {
            if (reading || string.IsNullOrEmpty(current) || !host.Idle())
                return;
            try
            {
                ValidateCurrent();
                string origin = current;
                var view = source.Where(f => !f.Link).ToArray();
                if (view.Length == 0)
                {
                    host.Toast("没有可以核算的本地项目。");
                    return;
                }
                if (view.Length > 20000)
                {
                    host.Toast("当前目录太大。请先进入一个子目录再核算。", true);
                    return;
                }
                var drive = Ntfs.VolumeAt(origin);
                var data = new Snapshot { Volumes = { drive } };
                for (int i = 0; i < view.Length; i++)
                    data.Apps.Add(new Installed { Id = i.ToString(Info.Display), Name = view[i].Name, Roots = { new RootInfo { Path = view[i].Path, VolId = drive.Id } } });
                var measured = await host.Run("核算当前目录", (ct, p) => Scanner.Measure(data, false, ct, p, null, host.Db.DirectoryPath));
                if (measured == null || !Ntfs.Same(current, origin) || currentId != drive.Id || !measured.Volumes[0].Online)
                    return;
                for (int i = 0; i < view.Length; i++)
                {
                    var r = measured.Apps[i].Roots[0];
                    view[i].Allocation = r.Bytes;
                    view[i].Measured = true;
                    view[i].Partial = r.Skip != 0;
                    view[i].Members = r.Count;
                    view[i].Ratio = measured.Volumes[0].Measured == 0 ? 0 : (double)(r.Bytes ?? 0) / measured.Volumes[0].Measured;
                }
                SizeColumn.Text = "实际占用";
                if (!restoring && Order.SelectedIndex != 1)
                    Order.SelectedIndex = 1;
                else
                    FilterFiles();
                host.Toast("已核算 " + Info.Bytes(measured.Volumes[0].Measured) + "，其中共享 " + Info.Bytes(measured.Volumes[0].Shared) + "。");
            }
            catch (Exception ex) { host.Alert("核算失败", ex); }
        }
        private int folderVisit;
        internal void Suspend()
        {
            folderVisit++;
            loading?.Cancel();
            loading=null;
            if(reading && Listing.ItemsSource!=null)
            {
                Listing.ItemsSource=null;
                source=new List<FileRow>();
            }
            reading=false;
            searchDelay.Stop();
            FinishPick(true);
        }
        internal bool Resume()
        {
            if(host.PendingFolder!=null || current=="" || Listing.ItemsSource==null || unavailable ||
                source.Any(x=>x.Measured) || Listing.Visibility!=Visibility.Visible)return false;
            DropBar();
            // 同一目录复核时保留已有行，旧身份不能用来操作文件。复核失败仍禁用列表。
            _=GoAsync(current,false,folderDepth,currentId,currentKey,quiet:true);
            return true;
        }
        internal void PrivacyChanged()
        {
            if(!initialized)return;
            Suspend();
            history.Clear();future.Clear();
            if(host.Privacy.Path(currentId,current,currentKey))
            {
                current=currentId=currentKey=Address.Text="";
                contextFolder=contextScope=targetPath=targetKey="";
                UpdateIntro();
            }
            source=new List<FileRow>();Listing.ItemsSource=null;
        }
        public void Reload()
        {
            folderVisit++;
            DropBar();
            if (host.PendingFolder is { } target)
            {
                host.PendingFolder = null;
                ReturnToTool=null;ReturnAnalysis.Visibility = Ui.Show(target.FromHome);
                history.Clear();future.Clear();Forward.IsEnabled=false;
                contextScope=target.Scope;contextFolder=target.Path;targetPath=target.Target;targetKey=target.Key;
                UpdateIntro();
                loading?.Cancel();
                current = currentId = currentKey = Address.Text = "";
                Up.IsEnabled=false;Prev.IsEnabled=target.FromHome;
                source=new List<FileRow>();
                Listing.ItemsSource = null;
                if(target.List) ListMode.IsChecked = true;
                Search.Clear();
                if (string.IsNullOrEmpty(target.Path))
                {
                    reading = false;
                    unavailable = true;
                    ChangeSelection();
                    ShowNote("请选择在线的本机 NTFS 磁盘。");
                    return;
                }
                _ = GoAsync(target.Path, false, 0, target.Volume,target.ParentKey);
                return;
            }
            if(!string.IsNullOrEmpty(current))
            {
                _ = RefreshHere(false);
                return;
            }
            if(host.IsTest){Go(host.Db.DirectoryPath,false);return;}
            RestoreFolder(folderVisit);
        }
        private async void RestoreFolder(int ticket)
        {
            var first=host.Data.Volumes.FirstOrDefault(v=>v.Supported);
            var visibility=host.Privacy;
            reading=true;
            ShowNote("正在读取目录…");
            // 使用导航时的隐私视图，不在界面线程等待偏好写入或卷连接。
            var db=host.Db;
            var (last,volume,valid)=await Task.Run(()=>
            {
                try
                {
                    string path=db.Get("lastFolder"),id=db.Get("lastFolderVolume");
                    bool usable=!string.IsNullOrWhiteSpace(path) && !visibility.Path(id,path) &&
                        Ntfs.VolumeIdentity(path).Id==id && Ntfs.SafeParents(path,out _) && Directory.Exists(path);
                    return (path,id,usable);
                }
                catch(Exception ex) when(Discovery.Recoverable(ex) || ex is InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
                {return ("","",false);}
            });
            if(ticket!=folderVisit)return;
            if(visibility!=host.Privacy){RestoreFolder(ticket);return;}
            reading=false;
            if(valid)_=GoAsync(last,false,0,volume);
            else if(first!=null)_=GoAsync(first.Root,false,0,first.Id);
            else ShowNote("没有找到在线的本机 NTFS 卷。");
        }
        public void Tick()
        {
        }
        public void FocusSearch()
        {
            Search.Focus();
            Search.SelectAll();
        }
        private void FileMoreClick(object sender,RoutedEventArgs args)
        {
            var menu=new ContextMenu { PlacementTarget=FileMore, Placement=PlacementMode.Bottom };
            void Add(string label,Action command,string keys="",bool active=true)
            {
                var item=new MenuItem {Header=label,InputGestureText=keys,IsEnabled=active};
                item.Click+=(s,e)=>command();menu.Items.Add(item);
            }
            Add("新建文件夹",()=>ChangeName(null),"Ctrl+Shift+N",CanWriteHere);
            Add("粘贴为副本…",PasteCopies,"Ctrl+V",CanWriteHere);
            menu.Items.Add(new Separator());
            Add("刷新",()=>Refresh(null,null),"F5");
            Add("核算目录",()=>_ = MeasureAsync(false),"",!reading && !unavailable && !string.IsNullOrEmpty(current));
            Add("文件标签",()=>ShowTags(null,null));
            if(!Order.IsVisible)
            {
                var order=new MenuItem{Header="排序"};
                foreach(var key in Order.Items.OfType<string>())
                {
                    var choice=new MenuItem{Header=key,IsChecked=Order.SelectedItem as string==key};
                    choice.Click+=(s,e)=>Order.SelectedItem=key;
                    order.Items.Add(choice);
                }
                menu.Items.Add(order);
            }
            menu.Items.Add(new Separator());
            Add("打开回收站",()=>OpenBin(null,null));
            FileMore.ContextMenu=menu;
            menu.Closed+=(s,e)=>{if(ReferenceEquals(FileMore.ContextMenu,menu))FileMore.ContextMenu=null;};
            menu.IsOpen=true;
        }
        private void SizeAdapt(object s, SizeChangedEventArgs e)
        {
            if (!initialized)
                return;
            bool tight = ActualWidth < 855;
            ShortDate = ActualWidth < 750;
            void Column(string name, int value)
            {
                if (Resources[name] is GridLength previous && Math.Abs(previous.Value - value) < .1) return;
                Resources[name] = new GridLength(value);
            }
            bool narrow = host.ActualWidth < 620;
            Column("FileTagWidth", narrow ? 0 : ShortDate ? 76 : tight ? 92 : 112);
            Column("FileDateWidth", ShortDate ? 92 : 160);
            Column("FileSizeWidth", ShortDate ? 92 : 112);
            SearchArea.Width = WorkspaceLayout.FilterWidth(host.ActualWidth);
            Order.Visibility=Ui.Show(host.ActualWidth>=750);
            foreach(var btn in new[]{Locate,AskFile,MoveSelected,TagItem})
                btn.Padding=new Thickness(tight ? 7 : 10,5,tight ? 7 : 10,5);
            bool small=ActualHeight<560;
            RowHeight=small?34:42;
            if(targetPath!=null && !reading)
            {
                var hi=source.FirstOrDefault(r=>r.Highlight);
                if(hi!=null && Listing.IsVisible && Listing.Items.Contains(hi))
                    _=Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{if(Listing.Items.Contains(hi))Listing.ScrollIntoView(hi);}));
            }
            DropBar();
        }
        private void ScrollTargets(object sender,MouseWheelEventArgs e)
        {
            if(TargetScroll.ScrollableWidth<=0 || Targets.Children.Count==0 || e.Delta==0)return;
            double step=TargetScroll.ExtentWidth/Targets.Children.Count;
            TargetScroll.ScrollToHorizontalOffset(TargetScroll.HorizontalOffset-Math.Sign(e.Delta)*step);
            e.Handled=true;
        }
        private void DropBar()
        {
            // 首次布局前宽度为零。SizeAdapt 会在取得实际宽度后构造拖放目标。
            if (ActualWidth <= 0) return;
            var root = Ntfs.Root(current);
            var drives = host.Data.Volumes.Where(v => v.CanChange && !Info.CI.Equals(currentId, v.Id) && !Info.CI.Equals(root, v.Root)).ToList();
            const double minTarget = 151;
            double action = Math.Min(500, Math.Max(0, ActualWidth - TrashSelected.Width));
            bool stacked = ActualWidth - action - TrashSelected.Width < minTarget * Math.Min(2, drives.Count);
            ActionColumn.Width = new GridLength(stacked ? 0 : action);
            Grid.SetColumnSpan(SummaryBand, stacked ? 2 : 1);
            Grid.SetRow(DropPanel, stacked ? 1 : 0);
            DropPanel.Margin = new Thickness(0, stacked ? 6 : 0, 0, 0);
            double area = Math.Max(minTarget, ActualWidth - ActionColumn.Width.Value - TrashSelected.Width);
            int slots = Math.Max(1, Math.Min(drives.Count, (int)Math.Floor(area / minTarget)));
            int width = (int)Math.Min(stacked ? 340 : 278, Math.Floor(area / slots));
            bool overflow = drives.Count > slots;
            double height = ActualHeight < 560 ? 40 : 44;
            TargetScroll.HorizontalScrollBarVisibility = overflow ? ScrollBarVisibility.Visible : ScrollBarVisibility.Disabled;
            TargetScroll.MaxWidth = overflow ? slots * width : double.PositiveInfinity;
            DropPanel.Height = height + (overflow ? 15 : 0);
            TrashSelected.Margin = new Thickness(0, 0, 0, overflow ? 15 : 0);
            while (Targets.Children.Count > drives.Count)
                Targets.Children.RemoveAt(Targets.Children.Count - 1);
            for (int i = 0; i < drives.Count; i++)
            {
                var v = drives[i];
                var b = i < Targets.Children.Count ? (Button)Targets.Children[i] : null;
                if (b == null)
                {
                    b = new Button
                    {
                        Style = (Style)FindResource("FileTarget"), Padding = new Thickness(7, 2, 7, 2),
                        Margin = new Thickness(0, 0, 7, 0), AllowDrop = true, VerticalAlignment = VerticalAlignment.Top
                    };
                    b.DragOver += DragOverTarget;
                    b.DragLeave += DragOff;
                    b.Drop += DropOnDrive;
                    b.Click += (s, e) => MoveTo((Volume)((Button)s).Tag, Selected());
                    Targets.Children.Add(b);
                }
                b.Tag = v;
                b.Width = width - 7;
                b.Height = height;
                bool compact=width<182;
                b.Padding=compact ? new Thickness(4,2,4,2) : new Thickness(7,2,7,2);
                if (draggingNow) b.BorderBrush = Ui.Color("SelectionEdge");
                else
                {
                    b.ClearValue(BorderBrushProperty);
                    b.ClearValue(BackgroundProperty);
                }
                string caption = v.Name + "  " + (string.IsNullOrEmpty(v.Label) ? "本地磁盘" : v.Label);
                string free = Info.Bytes(v.Available) + " 可用";
                var state=(caption,free,width,Appearance.Skin,Desk.Dark);
                if(b.Content is StackPanel prior && Equals(prior.Tag,state))continue;
                double iconSize=compact?17:21;
                var icon = new ToolGlyph { Symbol = ToolSymbol.Drive, Width = iconSize, Height = iconSize, Foreground = Ui.DriveColor(v.Name) };
                var name = Ui.Text(width >= 250 ? caption : v.Name, "SectionTitle", "Ink", 13);
                name.MaxWidth = compact?22:Math.Max(26, width - 156);
                var detail = Ui.Text(free, "Hint", "Sub", 12);
                detail.MaxWidth = compact?width-68:91;
                b.Content = Ui.Row(icon, name.Gap(0, 0, compact?4:8, compact?6:9), detail);
                ((FrameworkElement)b.Content).Tag=state;
                b.Help(caption + "  ·  " + free + "\n点击或拖入所选项，选择目标文件夹");
                System.Windows.Automation.AutomationProperties.SetName(b, "移动到 " + caption);
            }
        }
        internal void Go(string path, bool remember = true, int depth = 0) => _ = GoAsync(path,remember,depth);
        internal async Task GoAsync(string path, bool remember = true, int depth = 0, string expectedVolume = null, string expectedKey = null,int direction=0,bool quiet=false)
        {
            if (!initialized)
                return;
            string normalized = Ntfs.Normalize(path);
            if (string.IsNullOrEmpty(normalized))
            {
                host.Toast("请输入本机盘符开头的文件夹路径。", true);
                return;
            }
            folderVisit++;
            loading?.Cancel();
            FinishPick(true);
            var prior=CurrentSpot();
            var restore=direction<0 && history.Count>0?history.Peek():direction>0 && future.Count>0?future.Peek():null;
            var cts = new CancellationTokenSource();
            loading = cts;
            var token = cts.Token;
            string oldDirectory=current,oldId=currentId;
            bool same=Ntfs.Same(oldDirectory,normalized);
            var selected=same ? new HashSet<string>(Selected().Where(x=>!string.IsNullOrEmpty(x.Identity)).Select(x=>x.Identity+"|"+x.Name),Info.CI) : new HashSet<string>();
            unavailable=false;
            var policy = new FilePolicy(host.Data, host.Db.DirectoryPath);
            reading = true;
            bool preview=false,located=false;
            void PublishLocation(string volume,string folderKey)
            {
                if(located)return;
                located=true;
                if(restore!=null)
                {
                    if(direction<0){history.Pop();future.Push(prior);}
                    else{future.Pop();history.Push(prior);}
                }
                else if(remember && current!="" && !same){history.Push(prior);future.Clear();}
                Forward.IsEnabled=future.Count>0;
                if (!Ntfs.Same(current, normalized))
                    folderDepth = Math.Max(0,depth);
                if (!same)Search.Text=restore?.Query??"";
                searchDelay.Stop();
                if(restore!=null)Order.SelectedIndex=restore.Order;
                current = normalized;
                currentId = volume;
                currentKey = folderKey;
                Address.Text = normalized;
                Address.ToolTip = normalized;
                Address.CaretIndex = normalized.Length;
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { if (!Address.IsKeyboardFocusWithin) Address.ScrollToHorizontalOffset(Address.ExtentWidth); }));
                SizeColumn.Text = "文件大小";
                Prev.IsEnabled = history.Count > 0 || ReturnAnalysis.Visibility==Visibility.Visible;
                Up.IsEnabled = normalized.Length > 3;
            }
            bool retain=same && Listing.ItemsSource!=null && (quiet || Order.SelectedIndex is 1 or 5);
            Listing.IsEnabled = false;
            if(!retain)
            {
                Listing.UnselectAll();
                ShowNote("正在读取目录…");
                Listing.Visibility = Visibility.Hidden;
            }
            ChangeSelection();
            try
            {
                var visibility=host.Privacy;
                // 只对比发布后不再改动的行字段。换目录或隐私变化时换掉列表，避免并发清空。
                var priorRows=quiet?source:null;
                int limit=Math.Clamp((int)(Listing.ActualHeight/28)+8,24,64);
                bool canPreview=!retain && restore==null && string.IsNullOrEmpty(targetPath) &&
                    (!same || Search.Text.Length==0);
                // 首屏只交付本次访问中已经核对身份和可见性的行。后台仅追加新行。
                // 列表接受选择，完整核验结束前禁止文件命令。
                void Preview(string volume,string folderKey,List<FileRow> rows,
                    IReadOnlyDictionary<string,(string Path,string Tag)> tags)
                {
                    if(token.IsCancellationRequested || loading!=cts || !reading ||
                        visibility!=host.Privacy || !host.Db.TagsCurrent(tags) || (same && Search.Text.Length>0))return;
                    PublishLocation(volume,folderKey);
                    if(!same)source=new List<FileRow>();
                    preview=true;
                    FileEmpty.Visibility=Visibility.Collapsed;
                    Listing.ItemsSource=SortRows(rows,Order.SelectedIndex);
                    if(selected.Count!=0)Listing.Replace(rows.Where(x=>selected.Contains(x.Identity+"|"+x.Name)).ToArray());
                    Listing.Visibility=Visibility.Visible;
                    Listing.IsEnabled=true;
                    Ui.FindChild<ScrollViewer>(Listing)?.ScrollToTop();
                    ChangeSelection();
                }
                var sort=restore?.Order??Order.SelectedIndex;
                Task<(string volume,List<FileRow> input,List<FileRow> sorted,List<FileLabel> relocated,string folderKey,
                    IReadOnlyDictionary<string,(string Path,string Tag)> tags,bool unchanged)> ReadDirectory()=>Task.Run(() =>
                {
                    if (!Ntfs.SafeParents(normalized, out string why))
                        throw new IOException(why);
                    if (!Directory.Exists(normalized))
                        throw new IOException("找不到此文件夹");
                    var v = Ntfs.VolumeIdentity(normalized);
                    if (!Info.CI.Equals(v.Format,"NTFS"))
                        throw new IOException("仅支持浏览本机 NTFS 卷。");
                    if ((expectedVolume!=null && v.Id!=expectedVolume) || (same && oldId != "" && v.Id != oldId))
                        throw new IOException("原盘已离线，当前盘符指向另一卷。请重新选择磁盘。");
                    var folderKey=Ntfs.Fact(normalized).TagKey;
                    if(visibility.Path(v.Id,normalized,folderKey))throw new IOException("此位置已在本程序中隐藏。");
                    if (!string.IsNullOrEmpty(expectedKey) && expectedKey!=folderKey) throw new IOException("目录已被替换，请重新选择位置。");
                    token.ThrowIfCancellationRequested();
                    var tags = host.Db.FolderTags();
                    var input = new List<FileRow>();
                    var relocated = new List<FileLabel>();
                    var protectedThis = policy.ProtectedReason(normalized, true) != "";
                    var first=canPreview?new List<FileRow>(limit):null;
                    foreach (var item in Ntfs.Enumerate(normalized))
                    {
                        token.ThrowIfCancellationRequested();
                        if ((item.Flags & Ntfs.SystemAttr) != 0)
                            continue;
                        var row = new FileRow { Name = Path.GetFileName(item.Path), Path = item.Path, Length = item.Length, Folder = item.Directory, Link = item.Indirect, Tags = "" };
                        try
                        {
                            row.Stamp = DateTime.FromFileTimeUtc(item.Modified).ToLocalTime();
                        }
                        catch (ArgumentOutOfRangeException) { }
                        if (row.Link)
                            row.Marker = "链接或占位";
                        else if (protectedThis || (row.Folder && policy.ProtectedReason(item.Path) != ""))
                        {
                            row.Marker = "受保护";
                            row.Protected = true;
                        }
                        else if ((item.Flags & Ntfs.Hidden) != 0)
                            row.Marker = "隐藏";
                        if (!item.Indirect)
                        {
                            if(!row.Folder && !row.Protected && LocalDecoder.Supports(Path.GetExtension(row.Name).TrimStart('.').ToUpperInvariant()))
                            {
                                try
                                {
                                    var identity=Ntfs.Fact(row.Path);
                                    row.Identity=identity.TagKey;
                                    row.Preview=new CatalogEntry{Volume=v.Id,Key=row.Identity,Path=row.Path,Changed=identity.Changed,
                                        Flags=identity.Flags,Bytes=identity.Allocated,Logical=identity.Size};
                                }
                                catch(Exception ex) when(Discovery.Recoverable(ex)){row.Identity="";}
                            }
                            else row.Identity=Ntfs.TryTag(row.Path);
                            if(visibility.Path(v.Id,row.Path,row.Identity))continue;
                            if (tags.TryGetValue(row.Identity, out var label))
                            {
                                row.Tags = label.Tag;
                                if (!Ntfs.Same(row.Path, label.Path) && Ntfs.SafeParents(row.Path, out _) &&
                                    (!Ntfs.SafeParents(label.Path, out _) || Ntfs.TryTag(label.Path) != row.Identity))
                                    relocated.Add(new FileLabel { Entity = row.Identity, Path = row.Path, Tag = label.Tag });
                            }
                        }
                        if(item.Indirect && visibility.Path(v.Id,row.Path))continue;
                        input.Add(row);
                        if(first==null || string.IsNullOrEmpty(row.Identity))continue;
                        first.Add(row);
                        if(first.Count<limit)continue;
                        if(!Ntfs.SafeParents(normalized,out _) || Ntfs.VolumeIdentity(normalized).Id!=v.Id ||
                            Ntfs.Fact(normalized).TagKey!=folderKey)throw new IOException("读取期间目录已变化。");
                        var batch=first;
                        first=null;
                        Dispatcher.Invoke(()=>Preview(v.Id,folderKey,batch,tags),DispatcherPriority.Input,token);
                    }
                    var end=Ntfs.VolumeIdentity(normalized);
                    if(end.Id!=v.Id || !Info.CI.Equals(end.Format,"NTFS") || Ntfs.Fact(normalized).TagKey!=folderKey)
                        throw new IOException("读取期间目录已变化。");
                    bool unchanged=priorRows!=null && priorRows.Count==input.Count;
                    for(int i=0;unchanged && i<input.Count;i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var a=priorRows[i];
                        var b=input[i];
                        unchanged=a.Identity==b.Identity && a.Path==b.Path && a.Tags==b.Tags && a.Stamp==b.Stamp &&
                            a.Length==b.Length && a.Marker==b.Marker && a.Folder==b.Folder && a.Link==b.Link &&
                            a.Protected==b.Protected && a.Preview?.Changed==b.Preview?.Changed;
                    }
                    token.ThrowIfCancellationRequested();
                    var sorted=unchanged?null:SortRows(input,sort);
                    token.ThrowIfCancellationRequested();
                    return (v.Id,input,sorted,relocated,folderKey,tags,unchanged);
                },token);
                var result=await ReadDirectory();
                if(token.IsCancellationRequested || loading!=cts)return;
                // 后台增量发布也会重建隐私视图。仅在本次访问中重试，不发布旧视图的行。
                int retries=0;
                while(visibility!=host.Privacy || !host.Db.TagsCurrent(result.tags))
                {
                    if(preview || visibility!=host.Privacy)
                    {
                        preview=false;
                        selected.Clear();
                        visibility=host.Privacy;
                        priorRows=null;
                        source=new List<FileRow>();
                        Listing.ItemsSource=null;
                        Listing.Visibility=Visibility.Hidden;
                        ShowNote("正在读取目录…");
                    }
                    if(++retries>2)throw new IOException("读取期间视图多次变化，请刷新。");
                    result=await ReadDirectory();
                    if(token.IsCancellationRequested || loading!=cts)return;
                    if(visibility==host.Privacy && !host.Db.TagsCurrent(result.tags))
                        throw new IOException("读取期间文件标签已变化，请刷新。");
                }
                if(result.unchanged && ReferenceEquals(priorRows,source))
                {
                    reading=false;
                    Listing.IsEnabled=true;
                    if(lastFilter!=(Search.Text,Order.SelectedIndex))FilterFiles();
                    else ChangeSelection();
                    host.Db.ObserveTagLocations(result.relocated);
                    return;
                }
                PublishLocation(result.volume,result.folderKey);
                if(preview)
                {
                    selected.Clear();
                    foreach(var row in Selected())
                        if(!string.IsNullOrEmpty(row.Identity))selected.Add(row.Identity+"|"+row.Name);
                }
                source = result.input;
                var focus=source.FirstOrDefault(x=>!string.IsNullOrEmpty(targetKey) && x.Identity==targetKey && Ntfs.Same(x.Path,targetPath));
                if(focus!=null)focus.Highlight=true;
                else if(!string.IsNullOrEmpty(targetPath) && Ntfs.Same(normalized,contextFolder))
                    host.Toast("未找到原文件，位置或身份可能已变化。没有自动选择同名文件。",true);
                host.Db.ObserveTagLocations(result.relocated);
                if(!host.IsTest && (!same || oldId!=currentId))host.RememberFolder(currentId,normalized);
                reading = false;
                Listing.IsEnabled = true;
                ApplyFilter(sort==Order.SelectedIndex && Search.Text.Length==0?result.sorted:null);
                if(selected.Count>0)Listing.Replace(Listing.Items.Cast<FileRow>().Where(x=>selected.Contains(x.Identity+"|"+x.Name)).ToArray());
                if(focus!=null && Listing.Items.Contains(focus))Listing.ScrollIntoView(focus);
                else if(restore!=null || same)RestoreScroll(restore??prior);
                else Ui.FindChild<ScrollViewer>(Listing)?.ScrollToTop();
                UpdateIntro();DropBar();
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                if (loading == cts)
                {
                    SupportSummary.Record(e,LogArea.Browse);
                    reading = false;
                    Listing.IsEnabled = true;
                    Address.Text = current;
                    if(preview || located)
                    {
                        source=new List<FileRow>();
                        Listing.ItemsSource=null;
                        unavailable=true;
                        Listing.IsEnabled=false;
                        ShowNote("目录核验未完成，请刷新。"+Info.ShortError(e));
                        ChangeSelection();
                    }
                    else if (current != "")
                    {
                        FilterFiles();
                        unavailable = same;
                        Listing.IsEnabled = !unavailable;
                        ChangeSelection();
                        host.Toast("未更新，保留上次结果。"+Info.ShortError(e),true);
                    }
                    else
                    {
                        source=new List<FileRow>();
                        Listing.ItemsSource = null;
                        ShowNote(Info.ShortError(e) + "\n可以从上面的快捷位置重新选择。");
                    }
                }
            }
            finally { if (loading == cts) loading = null; cts.Dispose(); }
        }
        private void ShowNote(string text)
        {
            FileMessage.Text = text;
            FileEmpty.Visibility = Visibility.Visible;
        }
        private (string query,int order) lastFilter;
        private static List<FileRow> SortRows(IEnumerable<FileRow> filtered,int order)=>
            (order switch
            {
                1 => filtered.OrderByDescending(f => f.Measured ? f.Allocation : f.Folder ? (long?)null : f.Length).ThenBy(f => f.Name),
                2 => filtered.OrderByDescending(f => f.Stamp).ThenBy(f => f.Name),
                3 => filtered.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase),
                4 => filtered.OrderByDescending(f => f.Name, StringComparer.CurrentCultureIgnoreCase),
                5 => filtered.OrderBy(f => f.Measured ? f.Allocation??long.MaxValue : f.Folder ? long.MaxValue : f.Length).ThenBy(f=>f.Name),
                6 => filtered.OrderBy(f => f.Stamp).ThenBy(f=>f.Name),
                7 => filtered.OrderByDescending(f=>f.Folder).ThenBy(f=>Path.GetExtension(f.Name),Info.CI).ThenBy(f=>f.Name),
                _ => filtered.OrderByDescending(f => f.Folder).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)
            }).ToList();
        private void FilterFiles()=>ApplyFilter(null);
        private void ApplyFilter(List<FileRow> sorted)
        {
            if (!initialized || reading)
                return;
            FinishPick(true);
            var previous=Listing.SelectedItems.Count==0 ? null : new HashSet<FileRow>(Listing.SelectedItems.Cast<FileRow>());
            lastFilter=(Search.Text,Order.SelectedIndex);
            string query = SearchText.Key(Search.Text.Trim());
            var filtered = query.Length == 0 ? source : source.Where(f => SearchText.Contains(f.Name,query) || SearchText.Contains(f.Tags,query));
            var list = sorted??SortRows(filtered,Order.SelectedIndex);
            Listing.Visibility=Visibility.Visible;
            Listing.ItemsSource=list;
            if(previous!=null) Listing.Replace(list.Where(previous.Contains).ToArray());
            SortMarks();
            FileEmpty.Visibility = Ui.Show(list.Count == 0);
            if (list.Count == 0)
                FileMark.Subject = source.Count == 0 ? EmptySubject.Folder : EmptySubject.Search;
            FileMessage.Text = source.Count == 0 ? "目录中没有可显示的资料" : "没有匹配的文件";
            ChangeSelection();
        }
        private void SearchChange(object s, TextChangedEventArgs e)
        {
            if (!initialized)
                return;
            SearchHint.Visibility = Ui.Show(Search.Text.Length == 0);
            ClearFilter.Visibility=Ui.Show(Search.Text.Length>0);
            searchDelay.Stop();
            searchDelay.Start();
        }
        private void ClearFilterClick(object sender,RoutedEventArgs e)
        {
            Search.Clear();
            searchDelay.Stop();
            FilterFiles();
            Search.Focus();
        }
        private void SortMarks()
        {
            int index = Order.SelectedIndex;
            void Set(Button button, ToolGlyph mark, string name, int up, int down)
            {
                bool active = index == up || index == down;
                mark.Visibility = Ui.Show(active);
                mark.Symbol = ToolSymbol.Down;
                mark.RenderTransformOrigin = new Point(.5, .5);
                mark.RenderTransform = index == up ? new RotateTransform(180) : Transform.Identity;
                System.Windows.Automation.AutomationProperties.SetName(button,
                    name + (active ? (index == up ? "，升序" : "，降序") : ""));
            }
            Set(SortByName, NameSort, ListHeader.Text, 3, 4);
            Set(SortByTime, DateSort, "修改时间", 6, 2);
            Set(SortBySize, SizeSort, SizeColumn.Text, 5, 1);
        }
        private void OrderChanged(object s, SelectionChangedEventArgs e) => FilterFiles();
        private void Selection(object sender, SelectionChangedEventArgs e) => ChangeSelection();
        private void SelectBlock(FileRow row, ModifierKeys keys)
        {
            if (!Listing.IsEnabled || !Listing.Items.Contains(row))
                return;
            if ((keys & ModifierKeys.Shift) != 0)
            {
                if (!Listing.SelectedItems.Contains(row))
                    Listing.SelectedItems.Add(row);
            }
            else if ((keys & ModifierKeys.Control) != 0)
            {
                if (Listing.SelectedItems.Contains(row))
                    Listing.SelectedItems.Remove(row);
                else
                    Listing.SelectedItems.Add(row);
            }
            else
            {
                Listing.UnselectAll();
                Listing.SelectedItem = row;
            }
        }
        private void ChangeSelection()
        {
            if (!initialized)
                return;
            var list = Listing.SelectedItems;
            bool hasFolder = list.Count != 0 && list.Cast<FileRow>().Any(x => x.Folder);
            Locate.IsEnabled = TagItem.IsEnabled = AskFile.IsEnabled = list.Count == 1 && !reading && !unavailable;
            HeaderSelection.IsEnabled = Listing.Items.Count>0 && !reading;
            HeaderSelection.IsChecked = list.Count==0 ? false : list.Count==Listing.Items.Count ? true : (bool?)null;
            MoveSelected.IsEnabled = TrashSelected.IsEnabled = list.Count > 0 && !reading && !unavailable;
            // 选择时保持列表高度稳定，避免框选过程中目标行跳动。
            SelectionActions.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Hidden;
            Locate.Visibility = TagItem.Visibility = AskFile.Visibility = Ui.Show(list.Count == 1);
            SelectedNote.Text = list.Count == 0 ? Listing.Items.Count.ToString("N0", Info.Display) + " 项" : $"已选 {list.Count:N0} 项  ·  " +
                (hasFolder ? "含文件夹" : Info.Bytes(list.Cast<FileRow>().Sum(x => x.Length)));
            if(reading)SelectedNote.Text+=" · 更新中";
            BatchMenu.IsEnabled=!reading;
            SelectedNote.Help(SelectedNote.Text + (hasFolder ? "\n预览时核算目录大小" : "\nCtrl 或 Shift 多选，双击进入目录"));
        }
        private void Previous(object s, RoutedEventArgs e)=>BackOne();
        internal bool BackOne()
        {
            if(history.Count>0)
            {
                if(reading)return true;
                var entry=history.Peek();
                _=GoAsync(entry.Path,false,entry.Depth,entry.Volume,entry.Key,-1);
                return true;
            }
            if(ReturnAnalysis.Visibility!=Visibility.Visible)return false;
            BackToAnalysis(null,null);return true;
        }
        private void UpOne(object s, RoutedEventArgs e)
        {
            if (current.Length > 3)
                Go(Path.GetDirectoryName(current),true,folderDepth-1);
        }
        private void AddressKey(object s, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                Go(Address.Text);
                e.Handled = true;
            }
        }
        private void Refresh(object s, RoutedEventArgs e)
        {
            _ = RefreshHere(true);
        }
        internal async Task RefreshHere(bool notify)
        {
            var path=current;
            var id=currentId;
            if (path=="") return;
            bool measured=source.Any(x=>x.Measured);
            // 仅对明确消失的目录回到父级。权限错误、离线与路径替换保留旧画面。
            try
            {
                if (Ntfs.VolumeAt(path).Id==id)
                {
                    while (path.Length>3 && !Ntfs.TryFlags(path,out _) &&
                           System.Runtime.InteropServices.Marshal.GetLastWin32Error() is 2 or 3)
                        path=Path.GetDirectoryName(path);
                }
            }
            catch { }
            var original=Ntfs.Same(path,current);
            if (!original) host.Toast("原目录已移除，返回最近的父目录。");
            var read=GoAsync(path,false,folderDepth,id,original?currentKey:null);
            int ticket=folderVisit;
            await read;
            if (ticket!=folderVisit || unavailable || reading || currentId!=id || !Ntfs.Same(current,path)) return;
            if (measured && original && !host.Busy) await MeasureAsync(true);
            if (notify) host.DirectoryRefreshed(id,path);
        }
        private void Choose(object s, RoutedEventArgs e) => host.Try(() => { var p = PickFolder(host, "选择要浏览的资料夹", current); if (!string.IsNullOrEmpty(p)) Go(p); });
        private void OpenBin(object s, RoutedEventArgs e) => host.Try(Shell.OpenBin);
        private void Reveal(object s, RoutedEventArgs e)
        {
            if (Listing.SelectedItem is FileRow row)
                host.Try(() => { ValidateCurrent(); Shell.ShowLocation(row.Path); });
        }
        private void DoubleFile(object s, MouseButtonEventArgs e)
        {
            if (Ui.Parent<CheckBox>(e.OriginalSource as DependencyObject)==null && !forceBox && Ui.Parent<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is FileRow row)
                Open(row);
        }
        private void Open(FileRow row)
        {
            if(reading)
            {
                if(row.Folder && !row.Link && !string.IsNullOrEmpty(row.Identity) && Listing.IsEnabled)
                    _=GoAsync(row.Path,true,folderDepth+1,currentId,row.Identity);
                return;
            }
            if (row.Link)
            {
                host.Toast("为避免进入联接或下载云文件，此处只展示链接。", true);
                return;
            }
            host.Try(() => { ValidateCurrent(); if (row.Folder) Go(row.Path,true,folderDepth+1); else Shell.ShowLocation(row.Path); });
        }
        private void ValidateCurrent()
        {
            if (reading || unavailable || current == "" || Ntfs.VolumeAt(current).Id != currentId || !Ntfs.SafeParents(current, out _) || Ntfs.Fact(current).TagKey!=currentKey)
                throw new IOException("当前目录已变化，请刷新后重试");
        }
        private void FilesKey(object s, KeyEventArgs e)
        {
            if(HandleFileKeys(e)){e.Handled=true;return;}
            if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control)
            {
                Address.Focus();
                Address.SelectAll();
                e.Handled = true;
            }
            if (e.Key == Key.F5)
            {
                Refresh(s, e);
                e.Handled = true;
            }
            if (e.Key == Key.System && e.SystemKey == Key.Up)
            {
                UpOne(s, e);
                e.Handled = true;
            }
            if (e.Key == Key.System && e.SystemKey == Key.Left)
            {
                Previous(s, e);
                e.Handled = true;
            }
        }
        private void ListKeys(object s, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && Listing.SelectedItem is FileRow row)
            {
                Open(row);
                e.Handled = true;
            }
            else if (e.Key == Key.Back)
            {
                UpOne(s, e);
                e.Handled = true;
            }
            else if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
            {
                Recycle(Selected());
                e.Handled = true;
            }
            else if (e.Key == Key.M && Keyboard.Modifiers == ModifierKeys.Control)
            {
                MoveClick(s, e);
                e.Handled = true;
            }
        }
        private void Context(object s, MouseButtonEventArgs e)
        {
            if (Ui.Parent<ListBoxItem>(e.OriginalSource as DependencyObject) is not ListBoxItem item || item.DataContext is not FileRow row)
                return;
            if (!item.IsSelected)
                Listing.SelectedItem = row;
            FileMenu(s, e, row);
            e.Handled = true;
        }
        private void FileMenu(object s, RoutedEventArgs e, FileRow row)
        {
            if(reading)return;
            var menu = new ContextMenu { Placement = PlacementMode.MousePoint };
            void Add(string name, Action action, string keys = "")
            {
                var m = new MenuItem { Header = name, InputGestureText = keys };
                m.Click += (o, r) => action();
                menu.Items.Add(m);
            }
            if (Selected().Count == 1)
            {
                Add(row.Folder ? "进入文件夹" : "在资源管理器中显示", () => Open(row), "Enter");
                if(!row.Link && !string.IsNullOrEmpty(row.Identity))
                    Add("查看关联…",()=>host.OpenRowRelations(new AnalysisRow{Volume=currentId,Key=row.Identity,Path=row.Path}));
                Add("问 AI 这个"+(row.Folder?"文件夹":"文件")+"有什么用…",()=>AskRow(row));
                Add("属性与用途",()=>ShowFileDetails(row),"Alt+Enter");
                Add("重命名…",()=>ChangeName(row),"F2");
                Add("编辑标签…", () => TagClick(s, e));
                menu.Items.Add(new Separator());
            }
            Add("加入合集…",()=>host.CollectFileRows(currentId,Selected()));
            Add("复制路径",()=>CopyPaths(Selected()),"Ctrl+Shift+C");
            Add("复制到剪贴板",()=>CopyFiles(Selected()),"Ctrl+C");
            Add("复制到…",()=>host.MoveSelection(Selected().Select(x=>new CatalogEntry{
                Volume=currentId,Path=x.Path,Key=x.Identity,Folder=x.Folder}).ToList(),WorkType.Copy,false));
            Add("移动到…", () => MoveClick(s, e), "Ctrl+M");
            Add("移入回收站…", () => Recycle(Selected()), "Delete");
            menu.IsOpen = true;
            e.Handled = true;
        }
        private void TagClick(object s, RoutedEventArgs e)
        {
            if (!host.Idle() || Listing.SelectedItem is not FileRow row)
                return;
            host.Try(() =>
            {
                ValidateCurrent();
                if (row.Link || !Ntfs.SafeParents(row.Path, out _))
                    throw new IOException("无法确认文件身份");
                var fact = Ntfs.Fact(row.Path);
                if (!fact.Folder && fact.Links != 1)
                    throw new IOException("该文件有多个硬链接，先保留原标签。");
                string id = fact.TagKey;
                var text = Ui.AskText(host, "文件标签", "标签仅保存在本机数据库，不更改文件名。留空即可取消标签。", row.Tags);
                if (text == null)
                    return;
                if (id != Ntfs.Fact(row.Path).TagKey)
                    throw new IOException("文件已发生变化，请刷新");
                var p = new Preference { Tags = text };
                host.Db.Tag(id, row.Path, string.Join("，", p.TagList));
                host.Toast("文件标签已更新。");
                Go(current, false);
            });
        }
        private void ShowTags(object sender, RoutedEventArgs e)
        {
            var all = host.Db.TaggedFiles().Where(x=>!host.Privacy.Active || !host.Data.Volumes.Any(v=>
                !string.IsNullOrEmpty(v.Root) && x.Path.StartsWith(v.Root,StringComparison.OrdinalIgnoreCase) &&
                host.Privacy.Path(v.Id,x.Path,x.Entity))).ToList();
            var panel = new StackPanel();
            Ui.Text("按名称、原位置或标签查找本机文件。只展示你主动标记过的项目。", "Body").AddTo(panel);
            var search = Ui.Edit("", "查找文件或标签").Gap(10, 12).AddTo(panel);
            search.ToolTip = "输入名称、路径或标签";
            var count = Ui.Text("", "Hint").Gap(0, 7).AddTo(panel);
            var list = new ListBox { Height = Math.Max(150, Math.Min(560, host.ActualHeight - 370)) }.AddTo(panel);
            void Filter()
            {
                string text = search.Text.Trim();
                var rows = all.Where(x => (x.Path + " " + x.Tag).IndexOf(text, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
                list.Items.Clear();
                foreach (var item in rows)
                {
                    var cell = new StackPanel { Margin = new Thickness(9, 8, 9, 8) };
                    Ui.Text(item.Name, "SectionTitle", "Ink", 14).AddTo(cell);
                    Ui.Text(item.Tag, "Body", "Green", 13).Gap(3).AddTo(cell);
                    Ui.Text(item.Path, "Body", "Dim", 12).Gap(2).AddTo(cell);
                    list.Items.Add(new ListBoxItem { Content = cell, Tag = item });
                }
                count.Text = all.Count == 0 ? "还没有文件标签。先选择一个文件并点击“标签”。" : rows.Count.ToString("N0", Info.Display) + " 个匹配项";
                if (list.Items.Count > 0)
                    list.SelectedIndex = 0;
            }
            FileLabel SelectedEntry() => (list.SelectedItem as ListBoxItem)?.Tag as FileLabel;
            void LocateEntry()
            {
                var item = SelectedEntry();
                if (item == null)
                    return;
                host.Try(() =>
                {
                    if (!Ntfs.SafeParents(item.Path, out _) || Ntfs.TryTag(item.Path) != item.Entity)
                        throw new IOException("原位置已变化或磁盘离线。请接回磁盘，或在文件整理中打开改名后的所在目录。");
                    Shell.ShowLocation(item.Path);
                });
            }
            void Forget()
            {
                var item = SelectedEntry();
                if (item == null || !host.Idle() || !Ui.Confirm(host, "取消文件标签", "仅移除该项目的标签和位置记录，文件内容保持不变。", "取消标签"))
                    return;
                host.Db.Tag(item.Entity, item.Path, "");
                all.Remove(item);
                Filter();
                if (current != "")
                    Go(current, false);
            }
            search.TextChanged += (o, x) => Filter();
            list.MouseDoubleClick += (o, x) => { if (Ui.Parent<ListBoxItem>(x.OriginalSource as DependencyObject) != null) LocateEntry(); };
            list.KeyDown += (o, x) => { if (x.Key == Key.Enter) LocateEntry(); };
            Filter();
            Ui.Text("跨盘移动由本程序核验后迁移标签。在资源管理器中同盘改名后，浏览新位置可更新记录。", "Body", "Dim", 12.5).Gap(10).AddTo(panel);
            var buttons = Ui.Row(Ui.Btn("取消标签", Forget), Ui.Btn("打开位置", LocateEntry, "Primary").Gap(0, 0, 10));
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            host.ShowPanel("文件标签", panel, buttons, 485);
            search.Focus();
        }
        private void MoveClick(object s, RoutedEventArgs e) => MoveTo(null, Selected());
        private void RecycleClick(object s, RoutedEventArgs e) => Recycle(Selected());
        private void MoveTo(Volume v, List<FileRow> list)
        {
            if (!host.Idle())
                return;
            if (list.Count == 0)
            {
                host.Toast("先在目录中选择文件或资料夹。");
                return;
            }
            host.Try(() =>
            {
                ValidateCurrent();
                string start = v == null ? host.Data.Volumes.FirstOrDefault(x => x.CanChange && x.Id != currentId)?.Root ?? current : host.Db.Get("to." + v.Id, v.Root);
                if (v != null && (Ntfs.Root(start) != v.Root || !Ntfs.SafeParents(start, out _)))
                    start = v.Root;
                if (start == null)
                    throw new IOException("请先选择本机 NTFS 固定盘。");
                var dest = PickFolder(host, v == null ? "选择一个目标文件夹，下一步核对移动清单" : "选择 " + v.Name + " 上的目标文件夹", start);
                if (string.IsNullOrEmpty(dest))
                    return;
                var d = Ntfs.VolumeAt(dest);
                if (v != null && d.Id != v.Id)
                    throw new IOException("投放目标与选择的磁盘不同，请重新选择");
                if (!d.CanChange)
                    throw new IOException("请选择本机 NTFS 固定盘。");
                ValidateCurrent();
                host.Db.Set("to." + d.Id, dest);
                var expected=list.Select(x=>new CatalogEntry{Volume=currentId,Path=x.Path,Key=x.Identity,Folder=x.Folder}).ToArray();
                host.PlanFiles(list.Select(x => x.Path).ToArray(), WorkType.Move, dest,Conflict.Skip,expected);
            });
        }
        private void Recycle(List<FileRow> list)
        {
            if (list.Count == 0)
            {
                host.Toast("先选择要移入回收站的项目。");
                return;
            }
            host.Try(() => { ValidateCurrent(); host.PlanFiles(list.Select(x => x.Path).ToArray(), WorkType.Recycle); });
        }
        private void DragStart(object s, MouseButtonEventArgs e)
        {
            armed = Ui.Parent<CheckBox>(e.OriginalSource as DependencyObject)==null && Ui.Parent<ListBoxItem>(e.OriginalSource as DependencyObject) != null && e.ClickCount == 1;
            down = e.GetPosition(this);
        }
        private void Dragging(object s, MouseEventArgs e)
        {
            if (draggingNow || !armed || e.LeftButton != MouseButtonState.Pressed || reading || host.Busy)
                return;
            var now = e.GetPosition(this);
            var delta = now - down;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            dragging = Selected();
            if (dragging.Count == 0)
                return;
            armed = false;
            draggingNow = true;
            Border floating=null;
            var tile=s as SpaceTile;
            if(tile!=null)
            {
                tile.Lifted=true;tile.InvalidateVisual();
                var note=Ui.Text(dragging.Count==1?dragging[0].Name:"已选择 "+dragging.Count+" 项","SectionTitle","Ink",14);
                var hint=Ui.Text("松开后核对操作预览","Hint","Sub",12).Gap(6);
                var content=new StackPanel();
                note.AddTo(content);hint.AddTo(content);
                floating=Ui.Card(content,13,"Paper");
                floating.Width=185;
                floating.RenderTransform=new RotateTransform(-3);
                FloatingSelection.Children.Add(floating);
            }
            void Float(object sender,DragEventArgs eventArgs)
            {
                if(floating==null)return;
                Point p=eventArgs.GetPosition(this);
                Canvas.SetLeft(floating,Math.Max(0,Math.Min(ActualWidth-191,p.X-45)));
                Canvas.SetTop(floating,Math.Max(1,Math.Min(ActualHeight-84,p.Y-22)));
            }
            PreviewDragOver+=Float;
            try
            {
                Mouse.Capture(null);
                foreach (Button b in Targets.Children.OfType<Button>())
                    b.BorderBrush = Ui.Color("SelectionEdge");
                TrashSelected.BorderBrush = Ui.Color("Red");
                var data = new DataObject();
                data.SetData("WSM.PrivateSelection", true);
                DragDrop.DoDragDrop(s as DependencyObject ?? Listing, data, DragDropEffects.Move);
            }
            finally
            {
                PreviewDragOver-=Float;
                if(tile!=null){tile.Lifted=false;tile.InvalidateVisual();}
                FloatingSelection.Children.Clear();
                dragging = null;
                draggingNow = false;
                TrashSelected.ClearValue(BorderBrushProperty);
                TrashSelected.ClearValue(BackgroundProperty);
                DropBar();
            }
        }
        private void DragOverTarget(object sender, DragEventArgs e)
        {
            bool ok = draggingNow && dragging != null && e.Data.GetDataPresent("WSM.PrivateSelection");
            e.Effects = ok ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
            if (ok && sender is Button b)
                b.SetResourceReference(BackgroundProperty, b == TrashSelected ? "DangerWash" : "Mint");
        }
        private void DragOff(object sender, DragEventArgs e)
        {
            if (sender is Button b)
                b.ClearValue(BackgroundProperty);
        }
        private void DropInBin(object s, DragEventArgs e)
        {
            DragOff(s, e);
            e.Handled = true;
            if (!draggingNow || dragging == null)
                return;
            var list = dragging.ToList();
            Dispatcher.BeginInvoke(new Action(() => HandleInternalDrop(null, list)));
        }
        private void DropOnDrive(object sender, DragEventArgs e)
        {
            DragOff(sender, e);
            e.Handled = true;
            if (!draggingNow || dragging == null || ((Button)sender).Tag is not Volume v)
                return;
            var list = dragging.ToList();
            Dispatcher.BeginInvoke(new Action(() => HandleInternalDrop(v, list)));
        }
        internal void HandleInternalDrop(Volume target, List<FileRow> list)
        {
            if (list == null || list.Count == 0)
                return;
            if (list.Count < 12)
            {
                if (list.Any(item => !source.Contains(item)))
                    return;
            }
            else
            {
                var currentRows = new HashSet<FileRow>(source);
                if (!list.All(currentRows.Contains))
                    return;
            }
            if (target == null)
                Recycle(list);
            else
                MoveTo(target, list);
        }
        public void Dispose()
        {
            Suspend();pickScroll.Stop();
            GC.SuppressFinalize(this);
        }
    }
}
