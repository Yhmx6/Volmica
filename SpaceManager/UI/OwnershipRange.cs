using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;

namespace SpaceManager
{
    public partial class MainWindow
    {
        // 只处理用户在同一已发布目录里逐项选择的实体。滚动保留勾选，批次可从更正历史一次撤销。
        internal static bool RangeMatches(IndexedDetail scope,NavFrame frame,Volume current)=>
            current!=null && current.Id==scope.Volume && frame.Volume==scope.Volume && frame.Key==scope.Key &&
            Ntfs.Same(frame.Path,scope.Path) && frame.Generation==scope.Generation &&
            current.Generation==scope.Generation && current.Revision==scope.Revision;

        internal void SelectRange(IndexedDetail scope)
        {
            var disk = Data.Drive(scope.Volume);
            if (disk?.Supported!=true || !scope.Directory || scope.Key=="" || disk.Revision!=scope.Revision) return;
            PresentRange(scope,disk,(frame,ct)=>Task.Run(()=>Index.BrowsePage(frame,disk,ct),ct));
        }
        private void PresentRange(IndexedDetail scope,Volume disk,Func<NavFrame,CancellationToken,Task<AnalysisPage>> read)
        {
            var chosen = new Dictionary<string,AnalysisRow>(Info.CI);
            var panel=new StackPanel();
            Ui.PathText(scope.Path).AddTo(panel);
            var summary=Ui.Text("已选择 0 项","Hint","Sub",13);
            summary.VerticalAlignment=VerticalAlignment.Center;
            AutomationProperties.SetLiveSetting(summary,AutomationLiveSetting.Polite);
            var count=Ui.Text("","Hint","Sub",13);
            count.VerticalAlignment=VerticalAlignment.Center;
            Ui.Pair(Ui.Text("文件与子目录","SectionTitle","Ink",15)
                .Help("仅更正勾选项。保留独立项目边界，不改变位置和保护状态。"),count).Gap(12,5).AddTo(panel);
            var rows=new StackPanel().AddTo(panel);
            var fields=new StackPanel().AddTo(panel);
            Ui.Text("归入","SectionTitle","Ink",15).Gap(12,6).AddTo(fields);
            var groups=Kind.Main.Select(Kind.Display).ToArray();
            var line=new DockPanel().AddTo(fields);
            var kinds=new ComboBox{ItemsSource=groups,MinHeight=33,Width=122}.Gap(0,0,0,8).AddTo(line);
            var owners=new ComboBox{MinHeight=33,IsTextSearchEnabled=true}.AddTo(line);
            AutomationProperties.SetName(kinds,"归属分类");AutomationProperties.SetName(owners,"归属对象");
            var name=Ui.Edit("","新归属名称").Gap(6).AddTo(fields);name.MaxLength=90;
            var info=Ui.Explanation("","Hint","Red",13);
            void Warn(string message="")
            {
                info.Text=message;
                info.Visibility=Ui.Show(!string.IsNullOrEmpty(message));
            }
            info.Margin=new Thickness(0,0,0,8);
            Warn();
            AutomationProperties.SetLiveSetting(info,AutomationLiveSetting.Assertive);
            var footer=new StackPanel();
            info.AddTo(footer);
            var options=Targets();
            const int batchSize=32;
            const double rowHeight=38;
            AnalysisPage cache=null;
            ScrollingRows viewport=null;
            CancellationTokenSource pending=null;
            int requested=-1;
            bool saving=false;
            double savedOffset=0;
            void CancelRead()
            {
                var old=pending;
                pending=null;requested=-1;
                old?.Cancel();
            }
            panel.Unloaded+=(s,e)=>CancelRead();
            var accept=Ui.Btn("预览更正",null,"Primary");
            accept.IsEnabled=false;
            var retry=Ui.Btn("重试",null,"Primary");
            retry.Click+=(s,e)=>Load(0);
            retry.Visibility=Visibility.Collapsed;
            void Count()
            {
                summary.Text="已选择 "+chosen.Count+" 项  ·  "+Info.Bytes(chosen.Values.Sum(x=>x.Bytes??0));
                accept.IsEnabled=chosen.Count!=0 && !saving && pending==null && retry.Visibility!=Visibility.Visible;
            }
            void Choices()
            {
                var key=Kind.FromDisplay(kinds.SelectedItem as string);
                var matching=options.Where(x=>x.Kind==key).ToList();
                matching.Insert(0,new OwnerOption{Kind=key,Id="",Label="使用独立名称"});
                owners.ItemsSource=matching;
                owners.SelectedIndex=0;
            }
            owners.SelectionChanged+=(s,e)=>
            {
                Warn();
                var option=owners.SelectedItem as OwnerOption;
                name.Visibility=Ui.Show(option?.Id=="");
                owners.Help(option?.Label);
            };
            name.TextChanged+=(s,e)=>Warn();
            kinds.SelectionChanged+=(s,e)=>Choices();
            kinds.SelectedItem=Kind.Personal(scope.Category)?Kind.Display(scope.Category):Kind.Project;
            (FrameworkElement,CheckBox) Make(int i)
            {
                var item=cache?.At(i);
                if(item==null)return (null,null);
                bool allowed=!item.Blocked && item.Key!="";
                string size=Info.Bytes(item.Bytes);
                var label=FileNameView.Heading(item.Name,13.5).Gap(0,0,0,12);
                var meta=Ui.Text(allowed?size:"只读  ·  "+size,"Hint","Dim",12.5);
                meta.VerticalAlignment=VerticalAlignment.Center;
                var mark=new CheckBox{IsChecked=chosen.ContainsKey(item.Key),IsEnabled=allowed,Tag=item,
                    HorizontalContentAlignment=HorizontalAlignment.Stretch,MinHeight=30,ToolTip=item.Path,
                    Content=Ui.Pair(label,meta)}.Gap(1);
                ToolTipService.SetShowOnDisabled(mark,true);
                AutomationProperties.SetName(mark,item.Name+" "+meta.Text);
                mark.OnToggle(value=>{
                    if(!allowed || saving || PaneContent.Content!=panel)return;
                    if(value)chosen[item.Key]=item;else chosen.Remove(item.Key);
                    Count();
                });
                return (mark,mark);
            }
            void Scrolled()
            {
                if(viewport==null || cache==null || PaneContent.Content!=panel || saving)return;
                savedOffset=viewport.Range.Offset;
                int needed=cache.Missing(viewport.Range,batchSize);
                if(needed<0){CancelRead();Count();return;}
                viewport.Notice("正在读取目录…");
                if(needed!=requested)Load(needed);
            }
            async void Load(int number)
            {
                CancelRead();
                using var request=pending=new CancellationTokenSource();
                requested=number;
                var frame=new NavFrame{Volume=scope.Volume,Path=scope.Path,Key=scope.Key,Page=number,Size=batchSize,ByName=true};
                bool first=viewport==null;
                if(first)
                {
                    rows.Children.Clear();count.Text="";Warn();
                    retry.Visibility=Visibility.Collapsed;accept.Visibility=Visibility.Visible;
                    Ui.Explanation("正在读取目录…","Hint").Gap(12,8).AddTo(rows);
                    fields.Visibility=Visibility.Collapsed;
                }
                accept.IsEnabled=false;
                try
                {
                    if(!first)await Task.Delay(45,request.Token);
                    var items=await read(frame,request.Token);
                    if(shuttingDown || pending!=request || PaneContent.Content!=panel)return;
                    var current=Data.Drive(scope.Volume);
                    if(!RangeMatches(scope,frame,current))
                        throw new IOException("目录或索引已变化，请返回重新核对。");
                    if(first)
                    {
                        if(items.Items.Count!=Math.Min(items.Total,batchSize))throw new IOException("索引已变化，请重新核对。");
                        cache=items;
                        rows.Children.Clear();
                        count.Text=items.Total.ToString("N0")+" 项";
                        fields.Visibility=Ui.Show(items.Total>0 || chosen.Count>0);
                        if(items.Total==0)
                            EmptyArt.Message(EmptySubject.Folder,"暂无可更正的项目","本目录没有可单独更正的已计量项。").Gap(18,12).AddTo(rows);
                        else
                        {
                            viewport=new ScrollingRows(items.Total,rowHeight,savedOffset,i=>Make(i));
                            AutomationProperties.SetName(viewport,"文件与子目录，"+count.Text);
                            viewport.Changed=Scrolled;
                            DrawerRows.Attach(this,viewport,items.Total,405,96,380).AddTo(rows);
                        }
                        PaneScroll.ScrollToTop();
                    }
                    else cache.Include(items,number,batchSize,viewport.Range);
                    pending=null;requested=-1;
                    Count();
                    if(!first)viewport.UpdateRows();
                }
                catch(OperationCanceledException)when(request.IsCancellationRequested){}
                catch(Exception ex)
                {
                    if(pending!=request || PaneContent.Content!=panel || shuttingDown)return;
                    if(viewport!=null)viewport.Changed=null;
                    viewport=null;cache=null;
                    rows.Children.Clear();
                    fields.Visibility=Visibility.Collapsed;
                    accept.Visibility=Visibility.Collapsed;
                    retry.Visibility=Visibility.Visible;
                    var error=Ui.Explanation(Info.ShortError(ex),"Hint","Red",13).Gap(7,8);
                    AutomationProperties.SetLiveSetting(error,AutomationLiveSetting.Assertive);
                    error.TextAlignment=TextAlignment.Center;
                    EmptyArt.Message(EmptySubject.Unsupported,"目录读取失败",null).Gap(14).AddTo(rows);
                    error.AddTo(rows);
                    PaneScroll.ScrollToTop();
                }
                finally{if(pending==request){pending=null;requested=-1;}}
            }
            accept.Click+=async(s,e)=>
            {
                var target=owners.SelectedItem as OwnerOption;
                if (target==null || chosen.Count==0 || saving || pending!=null || viewport==null) return;
                string title=target.Id==""?Info.Clean(name.Text,90):target.Label;
                if(title==""){Warn("请填写归属名称。");name.Focus();name.BringIntoView();return;}
                var selected=chosen.Values.ToArray();
                if(!Ui.Confirm(this,"确认更正所选范围","把选中的 "+selected.Length+" 项归入 "+Kind.Display(target.Kind)+" / "+title+
                    "。\n\n"+summary.Text+"。只影响本机分类，可整批撤销。","保存更正"))return;
                saving=true;panel.IsEnabled=false;accept.IsEnabled=false;
                try
                {
                    var batch=await Task.Run(()=>BuildSelection(scope,disk,selected,target.Kind,target.Id,title));
                    if(!shuttingDown && PaneContent.Content==panel)await ApplyReviews(batch);
                }
                catch(Exception ex){Warn(Info.ShortError(ex));}
                finally{saving=false;panel.IsEnabled=true;Count();if(PaneContent.Content==panel)Scrolled();}
            };
            var back=Ui.Btn("返回",()=>EditOwnership(scope.Volume,scope.Key,scope.Path),"Quiet");
            Ui.Pair(summary,Ui.Row(back,accept.Gap(0,0,8),retry.Gap(0,0,8))).AddTo(footer);
            ShowPanel("选择更正范围",panel,footer,554);
            Load(0);
        }

