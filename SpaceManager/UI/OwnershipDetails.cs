using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;

namespace SpaceManager
{
    internal sealed class OwnerOption
    {
        internal string Id,Label,Kind;
        public override string ToString()=>Label;
    }
    public partial class MainWindow
    {
        private int requestPanel;
        internal string ObjectName(string id)
        {
            if(string.IsNullOrWhiteSpace(id))return "未归属";
            if(Privacy.Owner(id))return "已隐藏";
            return Data.Get(id)?.Name??Data.Volumes.SelectMany(x=>x.Breakdown).FirstOrDefault(x=>x.Owner==id)?.Title??"未核实对象";
        }
        private void BrowsePlace(RelatedPlace place)
        {
            HideDrawer();
            if(Current!=PageId.Home)Navigate(PageId.Home);
            var part=Data.Drive(place.Volume)?.Breakdown.FirstOrDefault(x=>x.Owner==place.Owner && x.Kind==place.Category);
            Home.Surface.Browse(new NavFrame {Volume=place.Volume,Owner=place.Owner,Category=place.Category,
                Path=place.Path,Label=place.Title,Mode=place.Path==""?"places":"folder",Bytes=part?.Bytes});
        }
        private static void AddSummary(Panel panel,string text,string value)
        {
            Ui.Pair(Ui.Explanation(text,"Hint","Sub"),Ui.Explanation(value,"Body","Ink",13)).Gap(7).AddTo(panel);
        }
        internal async void ShowOwnership(string id,string label, bool showArtwork = false)
        {
            if(string.IsNullOrEmpty(id) || Privacy.Owner(id))return;
            var host=new StackPanel();
            ShowPanel("归属详情",host,null,514,"owner:"+id);
            await FillOwnership(id,label,host,host,showArtwork);
        }
        private async Task FillOwnership(string id,string label,StackPanel host,StackPanel page,bool showArtwork=false)
        {
            if(!Index.Exists)
            {
                Ui.Explanation("尚未建立文件索引，扫描后可查看归属详情。","Hint").Gap(16).AddTo(host);
                return;
            }
            int ticket=++requestPanel;
            Ui.Explanation("正在核对本机索引…","Hint").Gap(16).AddTo(host);
            try
            {
                var list=await Task.Run(()=>Index.Connections(id));
                if(shuttingDown || ticket!=requestPanel || PaneContent.Content!=page || Privacy.Owner(id))return;
                host.Children.Clear();
                list.RemoveAll(x=>Privacy.Owner(x.Owner,x.Volume) || Privacy.Path(x.Volume,x.Path));
                var owned=list.Where(x=>x.Owner==id).ToArray();
                var associated=list.Where(x=>x.Owner!=id).ToArray();
                var title=owned.FirstOrDefault()?.Title??Data.Get(id)?.Name??label;
                var hero=new StackPanel();
                if(host==page && owned.Any(x=>x.Category is Kind.Game or Kind.App))
                {
                    var fallback=Ui.Glyph(ToolSymbol.Brand,28,"Accent").Gap(0,0,0,12);
                    var bar = new Grid();
                    bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) });
                    bar.ColumnDefinitions.Add(new ColumnDefinition());
                    fallback.AddTo(bar);
                    var name = Ui.Explanation(title, "SectionTitle", "Ink", 19).AddTo(bar);
                    name.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(name, 1);
                    AttachArtwork(bar,id,fallback,42);
                    ArtworkControls(id, bar, () => ShowOwnership(id, title, true)).AddTo(hero).IsExpanded = showArtwork;
                }
                else if(host==page)Ui.Explanation(title,"SectionTitle","Ink",19).AddTo(hero);
                long online=owned.Where(x=>Data.Drive(x.Volume)?.Online==true).Sum(x=>x.Bytes);
                var scope = Ui.Text("在线占用", "Hint", "Sub").Help("已建立索引的在线磁盘合计，关联容量不重复计入。");
                scope.VerticalAlignment = VerticalAlignment.Center;
                if(owned.Length!=0)
                    Ui.Pair(Ui.Text(Info.Bytes(online), "PageTitle", "Ink", 28), scope).Gap(11).AddTo(hero);
                foreach(var byDisk in owned.GroupBy(x=>x.Volume))
                {
                    var v=Data.Drive(byDisk.Key);
                    AddSummary(hero,(v?.Name??"历史磁盘")+(v?.Online==true?"":" · 离线"),Info.Bytes(byDisk.Sum(x=>x.Bytes)));
                }
                if(hero.Children.Count!=0)Ui.Card(hero,16).AddTo(host);
                var links=owned.SelectMany(x=>x.Related.Split('|')).Where(x=>x!="" && x!=id).Distinct(Info.CI).ToArray();
                if(links.Length>0)
                {
                    Ui.Section(owned.Any(x=>x.Category==Kind.Shared)?"涉及对象":"关联软件与项目").AddTo(host);
                    foreach(var name in links)
                    {
                        Ui.Btn(ObjectName(name),()=>ShowOwnership(name,ObjectName(name)),"Link").Gap(3).AddTo(host);
                        if(Data.Get(name) is Installed a)
                        {
                            var evidence=a.Name+"  ·  "+a.Publisher+"  "+a.Version+"\n"+a.Source;
                            Ui.Explanation(evidence,"Hint").Gap(3).AddTo(host);
                        }
                    }
                }
                void Rows(IEnumerable<RelatedPlace> parts,bool related)
                {
                    foreach(var x in parts.OrderByDescending(t=>t.Bytes))
                    {
                        var card=new StackPanel();var volume=Data.Drive(x.Volume);
                        AddSummary(card,(volume?.Name??"历史")+"  ·  "+(related?x.Title+" · ":"")+x.Role,Info.Bytes(x.Bytes));
                        Ui.Explanation(x.Evidence+"  ·  "+x.Files.ToString("N0")+" 个文件","Hint").Gap(6).AddTo(card);
                        if(x.Path!="")Ui.PathText(x.Path).Gap(7).AddTo(card);
                        var b=Ui.Btn(x.Path==""?"查看计量路径":"在分析中查看",()=>BrowsePlace(x),"Link").Gap(7).AddTo(card);
                        b.IsEnabled=volume?.Generation>0;
                        if(x.Category==Kind.Shared)Ui.Explanation("共享空间只计算一次。确认主归属后会从共享项等量转出。","Hint").Gap(3).AddTo(card);
                        Ui.Card(card,12).Gap(8).AddTo(host);
                    }
                }
                if(owned.Length>0){Ui.Section("计入本对象").AddTo(host);Rows(owned,false);}
                if(associated.Length>0){Ui.Section("关联与共享 · 未重复计入").AddTo(host);Rows(associated,true);}
                if(list.Count==0)Ui.Explanation("尚无已计量的文件位置。","Hint").Gap(16).AddTo(host);
            }
            catch(Exception e)
            {
                if(ticket!=requestPanel || PaneContent.Content!=page)return;
                host.Children.Clear();
                Ui.Explanation("无法核对关联。"+Info.ShortError(e),"Hint").AddTo(host);
            }
        }
        private List<OwnerOption> Targets()
        {
            var options=Data.Volumes.SelectMany(v=>v.Breakdown.Where(p=>!Privacy.Hidden(p,v.Id)))
                .Where(p=>!string.IsNullOrEmpty(p.Owner) && p.Kind is Kind.Game or Kind.App or Kind.Project)
                .Select(p=>new OwnerOption{Id=p.Owner,Kind=p.Kind,Label=p.Title}).ToList();
            options.AddRange(Data.Apps.Where(a=>!Privacy.Owner(a.Id)).Select(a=>new OwnerOption{Id=a.Id,Label=a.Name,Kind=AppPurpose.Resolve(a,GetPref(a.Id)).Name}));
            return options.GroupBy(x=>x.Id,Info.CI).Select(g=>g.First()).OrderBy(x=>x.Label,Info.CI).ToList();
        }
        internal async void EditOwnership(string volume,string key,string path)
        {
            var v=Data.Drive(volume);
            if(v==null || key==""){Toast("无法确认对象身份，请刷新。",true);return;}
            var panel=new StackPanel();int ticket=++requestPanel;
            ShowPanel("位置与归属",panel,null,507);
            try
            {
                var detail=await Task.Run(()=>Index.Detail(v,key,path));
                if(shuttingDown || ticket!=requestPanel || PaneContent.Content!=panel)return;
                PresentOwnership(panel,v,detail);
            }
            catch(Exception ex){if(PaneContent.Content==panel)Ui.Explanation(Info.ShortError(ex),"Body","Sub").AddTo(panel);}
        }
        private void PresentOwnership(StackPanel panel,Volume v,IndexedDetail detail)
        {
            string volume=detail.Volume,key=detail.Key,path=detail.Path;
            string heading=Path.GetFileName(path);
            if(string.IsNullOrEmpty(heading))heading=path;
            var caption=Ui.Explanation(heading,"SectionTitle","Ink",17).Gap(0,0,0,10);
            var amount=Ui.Text(Info.Bytes(detail.Bytes),"SectionTitle","Ink",16);
            amount.Help((detail.Directory?"整个目录计入量":"实际占用")+"  "+detail.Bytes.ToString("N0")+" 字节");
            Ui.Pair(caption,amount).AddTo(panel);
            Ui.PathText(path).Gap(4).AddTo(panel);
            if(detail.Directory)
            {
                var facts=new List<string>{"已计量 "+detail.Files.ToString("N0")+" 个文件"};
                if(detail.Skipped>0)facts.Add("受限或跳过 "+detail.Skipped+" 项");
                if(detail.Shared>0)facts.Add("含共享 "+Info.Bytes(detail.Shared));
                Ui.Explanation(string.Join("  ·  ",facts),"Hint").Gap(6).AddTo(panel);
            }
            if(!detail.Directory && (detail.Links>1 || detail.Names.Count>1))
            {
                var locations=new StackPanel();
                foreach(string location in detail.Names.Take(24))Ui.PathText(location).Gap(4).AddTo(locations);
                if(detail.Names.Count>24)Ui.Explanation("仅显示前 24 条路径。","Hint").Gap(5).AddTo(locations);
                Ui.Disclosure("同一文件  ·  已找到 "+detail.Names.Count+" 条路径  ·  系统报告 "+detail.Links+" 个链接",
                    locations).Gap(7,0,-6,-6).AddTo(panel);
            }
            if(detail.Reason!="")
            {
                var current=string.Join("  ·  ",new[]{detail.Title,detail.Role}.Where(value=>!string.IsNullOrWhiteSpace(value)));
                var label=Ui.Explanation(current==""?"归属依据":current,"Body","Ink",14);
                Ui.Disclosure("归属依据",Ui.Explanation(detail.Reason,"Body","Sub",13).Gap(4,6),label)
                    .Gap(5,0,-6,-6).AddTo(panel);
            }
            else Ui.Explanation("这个目录有不同的用途，子项可分别核对。","Hint").Gap(7).AddTo(panel);
            if(detail.Category==Kind.System)
            {
                Ui.Explanation("Windows 系统项目仅供查看，不能在这里更正归属或迁移。").Gap(10).AddTo(panel);
                return;
            }
            var actions=new WrapPanel().AddTo(panel);
            void Link(string label,Action action)
            {
                var button=Ui.Btn(label,action,"Link").Gap(4,0,0,9).AddTo(actions);
                button.MinHeight=28;button.Padding=new Thickness(4,1,4,1);button.FontSize=13;
            }
            if(detail.Owner!="")Link("关联与跨盘占用",()=>ShowOwnership(detail.Owner,detail.Title));
            if(!v.Supported || detail.Path.Length<=3)
            {
                Ui.Explanation("磁盘离线或该位置是卷根，不允许修改归属。","Hint").Gap(12).AddTo(panel);return;
            }
            var last=Db.Reviews(volume).LastOrDefault(x=>x.Key==key);
            if(detail.Directory && detail.Category!=Kind.System && (last==null || last.Disabled))
            {
                var profile=AiSettings.Load(Db);
                Link(profile.IsDeepSeek?"DeepSeek 复核…":"模型复核…",()=>ReviewOne(detail));
            }
            if(last!=null && !last.Disabled)
                Link("撤销上次更正",()=>UndoRule(last));
            if (detail.Directory && detail.Files>0)
                Link("选择部分更正…",()=>SelectRange(detail));
            Ui.Text("更正归属","SectionTitle","Ink",15).Gap(12,5).AddTo(panel);
            if(detail.Directory || detail.Links>1 || detail.Names.Count>1)
                Ui.Explanation(detail.Directory?"含子项，独立安装目录、子项目和已有的更正单独判断。":"此文件的所有硬链接会一并更正。","Hint").AddTo(panel);
            var fields=new DockPanel().Gap(9).AddTo(panel);
            var choices=new ComboBox{ItemsSource=Kind.Main.Select(Kind.Display).ToArray(),MinHeight=33,Width=122}.Gap(0,0,0,8).AddTo(fields);
            AutomationProperties.SetName(choices,"归属分类");
            var associateOnly=new CheckBox{Content="仅关联，不改变原分类",VerticalAlignment=VerticalAlignment.Center};
            string Chosen()=>associateOnly.IsChecked==true?"仅关联":Kind.FromDisplay(choices.SelectedItem as string);
            var targets=new ComboBox{MinHeight=33,IsTextSearchEnabled=true}.AddTo(fields);
            AutomationProperties.SetName(targets,"归属对象");
            var suggested=Path.GetFileName(path);
            var name=Ui.Edit(suggested,"新归属名称").Gap().AddTo(panel);name.MaxLength=90;
            var options=Targets();
            associateOnly.Help("主归属和容量保持不变，目标对象可以查到这份资料。");
            var problem=Ui.Explanation("","Hint","Red",13).Gap(0,8);
            problem.Visibility=Visibility.Collapsed;
            AutomationProperties.SetLiveSetting(problem,AutomationLiveSetting.Assertive);
            name.TextChanged+=(s,e)=>problem.Visibility=Visibility.Collapsed;
            void Warn(Control field,string message)
            {
                problem.Text=message;problem.Visibility=Visibility.Visible;
                field.Focus();field.BringIntoView();
            }
            targets.SelectionChanged+=(s,e)=>
            {
                problem.Visibility=Visibility.Collapsed;
                var option=targets.SelectedItem as OwnerOption;
                name.Visibility=Ui.Show(option?.Id=="");
                targets.Help(option?.Label);
            };
            void ChangeTargets()
            {
                choices.IsEnabled=associateOnly.IsChecked!=true;
                string cat=Chosen();
                var list=options.Where(x=>cat=="仅关联" ? x.Id!=detail.Owner : x.Kind==cat).ToList();
                if(cat!="仅关联")list.Insert(0,new OwnerOption{Id="",Kind=cat,Label=cat==Kind.Project?"设为独立项目 / 拆出子项目":"使用独立名称"});
                targets.ItemsSource=list;
                targets.SelectedIndex=list.Count==0?-1:0;
                choices.Help(cat=="仅关联"?"主归属和容量保持不变，目标对象可以查到这份资料。":
                    cat==Kind.Project?"选已有项目可以合并归属。原文件的位置和名称保持不变。":"更正只改变本机分类，不能解除系统或应用保护。");
            }
            choices.SelectionChanged+=(s,e)=>ChangeTargets();
            associateOnly.OnToggle(value=>ChangeTargets());
            choices.SelectedItem=Kind.Display(Kind.Personal(detail.Category)?detail.Category:Kind.Project);
            var save=Ui.Btn("预览更正",()=>
            {
                if(!(targets.SelectedItem is OwnerOption target)){Warn(targets,targets.Items.Count==0?"暂无其他可关联的对象。":"请选择一个关联对象。");return;}
                string cat=Chosen();
                bool link=cat=="仅关联";
                string title=target.Id!=""?target.Label:Info.Clean(name.Text,90);
                if(title==""){Warn(name,"请填写归属名称。");return;}
                var rule=new ReviewRule{Volume=volume,Key=key,Subtree=detail.Directory,Batch=Guid.NewGuid().ToString("N")};
                if(link)
                {
                    if(last!=null && !last.Disabled)
                    {
                        rule.Kind=last.Kind;rule.Role=last.Role;rule.Title=last.Title;rule.Owner=last.Owner;rule.Association=last.Association;
                    }
                    rule.Association=Ownership.MergeLinks(rule.Association,target.Id);
                }
                else
                {
                    rule.Owner=target.Id==""?"manual:"+Info.Id(volume+"|"+key+"|"+cat):target.Id;
                    rule.Kind=cat;rule.Title=title;rule.Role=cat==Kind.Project?"项目资料":"人工归属";
                }
                string scope=(detail.Directory?"目录范围共 ":"文件计入 ")+Info.Bytes(detail.Bytes)+"，"+detail.Files+" 个已计量文件。"+
                    (detail.Shared>0?"含共享 "+Info.Bytes(detail.Shared)+"。":"")+(detail.Skipped>0?"跳过 "+detail.Skipped+" 项。":"");
                if(!Ui.Confirm(this,link?"确认仅添加关联":"确认更正归属",
                    (link?"关联至 ":"归入 "+Kind.Display(cat)+" / ")+title+"\n\n"+scope+"\n仅更新本机分类，可撤销。不会移动、重命名或删除磁盘文件。","保存"))return;
                _ = ApplyReviews(new[]{(detail,rule)});
            },"Primary");
            var footer=new StackPanel();
            problem.AddTo(footer);
            Ui.Pair(associateOnly,save).AddTo(footer);
            PaneFoot.Child=footer;
            PaneFoot.Visibility=Visibility.Visible;
        }
        internal async Task<bool> ApplyReviews((IndexedDetail Detail,ReviewRule Rule)[] changes)
        {
            if(!Idle() || changes.Length==0)return false;
            await WaitForSilent();
            var before=Data.Copy();var prefs=Prefs.ToDictionary(x=>x.Key,x=>x.Value.Copy(),Info.CI);
            var result=await Run("保存归属并核对占用",(ct,p)=>
            {
                var revisions=new Dictionary<string,long>();
                foreach(var pair in changes)
                {
                    ct.ThrowIfCancellationRequested();
                    var d=pair.Detail;var volume=before.Drive(d.Volume);
                    if(d.Volume!=pair.Rule.Volume || d.Key!=pair.Rule.Key || volume?.Supported!=true ||
                       d.Generation!=volume.Generation || d.Revision!=volume.Revision || !Ntfs.SafeParents(d.Path,out _) ||
                       Ntfs.VolumeAt(d.Path).Id!=volume.Id || Ntfs.TryTag(d.Path)!=d.Key)throw new IOException("对象或索引已变化，请刷新后重新确认。");
                    if(!revisions.ContainsKey(d.Volume))revisions[d.Volume]=Db.RuleRevision(d.Volume);
                }
                Db.SaveReviews(changes.Select(x=>x.Rule));
                var snap=before;
                foreach(string vol in revisions.Keys)
                {
                    var disk=snap.Drive(vol);
                    snap=Index.Update(snap,vol,prefs,ct,p,testRoot:IsTest?disk.IndexRoot:null,metadataOnly:true);
                    PublishIndexed(snap);
                    if(snap.Drive(vol).Measured!=disk.Measured)throw new IOException("计量发生变化，请重新核对。");
                }
                return snap;
            });
            if(result==null)
            {
                ReloadPersisted();
                Toast("更正未全部核实。已记录的更正会在下次核对时应用，可在设置中撤销。",true);
                return false;
            }
            HideDrawer();ShowIndex(result);Toast("已更新归属，磁盘文件保持原样。");return true;
        }
        private void ReloadPersisted()
        {
            if(shuttingDown)return;
            var durable=Db.ReadSnapshot();
            Index.Restore(durable);
            if(!IsTest)durable.RefreshOnline(Ntfs.Drives());
            ShowIndex(durable);
        }
        internal async void UndoRule(ReviewRule last)
        {
            if(!Idle() || !Ui.Confirm(this,"撤销这批分类更正","将恢复之前的归属，保留之后的手动修改。不会改动文件。","撤销"))return;
            await WaitForSilent();
            var before=Data.Copy();var prefs=Prefs.ToDictionary(x=>x.Key,x=>x.Value.Copy(),Info.CI);
            var result=await Run("撤销更正",(ct,p)=>
            {
                var changed=Db.UndoReviews(last.Batch);
                var snap=before;
                foreach(string vol in changed.Select(x=>x.Volume).Distinct())
                {
                    var v=snap.Drive(vol);
                    if(v?.Supported!=true || v.Generation==0)continue;
                    snap=Index.Update(snap,vol,prefs,ct,p,testRoot:IsTest?v.IndexRoot:null,metadataOnly:true);
                    PublishIndexed(snap);
                }
                return snap;
            });
            if(result==null){ReloadPersisted();return;}
            HideDrawer();ShowIndex(result);Toast("已撤销仍有效的更正，离线位置将在下次核对时更新。");
        }
        internal void ReviewHistory()=>ShowReviews(Db.Reviews());
        private void ShowReviews(IEnumerable<ReviewRule> rules)
        {
            var body=new StackPanel();
            var entries=rules.GroupBy(x=>(x.Volume,x.Key)).Select(x=>x.Last()).Where(x=>!x.Disabled && x.Batch!="")
                .GroupBy(x=>x.Batch).OrderByDescending(g=>g.Max(x=>x.Seq)).ToList();
            if(entries.Count==0)
            {
                var empty=EmptyArt.Message(EmptySubject.History,"暂无可撤销的更正","已撤销的记录不在这里显示。");
                ShowPanel("归属更正",empty.Gap(30,35),width:440,key:"sheet:reviews");
                return;
            }
            foreach(var group in entries)
            {
                var first=group.First();
                var titles=group.Select(item=>string.IsNullOrWhiteSpace(item.Title)?"关联记录":item.Title)
                    .Distinct(Info.CI).ToArray();
                string name=titles.Length>1?titles[0]+" 等 "+titles.Length+" 个归属":titles[0];
                int count=group.Count();
                string source=string.IsNullOrWhiteSpace(first.Origin)?"更正":first.Origin;
                string time=Info.Time(new DateTime(first.Changed,DateTimeKind.Utc));
                string meta=source+"  ·  "+count+" 项  ·  "+time;
                var summary=new StackPanel();
                Ui.Explanation(name,"Body","Ink",14.5).AddTo(summary).FontWeight=FontWeights.SemiBold;
                Ui.Explanation(meta,"Hint","Sub",12.5).Gap(3).AddTo(summary);
                var undo=Ui.Btn("撤销",()=>UndoRule(first),"Link");
                undo.Help("撤销此批仍有效的 "+count+" 项。保留之后单独修改的归属，不改动磁盘文件。");
                AutomationProperties.SetName(undo,"撤销 "+name+"，"+meta);
                undo.VerticalAlignment=VerticalAlignment.Center;
                if(body.Children.Count>0)Ui.Line().Gap(0).AddTo(body);
                Ui.Pair(summary.Gap(0,0,0,10),undo).Gap(10,10).AddTo(body);
            }
            ShowPanel("已保存的归属更正",body,width:522);
        }
    }
}
