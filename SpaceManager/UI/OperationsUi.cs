using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SpaceManager
{
    public partial class MainWindow
    {
        private Transfers NewEngine() => new Transfers(Db, new FilePolicy(Data, Db.DirectoryPath));
        internal static Conflict? SelectedConflict(string result)=>result switch
        {
            "rename"=>Conflict.Both,"skip"=>Conflict.Skip,"folders"=>Conflict.Folders,_=>(Conflict?)null
        };
        internal async void PlanFiles(string[] paths, WorkType type, string target = "", Conflict choice = Conflict.Skip,
            IReadOnlyList<CatalogEntry> identities=null)
        {
            if (type==WorkType.Cache || !Idle() || paths.Length == 0)
                return;
            HideDrawer();
            var engine = NewEngine();
            string parentId=null;
            while (true)
            {
                var plan = await Run("准备操作清单", (ct, p) =>{
                    var prepared=engine.Prepare(paths,type,target,choice,ct,p);
                    RequireSelection(prepared,identities,parentId);
                    return prepared;
                });
                if (plan == null || shuttingDown || closeAfter)
                    return;
                var next = Preview(plan);
                if(next=="copy" && type==WorkType.Move)
                {
                    type=WorkType.Copy;parentId=plan.DestinationKey;continue;
                }
                if (SelectedConflict(next) is Conflict selected)
                {
                    parentId=plan.DestinationKey;
                    choice=selected;
                    continue;
                }
                if (next == "ok")
                    await ExecutePlan(engine, plan);
                return;
            }
        }
        private void NameRecord(WorkPlan job)
        {
            var content=new StackPanel();
            Ui.Pair(Ui.Text(job.Action,"PageTitle","Ink",22),Ui.Badge(job.Status)).AddTo(content);
            Ui.Explanation(job.When+"    "+job.Note).Gap(6).AddTo(content);
            var item=job.Items.FirstOrDefault();
            if(item!=null)
            {
                if(job.Type==WorkType.Rename){Ui.Section("原始位置").AddTo(content);Ui.PathText(item.Source).AddTo(content);}
                Ui.Section("目标位置").AddTo(content);Ui.PathText(item.Target).AddTo(content);
                Ui.Btn("查看所在目录",()=>Try(()=>
                {
                    if(!Ntfs.SafeParents(job.Destination,out _)||Ntfs.TryTag(job.Destination)!=job.DestinationKey)
                        throw new IOException("原目录已改变。");
                    OpenFiles(job.Destination,true,job.DestinationVolume,parentKey:job.DestinationKey);
                }),"Link").Gap(10).AddTo(content);
            }
            if(!job.Finished || job.State=="需核对")
                Ui.Btn("已核对当前位置",()=>{Db.MarkReviewed(job.Id);HideDrawer();Reload();}).Gap(8).AddTo(content);
            ShowPanel("操作详情",content,Ui.Btn("完成",HideDrawer,"Primary"),514,"job:"+job.Id);
        }
        private string Preview(WorkPlan plan)
        {
            string decision = "cancel";
            var w = BuildPreview(plan, value => decision = value);
            w.ShowDialog();
            return decision;
        }
        internal Window BuildPreview(WorkPlan plan, Action<string> choose)
        {
            bool moving = plan.Type is WorkType.Move or WorkType.Copy;
            bool single = plan.Items.Count == 1 && !(plan.Items[0].Folder && plan.Items[0].Files.Count > 1);
            var w = new Window
            {
                Title = plan.Action + "预览",
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.CanResize,
                ShowInTaskbar = false,
                Width = Math.Min(single ? 676 : 855, ActualWidth - 32),
                Height = Math.Min(single ? 445 : plan.Items.Count == 1 ? 600 : 735, ActualHeight - 12),
                MinWidth = Math.Min(598, Math.Max(448, ActualWidth - 32)),
                MinHeight = Math.Min(445, Math.Max(398, ActualHeight - 12))
            };
            w.SetResourceReference(Control.BackgroundProperty, "DialogSurface");
            w.SetResourceReference(Control.ForegroundProperty, "Ink");
            if (IsTest)
            {
                w.WindowStartupLocation = WindowStartupLocation.Manual;
                w.ShowActivated = false;
                w.Left = Left;
                w.Top = Top;
            }
            var root = new Grid();
            foreach (var n in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
                root.RowDefinitions.Add(new RowDefinition { Height = n });
            var header = new StackPanel().AddTo(root);
            var caption = Ui.Text(w.Title, "SectionTitle", "Ink", 19).Gap(0, 0, 0, 16);
            var count = plan.JobCount == 0 ? "没有可以处理的项目" : plan.Summary;
            var summary = LibraryUi.Trimmed(count, 13, "Sub").Gap(0, 0, 0, 12);
            var bar = new DockPanel();
            caption.AddTo(bar);
            var close = Ui.DialogClose(w).AddTo(bar);
            DockPanel.SetDock(close, Dock.Right);
            if (plan.Skips > 0)
            {
                var skips = Ui.Badge("跳过 " + plan.Skips + " 项", "Ochre", "Pale").Gap(0,0,0,10).AddTo(bar);
                DockPanel.SetDock(skips, Dock.Right);
            }
            summary.AddTo(bar);
            bar.Gap(0, 5).AddTo(header);
            if (moving)
            {
                var target=FileNameView.Heading(plan.Destination,13.5);
                System.Windows.Automation.AutomationProperties.SetName(target,"目标文件夹 "+plan.Destination);
                var destination=new DockPanel().Gap(1,5).AddTo(header);
                Ui.Text("目标文件夹","Hint","Sub",13).Gap(0,0,0,11).AddTo(destination);
                target.AddTo(destination);
                var totals=new StackPanel();
                foreach(var volume in plan.Forecast)
                {
                    var role=volume.Source && volume.Target?"源盘与目标盘":volume.Target?"目标盘":"源盘";
                    var delta=volume.CopyBytes>0?"预计新增 "+Info.Bytes(volume.CopyBytes,2):
                        volume.Recycle>0?"回收仍可能占用 "+Info.Bytes(volume.Recycle,2):"不新增副本";
                    var space=Ui.Pair(LibraryUi.Trimmed(volume.Name+"  "+role+"    ·    "+delta,12.6,"Sub"),
                        LibraryUi.Trimmed("可用 "+Info.Bytes(volume.Before,2)+"  →  约余 "+Info.Bytes(volume.After,2),12.6,"Ink",true));
                    space.ToolTip=volume.Target?"峰值空间要求 "+Info.Bytes(volume.Peak,2)+"，含复制元数据余量。":
                        "跨盘原件最终进入系统回收站。这里按未释放估算。";
                    space.AddTo(totals);
                }
                var list=LibraryUi.Scroll(totals);
                void Limit() => list.MaxHeight=w.ActualHeight>=580?98:49;
                Limit();
                w.SizeChanged+=(s,e)=>{if(e.HeightChanged)Limit();};
                list.Gap(0,5).AddTo(header);
                var conflict=new ComboBox{MinWidth=188,MinHeight=32,ItemsSource=new[]{"遇到重名时跳过","自动改名，保留两份","保留来源子目录"},
                    SelectedIndex=(int)plan.Conflict};
                System.Windows.Automation.AutomationProperties.SetName(conflict,"同名处理");
                conflict.IsEnabled=string.IsNullOrEmpty(plan.ReturnOf);
                conflict.SelectionChanged+=(s,e)=>{
                    if(conflict.SelectedIndex<0 || conflict.SelectedIndex==(int)plan.Conflict)return;
                    choose(conflict.SelectedIndex switch{1=>"rename",2=>"folders",_=>"skip"});
                    w.DialogResult=false;
                };
                string reserve=plan.JobCount==0?"同名处理":plan.Required==0 && plan.Type==WorkType.Move?"同盘移动，不复制内容":"目标峰值预留 "+Info.Bytes(plan.Required,2);
                Ui.Pair(LibraryUi.Trimmed(reserve,13,"Ink"),conflict).Gap(1,8).AddTo(header);
            }
            else
            {
                Ui.Text("原件在回收站中仍会占用空间。逐项建立校验副本，最多临时需要约 " + Info.Bytes(plan.Required) + "。", "Body", "Sub", 13).Gap(3, 11).AddTo(header);
            }
            var view = Ui.Card(new PlanList(plan), 5);
            Grid.SetRow(view, 1);
            view.AddTo(root);
            var foot = new StackPanel();
            Grid.SetRow(foot, 2);
            foot.AddTo(root);
            if (plan.JobCount > 0)
            {
                string safety=plan.Type==WorkType.Copy
                    ? "复制后校验，保留原件，不覆盖已有文件。副本继承目标目录权限。"
                    : moving
                        ? (plan.Items.Any(i=>i.Included && i.LocalMove)?"同盘只改变位置，不经回收站。":"")+
                          (plan.Items.Any(i=>i.Included && !i.LocalMove)?"跨盘先复制校验，再将原件放入源盘回收站。副本继承目标目录权限。":"")+
                          "原路径引用可能失效。"
                        : "请核对目录内容。变化、锁定或无法回收的项目会跳过，不会改为永久删除。";
                var warning=Ui.Explanation(safety, "Body", "Ochre", 13).Gap(8, 7).AddTo(foot);
                warning.LineHeight=20;
            }
            else foot.Margin=new Thickness(0,9,0,0);
            var cancel = Ui.Btn("取消", () => w.DialogResult = false, "Quiet");
            cancel.IsCancel = true;
            var accept = Ui.Btn(plan.Type==WorkType.Copy?"确认复制":moving ? "确认移动" : "确认移入回收站", () => { choose("ok"); w.DialogResult = true; }, moving ? "Primary" : "WarnButton");
            accept.IsEnabled = plan.JobCount > 0;
            var choices=Ui.Row(cancel,accept.Gap(0,0,10));
            if(plan.Type==WorkType.Move && plan.Items.Any(i=>i.ReviewOnly))
                choices.Children.Insert(0,Ui.Btn("改为预览复制",()=>{choose("copy");w.DialogResult=false;},"Link").Gap(0,0,0,10));
            var note = plan.JobCount == 0 ? "保留全部原件" : "仅处理待确认的 " + plan.JobCount + " 项";
            var noteLabel=LibraryUi.Trimmed(note,13,"Sub");
            noteLabel.ToolTip=note;
            if (w.MinWidth<530 && choices.Children.Count>2)
            {
                noteLabel.AddTo(foot);
                choices.HorizontalAlignment=HorizontalAlignment.Right;
                choices.AddTo(foot);
            }
            else Ui.Pair(noteLabel, choices).AddTo(foot);
            var frame=Ui.DialogFrame(w,true);
            frame.Padding=new Thickness(19,10,19,14);
            frame.Child=root;
            w.Content=frame;
            System.Windows.Input.FocusManager.SetFocusedElement(w,cancel);
            w.ContentRendered += (s, e) => {if(w.IsActive)cancel.Focus();};
            return w;
        }
        internal async System.Threading.Tasks.Task ExecutePlan(Transfers engine, WorkPlan plan, bool showDetails=true)
        {
            var done = await Run(plan.Action, (ct, p) => engine.Execute(plan, ct, p), true);
            if (shuttingDown || closeAfter)
                return;
            if (done == null)
            {
                Reload();
                return;
            }
            long version=done.Updated;
            Prefs = Db.Preferences();
            if(Db.HasUnknownPreferenceOwner)
            {
                History.PauseForUnknownOwner();
                PublishHistory();
            }
            else History.Bind(Data,Prefs);
            if (views.TryGetValue(PageId.Files, out var files))
                ((FilesView)files).Reload();
            if (Current is PageId.Jobs or PageId.Collections)
                Reload();
            if(showDetails)JobDetail(done);
            await RefreshVolumes(showDetails);
            if (done.Items.Any(x => x.Submitted || x.Recycled))
            {
                var paths = done.Items.Where(x=>x.Submitted || x.Recycled)
                    .SelectMany(x=>new[]{x.Source,x.Target}).Where(Ntfs.IsDrivePath).Distinct(Info.CI).ToArray();
                bool linked=Data.Apps.Any(a=>a.Roots.Any(r=>paths.Any(p=>Ntfs.Inside(p,r.Path) || Ntfs.Inside(r.Path,p))));
                if(linked && done.Type!=WorkType.Cache)await Scan(false,true);
                var notes = new List<string>();
                foreach(var group in paths.GroupBy(Ntfs.Root,Info.CI))
                {
                    var disk=Data.Volumes.FirstOrDefault(v=>v.Supported && Info.CI.Equals(v.Root,group.Key));
                    if (disk?.Generation > 0)
                    {
                        long prior = disk.Revision;
                        await RefreshDisk(disk, group.ToArray(), RefreshOrigin.Operation);
                        if (shuttingDown || closeAfter) return;
                        var now = Data.Drive(disk.Id);
                        notes.Add(disk.Name + (now == null || now.Revision <= prior || CheckFailures.ContainsKey(disk.Id)
                            ? " 操作已记录，索引待复查" : " 已复核操作位置"));
                    }
                    else notes.Add(group.Key.TrimEnd('\\')+" 暂无在线索引，文件操作结果已保留");
                }
                string note=string.Join("  ·  ", notes);
                if(shuttingDown || closeAfter || !Db.TrySetIndexNote(done.Id,version,note))return;
                done.IndexNote=note;
                if(Current==PageId.Collections)Reload();
                if (panelKey == "job:" + done.Id && currentIndexNote != null)
                {
                    currentIndexNote.Text = done.IndexNote;
                    currentIndexNote.Visibility = Visibility.Visible;
                }
            }
        }
        private async void RestoreGroup(WorkPlan shown)
        {
            if(!Idle() || !Transfers.CanRestore(shown))return;
            var current=Db.Job(shown.Id);
            if(!Transfers.CanRestore(current))return;
            var eligible=current.Items.Where(x=>x.Recycled && !x.Restored && !string.IsNullOrEmpty(x.RecycleToken) &&
                (x.Stage=="" || x.Returning)).ToArray();
            string preview=string.Join("\n",eligible.Take(4).Select(x=>x.Source));
            if(!Ui.Confirm(this,"恢复这组已回收项","尝试恢复 "+eligible.Length+" 个项目到原位置。已有同名内容、产品运行、位置或文件身份变化时停止。\n\n"+
                preview+(eligible.Length>4?"\n其余项目见原操作清单。":""),"确认恢复"))return;
            HideDrawer();
            if(IsTest)return;
            var engine=NewEngine();
            var done=await Run("恢复缓存组",(ct,progress)=>engine.RestoreCached(current.Id,ct,progress),true);
            if(done==null || shuttingDown || closeAfter)return;
            foreach(var group in done.Items.Where(t=>t.Restored).GroupBy(t=>t.SourceVolume))
            {
                var disk=Data.Drive(group.Key);
                if(disk?.Supported==true && disk.Generation>0)
                    await RefreshDisk(disk,group.Select(x=>x.Source).ToArray(),RefreshOrigin.Operation);
            }
            await RefreshVolumes(true);
            if(!shuttingDown){Reload();JobDetail(done);}
        }

        private async void Retry(WorkPlan old)
        {
            if (!Idle())
                return;
            HideDrawer();
            var engine = NewEngine();
            var plan = await Run("复核上次任务", (ct, p) => engine.ReviewRetry(old, ct, p));
            if (plan == null || shuttingDown || closeAfter)
                return;
            if (old.Type == WorkType.Move && plan.Type == WorkType.Recycle &&
                !Ui.Confirm(this, "目标已有完整副本", "已重新核对目标内容。接下来只会预览原件的回收范围。你仍可选择保留两份。", "查看回收预览"))
                return;
            string answer = Preview(plan);
            if (answer == "ok")
                await ExecutePlan(engine, plan);
            if(answer=="copy" && plan.Type==WorkType.Move)
                PlanFiles(plan.Items.Select(i=>i.Source).ToArray(),WorkType.Copy,plan.Destination);
            if (SelectedConflict(answer) is Conflict selected)
                PlanFiles(plan.Items.Where(i=>i.Included).Select(i=>i.Source).ToArray(),plan.Type,plan.Destination,selected);
        }
        private TextBlock currentIndexNote;
        internal void JobDetail(WorkPlan job)
        {
            if (job == null)
                return;
            if(job.Type==WorkType.Platform){PlatformDetail(job);return;}
            if(job.Type is WorkType.NewFolder or WorkType.Rename){NameRecord(job);return;}
            var content = new StackPanel();
            bool done = job.Status == "已完成" || job.Status == "已恢复" || job.Status == "已核对";
            Ui.Pair(Ui.Text(job.Action, "PageTitle", "Ink", 21),
                Ui.Text(job.Status, "SectionTitle", done ? "Green" : "Ochre", 14)).AddTo(content);
            Ui.Explanation(job.When + "  ·  " + job.Summary, "Body", "Dim", 13).Gap(4).AddTo(content);
            if (!job.Finished || !string.IsNullOrWhiteSpace(job.Note))
                Ui.Explanation(!job.Finished ? "上次任务中断，未自动重试。请检查源、目标和暂存位置。" : job.Note,
                    "Body", done ? "Sub" : "Ochre", 13.5).Gap(8).AddTo(content);
            if (job.Type is WorkType.Move or WorkType.Copy)
            {
                var impact = new StackPanel();
                var readings = new StackPanel();
                foreach (var volume in job.Readings ?? new List<VolumeReading>())
                {
                    string name = volume.Name + "  " + (volume.Id == job.DestinationVolume
                        ? (job.Items.Any(x => x.SourceVolume == volume.Id) ? "源盘和目标盘" : "目标盘") : "源盘");
                    Ui.Fact(name + "可用空间变化", volume.Delta.HasValue ? Info.Signed(volume.Delta.Value) : "未取得读数")
                        .Gap(impact.Children.Count == 0 ? 0 : 6).AddTo(impact);
                    Ui.Fact(volume.Name, Info.Bytes(volume.Before, 2) + "  →  " + Info.Bytes(volume.After, 2)).Gap(4).AddTo(readings);
                }
                if (impact.Children.Count == 0)
                    Ui.Fact("可用空间变化", "未取得读数").AddTo(impact);
                if (job.Type == WorkType.Copy)
                    Ui.Explanation("已提交 " + job.Items.Count(x => x.Submitted) + " 项，原件保留。").Gap(7).AddTo(readings);
                else
                {
                    if (job.Items.Any(x => x.Relocated))
                        Ui.Explanation("同盘移动 " + job.Items.Count(x => x.Relocated) + " 项。").Gap(7).AddTo(readings);
                    if (job.Items.Any(x => !x.LocalMove && x.Included))
                        Ui.Explanation("回收站保留 " + Info.Bytes(job.SentAllocated) + "，源盘可用量可能没有增加。", "Body", "Sub", 13).Gap(7).AddTo(impact);
                }
                Ui.Explanation("可用空间变化取操作前后的实测差额，其他程序的读写也会影响结果。").Gap(5).AddTo(readings);
                Ui.Disclosure("操作前后读数", readings).Gap(5).AddTo(impact);
                Ui.Card(impact, 12).Gap(12, 2).AddTo(content);
            }
            else
            {
                var impact = new StackPanel();
                Ui.Fact("已回收", Info.Bytes(job.Type == WorkType.Cache ? job.SentAllocated : job.Sent)).AddTo(impact);
                Ui.Fact("源卷可用空间净变化", job.FreeChange.HasValue ? Info.Signed(job.FreeChange.Value) : "未知").Gap(6).AddTo(impact);
                Ui.Explanation("回收站仍会占用源盘。净变化也受其他程序的读写影响。", "Body", "Sub", 12.5).Gap(8).AddTo(impact);
                Ui.Card(impact, 12).Gap(12, 2).AddTo(content);
            }
            currentIndexNote = Ui.Explanation(job.IndexNote, "Hint", "Sub", 12.5).Gap(5).AddTo(content);
            currentIndexNote.Visibility=Ui.Show(!string.IsNullOrWhiteSpace(job.IndexNote));
            if(job.Type==WorkType.Cache)
            {
                Ui.Explanation("规则 "+job.RuleId+"  ·  修订 "+(string.IsNullOrEmpty(job.RuleVersion)?"旧版":job.RuleVersion)+
                    "  ·  历史回收量采用清单中的分配字节。").Gap(5).AddTo(content);
                foreach(var d in job.Readings??new List<VolumeReading>())
                    Ui.Explanation(d.Name+"  "+LocalTime(d.Began)+" → "+LocalTime(d.Ended)+"\n可用空间 "+Info.Bytes(d.Before,2)+" → "+
                        Info.Bytes(d.After,2)+"   净变化 "+(d.Delta.HasValue?Info.Signed(d.Delta.Value):"未核实")).Gap(6).AddTo(content);
                if(job.Items.Any(x=>x.Restored))Ui.Explanation("已恢复 "+job.Items.Count(x=>x.Restored)+" 项，原回收时点的读数保留在上方。").Gap(5).AddTo(content);
            }
            if(job.Type==WorkType.Move && job.Items.Any(Transfers.NeedsMappingReview))
            {
                Ui.Explanation("有已提交或意外中断的位置。核实身份和内容后可以补记结果，不会重新移动文件。").Gap(12).AddTo(content);
                Ui.Btn("核对并补记位置",async ()=>{
                    if(!Idle())return;
                    HideDrawer();
                    var fixedJob=await Run("核对原位置与目标",(ct,p)=>NewEngine().RepairLocalResult(job.Id,ct));
                    if(fixedJob==null || shuttingDown)return;
                    if(Current==PageId.Jobs)Reload();
                    JobDetail(fixedJob);
                },"Link").Gap(5).AddTo(content);
            }
            if(job.Type==WorkType.Move && job.Items.Any(i=>Transfers.CanReturn(job,i)))
            {
                Ui.Btn("从已核实目标复制回原位置…",()=>ReturnOptions(job),"Flat").Gap(14,2).AddTo(content);
                Ui.Explanation("一次选一项。当前副本保留，原位置被占用或内容改变时停止。").Gap(4).AddTo(content);
            }
            var hasReview = job.Items.Any(i => !string.IsNullOrWhiteSpace(i.Review));
            Ui.Pair(Ui.Section(hasReview ? "只读复核结果" : "逐项结果"), Ui.Btn("核对现有副本", async () =>
            {
                if (!Idle())
                    return;
                HideDrawer();
                var checkedJob = await Run("核对现有副本", (ct, progress) => Transfers.InspectRecord(Db.Job(job.Id), ct, progress));
                if (checkedJob != null && !shuttingDown && !closeAfter)
                    JobDetail(checkedJob);
            }, "Link").Gap(13)).AddTo(content);
            if (hasReview)
                Ui.Text("本次只读核对没有移动或清除文件。内容已修改的副本不会自动处理。", "Body", "Green", 13).Gap(0, 8).AddTo(content);
            var list = new PlanList(job, true);
            Ui.FitListHeight(this, list, 388, 190, 395);
            Ui.Card(list, 4).AddTo(content);
            if (!string.IsNullOrWhiteSpace(job.Destination))
            {
                var open = Ui.Btn("打开目标目录", () => Try(() =>
                {
                    if (Ntfs.VolumeAt(job.Destination).Id != job.DestinationVolume) throw new IOException("目标磁盘已更换或离线");
                    Shell.ShowLocation(job.Destination);
                }), "Link");
                Ui.Pair(Ui.Text("目标目录", "SectionTitle"), open).Gap(12).AddTo(content);
                Ui.PathText(job.Destination).Gap(2).AddTo(content);
            }
            if (job.Items.Any(i => i.Stage != ""))
            {
                Ui.Section("需要核对的临时位置").AddTo(content);
                foreach (var i in job.Items.Where(t => t.Stage != "").Take(20))
                {
                    Ui.PathText(i.Stage).Gap(5).AddTo(content);
                    Ui.Btn("打开临时位置", () => Try(() => Shell.ShowLocation(i.Stage)), "Link").AddTo(content);
                }
                Ui.Text("不确定副本是否完整时，请先保留。重启后可从操作记录继续核对。", "Body", "#87551C").Gap(7).AddTo(content);
            }
            if (!job.Finished || job.State == "需核对")
            {
                Ui.Btn("已人工核对，保留现状", () =>
                {
                    if (!Idle() || !Ui.Confirm(this, "标记为已核对", "请先查看源和副本。此操作只更新任务标记，不删除、覆盖或移动任何文件。", "已核对"))
                        return;
                    Db.MarkReviewed(job.Id);
                    HideDrawer();
                    Reload();
                }, "Link").Gap(12).AddTo(content);
            }
            if (job.Finished && job.Items.All(i => i.Stage == "") && (job.State == "已核对" || job.Items.All(i => i.Recycled || i.Relocated || i.Step == ItemStep.Skipped || job.Type==WorkType.Copy && i.Step==ItemStep.Complete)))
            {
                var forget = Ui.Btn("移除这条记录", () =>
                {
                    if (!Ui.Confirm(this, "移除操作记录", "仅移除这条本机任务记录，不影响文件和回收站。", "移除", true))
                        return;
                    Db.ForgetJob(job.Id);
                    HideDrawer();
                    Reload();
                }, "Quiet").Gap(16).AddTo(content);
                forget.HorizontalAlignment = HorizontalAlignment.Left;
                forget.SetResourceReference(Control.ForegroundProperty, "Red");
                forget.Help("仅移除本机操作记录，文件和回收站保持原样");
            }
            var foot = Ui.Row(Ui.Btn("打开系统回收站", () => Try(Shell.OpenBin)));
            if(Transfers.CanRestore(job))Ui.Btn("恢复已回收项…",()=>RestoreGroup(job),"Flat").Gap(0,0,8).AddTo(foot);
            if (job.Type is WorkType.Move or WorkType.Recycle && job.Items.Any(t => !t.Recycled && !t.Relocated && t.Included && !(t.LocalMove && t.Submitted)))
                Ui.Btn("复核后重试", () => Retry(job), "Primary").Gap(0, 0, 8).AddTo(foot);
            else
                Ui.Btn("完成", HideDrawer, "Primary").Gap(0, 0, 8).AddTo(foot);
            ShowPanel("操作详情", content, foot, 580, "job:"+job.Id);
        }
    }

    internal sealed class ManifestList : ListBox
    {
        internal ManifestList(IEnumerable<ManifestFile> files)
        {
            SetResourceReference(StyleProperty, typeof(ListBox));
            MaxHeight = 185;
            ItemsSource = files.Skip(1).ToList();
            ScrollViewer.SetHorizontalScrollBarVisibility(this, ScrollBarVisibility.Disabled);
            System.Windows.Automation.AutomationProperties.SetName(this, "目录内的项目");
        }
        protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
        {
            base.OnPreviewMouseWheel(e);
            if (e.Handled || e.Delta == 0) return;
            var inner = Ui.FindChild<ScrollViewer>(this);
            if (inner == null) return;
            bool down = e.Delta < 0;
            bool CanScroll(ScrollViewer view) => down
                ? view.VerticalOffset < view.ScrollableHeight - .5
                : view.VerticalOffset > .5;
            if (CanScroll(inner)) return;
            var outer = Ui.Parent<ScrollViewer>(VisualTreeHelper.GetParent(this));
            if (outer == null || !CanScroll(outer)) return;
            var wheel = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = Mouse.MouseWheelEvent };
            outer.RaiseEvent(wheel);
            e.Handled = wheel.Handled;
        }
        protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
        {
            base.PrepareContainerForItemOverride(element, item);
            if (element is not ListBoxItem row || item is not ManifestFile entry) return;
            var name = Ui.Explanation(entry.Relative, "Body", "Ink", 13).Gap(0, 0, 0, 10);
            name.LineHeight = 20;
            string label = entry.Folder ? "目录" : Info.Bytes(entry.Size);
            var amount = Ui.Text(label, "Hint", "Sub", 12.5);
            amount.VerticalAlignment = VerticalAlignment.Top;
            row.Content = Ui.Pair(name, amount).Gap(3, 3, 4, 8);
            System.Windows.Automation.AutomationProperties.SetName(row, entry.Relative + "，" + label);
        }
    }

    internal sealed class PlanList : ListBox
    {
        private readonly bool finished;
        internal PlanList(WorkPlan record, bool finished = false)
        {
            this.finished = finished;
            // 派生列表显式采用应用样式，避免深色主题使用系统白底。
            SetResourceReference(StyleProperty, typeof(ListBox));
            ItemsSource = record.Items;
            ScrollViewer.SetHorizontalScrollBarVisibility(this, ScrollBarVisibility.Disabled);
            ScrollViewer.SetCanContentScroll(this, true);
            VirtualizingPanel.SetIsVirtualizing(this, true);
            VirtualizingPanel.SetScrollUnit(this, ScrollUnit.Pixel);
            System.Windows.Automation.AutomationProperties.SetName(this, "操作项目明细");
        }
        protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
        {
            base.PrepareContainerForItemOverride(element, item);
            if (element is not ListBoxItem container || item is not PlanItem i)
                return;
            var p = new StackPanel();
            bool ready = i.Step == ItemStep.Complete || i.Step == ItemStep.Ready;
            var title = FileNameView.Heading(i.Name).Gap(0, 0, 0, 12);
            var status = Ui.Row();
            if (i.Included)
                Ui.Text((i.Folder ? i.Count.ToString("N0")+" 个文件  ·  " : "")+Info.Bytes(i.Length), "Hint", "Sub", 12.5).Gap(0,0,0,12).AddTo(status);
            Ui.Text(i.StateText, "SectionTitle", ready ? "Green" : "Ochre", 13).AddTo(status);
            Ui.Pair(title, status).AddTo(p);
            System.Windows.Automation.AutomationProperties.SetName(container, i.Name + "，" + i.StateText);
            void Location(string key,string value)
            {
                var line=new DockPanel().Gap(3).AddTo(p);
                var label=Ui.Text(key,"Hint","Dim",12.5).Gap(0,0,0,9).AddTo(line);
                label.VerticalAlignment=VerticalAlignment.Top;
                var path=Ui.PathText(value).AddTo(line);
                System.Windows.Automation.AutomationProperties.SetName(path,key+"路径");
            }
            Location("来源",i.Source);
            if (!string.IsNullOrEmpty(i.Target)) Location("目标",i.Target);
            if (i.LocalMove)Ui.Explanation("同盘移动 · 保留文件身份","Hint","Sub",12.5).Gap(4).AddTo(p);
            if (!string.IsNullOrEmpty(i.Impact))Ui.Explanation(i.Impact,"Body","Sub",12.5).Gap(4).AddTo(p);
            if (!string.IsNullOrEmpty(i.RestoreNote))Ui.Explanation(i.RestoreNote,"Body","Sub",13).Gap(4).AddTo(p);
            if (i.Note != "")
                Ui.Explanation(i.Note, "Body", i.Step == ItemStep.Complete ? "Green" : "Ochre", 13).Gap(4).AddTo(p);
            if (finished && !string.IsNullOrWhiteSpace(i.Review))
                Ui.Card(Ui.Text(i.Review, "Body", "Sub", 13), 9, "#EFF6F5").Gap(6).AddTo(p);
            if (i.Folder && i.Files.Count > 1)
            {
                var expander = Ui.Disclosure("核对目录清单（" + (i.Files.Count - 1).ToString("N0", Info.Display) + " 项）", null);
                expander.Expanded += (s, e) =>
                {
                    if (expander.Content != null)
                        return;
                    expander.Content = new ManifestList(i.Files);
                };
                expander.Gap(7).AddTo(p);
            }
            container.Content = new Border { Child = p, Padding = new Thickness(11, 8, 11, 11), BorderBrush = Ui.Color("Edge"), BorderThickness = new Thickness(0, 0, 0, Items.Count > 1 ? 1 : 0) };
        }
    }
}
