using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Automation;
using System.Windows.Data;
using System.Globalization;
using System.Windows.Media;
using Microsoft.Win32;

namespace SpaceManager
{
    public sealed class UsageAmount : IValueConverter
    {
        public object Convert(object value, Type type, object parameter, CultureInfo culture) =>
            value is long bytes ? Info.Bytes(bytes, 2) : "待核实";

        public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    public partial class StatsView : UserControl,ISpaceView
    {
        private readonly MainWindow host;
        private int generation;
        private bool ready;
        private HistoryItem[] visible=Array.Empty<HistoryItem>();
        internal StatsView(MainWindow main)
        {
            host=main;
            InitializeComponent();
            WheelMotion.Attach(Leaders);
            host.Header(PageId.Stats,Summary);
            host.Header(PageId.Stats,StatsActions,true);
            Ui.AlignHeader(Leaders, LeaderHeader);
            host.PageBar.SizeChanged += (s, e) => FitSummary();
            Summary.IsVisibleChanged += (s, e) => FitSummary();
            Sort.ItemsSource=new[]{"按使用时长","按最近记录","按前台次数","按名称","按占用空间"};
            Sort.SelectedIndex=Scope.SelectedIndex=0;
            ready=true;
            Summary.Select(Scope.SelectedItem as TabItem);
            FitSummary();
        }
        public void FocusSearch(){UsageFind.Focus();UsageFind.SelectAll();}
        public void Tick(){}
        internal void Suspend()=>generation++;
        public void Reload()=>RefreshSystem(false);
        internal async void RefreshSystem(bool force=true)
        {
            if(!ready)return;
            int current=++generation;
            Current.Visibility = Visibility.Visible;
            Current.Text = "正在读取 Windows 使用历史…";
            Refresh.IsEnabled=Export.IsEnabled=Leaders.IsEnabled=false;
            try{
                await host.LoadHistory(force);
                if(current!=generation || host.Current!=PageId.Stats)return;
                Apply();
                // 手工更改图标或主题后，列表顺序可能完全相同，仍要更新当前可见的图片。
                RefreshImages(null);
            }
            finally{if(current==generation){Refresh.IsEnabled=!host.History.Paused;Leaders.IsEnabled=true;}}
        }
        private void RefreshClick(object sender,RoutedEventArgs e)=>RefreshSystem();
        private void SearchChanged(object sender, TextChangedEventArgs e)
        {
            if (!ready) return;
            Hint.Visibility = Ui.Show(UsageFind.Text.Length == 0);
            ClearSearch.Visibility = Ui.Show(UsageFind.Text.Length > 0);
            Apply(true);
            host.ShowResults(Leaders);
        }
        private void ClearFind(object sender, RoutedEventArgs e)
        {
            UsageFind.Clear();
            UsageFind.Focus();
        }
        private void FilterChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ready) return;
            if (sender == Scope) Summary.Select(Scope.SelectedItem as TabItem);
            FitColumns();
            Apply(true);
        }
        internal void UpdateAmounts()=>Apply();
        private bool resetPending;
        private string displayedStatus="";
        private void Apply(bool reset=false)
        {
            if(!ready)return;
            if(reset)resetPending=true;
            if(host.History.Loading)return;
            reset=resetPending;resetPending=false;
            var book=host.History;
            var items=book.Items.Where(r=>!host.Privacy.Owner(r.Id)).ToList();
            Current.Text = displayedStatus = book.Status;
            Current.Help(book.Issue != "" ? book.Issue : "Windows 系统历史  ·  " + book.Status);
            bool unavailable=book.Issue!="" && !book.ReadAt.HasValue;
            string CountLabel(int count)=>unavailable?"—":count.ToString("N0",Info.Display);
            Total.Text=CountLabel(items.Count);
            Timed.Text=CountLabel(items.Count(r=>r.Source==Kind.App));
            Mapped.Text=CountLabel(items.Count(r=>r.Source==Kind.Game));
            void Label(TabItem tab, string name, TextBlock amount)
            {
                var info = name + (unavailable?"  数量未知":"  "+amount.Text);
                AutomationProperties.SetName(tab, info);
                tab.Help(unavailable?book.Issue:info+" 项");
            }
            Label(AllUsage, "全部", Total);
            Label(AppUsage, "应用", Timed);
            Label(GameUsage, "游戏", Mapped);
            FitSummary();
            string find=SearchText.Key((UsageFind.Text??"").Trim());
            Hint.Visibility=Ui.Show(UsageFind.Text.Length == 0);
            var selection=items.Where(r=>(find==""||SearchText.Contains(r.Name,find)) &&
                (Scope.SelectedIndex switch {
                    1=>r.Source==Kind.App,2=>r.Source==Kind.Game,_=>true
                }));
            var next=(Sort.SelectedIndex switch {
                1=>selection.OrderByDescending(x=>x.Last),2=>selection.OrderByDescending(x=>x.Switches),
                3=>selection.OrderBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase),
                4=>selection.OrderByDescending(x=>x.Occupied),
                _=>selection.OrderByDescending(x=>x.Millis).ThenByDescending(x=>x.Last)
            }).ThenBy(x=>x.Name,Info.CI).ThenBy(x=>x.Id,Info.CI).ToArray();
            long max=next.Length==0?1:Math.Max(1,next.Max(r=>r.Millis));
            int rank=0;
            foreach(var row in next){row.Rank=++rank;row.Relative=row.Millis/(double)max;}
            PublishRows(next,reset);
            bool hasResults = visible.Length != 0;
            bool failed = book.Issue != "" && items.Count == 0;
            ResultMark.Subject = items.Count > 0 ? EmptySubject.Search : EmptySubject.Stats;
            Empty.Visibility = Ui.Show(!hasResults);
            Empty.Text = items.Count == 0 ? book.EmptyMessage : "没有匹配的记录";
            Empty.Help(failed ? book.Issue : items.Count == 0 ? "在应用里刷新登记或在详情中关联主程序。" : "试试其他名称或筛选条件。");
            LeaderHeader.Visibility = SpanNote.Visibility = Ui.Show(hasResults);
            Retry.Visibility = Ui.Show(failed && !book.Paused);
            Current.Visibility = Ui.Show(!failed);
            SpanNote.Text = visible.Length.ToString("N0", Info.Display) + " 项";
            SpanNote.Help("前台时间可能包含空闲。容量取在线磁盘已核实的合计。缺少记录不代表从未使用。");
            Export.IsEnabled=visible.Length>0;
        }

        private void PublishRows(HistoryItem[] next,bool reset)
        {
            if(!reset && Leaders.ItemsSource!=null && visible.Length==next.Length &&
                visible.Select(x=>x.Id).SequenceEqual(next.Select(x=>x.Id),Info.CI))
            {
                for(int i=0;i<next.Length;i++)visible[i].RefreshFrom(next[i]);
                return;
            }
            var scroll=Ui.FindChild<ScrollViewer>(Leaders);
            string selected=(Leaders.SelectedItem as HistoryItem)?.Id;
            bool focus=Leaders.IsKeyboardFocusWithin;
            double offset=scroll?.VerticalOffset??0;
            int target=-1;
            double top=0;
            if(!reset && offset>0 && scroll!=null)
            {
                // 保存第一条仍在结果中的可见记录及露出的高度。首行消失时用下一条。
                var panel=Ui.FindChild<VirtualizingStackPanel>(Leaders);
                if(panel!=null)
                foreach(var cell in panel.Children.OfType<ListBoxItem>()
                    .Where(c=>c.IsVisible && c.DataContext is HistoryItem)
                    .OrderBy(c=>c.TranslatePoint(new Point(),scroll).Y))
                {
                    top=cell.TranslatePoint(new Point(),scroll).Y;
                    if(top+cell.ActualHeight<=.5 || top>=scroll.ActualHeight)continue;
                    string id=((HistoryItem)cell.DataContext).Id;
                    target=Array.FindIndex(next,x=>Info.CI.Equals(x.Id,id));
                    if(target<0)continue;
                    int prior=Leaders.ItemContainerGenerator.IndexFromContainer(cell);
                    if(prior>=0)offset+=cell.ActualHeight*(target-prior);
                    break;
                }
            }
            visible=next.Select(x=>x.DisplayCopy()).ToArray();
            Leaders.ItemsSource=visible;
            if(!reset && selected!=null)
                Leaders.SelectedItem=visible.FirstOrDefault(x=>Info.CI.Equals(x.Id,selected));
            if(scroll==null)return;
            if(reset || visible.Length==0){scroll.ScrollToTop();return;}
            // 使用像素滚动。同步完成锚点校正，避免延迟回调覆盖用户之后的滚轮输入。
            Leaders.UpdateLayout();
            scroll.ScrollToVerticalOffset(Math.Max(0,offset));Leaders.UpdateLayout();
            if(target>=0 && Leaders.ItemContainerGenerator.ContainerFromIndex(target) is ListBoxItem anchor)
            {
                double delta=anchor.TranslatePoint(new Point(),scroll).Y-top;
                if(Math.Abs(delta)>.5)scroll.ScrollToVerticalOffset(scroll.VerticalOffset+delta);
            }
            if(focus && Leaders.SelectedItem!=null &&
               Leaders.ItemContainerGenerator.ContainerFromItem(Leaders.SelectedItem) is ListBoxItem current &&
               current.TranslatePoint(new Point(),scroll).Y>=0 &&
               current.TranslatePoint(new Point(),scroll).Y+current.ActualHeight<=scroll.ActualHeight)current.Focus();
        }
        private void FitSummary()
        {
            if (!ready) return;
            double available = Math.Max(0, host.PageBar.ActualWidth - 10);
            double full = 3 * (64 + Math.Max(2, Total.Text.Length) * 8);
            bool numbers = full <= available;
            Total.Visibility = Timed.Visibility = Mapped.Visibility = Ui.Show(numbers);
            Scope.Width = numbers ? full : host.FilterRailWidth(144,184);
        }
        private void FitColumns()
        {
            if (!ready || ActualWidth < 1) return;
            double width = ActualWidth;
            bool recent = Sort.SelectedIndex == 1;
            bool times = Sort.SelectedIndex == 2;
            bool storage = Sort.SelectedIndex == 4;
            void Set(string name, double pixels)
            {
                pixels=4*Math.Round(pixels/4,MidpointRounding.AwayFromZero);
                if (Resources[name] is GridLength prior && Math.Abs(prior.Value - pixels) < .1) return;
                Resources[name] = new GridLength(pixels);
            }
            Set("StatsType", width >= 1040 && Scope.SelectedIndex == 0 ? 82 : 0);
            Set("StatsTime", width >= 810 ? 114 : 102);
            Set("StatsCount", width >= 750 || times || (!recent && !storage) ? (width >= 980 ? 100 : 80) : 0);
            Set("StatsBytes", width >= 870 || storage ? (width >= 980 ? 127 : 109) : 0);
            Set("StatsDate", width >= 870 || recent ? (width >= 980 ? 161 : 137) : 0);
            double track = width >= 970 ? Math.Min(362, width * .225) : width >= 870 ? 117 :
                width >= 730 ? 110 : recent || storage ? 0 : 74;
            Set("StatsMeterWidth", width < 605 ? 0 : track);
        }
        private void WindowResized(object sender, SizeChangedEventArgs e)
        {
            if (!ready) return;
            FitSummary();
            FitColumns();
            Current.MaxWidth = Math.Max(158, ActualWidth * .55);
            Sort.Width = WorkspaceLayout.FilterWidth(host.ActualWidth);
        }
        private readonly HashSet<Border> loadedIcons=new HashSet<Border>();
        private void LogoLoaded(object sender,RoutedEventArgs e)
        {
            var cell=(Border)sender;loadedIcons.Add(cell);UpdateLogo(cell);
        }
        private void LogoUnloaded(object sender,RoutedEventArgs e)=>loadedIcons.Remove((Border)sender);
        private void LogoChanged(object sender,DependencyPropertyChangedEventArgs e)
        {
            var cell=(Border)sender;
            if(cell.IsLoaded)UpdateLogo(cell);
        }
        internal void RefreshImages(HashSet<string> owners)
        {
            foreach(var cell in loadedIcons.ToArray())
                if(cell.IsLoaded && cell.DataContext is HistoryItem row && (owners==null || owners.Contains(row.Id)))
                    UpdateLogo(cell);
        }
        private async void UpdateLogo(Border cell)
        {
            var generation=cell.Tag=new object();
            cell.Child=null;
            cell.ToolTip=null;
            cell.Background = Brushes.Transparent;
            if(cell.DataContext is not HistoryItem row)return;
            var monogram=string.IsNullOrEmpty(row.Name)?"?":System.Globalization.StringInfo.GetNextTextElement(row.Name).ToUpperInvariant();
            cell.Child=new TextBlock{Text=monogram,FontWeight=FontWeights.SemiBold,FontSize=14,
                HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Foreground=Ui.Color("Sub")};
            // 仅显示本机已有清单中明确匹配的应用图标。系统历史中的自由路径绝不用于打开文件。
            if(string.IsNullOrEmpty(row.Id))return;
            var ticket=Icons.Ticket(row.Id);
            var logo=await Icons.ForOwner(row.Id,host.Data);
            if(!cell.IsLoaded || cell.DataContext!=row || cell.Tag!=generation || Icons.Ticket(row.Id)!=ticket)return;
            cell.ToolTip=Icons.InfoFor(row.Id)?.Label;
            if (AppSymbol.Element(logo, 25, SpaceLeaf.Initials(row.Name)) is SymbolImage mark) cell.Child=mark;
        }
        private void ShowApp(object sender,MouseButtonEventArgs e)
        {
            if(Ui.Parent<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is HistoryItem row)
            {e.Handled=true;Details(row);}
        }
        private void LeaderKey(object sender,KeyEventArgs e)
        {
            if(e.Key==Key.Enter && Leaders.SelectedItem is HistoryItem row)
            {e.Handled=true;Details(row);}
        }
        internal async void OpenApp(string id)
        {
            int ticket=generation;
            await host.LoadHistory();
            if(ticket!=generation || host.Current!=PageId.Stats)return;
            if(host.Privacy.Owner(id))return;
            var record=host.History.Find(id);
            if(record!=null)Details(record);
            else if(host.History.Paused)host.Toast(host.History.Issue,true);
            else host.Toast(host.GetPref(id).Excluded?"此应用的记录已在本程序中隐藏。":"Windows 未提供可明确匹配的记录。");
        }
        private void Details(HistoryItem item)
        {
            var panel = new StackPanel();
            var heading = new Grid();
            heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) });
            heading.ColumnDefinitions.Add(new ColumnDefinition());
            var fallback = Ui.Glyph(ToolSymbol.Brand, 31, "Sub").Gap(0, 0, 0, 13).AddTo(heading);
            var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center }.AddTo(heading);
            Grid.SetColumn(label, 1);
            Ui.Explanation(item.Name, "SectionTitle", "Ink", item.Name.Length > 22 ? 17 : 20).AddTo(label);
            Ui.Text(item.Source, "Hint").Gap(3).AddTo(label);
            heading.Gap(2, 15).AddTo(panel);
            if (!string.IsNullOrEmpty(item.Id)) host.AttachArtwork(heading, item.Id, fallback, 38);

            string status = host.History.Status;
            if (host.History.Issue != "")
                Ui.Explanation(status, "Body", "Sub", 13).Help(host.History.Issue).Gap(0, 9).AddTo(panel);
            var numbers = new StackPanel();
            Ui.Fact("累计前台时间", item.Focus).Help("窗口获得焦点的累计时间，可能包含空闲。").AddTo(numbers);
            Ui.Fact("前台次数", item.Count).Help("窗口获得焦点的次数。").Gap(5).AddTo(numbers);
            Ui.Fact("最近记录", item.When).Help("系统记录的时间戳，不保证是最后使用时间。").Gap(5).AddTo(numbers);
            Ui.Fact("已核实占用", item.Occupied.HasValue ? Info.Bytes(item.Occupied, 2) : "待核实").Gap(5).AddTo(numbers);
            Ui.Card(numbers, 15).AddTo(panel);
            var source = new StackPanel();
            Ui.Explanation(item.Match, "Body", "Sub", 13).AddTo(source);
            if (!string.IsNullOrEmpty(item.Program)) Ui.PathText(item.Program).Gap(5).AddTo(source);
            Ui.Explanation("每款软件选取一条匹配记录，优先采用有时长的记录，再按时间选择。前台时间可能包含空闲，快捷方式操作也可能更新时间戳。",
                "Hint").Gap(10).AddTo(source);
            var title = Ui.Pair(Ui.Text("匹配与来源", "Body", "Ink", 13.5),
                Ui.Text(host.History.Issue == "" ? status : "", "Body", "Dim", 12.5));
            Ui.Disclosure("匹配与来源", source, title).Gap(10).AddTo(panel);
            var app = host.Data.Get(item.Id);
            var actions = Ui.Row(Ui.Btn("返回", host.HideDrawer, "Quiet"));
            if (app != null) Ui.Btn("查看应用详情", () => host.InspectApp(app), "Primary").Gap(0, 0, 9).AddTo(actions);
            actions.HorizontalAlignment = HorizontalAlignment.Right;
            host.ShowPanel("系统历史详情", panel, actions, 494);
        }
        private void Explain(object sender,RoutedEventArgs e)
        {
            var p=new StackPanel();
            void Section(string title,string body){Ui.Section(title).AddTo(p);Ui.Explanation(body).Gap(6,11).AddTo(p);}
            Section("数据来自 Windows","只读当前账户的 UserAssist 应用条目。程序不会监视前台窗口、添加启动项、修改系统记录或把历史发送给模型。关闭本程序后，是否保留新记录由 Windows 决定。");
            Section("使用时长与前台次数","使用时长按窗口在前台获得焦点的累计时间显示，可能包含空闲。前台次数指窗口获得焦点的次数，不能作为启动次数。Windows 没有提供逐日明细，无法拆分为今天、本周或本月。");
            Section("最近记录","显示系统条目的时间戳，仅供参考。部分启动方式不会留下记录，快捷方式操作也可能更新时间。没有匹配数据的应用不会因为空白被判为少用。");
            Section("范围与隐私","仅显示与本机应用或游戏有明确对应关系的记录。使用已登记的主程序、应用包、核实过的手动关联和唯一游戏目录。忽略未知、冲突、辅助组件和已隐藏的条目。同一款软件不重复累计。");
            var dismiss = Ui.Btn("知道了", host.HideDrawer, "Primary");
            dismiss.HorizontalAlignment = HorizontalAlignment.Right;
            host.ShowPanel("统计说明", p, dismiss, 502);
        }
        internal static string ExportHtml(IEnumerable<HistoryItem> rows,string status=null)
        {
            var b=new StringBuilder("<!doctype html><html lang='zh-CN'><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'><meta http-equiv='Content-Security-Policy' content=\"default-src 'none';style-src 'unsafe-inline'\"><title>Windows 使用历史</title><style>body{max-width:920px;margin:3em auto;padding:0 5%;font:15px/1.7 'Microsoft YaHei UI',sans-serif;color:#17273c}table{width:100%;border-collapse:collapse}td,th{border-bottom:1px solid #dae0e8;padding:10px;text-align:right}td:first-child,th:first-child{text-align:left;overflow-wrap:anywhere}</style><h1>Windows 使用历史</h1><p>当前筛选范围 · 导出于 ");
            b.Append(Info.Time(DateTime.Now)).Append(" · ").Append(WebUtility.HtmlEncode(status??"")).Append("。使用时长为 Windows 累计前台时间，可能包含空闲。最近记录不保证是最后使用时间。空白不能证明从未使用。</p><table><tr><th>名称</th><th>类别</th><th>在线已核实占用</th><th>累计前台时间</th><th>毫秒</th><th>前台次数</th><th>最近记录</th></tr>");
            foreach(var row in rows.Where(r=>!string.IsNullOrEmpty(r.Id)&&r.Source is Kind.App or Kind.Game))
            {
                b.Append("<tr>");foreach(var v in new[]{row.Name,row.Source,row.Occupied.HasValue?Info.Bytes(row.Occupied,2):"待核实",row.Focus,row.Millis>0?row.Millis.ToString(System.Globalization.CultureInfo.InvariantCulture):"暂无记录",row.Count,row.When})b.Append("<td>").Append(WebUtility.HtmlEncode(v)).Append("</td>");
                b.Append("</tr>");
            }
            return b.Append("</table></html>").ToString();
        }
        private void SaveReport(object sender,RoutedEventArgs e)
        {
            if(host.History.Loading || visible.Length==0 || !host.Idle())return;
            string text=ExportHtml(visible,displayedStatus);
            if(!Ui.Confirm(host,"导出 Windows 使用历史","导出当前筛选的 "+visible.Length+" 条记录，含名称、类别、已核实占用、使用时长、前台次数和最近记录，不含路径。请妥善保管。","选择保存位置"))return;
            var dlg=new SaveFileDialog{Title="另存离线报告",Filter="HTML 报告|*.html",DefaultExt=".html",FileName="Windows 使用历史-"+Info.Day(DateTime.Today)+".html",OverwritePrompt=false};
            if(dlg.ShowDialog(host)!=true)return;
            host.Try(()=>{
                var file=FilePolicy.CleanInput(dlg.FileName);
                if(!file.EndsWith(".html",StringComparison.OrdinalIgnoreCase))throw new IOException("请使用 .html 文件名。");
                new FilePolicy(host.Data,host.Db.DirectoryPath).Guard(Path.GetDirectoryName(file),true);
                using(var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                using(var writer=new StreamWriter(stream,new UTF8Encoding(false)))writer.Write(text);
                host.Toast("已另存离线报告。");
            });
        }
    }
}
