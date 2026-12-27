using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Threading.Tasks;

namespace SpaceManager
{
    internal sealed partial class JobsView : UserControl, ISpaceView
    {
        private readonly MainWindow host;
        private List<JobHeader> records = new List<JobHeader>();
        private bool resetting;

        public JobsView(MainWindow owner)
        {
            host = owner;
            InitializeComponent();
            WheelMotion.Attach(Rows);
            host.Header(PageId.Jobs, FilterRail);
            host.Header(PageId.Jobs, OpenBin, true);
            host.PageBar.SizeChanged += (s, e) => Fit();
            FilterRail.IsVisibleChanged += (s, e) => Fit();
            Status.SelectionChanged += (s, e) =>
            {
                FilterRail.Select(Status.SelectedItem as TabItem);
                if (!resetting) Fill();
            };
            Find.TextChanged += (s, e) => { if (!resetting) { Fill();host.ShowResults(Rows); } };
            FilterRail.Select(Status.SelectedItem as TabItem);
            Fit();
        }
        private void Fit() => Status.Width = Math.Min(237, Math.Max(147, host.PageBar.ActualWidth - 10));
        public void Tick() { }
        public void FocusSearch()
        {
            Find.Focus();
            Find.SelectAll();
        }
        private int version=-1,request;
        internal void Suspend()=>request++;
        internal bool UpToDate=>version==host.Db.JobVersion;
        public async void Reload()
        {
            int ticket=++request;
            int readVersion=host.Db.JobVersion;
            try
            {
                // 查询限定 500 条。只把已复制的字符串交给后台解析，连接和控件均留在调用线程。
                var states=host.Db.JobStates(500);
                List<JobHeader> Parse()=>states.ConvertAll(s=>Info.Read<JobHeader>(s));
                List<JobHeader> next;
                if(states.Count<48)next=Parse();
                else
                {
                    Count.Text="正在读取…";
                    version=-1;
                    next=await Task.Run(Parse);
                    if(ticket!=request || host.Current!=PageId.Jobs)return;
                    if(readVersion!=host.Db.JobVersion){Reload();return;}
                }
                records=next;
                version=readVersion;
                Publish(true);
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                if(ticket!=request || host.Current!=PageId.Jobs)return;
                version=-1;
                Count.Text="读取失败";
                host.Alert("未能更新操作记录",error);
            }
        }
        private void ClearClick(object sender, RoutedEventArgs args)
        {
            Find.Clear();
            Find.Focus();
        }
        private void ResetClick(object sender, RoutedEventArgs args)
        {
            resetting = true;
            try { Status.SelectedIndex = 0; Find.Clear(); }
            finally { resetting = false; }
            Fill();
            Find.Focus();
        }
        private void OpenBinClick(object sender, RoutedEventArgs args) => host.Try(Shell.OpenBin);
        private void OpenJob(object sender, RoutedEventArgs args)
        {
            if (sender is Button { DataContext: JobLine line }) Show(line);
        }
        private void OnListKey(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter && e.Key != Key.Space || Keyboard.Modifiers != ModifierKeys.None) return;
            var item = Ui.Parent<ListBoxItem>(e.OriginalSource as DependencyObject);
            if ((item?.DataContext ?? Rows.SelectedItem) is not JobLine line) return;
            e.Handled = true;
            Show(line);
        }
        private void Show(JobLine line)
        {
            Rows.SelectedItem = line;
            (Rows.ItemContainerGenerator.ContainerFromItem(line) as ListBoxItem)?.Focus();
            host.Try(() =>
            {
                var job = host.Db.Job(line.Id);
                if (job == null)
                {
                    Reload();
                    host.Toast("找不到这条记录，列表已更新。", true);
                    return;
                }
                host.JobDetail(job);
            });
        }
        private void Fill()=>Publish(false);
        private void Publish(bool preserve)
        {
            string selected=preserve?(Rows.SelectedItem as JobLine)?.Id:null;
            string query = Find.Text.Trim();
            int filter = Status.SelectedIndex;
            var lines = new List<JobLine>();
            string day = null;
            foreach (var record in records)
            {
                if (filter == 1 && !JobLine.NeedsReview(record) || filter == 2 && !JobLine.Done(record)) continue;
                if (query != "" && (record.Label + " " + record.Action + " " + record.Status + " " + record.Note)
                    .IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var line = new JobLine(record, day);
                day = line.Day;
                lines.Add(line);
            }
            Rows.ItemsSource = lines;
            if(selected!=null)Rows.SelectedItem=lines.FirstOrDefault(x=>x.Id==selected);
            if(!preserve)Ui.FindChild<ScrollViewer>(Rows)?.ScrollToTop();
            Placeholder.Visibility = Ui.Show(Find.Text.Length == 0);
            Clear.Visibility = Ui.Show(Find.Text.Length > 0);
            Surface.Visibility = Ui.Show(lines.Count != 0);
            Empty.Visibility = Ui.Show(lines.Count == 0);
            Count.Text = lines.Count == 0 ? "" : lines.Count.ToString("N0", Info.Display) + " 条";
            bool first = records.Count == 0 && filter == 0 && query == "";
            Mark.Subject = first ? EmptySubject.History : EmptySubject.Search;
            Message.Text = first ? "还没有文件操作" : query != "" ? "未找到匹配的记录" :
                filter == 1 ? "没有需要核对的任务" : "还没有已完成的任务";
            Reset.Visibility = Ui.Show(!first);
        }

        internal sealed class JobLine
        {
            internal string Id { get; }
            public string Day { get; }
            public string Clock { get; }
            public string Title { get; }
            public string Action { get; }
            public string Summary { get; }
            public string Description { get; }
            public string Status { get; }
            public string Warning { get; }
            public bool Attention { get; }
            public ToolSymbol Symbol { get; }
            public Visibility ShowWarning => Ui.Show(!string.IsNullOrWhiteSpace(Warning));
            public Visibility ShowDay { get; }
            internal static bool Done(JobHeader r) => r.Status == "已完成" || r.Status == "已恢复";
            internal static bool NeedsReview(JobHeader r) => !Done(r) && r.Status != "已核对";

            internal JobLine(JobHeader record, string previousDay)
            {
                Id = record.Id;
                bool valid = record.Stamp > 0 && record.Stamp <= DateTime.MaxValue.Ticks;
                var time = valid ? new DateTime(record.Stamp, DateTimeKind.Utc).ToLocalTime() : default;
                Day = valid ? time.ToString("yyyy 年 M 月 d 日", Info.Display) : "日期未知";
                ShowDay = Ui.Show(previousDay != Day);
                Clock = valid ? time.ToString("HH:mm", Info.Display) : "—";
                Title = string.IsNullOrWhiteSpace(record.Label) ? record.Action : record.Label;
                Action = Title == record.Action ? "" : record.Action ?? "";
                Summary = record.Summary;
                Status = record.Status;
                Attention = NeedsReview(record);
                Warning = !record.Finished ? "上次任务中断，未自动恢复。请核对源和目标。" : Attention ? record.Note : "";
                Symbol = (record.Action ?? "") switch
                {
                    "复制" or "复制回原位置" => ToolSymbol.Copy,
                    "移入回收站" or "缓存回收" => ToolSymbol.Trash,
                    "重命名" => ToolSymbol.Rename,
                    "新建文件夹" => ToolSymbol.Folder,
                    "移动" or "跨盘移动" or "同盘移动" => ToolSymbol.Move,
                    _ => ToolSymbol.Link
                };
                Description = string.Join("\n", new[] { Title, Action, Status, valid ? record.Time : Day, Summary, Warning }
                    .Where(t => !string.IsNullOrWhiteSpace(t)));
            }
        }
    }
}
