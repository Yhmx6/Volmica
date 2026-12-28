using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Threading.Tasks;
using System.Threading;

namespace SpaceManager
{
    internal sealed partial class JobsView : UserControl, ISpaceView
    {
        private readonly MainWindow host;
        private const int PageSize=500;
        private readonly System.Collections.ObjectModel.ObservableCollection<JobLine> lines=new();
        private int total;
        private bool loading;
        private bool resetting;

        public JobsView(MainWindow owner)
        {
            host = owner;
            InitializeComponent();
            Rows.ItemsSource=lines;
            WheelMotion.Attach(Rows);
            Rows.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler((_,e)=>
            {
                if(!loading && lines.Count<total && e.VerticalOffset+e.ViewportHeight>=e.ExtentHeight-2)
                    Load(true,false);
            }));
            host.Header(PageId.Jobs, FilterRail);
            host.Header(PageId.Jobs, OpenBin, true);
            host.PageBar.SizeChanged += (s, e) => Fit();
            FilterRail.IsVisibleChanged += (s, e) => Fit();
            Status.SelectionChanged += (s, e) =>
            {
                FilterRail.Select(Status.SelectedItem as TabItem);
                if (!resetting) Fill();
            };
            Find.TextChanged += (s, e) => { if (!resetting) { Load(false,false,Find.Text.Length>0);host.ShowResults(Rows); } };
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
        private CancellationTokenSource reading;
        internal void Suspend(){request++;loading=false;reading?.Cancel();}
        internal bool UpToDate=>version==host.Db.JobVersion;
        public void Reload()=>Load(false,true);
        private void Fill()=>Load(false,false);
        private async void Load(bool append,bool preserve,bool typing=false)
        {
            int ticket=++request, readVersion=host.Db.JobVersion;
            if(append && version!=readVersion){Reload();return;}
            string selected=preserve?(Rows.SelectedItem as JobLine)?.Id:null;
            string query=Find.Text.Trim();
            int filter=Status.SelectedIndex,offset=append?lines.Count:0;
            loading=true;
            version=-1;
            reading?.Cancel();
            using var current=reading=new CancellationTokenSource();
            Placeholder.Visibility=Ui.Show(Find.Text.Length==0);
            Clear.Visibility=Ui.Show(Find.Text.Length>0);
            try
            {
                if(!append)Count.Text="正在读取…";
                if(typing)await Task.Delay(60,current.Token);
                var page=await Task.Run(()=>host.Db.JobPage(filter,query,offset,PageSize,current.Token),current.Token);
                if(ticket!=request || host.Current!=PageId.Jobs)return;
                if(readVersion!=host.Db.JobVersion){Reload();return;}
                if(!append)lines.Clear();
                total=page.Total;
                string day=lines.LastOrDefault()?.Day;
                foreach(var record in page.Rows)
                {
                    var line=new JobLine(record,day);
                    lines.Add(line);
                    day=line.Day;
                }
                version=readVersion;
                if(selected!=null)Rows.SelectedItem=lines.FirstOrDefault(x=>x.Id==selected);
                if(!append && !preserve)Ui.FindChild<ScrollViewer>(Rows)?.ScrollToTop();
                Surface.Visibility=Ui.Show(total!=0);
                Empty.Visibility=Ui.Show(total==0);
                Count.Text=total==0?"":total.ToString("N0",Info.Display)+" 条";
                bool first=total==0 && filter==0 && query=="";
                Mark.Subject=first?EmptySubject.History:EmptySubject.Search;
                Message.Text=first?"还没有文件操作":query!=""?"未找到匹配的记录":
                    filter==1?"没有需要核对的任务":"还没有已完成的任务";
                Reset.Visibility=Ui.Show(!first);
            }
            catch(OperationCanceledException) when(current.IsCancellationRequested){}
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                if(ticket!=request || host.Current!=PageId.Jobs)return;
                Count.Text="读取失败";
                host.Alert("未能更新操作记录",error);
            }
            finally
            {
                if(reading==current)reading=null;
                if(ticket==request)loading=false;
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
            internal static bool Done(JobHeader r) => r.Finished && (r.Status == "已完成" || r.Status == "已恢复");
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
                Warning = record.Damaged ? record.Note : !record.Finished ? "上次任务中断，未自动恢复。请核对源和目标。" : Attention ? record.Note : "";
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
