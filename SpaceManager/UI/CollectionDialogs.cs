using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SpaceManager
{
    public partial class MainWindow
    {
        private CancellationTokenSource picker;
        internal void NameShelf(CollectionInfo original,Action<string> created)
        {
            var body=new StackPanel();
            var input=Ui.Edit(original?.Name??"","合集名称");
            input.MaxLength=80;
            Ui.Text("合集名称","SectionTitle","Ink",15).AddTo(body);
            input.Gap(8,7).AddTo(body);
            input.Help("合集名称，最多 80 个字符");
            var error=Ui.Explanation("","Hint","Red").AddTo(body);
            error.Visibility=Visibility.Collapsed;
            AutomationProperties.SetLiveSetting(error,AutomationLiveSetting.Assertive);
            input.TextChanged+=(s,e)=>error.Visibility=Visibility.Collapsed;
            void Save()
            {
                try
                {
                    string id=Db.NameCollection(input.Text,original?.Id);
                    HideDrawer();created(id);
                }
                catch(Exception ex){error.Text=Info.ShortError(ex);error.Visibility=Visibility.Visible;input.Focus();}
            }
            var ok=Ui.Btn(original==null?"创建空合集":"保存名称",Save,"Primary");
            var buttons=Ui.Row(Ui.Btn("取消",HideDrawer,"Quiet").Gap(0,0,0,10),ok);
            buttons.HorizontalAlignment=HorizontalAlignment.Right;
            input.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){e.Handled=true;Save();}};
            ShowPanel(original==null?"新建合集":"重命名合集",body,buttons,468,"sheet:name");
            input.Focus();input.SelectAll();
        }
        internal void ConfirmLibrary(string title,string text,string accept,Action action)
        {
            var buttons=Ui.Row(Ui.Btn("取消",HideDrawer,"Quiet").Gap(0,0,0,10),
                Ui.Btn(accept,()=>Try(()=>{HideDrawer();action();}),accept is "解散合集" or "移出"?"WarnButton":"Primary"));
            buttons.HorizontalAlignment=HorizontalAlignment.Right;
            ShowPanel(title,Ui.Explanation(text,"Body","Ink",14).Gap(5,8),buttons,480,"sheet:confirm");
        }
        partial void AddOrganization(StackPanel panel,WrapPanel footer,ObjectAccount summary,SpaceLeaf leaf,
            string scope,List<RelatedPlace> positions,CancellationToken token)
        {
            _=EnableOrganization(panel,footer,summary,leaf,scope,positions,token);
        }
        private async Task EnableOrganization(StackPanel panel,WrapPanel footer,ObjectAccount summary,SpaceLeaf leaf,
            string scope,List<RelatedPlace> positions,CancellationToken token)
        {
            try
            {
                var data=Data;
                var candidates=await Task.Run(()=>Index.ObjectEntries(data,summary,positions,token),token);
                candidates.RemoveAll(Privacy.Hidden);
                if(token.IsCancellationRequested || candidates.Count==0)return;
                var save=Ui.Btn("加入合集",()=>ChooseCollection(candidates,candidates.Count==1,true),"ObjectAction",ToolSymbol.Collection);
                footer.Children.Insert(0,save);
                OfferRelations(panel,summary,leaf,scope,candidates,token);
            }
            catch(Exception ex) when(ex is OperationCanceledException or Microsoft.Data.Sqlite.SqliteException || Discovery.Recoverable(ex)){}
        }
        partial void OfferRelations(StackPanel panel,ObjectAccount summary,SpaceLeaf leaf,string scope,
            List<CatalogEntry> candidates,CancellationToken token);

        private (FrameworkElement,System.Windows.Controls.Primitives.ButtonBase) PickLine(CatalogEntry entry,bool selected,Action<bool> toggled,Action openFolder=null)
        {
            var line=new DockPanel();
            var check=new CheckBox{VerticalAlignment=VerticalAlignment.Center,IsChecked=selected,Tag=entry,
                Padding=new Thickness(0),Width=24,MinHeight=26};
            AutomationProperties.SetName(check,"选择 "+entry.Name);
            check.OnToggle(toggled);
            check.Gap(0,0,0,7).AddTo(line);
            LibraryUi.Symbol(entry.Folder?"文件夹":entry.Kind,entry.Key,34,entry,true).Gap(0,0,0,8).AddTo(line);
            var size=LibraryUi.Trimmed(entry.Offline?"离线":Info.Bytes(entry.Bytes),12.5,"Sub");
            size.ToolTip=entry.Folder?"目录主账合计":entry.Charged?"文件占用":"同一实体的其他路径，主账只算一次";
            DockPanel.SetDock(size,Dock.Right);size.Gap(0,0,9,6).AddTo(line);
            if(openFolder!=null && entry.Folder)
            {
                var next=LibraryUi.Tool(ToolSymbol.Next,"进入","进入这个目录",openFolder);
                next.Tag=entry;DockPanel.SetDock(next,Dock.Right);next.AddTo(line);
            }
            var text=new StackPanel();
            FileNameView.Heading(entry.Name,13.5).AddTo(text);
            LibraryUi.ParentPath(entry.Path).Gap(2).AddTo(text);
            var select=Ui.Btn(entry.Name,()=>check.IsChecked=check.IsChecked!=true,"Quiet");
            select.Content=text;select.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            select.ToolTip=entry.Path;select.Padding=new Thickness(3,4,3,4);select.AddTo(line);
            var shell=new Border{Padding=new Thickness(7,3,5,3),Child=line};
            shell.SetResourceReference(Border.CornerRadiusProperty,"TagRadius");
            void Tint()
            {
                if(check.IsChecked==true)shell.SetResourceReference(BackgroundProperty,"Mint");
                else shell.Background=Brushes.Transparent;
            }
            check.Checked+=(s,e)=>Tint();check.Unchecked+=(s,e)=>Tint();Tint();
            return (shell,check);
        }
        private async Task<int> AddChecked(CollectionInfo target,IEnumerable<CatalogEntry> rows,CancellationToken ct)
        {
            var data=Data;
            var selection=rows.ToArray();
            var checkedRows=await Task.Run(()=>Index.CheckSelection(data,selection,ct),ct);
            ct.ThrowIfCancellationRequested();
            return Db.AddMembers(target.Id,checkedRows);
        }
        internal void ChooseCollection(IReadOnlyList<CatalogEntry> entries,bool preselect,bool fromDetail=false)
        {
            if(entries==null || entries.Count==0){Toast("请先选择文件或目录。");return;}
            var all=Db.Collections();
            if(all.Count==0)
            {
                NameShelf(null,id=>ChooseCollection(entries,preselect,fromDetail));
                return;
            }
            var body=new StackPanel();
            var target=new ComboBox{ItemsSource=all,SelectedIndex=0,MinHeight=36};
            AutomationProperties.SetName(target,"选择目标合集");
            var create=LibraryUi.Tool(ToolSymbol.Add,"新建合集","新建合集",()=>NameShelf(null,id=>ChooseCollection(entries,preselect,fromDetail)));
            Ui.Pair(target,create.Gap(0,0,9)).Gap(0,9).AddTo(body);
            var selected=new Dictionary<string,CatalogEntry>(Info.CI);
            var message=Ui.Explanation(fromDetail && entries.Any(x=>x.Folder)?
                "选择目录时会加入整个目录。只保存引用，原件仍在原位置。":"只保存引用，原件仍在原位置。","Hint");
            message.Gap(2,8).AddTo(body);
            var submit=Ui.Btn("加入合集",null,"Primary");
            void Refresh()
            {
                submit.Content="加入合集  ·  "+selected.Count;
                submit.IsEnabled=selected.Count!=0;
            }
            if(preselect)foreach(var entry in entries)selected[entry.Identity]=entry;
            var scroller=new ScrollingRows(entries.Count,54,0,index=>{
                var e=entries[index];
                return PickLine(e,selected.ContainsKey(e.Identity),value=>{
                    if(value)selected[e.Identity]=e;else selected.Remove(e.Identity);
                    Refresh();
                });
            });
            Ui.FitListHeight(this,scroller,318,126,342);scroller.AddTo(body);
            Refresh();
            var buttons=Ui.Row(Ui.Btn("取消",HideDrawer,"Quiet").Gap(0,0,0,8),submit);
            buttons.HorizontalAlignment=HorizontalAlignment.Right;
            ShowPanel("加入合集",body,buttons,592,"sheet:choose");
            var token=sheetToken.Token;
            submit.Click+=async (s,e)=>{
                if(target.SelectedItem is not CollectionInfo choice || selected.Count==0)return;
                submit.IsEnabled=body.IsEnabled=false;
                try
                {
                    int n=await AddChecked(choice,selected.Values,token);
                    if(token.IsCancellationRequested)return;
                    HideDrawer();
                    Toast(n==0?"所选内容都在“"+choice.Name+"”中。":"已向“"+choice.Name+"”加入 "+n+" 项，原件位置不变。");
                    if(Current==PageId.Collections)Reload();
                }
                catch(OperationCanceledException){}
                catch(Exception ex){if(!token.IsCancellationRequested){message.Text=Info.ShortError(ex);message.Foreground=Ui.Color("Red");}}
                finally{submit.IsEnabled=body.IsEnabled=true;}
            };
        }

        internal void PickMembers(CollectionInfo target,Action changed)
        {
            ShowCatalogPicker("添加到“"+target.Name+"”","添加选中项",false,async (entries,ct)=>{
                int count=await AddChecked(target,entries,ct);
                if(ct.IsCancellationRequested)return;
                HideDrawer();changed();
                Toast(count>0?"已添加 "+count+" 项，原文件留在原位置。":"所选内容都已在这个合集中。");
            });
        }
        internal void ShowCatalogPicker(string title,string action,bool single,
            Func<List<CatalogEntry>,CancellationToken,Task> save)
        {
            var data=Data;
            var volumes=data.Volumes.Where(v=>v.Generation>0 && v.IndexError==null).OrderByDescending(v=>v.Online).ThenBy(v=>v.Name).ToArray();
            if(volumes.Length==0 || !Index.Exists)
            {
                ShowPanel("还没有可用的文件地图",LibraryUi.Blank("请先扫描磁盘","扫描后可以按文件名、路径或所在目录选取内容。",
                    Ui.Btn("前往主页",ShowHome,"Primary")),null,500,"sheet:noindex");
                return;
            }
            var body=new StackPanel();
            var query=Ui.Edit("","按名称或路径搜索所有磁盘");
            var scope=new ComboBox{Width=146,MinHeight=35};
            scope.Items.Add("全部磁盘");
            foreach(var disk in volumes)scope.Items.Add(disk.Name+"  "+(disk.Online?Desk.Label(disk):"离线"));
            scope.SelectedIndex=0;
            AutomationProperties.SetName(scope,"选择文件来源");
            Ui.Pair(LibraryUi.Search(query,"跨盘搜索名称或路径"),scope.Gap(0,0,10)).AddTo(body);
            var address=new DockPanel().Gap(9,6).AddTo(body);
            StackPanel list=null;
            var viewport=new Grid();
            Ui.FitListHeight(this,viewport,318,132,405);viewport.AddTo(body);
            var message=Ui.Explanation("","Hint","Red").Gap(8).AddTo(body);
            message.Visibility=Visibility.Collapsed;
            var saveButton=Ui.Btn(action,null,"Primary");
            var selected=new Dictionary<string,CatalogEntry>(Info.CI);
            bool reviewing=false,busy=false;
            string folder="",folderVolume="";
            var positions=new Dictionary<string,double>(Info.CI);
            int cycle=0;
            string StillHere()=>reviewing?"selected":scope.SelectedIndex+"|"+folderVolume+"|"+folder+"|"+query.Text.Trim();
            var show=LibraryUi.Compact("已选 0 项",null,"Link");
            show.Help("切换磁盘和搜索结果会保留本次选择");
            var footer=Ui.Pair(show,Ui.Row(Ui.Btn("取消",HideDrawer,"Quiet").Gap(0,0,0,9),saveButton));
            ShowPanel(title,body,footer,734,"sheet:picker");
            var life=sheetToken.Token;
            var delay=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(235)};
            void Status()
            {
                show.Content=reviewing?"返回文件地图":"已选 "+selected.Count+" 项";
                AutomationProperties.SetName(show,reviewing?"返回文件地图":"查看已选成员");
                show.IsEnabled=reviewing || selected.Count>0;
                show.Visibility=Ui.Show(show.IsEnabled);
                saveButton.IsEnabled=!busy && selected.Count!=0;
            }
            void Folder(string path,string volume=null)
            {
                reviewing=false;
                if(query.Text.Length!=0)query.Clear();
                folder=path;folderVolume=path==""?"":volume??folderVolume;
                Read();
            }
            void Draw(CatalogWindow cache,Volume[] range,string text,string parent)
            {
                int stamp=cycle;
                string key=StillHere();
                positions.TryGetValue(key,out double y);
                var picks=reviewing?selected.Values.ToArray():null;
                int total=picks?.Length??cache.Count;
                list.Children.Clear();
                if(total==0)
                {
                    Ui.Explanation(reviewing?"还没有勾选内容。":query.Text.Length>0?"没有匹配结果。可以换个名称、盘符或路径。":
                        "此处没有可读取的文件或目录。").Gap(16).AddTo(list);
                    return;
                }
                viewport.Children.Clear();
                ScrollingRows rows=null;
                rows=new ScrollingRows(total,54,y,index=>{
                    var entry=picks==null?cache.At(index):picks[index];
                    if(entry==null)return default;
                    return PickLine(entry,selected.ContainsKey(entry.Identity),value=>{
                        if(life.IsCancellationRequested || stamp!=cycle || busy)return;
                        if(value)
                        {
                            if(single)selected.Clear();
                            selected[entry.Identity]=entry;
                        }
                        else selected.Remove(entry.Identity);
                        Status();
                        if(reviewing)Read();
                        else if(single)rows.ResetRows();
                    },reviewing?null:()=>Folder(entry.Path,entry.Volume));
                });
                void DescribeRange()
                {
                    if(cache?.HasMore==true)
                        AutomationProperties.SetName(rows,"文件地图，已载入至第 "+(cache.Count-1).ToString("N0")+" 项，继续滚动载入更多");
                }
                DescribeRange();
                int pending=-1;
                rows.Changed=async ()=>{
                    if(stamp!=cycle || life.IsCancellationRequested || rows.Parent!=viewport)return;
                    positions[key]=rows.Range.Offset;
                    if(picks!=null)return;
                    int needed=cache.Need(rows.Range);
                    if(needed<0){if(pending>=0){picker?.Cancel();picker=null;pending=-1;}return;}
                    rows.Notice("正在读取索引…");
                    if(pending==needed)return;
                    picker?.Cancel();
                    pending=needed;
                    using var source=picker=CancellationTokenSource.CreateLinkedTokenSource(life);
                    try
                    {
                        await Task.Delay(50,source.Token);
                        var page=await Task.Run(()=>Index.BrowseCatalog(range,text,checked(needed*CatalogWindow.Batch),
                            CatalogWindow.Batch,source.Token,parent,privacy:Privacy),source.Token);
                        if(source!=picker || source.IsCancellationRequested || stamp!=cycle)return;
                        cache.Store(needed,page,rows.Range);
                        pending=-1;picker=null;
                        rows.ResizeCount(cache.Count);DescribeRange();
                    }
                    catch(OperationCanceledException)when(source.IsCancellationRequested){}
                    catch(Exception ex)
                    {
                        if(source==picker && !life.IsCancellationRequested && stamp==cycle)
                        {
                            rows.Notice("读取未完成，点击重试",Read);
                            message.Text=Info.ShortError(ex);message.Visibility=Visibility.Visible;
                        }
                    }
                    finally{if(source==picker){picker=null;pending=-1;}}
                };
                rows.AddTo(viewport);
            }
            void Address()
            {
                address.Children.Clear();
                if(!reviewing && (folder!="" || query.Text.Length>0))
                {
                    LibraryUi.Compact("文件地图",()=>Folder(""),"Link").AddTo(address);
                    var disk=volumes.FirstOrDefault(v=>v.Id==folderVolume);
                    if(folder!="" && disk!=null && !Ntfs.Same(folder,disk.IndexRoot) && query.Text.Length==0)
                        LibraryUi.Tool(ToolSymbol.Up,"上一级","上一级",()=>Folder(Path.GetDirectoryName(folder))).AddTo(address);
                }
                string caption=reviewing?"已选择 "+selected.Count+" 项":query.Text.Length>0?"搜索结果":folder==""?"文件地图":folder;
                LibraryUi.Trimmed(caption,13,"Sub",true).Gap(0,0,4).AddTo(address);
            }
            async void Read()
            {
                if(life.IsCancellationRequested || busy)return;
                cycle++;
                delay.Stop();picker?.Cancel();picker=null;
                viewport.Children.Clear();viewport.IsEnabled=true;message.Visibility=Visibility.Collapsed;
                list=new StackPanel();
                LibraryUi.Scroll(list).AddTo(viewport);
                Address();
                if(reviewing){Draw(null,null,"",null);return;}
                string text=query.Text.Trim();
                var range=folder!="" && folderVolume!=""?volumes.Where(v=>v.Id==folderVolume).ToArray():
                    scope.SelectedIndex>0?new[]{volumes[scope.SelectedIndex-1]}:volumes;
                if(folder=="" && text=="")
                {
                    foreach(var disk in range)
                    {
                        var button=Ui.Btn(disk.Name+" "+Desk.Label(disk),()=>Folder(disk.IndexRoot,disk.Id),"Flat");
                        button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                        string amount=disk.Online?Info.Bytes(disk.Available)+" 可用":"离线 · 上次结果";
                        var row=Ui.Pair(LibraryUi.Trimmed(disk.Name+"   "+Desk.Label(disk),14,"Ink",true),
                            Ui.Row(LibraryUi.Trimmed(amount,12.5,"Sub"),Ui.Glyph(ToolSymbol.Next,14,"Dim").Gap(0,0,10)));
                        var shell=new StackPanel();
                        row.AddTo(shell);Ui.Meter(Desk.UsedRatio(disk),Ui.DriveColor(disk.Name),3).Gap(6).AddTo(shell);
                        button.Content=shell;button.Tag=disk;button.Padding=new Thickness(12,5,12,5);
                        button.Gap(1,2).AddTo(list);
                    }
                    return;
                }
                using var source=picker=CancellationTokenSource.CreateLinkedTokenSource(life);
                try
                {
                    Ui.Explanation("正在读取索引…").Gap(15).AddTo(list);
                    string parent=text==""?folder:null;
                    string key=StillHere();
                    positions.TryGetValue(key,out double y);
                    int block=(int)(y/54)/CatalogWindow.Batch;
                    var results=await Task.Run(()=>Index.BrowseCatalog(range,text,checked(block*CatalogWindow.Batch),
                        CatalogWindow.Batch,source.Token,parent,privacy:Privacy),source.Token);
                    if(source!=picker || source.IsCancellationRequested)return;
                    if(block>0 && results.Rows.Count==0){positions[key]=0;Read();return;}
                    var cache=new CatalogWindow();
                    cache.Store(block,results,default);
                    Draw(cache,range,text,parent);
                }
                catch(OperationCanceledException){}
                catch(Exception ex)
                {
                    if(source!=picker || life.IsCancellationRequested)return;
                    list.Children.Clear();Ui.Explanation("这次读取未完成。"+Info.ShortError(ex)).AddTo(list);
                }
                finally{if(source==picker)picker=null;}
            }
            delay.Tick+=(s,e)=>{delay.Stop();Read();};
            scope.SelectionChanged+=(s,e)=>{reviewing=false;folder=folderVolume="";Status();Read();};
            query.TextChanged+=(s,e)=>{
                if(life.IsCancellationRequested)return;
                reviewing=false;folder=folderVolume="";cycle++;viewport.IsEnabled=false;Status();picker?.Cancel();picker=null;
                delay.Stop();delay.Start();
            };
            query.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){e.Handled=true;Read();}};
            show.Click+=(s,e)=>{reviewing=!reviewing;Status();Read();};
            saveButton.Click+=async(s,e)=>{
                if(busy || selected.Count==0)return;
                busy=true;Status();body.IsEnabled=show.IsEnabled=false;
                try{await save(selected.Values.ToList(),life);}
                catch(OperationCanceledException){}
                catch(Exception ex){if(!life.IsCancellationRequested){message.Text=Info.ShortError(ex);message.Visibility=Visibility.Visible;}}
                finally{busy=false;body.IsEnabled=true;Status();}
            };
            body.Unloaded+=(s,e)=>delay.Stop();
            Status();Read();query.Focus();
        }
    }
}