        internal (IndexedDetail Detail,ReviewRule Rule)[] BuildSelection(IndexedDetail parent, Volume volume,
            IEnumerable<AnalysisRow> rows, string kind, string owner, string name)
        {
            if(!parent.Directory || parent.Key=="" || volume.Id!=parent.Volume || !Kind.Selectable.Contains(kind) ||
                !Ntfs.SafeParents(parent.Path,out _) || Ntfs.TryTag(parent.Path)!=parent.Key ||
                parent.Generation!=volume.Generation || parent.Revision!=volume.Revision)
                throw new IOException("原目录或索引已变化，请重新选择。");
            string batch=Guid.NewGuid().ToString("N");
            if(string.IsNullOrEmpty(owner))owner="manual:"+Info.Id(parent.Volume+"|"+batch);
            var selection=new List<(IndexedDetail,ReviewRule)>();
            foreach(var row in rows.GroupBy(r=>r.Key,Info.CI).Select(g=>g.First()))
            {
                if(row.Blocked || row.Key=="" || row.Volume!=parent.Volume || !Ntfs.Same(Path.GetDirectoryName(row.Path),parent.Path))
                    throw new IOException("所选项目超出目录。");
                var item=Index.Detail(volume,row.Key,row.Path);
                if(item.Directory!=row.Directory || item.Generation!=parent.Generation || item.Revision!=parent.Revision)
                    throw new IOException("归属证据已变化，请重新预览。");
                selection.Add((item,new ReviewRule{Volume=parent.Volume, Key=item.Key, Kind=kind, Owner=owner, Title=name,
                    Subtree=item.Directory, Batch=batch, Role="人工归属"}));
            }
            return selection.ToArray();
        }
    }
}
