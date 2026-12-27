using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;
using System.Threading;
using System.Threading.Tasks;

namespace SpaceManager
{
    public partial class MainWindow
    {
        private SpaceTools tools;
        private void StopSpaceTool(){tools?.Stop();tools=null;}
        internal void ShowSpaceTool(string mode,string scope)
        {
            var view=new SpaceTools(this,mode,scope);view.Open();
        }
        internal void ShowSpaceToolPanel(SpaceTools panel,StackPanel body,UIElement foot)
        {
            ShowPanel("空间分析",body,foot,780,"insights");
            tools=panel;
        }
    }

    internal sealed partial class SpaceTools
    {
        private readonly MainWindow w;
        private string mode,scope;
        private int threshold=2;
        private double scrollY;
        private string filter="";
        private readonly string[] modes={"growth","large","folders","move","archives","duplicates","projects","pending","former"};
        private readonly string[] labels={"空间变化","大文件","大文件夹","可迁移资料","安装包和归档","重复内容核对","项目与依赖","归属待核实","旧安装目录核对"};
        private readonly long[] minimum={1L<<20,10L<<20,100L<<20,1L<<30,10L<<30};
        private StackPanel results;
        private CancellationTokenSource loading;
        private int serial;
        internal SpaceTools(MainWindow host,string start,string disk)
        {
            w=host;scope=disk;mode=start;
            if(mode is "projects" or "pending" or "former")threshold=0;
        }
        internal void Stop(){serial++;loading?.Cancel();}
        private static ComboBox Choice(string caption,string[] names,int index,double width)
        {
            var box=new ComboBox{ItemsSource=names,SelectedIndex=index,Width=width,MinHeight=34,VerticalAlignment=VerticalAlignment.Center};
            AutomationProperties.SetName(box,caption);return box;
        }
        private static TextBlock One(string text,int size=14,string brush="Ink")
        {
            var value=Ui.Text(text,"Body",brush,size);
            value.TextWrapping=TextWrapping.NoWrap;value.TextTrimming=TextTrimming.CharacterEllipsis;value.ToolTip=text;return value;
        }
        private void Switch(string next)
        {
            mode=next;scrollY=0;filter="";
            if(mode is "projects" or "pending" or "former")threshold=0;
            Open();
        }
        internal void Open()
        {
            Stop();
            var body=new StackPanel();
            var volumes=DriveData.Online(w.Data);
            var id=Array.FindIndex(volumes,x=>x.Id==scope)+1;
            if(id==0 && scope!=VolumeScreen.EveryDisk)
            {
                Ui.Explanation("原磁盘已离线或容量不可用，请重新选择分析范围。","Body","Sub",14).AddTo(body);
                results=new StackPanel().AddTo(body);
                w.ShowSpaceToolPanel(this,body,Ui.Btn("查看全部磁盘",()=>{scope=VolumeScreen.EveryDisk;Open();},"Primary"));
                return;
            }
            var top=new DockPanel().Gap(0,12).AddTo(body);
            var update=LibraryUi.Tool(ToolSymbol.Refresh,"重新读取","重新读取最新索引，不发起扫描",()=>{scrollY=0;Open();});
            DockPanel.SetDock(update,Dock.Right);update.Gap(0,0,6).AddTo(top);
            var choices=new Grid().AddTo(top);
            ComboBox AddChoice(string label,string[] values,int index,double weight)
            {
                int slot=choices.ColumnDefinitions.Count;
                choices.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(weight,GridUnitType.Star)});
                var choice=Choice(label,values,index,double.NaN);
                Grid.SetColumn(choice,slot);choice.Gap(0,0,slot>0?7:0).AddTo(choices);
                return choice;
            }
            var types=AddChoice("分析方式",labels,Array.IndexOf(modes,mode),1);
            types.Help(Description(mode));
            var disks=AddChoice("分析磁盘",new[]{"全部在线磁盘"}.Concat(volumes.Select(v=>v.Name+"  "+Desk.Label(v))).ToArray(),id,1.1);
            disks.Help(disks.SelectedItem?.ToString());
            var sizes=mode=="growth"?null:AddChoice("最小占用",minimum.Select(x=>"至少 "+Info.Bytes(x)).ToArray(),threshold,.94);
            results=new StackPanel().AddTo(body);
            w.ShowSpaceToolPanel(this,body,null);
            types.SelectionChanged+=(s,e)=>{if(types.SelectedIndex>=0)Switch(modes[types.SelectedIndex]);};
            disks.SelectionChanged+=(s,e)=>{if(disks.SelectedIndex<0)return;scope=disks.SelectedIndex==0?VolumeScreen.EveryDisk:volumes[disks.SelectedIndex-1].Id;scrollY=0;Open();};
            if(sizes!=null)sizes.SelectionChanged+=(s,e)=>{if(sizes.SelectedIndex<0)return;threshold=sizes.SelectedIndex;scrollY=0;Open();};
            if(!volumes.Any())
            {
                EmptyArt.Message(EmptySubject.Offline,"没有可分析的在线磁盘","接入可用磁盘后重新打开空间分析。").Gap(42).AddTo(results);
                return;
            }
            if(mode=="growth"){LoadChanges(volumes);return;}
            LoadItems();
        }
        private static string Description(string key)=>key switch
        {
            "growth"=>"比较两次真实扫描，查看磁盘、目录和应用占用的增减。未积累的时间段不推算。",
            "large"=>"按实际占用查看索引中的文件，包括只读项目。大文件可能是唯一的素材或工程。",
            "folders"=>"按占用排列目录。父目录包含子目录，不能把多行容量相加。点击目录名可继续向下查看。",
            "move"=>"已初步核对普通资料、文件身份和保留标记。选择目标盘后仍要预览。项目素材迁移可能需要重新关联。",
            "archives"=>"按类型查看安装介质、镜像与压缩包。分卷文件应成套保留，名称无法证明安装包是否仍有用。",
            "duplicates"=>"先按逻辑长度筛选不同实体。仅在你确认后读取候选文件内容并在本机校验，不上传，不自动处理。",
            "projects"=>"仅展示归入项目的占用。点击查看关联位置、素材、依赖与备份。父子目录的统计会重叠。",
            "former"=>"匹配历史安装目录的身份，核对登记已变化但目录仍存在的位置。不能凭此确认卸载或判定可以删除。",
            "pending"=>"只统计缺少可靠归属的部分，可手动核查旧安装目录。未匹配不代表已经卸载或可以删除。",
            _=>""
        };
        private async void LoadItems(bool verify=false,InsightResult candidates=null)
        {
            Stop();int ticket=serial;
            using var cancel=loading=new CancellationTokenSource();
            var ct=cancel.Token;
            var snap=w.Data.Copy();
            var diskId=scope;var tab=mode;long lower=minimum[threshold];
            results.Children.Clear();
            var status=Ui.Explanation(verify?"正在核对文件内容…":"正在读取空间索引…","Body","Sub",14).Gap(16,10).AddTo(results);
            var meter=new ProgressBar{IsIndeterminate=true,Height=5}.AddTo(results);
            Ui.Btn("取消",()=>cancel.Cancel(),"Link").Gap(8).AddTo(results);
            var progress=new Progress<ProgressInfo>(p=>
            {
                if(serial!=ticket||ct.IsCancellationRequested)return;
                meter.IsIndeterminate=false;meter.Maximum=1;meter.Value=p.Progress??0;
                status.Text=p.Stage+"   "+p.Count+"   ·   "+p.Detail;
            });
            try
            {
                var result=await Task.Run(()=>verify?w.Index.ResolveDuplicates(snap,candidates,ct,progress):w.Index.Insights(snap,diskId,tab,lower,ct),ct);
                ct.ThrowIfCancellationRequested();
                if(ticket!=serial)return;
                result.Items.RemoveAll(row=>w.Privacy.Owner(row.Owner,row.Volume) || w.Privacy.Path(row.Volume,row.Path,row.Key));
                DisplayInsights(result,verify);
            }
            catch(Exception ex)
            {
                if(ticket!=serial)return;
                results.Children.Clear();
                Ui.Explanation(ct.IsCancellationRequested?"已取消，没有更改文件。":"无法完成分析。"+Info.ShortError(ex),
                    "Body",ct.IsCancellationRequested?"Sub":"Red").Gap(8).AddTo(results);
                Ui.Btn("重新读取索引",()=>Open(),"Quiet").Gap(8).AddTo(results);
            }
            finally{if(loading==cancel)loading=null;}
        }
        private void DisplayInsights(InsightResult result,bool verify)
        {
            results.Children.Clear();
            if(result.Notes.Count>0)
                Ui.Explanation(string.Join("　",result.Notes),"Hint","Sub",12.5).Gap(1,8).AddTo(results);
            if(result.Included==0)
            {
                var scan=Ui.Btn("开始扫描",()=>{
                    w.HideDrawer();
                    if(scope==VolumeScreen.EveryDisk)w.RequestScan();
                    else _=w.RefreshDisk(w.Data.Drive(scope));
                },"Primary");
                EmptyArt.Message(EmptySubject.Scan,"暂无扫描结果","请先扫描所选磁盘。",scan).Gap(38,12).AddTo(results);
                return;
            }
            if(result.Limited)
            {
                int limit=mode=="duplicates"?3000:mode=="move"?1000:500;
                Ui.Explanation("每盘仅取最大的 "+limit+" 项再筛选，未覆盖全部文件。","Hint","Sub",12.5).Gap(1,9).AddTo(results);
            }
            if(mode=="duplicates" && !verify)
            {
                PreviewDuplicates(result);
                return;
            }
            ShowItems(result);
        }

        private void PreviewDuplicates(InsightResult result)
        {
            var same=result.Items.GroupBy(x=>x.Logical).Where(g=>g.Count()>1).SelectMany(g=>g).ToList();
            if(same.Count==0)
            {
                EmptyArt.Message(EmptySubject.Search,"没有同长度候选","当前条件下没有可进一步比对的文件。").Gap(35).AddTo(results);
                return;
            }
            var title=Ui.Text(same.Count+" 个同长度候选","SectionTitle","Ink",17);
            var amount=Ui.Text("最多读取 "+Info.Bytes(same.Sum(x=>x.Logical)),"Body","Sub",13);
            Ui.Pair(title,amount).Gap(6,8).AddTo(results);
            Ui.Explanation("确认后才会在本机读取下面的文件，用完整 SHA-256 比对。文件不会上传或自动选中。内容相同的副本也可能被不同项目引用。","Body","Sub",13).Gap(0,10).AddTo(results);
            var preview=new ListBox{
                ItemsSource=same.Select(x=>new{Location=x.Path,Amount=Info.Bytes(x.Logical,2)}).ToArray(),
                ItemTemplate=(DataTemplate)w.FindResource("ComparisonCandidate")
            };
            AutomationProperties.SetName(preview,"候选文件完整清单");
            Ui.FitListHeight(w,preview,399,72,328);
            preview.AddTo(results);
            Ui.Btn("确认在本机比对 "+same.Count+" 个文件",()=>LoadItems(true,result),"Primary").Gap(13).AddTo(results);
        }

        internal static List<InsightItem> MatchingItems(InsightResult data,string filter)=>
            data.Items.Where(x=>string.IsNullOrEmpty(filter) ||
                (x.Path+" "+x.Title+" "+x.Role+" "+x.Category+" "+x.Group).IndexOf(filter,StringComparison.OrdinalIgnoreCase)>=0).ToList();

        private void ShowItems(InsightResult data)
        {
            string warning=mode switch
            {
                "pending"=>"归属未确认，不能据此判断已卸载或可以删除。",
                "former"=>"仅供核对，登记变化不代表已卸载或可以删除。",
                "move"=>"迁移前需预览，部分项目素材移动后需重新关联。",
                "archives"=>"分卷文件应成套保留。",
                _=>""
            };
            if(data.Items.Count!=0 && warning!="")
                Ui.Explanation(warning,"Hint","Sub",12.5).Gap(0,9).AddTo(results);
            if(mode=="duplicates")
            {
                string verified=data.Sets+" 组相同内容   ·   已校验 "+data.Compared+" 份   ·   "+Info.Bytes(data.CheckedBytes);
                Ui.Explanation(verified,"Body","Ink",14).Gap(0,9).AddTo(results);
            }
            var bar=new DockPanel();
            var count=One("",13,"Sub");
            count.VerticalAlignment=VerticalAlignment.Center;
            var search=Ui.Edit(filter,"在结果中筛选名称、路径或类型");
            search.Help("筛选名称、路径或类型");
            var field=LibraryUi.Search(search,"筛选名称、路径或类型");
            field.Width=211;
            field.Gap(0,0,0,12).AddTo(bar);
            count.AddTo(bar);
            bar.Gap(0,9).AddTo(results);
            var list=new StackPanel().AddTo(results);

            void Display()
            {
                list.Children.Clear();
                var rows=MatchingItems(data,filter);
                count.Text=(filter!=""?rows.Count+" / ":"")+data.Items.Count.ToString("N0")+" 项"+
                    (data.Skipped>0?"  ·  跳过 "+data.Skipped+" 项":"");
                count.Help(count.Text+" · "+data.Included+" 块磁盘\n"+Description(mode));
                if(rows.Count==0)
                {
                    string title=filter!=""?"没有匹配的项目":mode=="duplicates"?"未发现相同内容":"暂无符合条件的项目";
                    EmptyArt.Message(EmptySubject.Search,title,"可调整筛选、磁盘或大小下限。").Gap(28,10).AddTo(list);
                    return;
                }
                if(mode is "folders" or "projects")
                    Ui.Explanation("父目录已包含子目录，容量不可相加。","Hint","Sub",12).Gap(0,6).AddTo(list);
                bool grouped=mode=="duplicates";
                // 同组文件滚出标题后仍须能核对组号。标题与操作作为同一个可复用的视口行。
                var viewport=new ScrollingRows(rows.Count,grouped?86:64,scrollY,i=>
                {
                    var item=rows[i];
                    var entry=new StackPanel();
                    if(grouped && item.Group!=null)One(item.Group,12,"Sub").Gap(2,1,6).AddTo(entry);
                    var button=ResultButton(item).AddTo(entry);
                    if(i+1<rows.Count)Ui.Line().Gap(2,0,40,4).AddTo(entry);
                    return (entry,button);
                });
                viewport.Changed=()=>scrollY=viewport.Range.Offset;
                AutomationProperties.SetName(viewport,"分析结果，"+rows.Count.ToString("N0")+" 项");
                DrawerRows.Attach(w,viewport,rows.Count,grouped?356:319,105,580).AddTo(list);
            }
            search.TextChanged+=(s,e)=>{filter=search.Text.Trim();scrollY=0;Display();};
            Display();
        }

        private Button ResultButton(InsightItem item)
        {
            var button=Ui.Btn(item.Name,()=>ItemDetails(item),"Quiet");
            button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            button.Padding=new Thickness(6,5,6,5);
            button.MinHeight=52;
            button.Tag=item;
            var symbol=new FileRow{Name=item.Name,Folder=item.IsFolder}.Symbol;
            var line=new DockPanel();
            Ui.Glyph(symbol,19,"Sub").Gap(0,0,1,11).AddTo(line);
            var label=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            FileNameView.Heading(item.Name,14).AddTo(label);
            FileNameView.Subline(System.IO.Path.GetDirectoryName(item.Path)??item.Path).Gap(1).AddTo(label);
            string status=item.Kept?"保留":mode=="former"?"仅核对":item.Protected?"只读":mode=="move"?"选目标盘":item.Role;
            var role=LibraryUi.Trimmed(status??"",12.5,item.Kept || item.Protected?"Accent":"Sub");
            role.MaxWidth=92;
            var size=LibraryUi.Trimmed(Info.Bytes(item.Size,2),13,"Ink");
            size.Width=100;size.TextAlignment=TextAlignment.Right;
            var data=Ui.Row(role,size,Ui.Glyph(ToolSymbol.Next,13,"Dim").Gap(0,0,9));
            Ui.Pair(label,data.Gap(0,0,9)).AddTo(line);
            button.Content=line;
            button.Help(item.Path+"\n"+status+" · "+size.Text+(item.Group==null?"":" · "+item.Group));
            return button;
        }
        private void ItemDetails(InsightItem item)
        {
            w.Try(()=>
            {
                var disk=w.Data.Drive(item.Volume);
                if(disk?.Supported!=true || !Ntfs.SafeParents(item.Path,out _) || Ntfs.VolumeAt(item.Path).Id!=item.Volume || Ntfs.TryTag(item.Path)!=item.Key)
                    throw new IOException("原位置已经改变，请重新扫描。");
                PresentItem(item,disk);
            });
        }
        private void PresentItem(InsightItem item,Volume disk)
        {
            var info=new StackPanel();
            var head=new DockPanel();
            var symbol=new FileRow{Name=item.Name,Folder=item.IsFolder}.Symbol;
            Ui.Glyph(symbol,28,"Sub").Gap(0,0,2,14).AddTo(head);
            var title=new StackPanel().AddTo(head);
            Ui.Explanation(item.Name,"SectionTitle","Ink",17).AddTo(title);
            var parts=new[]{string.IsNullOrEmpty(item.Category)?"混合目录":Kind.Display(item.Category),item.Role};
            Ui.Explanation(string.Join("  ·  ",parts.Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct()),"Body","Sub",13).Gap(3).AddTo(title);
            head.AddTo(info);
            var amount=Ui.Text(Info.Bytes(item.Size,2),"PageTitle","Ink",30);
            amount.Help("实际占用 "+item.Size.ToString("N0")+" 字节").Gap(17,3).AddTo(info);
            Ui.PathText(item.Path).Gap(0,10).AddTo(info);
            if(item.Kept || item.Protected)
                Ui.Explanation(item.Kept?"已标记保留。":"受保护或共享项，仅供查看。","Body","Accent",13).Gap(0,9).AddTo(info);
            if(item.Group!=null)
                Ui.Explanation(item.Group+"。内容相同仍可能分别被其他项目依赖，核对引用后再决定是否处理。","Body","Sub",13).Gap(0,9).AddTo(info);
            if(mode=="former")
                Ui.Explanation("目录仍存在，无法据此判断已卸载或可以删除。","Body","Sub",13).Gap(0,9).AddTo(info);
            string reason=string.Join("  ·  ",new[]{item.Title,item.Reason}.Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct());
            if(reason!="")Ui.Explanation(reason,"Hint","Sub",13).Gap(0,9).AddTo(info);
            if(w.Db.Flag("expertView"))Ui.Explanation("本机文件身份 "+item.Key+"  ·  已统计 "+item.Size.ToString("N0")+" 字节").Gap(4).AddTo(info);
            if(item.IsFolder)
                Ui.Btn("查看目录明细",()=>{
                    w.HideDrawer();w.Home.Surface.Browse(new NavFrame{Volume=item.Volume,Path=item.Path,Key=item.Key,
                        Category=mode is "projects" or "pending"?item.Category:"",Bytes=item.Size});
                },"Primary",ToolSymbol.Folder).Gap(9).AddTo(info);
            if(mode!="former")
                Ui.Btn("在文件整理中定位",()=>{
                    w.LocateInFolder(item.Path,item.Volume,item.Key);
                    if(w.Current==PageId.Files)w.Files.ReturnToTool=Open;
                },item.IsFolder || mode=="move"?"Flat":"Primary",ToolSymbol.Locate).Gap(8).AddTo(info);
            if(mode=="move" && MapSelection.FromRow(disk,item.AsRow()) is MapSelection pick)
            {
                Ui.Text("选择目标磁盘","SectionTitle","Ink",16).Gap(19,5).AddTo(info);
                Ui.Explanation("按已测占用估算。确认移动前将重新核对文件、同名冲突、权限和空间。原件回收后仍可能占用源盘。").Gap(0,6).AddTo(info);
                var targets=DriveData.Online(w.Data).Where(d=>VolumeScreen.CanDrop(pick,d)).ToList();
                if(targets.Count==0)Ui.Explanation("需要另一块可写的本机固定 NTFS 磁盘。").Gap(6).AddTo(info);
                foreach(var target in targets)
                {
                    long after=target.Available-item.Size;
                    var label=target.Name+"  "+Desk.Label(target);
                    string balance=after>=0?"预计还剩 "+Info.Bytes(after):"预计不足 "+Info.Bytes(-after);
                    var action=Ui.Btn(label+"   ·   "+balance,()=>_=w.Home.Surface.BeginMapMove(pick,target.Id),"Flat");
                    var end=Ui.Row(Ui.Text(balance,"Body",after>=0?"Sub":"Red",13),Ui.Glyph(ToolSymbol.Next,14,"Dim").Gap(0,0,10));
                    action.Content=Ui.Pair(LibraryUi.Trimmed(label,14,"Ink",true),end);
                    action.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                    action.Gap(6).AddTo(info);
                }
            }
            Ui.Line().Gap(16,7).AddTo(info);
            if(mode=="pending")
                Ui.DetailLink("核对或更正归属",()=>w.EditOwnership(item.Volume,item.Key,item.Path)).AddTo(info);
            if(item.Owner!="" && !string.IsNullOrEmpty(item.Title))
                Ui.DetailLink("查看归属、依赖和关联位置",()=>w.ShowOwnership(item.Owner,item.Title)).AddTo(info);
            Ui.DetailLink("问 AI 这个"+(item.IsFolder?"文件夹":"文件")+"有什么用",
                ()=>w.AskAbout(item.Path,item.IsFolder,item.Logical,item.Category,item.Role,item.Key)).AddTo(info);
            w.ShowPanel("查看项目",info,Ui.Btn("返回分析结果",Open),570);
        }
    }
}
