using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace SpaceManager
{
    public partial class MainWindow
    {
        private Action otherFilesChanged;

        // 只列出已发布索引的主计费行。文件系统差额、预留和补查线索仍由核对页解释。
        internal void AddOtherFiles(Panel parent,string scope)
        {
            const int size=8;
            var body=new StackPanel();
            var title=Ui.Text("其他已用 · 文件明细","SectionTitle","Ink",16);
            var page=Ui.Text("","Hint","Sub",12);
            int start=0;
            CancellationTokenSource request=null;
            var previous=Ui.Btn("上一页",null,"Link");
            var next=Ui.Btn("下一页",null,"Link");
            AutomationProperties.SetAutomationId(previous,"OtherFilePrevious");
            AutomationProperties.SetAutomationId(next,"OtherFileNext");
            var pager=Ui.Row(previous,page.Gap(0,0,5,5),next);
            Ui.Pair(title,pager).AddTo(body);
            var status=Ui.Explanation("正在读取索引…","Hint","Sub",12.5).Gap(3,6).AddTo(body);
            AutomationProperties.SetAutomationId(status,"OtherFileStatus");
            AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
            var rows=new StackPanel().AddTo(body);
            Ui.Card(body,13).Gap(10,6).AddTo(parent);
            Snapshot snapshot=null;
            PrivateSpace filter=null;
            previous.Click+=(s,e)=>Read(start-size);
            next.Click+=(s,e)=>Read(start+size);
            void Cancel()
            {
                var prior=request;
                request=null;
                prior?.Cancel();
            }
            void Changed()
            {
                if(snapshot==Data && filter==Privacy)return;
                Cancel();
                rows.Children.Clear();
                pager.Visibility=Visibility.Collapsed;
                status.Text="索引或隐私设置已更新。";
                // 等本次快照及隐私映射一并发布，再从第一页读取。
                Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
                    if(body.IsVisible && PaneContent.Content==parent && (snapshot!=Data || filter!=Privacy))Read(0);
                }));
            }
            body.IsVisibleChanged+=(s,e)=>{
                otherFilesChanged-=Changed;
                if(!body.IsVisible){Cancel();return;}
                otherFilesChanged+=Changed;
                Read(0);
            };
            async void Read(int offset)
            {
                if(shuttingDown || !body.IsVisible || PaneContent.Content!=parent || offset<0)return;
                Cancel();
                using var current=request=new CancellationTokenSource();
                var token=current.Token;
                var data=snapshot=Data;
                var privacy=filter=Privacy;
                previous.IsEnabled=next.IsEnabled=false;
                status.Text="正在读取索引…";
                try
                {
                    var available=scope==VolumeScreen.EveryDisk?DriveData.Online(data):
                        data.Volumes.Where(v=>v.Id==scope && v.Online).ToArray();
                    var disks=available.Where(d=>d.Generation>0 && !d.Legacy && d.IndexError==null && !d.ConnectionPending).ToArray();
                    void Empty(string note)
                    {
                        rows.Children.Clear();
                        pager.Visibility=Visibility.Collapsed;
                        status.Text=note;
                    }
                    if(privacy.Damaged){Empty("隐私清单无法核对，已暂停显示文件名。");return;}
                    if(disks.Length==0 || !Index.Exists)
                    {
                        Empty(available.Length==0?"磁盘已离线，无法列出文件。":"暂无可读取的文件索引。完成扫描后可查看明细。");
                        return;
                    }
                    var result=await Task.Run(()=>Index.OtherFiles(disks,offset,size,token,privacy),token);
                    if(request!=current || shuttingDown || !body.IsVisible || PaneContent.Content!=parent ||
                        Data!=data || Privacy!=privacy)return;
                    if(result.TotalBytes!=new UsageSplit(disks).OutsideFiles ||
                        result.HasMore!=((long)offset+result.Rows.Count<result.TotalFiles) ||
                        result.Rows.Count!=Math.Min(size,Math.Max(0,result.TotalFiles-offset)) ||
                        result.Rows.Any(x=>privacy.Hidden(x) || x.Folder || !x.Charged || Kind.OnHome(x.Kind)))
                        throw new InvalidDataException("索引与当前文件统计不一致。");
                    if(result.TotalFiles==0)
                    {
                        Empty(result.HiddenBytes>0?"当前没有可显示的文件。隐私设置不改变用量。":
                            "当前索引没有可列出的其他文件。未查明的空间差额不对应已知文件。");
                        return;
                    }
                    start=offset;
                    status.Text=$"{result.TotalFiles.ToString("N0",Info.Display)} 个文件  ·  {Info.Bytes(result.VisibleBytes,2)}  ·  按占用从大到小"+
                        (disks.Length!=available.Length?"\n仅含可读取的已索引磁盘。":"")+
                        (result.HiddenBytes>0?"\n已隐藏的文件不在列表中，用量仍计入总计。":"");
                    rows.Children.Clear();
                    foreach(var file in result.Rows)AddOtherFile(rows,file,data.Drive(file.Volume));
                    page.Text=$"{start/size+1} / {(result.TotalFiles-1)/size+1}";
                    previous.IsEnabled=start>0;
                    next.IsEnabled=result.HasMore && start<=int.MaxValue-size;
                    pager.Visibility=Ui.Show(result.TotalFiles>size);
                }
                catch(OperationCanceledException)when(token.IsCancellationRequested){ }
                catch(Exception ex)when(Discovery.Recoverable(ex) || ex is Microsoft.Data.Sqlite.SqliteException)
                {
                    if(request!=current || !body.IsVisible || PaneContent.Content!=parent)return;
                    rows.Children.Clear();
                    pager.Visibility=Visibility.Collapsed;
                    status.Text="索引暂时无法核对。请重试，或刷新磁盘后查看。";
                    Ui.Btn("重试",()=>Read(0),"Link").AddTo(rows);
                }
                finally{if(request==current)request=null;}
            }
        }

        private static void AddOtherFile(StackPanel rows,CatalogEntry file,Volume disk)
        {
            var filename=Ui.Text(file.Name,"Body","Ink",14);
            filename.FontWeight=FontWeights.SemiBold;
            string category=file.Kind==Kind.Pending?"未分类":Kind.Display(file.Kind);
            var location=Ui.Text(disk?.Name+"  ·  "+category+"  ·  "+Path.GetDirectoryName(file.Path),"Hint","Sub",12);
            foreach(var line in new[]{filename,location})
            {
                line.TextWrapping=TextWrapping.NoWrap;
                line.TextTrimming=TextTrimming.CharacterEllipsis;
            }
            var text=new StackPanel();
            text.Children.Add(filename);text.Children.Add(location);
            var amount=Ui.Text(Info.Bytes(file.Bytes,2),"Body","Ink",13);
            amount.FontWeight=FontWeights.SemiBold;
            var path=Ui.Explanation(file.Path,"Hint","Sub",12.5);
            AutomationProperties.SetAutomationId(path,"OtherFilePath");
            var details=new StackPanel{Visibility=Visibility.Collapsed,Margin=new Thickness(8,1,8,8)};
            details.Children.Add(path);
            Ui.Explanation($"{file.Bytes.ToString("N0",Info.Display)} 字节  ·  {disk?.Name}  {Kind.Display(file.Kind)}","Hint","Dim",12)
                .Gap(3).AddTo(details);
            var entry=Ui.Btn(file.Name+"  "+disk?.Name+"  "+Info.Bytes(file.Bytes,2),null,"Quiet");
            AutomationProperties.SetAutomationId(entry,"OtherFileRow");
            AutomationProperties.SetHelpText(entry,"展开或收起完整路径和精确占用");
            entry.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            entry.Padding=new Thickness(7,6,7,6);
            var arrow=Ui.Glyph(ToolSymbol.Next,14,"Dim").Gap(0,0,6);
            entry.Content=Ui.Pair(text,Ui.Row(amount,arrow).Gap(0,0,8));
            entry.ToolTip=file.Path;
            entry.Click+=(s,e)=>{
                bool expand=details.Visibility!=Visibility.Visible;
                details.Visibility=Ui.Show(expand);
                arrow.RenderTransformOrigin=new Point(.5,.5);
                arrow.RenderTransform=expand?new System.Windows.Media.RotateTransform(90):null;
            };
            Ui.Line().AddTo(rows);
            rows.Children.Add(entry);rows.Children.Add(details);
        }
    }
}
