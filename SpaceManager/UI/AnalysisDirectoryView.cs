using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace SpaceManager
{
    // 每帧持有稳定的卷与对象身份。滚动位置与焦点随导航帧恢复，Page 仅用于索引分块。
    internal sealed class NavFrame
    {
        internal string Volume="", Path="", Key="", Category="", Owner="", Label="", Query="", Focus="", Mode="folder";
        internal long? Bytes;
        internal int Page, Size;
        internal double ScrollY;
        internal bool ByName;
        internal long Generation;
        internal NavFrame Copy()=>(NavFrame)MemberwiseClone();
        internal string Caption => Label!=""?Label:Path.Length<=3?Path:System.IO.Path.GetFileName(Path);
    }
    internal sealed class AnalysisRow
    {
        internal string Volume="", Name="", Path="", Key="", Category="", Owner="", Role="", Reason="", Related="", Mode="folder";
        internal long? Bytes, Logical;
        internal bool Directory, Blocked;
        internal string Token => Key+"|"+Path+"|"+Owner;
    }
    internal sealed partial class AnalysisPage
    {
        internal List<AnalysisRow> Items = new List<AnalysisRow>();
        internal int Total;
        internal string Note;
    }

    public partial class VolumeScreen
    {
        internal NavFrame Analysis {get; private set;}
        internal AnalysisPage VisiblePage {get;private set;}
        private readonly Stack<NavFrame> ancestors=new Stack<NavFrame>();
        private CancellationTokenSource readingDirectory;
        private int mapPage;
        private string mapFocus,savedDisk;
        private const int RowsPerChunk=64;
        private static int AnalysisPitch(NavFrame frame)=>frame.Mode=="search"?54:44;
        private void ResizeAnalysis()
        {
            if(Analysis==null || Searching && Analysis.Mode!="search" || Comparing ||
               !ReadingArea.IsEnabled || VisiblePage==null || resultWidth==WidthClass)return;
            TrailForAnalysis();
            PaintPage(Analysis,VisiblePage,ReadingArea.IsKeyboardFocusWithin);
        }
        private void ShowPendingScan()
        {
            var panel=new StackPanel();
            Ui.Btn("扫描全部磁盘",Host.RequestScan,"Primary")
                .Help("在本机建立索引，可随时取消。已完成的磁盘会单独保留。不会发送数据或移动文件。").AddTo(panel);
            if(!IsCombined)Ui.Btn("仅扫描当前磁盘",()=>{Host.HideDrawer();_ = Host.RefreshDisk(Drive);}).Gap().AddTo(panel);
            Host.ShowPanel("尚未建立文件索引",panel);
        }
        internal void Browse(NavFrame next)
        {
            if(Analysis!=null) ancestors.Push(Analysis);
            else
            {
                savedDisk=Selected;
                mapPage=Map.Lines?.Page??0;
                mapFocus=(Keyboard.FocusedElement as SpaceTile)?.Node.Key;
            }
            Analysis=next;
            ActivateFrame();
        }
        private void ActivateFrame()
        {
            StopObjectPage();
            bool search=Analysis.Mode=="search";
            SearchPanel.Visibility=Ui.Show(search);
            if(search && Find.Text!=Analysis.Query)Find.Text=Analysis.Query;
            delay.Stop();
            if(!IsCombined && Analysis.Volume!=Selected && Host.Data.Drive(Analysis.Volume)!=null)
            {
                Selected=Analysis.Volume;
                first=Math.Max(0,Host.Data.Volumes.FindIndex(x=>x.Id==Selected))/3*3;
                BuildTabs();
            }
            RefreshAnalysis();
            Host.FadeView(ReadingArea);
        }
        private void CloseAnalysis()
        {
            readingDirectory?.Cancel();
            if(Analysis!=null && !string.IsNullOrEmpty(savedDisk) && savedDisk!=Selected && Host.Data.Drive(savedDisk)!=null)
            {
                Selected=savedDisk;
                first=Math.Max(0,Host.Data.Volumes.FindIndex(x=>x.Id==Selected))/3*3;
                BuildTabs();
            }
            Analysis=null;VisiblePage=null;ancestors.Clear();StopResults();ReadingArea.IsEnabled=true;
            delay.Stop();SearchPanel.Visibility=Visibility.Collapsed;
            ReadingArea.Children.Clear();ReadingArea.Visibility=Visibility.Collapsed;
            Space.Visibility=Visibility.Visible;
        }
        private void PopAnalysis()
        {
            if(ancestors.Count>0) {Analysis=ancestors.Pop();ActivateFrame();return;}
            CloseAnalysis();Render(false);Host.FadeView(Space);
            Map.Lines?.Move(mapPage-Map.Lines.Page);
            if(Map.Lines!=null)Map.Lines.RestoreFocus(mapFocus);
            else Map.Tiles.FirstOrDefault(t=>t.Node.Key==mapFocus)?.Focus();
        }
        private void TrailForAnalysis()
        {
            AddressLine.Tag="detail";
            BackButton.Visibility=Ui.Show(!Searching);
            Trail.Children.Clear();
            if(Searching){UpdateUsage();return;}
            var locations=new List<(string Name,string Path,Action Jump)>();
            if(Level!="") locations.Add((Kind.Display(Level),"",()=>{CloseAnalysis();tail=false;Render(false);}));
            foreach(var item in ancestors.Reverse())
            {
                var frame=item;
                locations.Add((frame.Caption,frame.Path,()=>{
                    if(!ancestors.Contains(frame))return;
                    while(ancestors.Peek()!=frame)ancestors.Pop();
                    PopAnalysis();
                }));
            }
            void Add(Button button)
            {
                button.AddTo(Trail);
                Ui.Glyph(ToolSymbol.Next,12,"Dim").Gap(0,0,1,1).AddTo(Trail);
            }
            void Link(string name,string path,Action jump,double width)
            {
                var link=Ui.Btn(name,jump,"Quiet");
                link.Content=LibraryUi.Trimmed(name,13,"Sub");
                link.Padding=new Thickness(5,0,5,0);
                link.Height=28;link.MinHeight=0;link.MaxWidth=width;
                link.Help(string.IsNullOrEmpty(path)?name:path);
                Add(link);
            }
            string root=IsCombined?"全部磁盘":Drive?.Name??"磁盘";
            string drive=Host.Data.Drive(Analysis.Volume)?.Name;
            if(IsCombined && !string.IsNullOrEmpty(drive))root+="  "+drive;
            bool tight=WidthClass==0;
            Link(root,root,()=>{CloseAnalysis();Level="";tail=false;Render(false);},tight?90:145);
            int hidden=Math.Max(0,locations.Count-(tight && locations.Count>1?0:WidthClass==2?2:1));
            if(hidden>0)
            {
                var more=Ui.Icon(ToolSymbol.More,"上级位置",null);
                more.Width=32;more.Padding=new Thickness(2,0,2,0);
                var menu=new ContextMenu{PlacementTarget=more,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
                foreach(var item in locations.Take(hidden))
                {
                    var entry=new MenuItem{Header=item.Name,ToolTip=string.IsNullOrEmpty(item.Path)?item.Name:item.Path};
                    entry.Click+=(s,e)=>item.Jump();
                    menu.Items.Add(entry);
                }
                more.ContextMenu=menu;
                more.Click+=(s,e)=>{menu.IsOpen=true;e.Handled=true;};
                Add(more);
            }
            foreach(var item in locations.Skip(hidden))Link(item.Name,item.Path,item.Jump,tight?90:WidthClass==1?112:140);
            var current=FileNameView.Heading(Analysis.Caption,14);
            current.MaxWidth=tight?148:WidthClass==1?180:246;
            current.Help(string.IsNullOrEmpty(Analysis.Path)?Analysis.Caption:Analysis.Path);
            current.Gap(0,0,5).AddTo(Trail);
            UpdateUsage();
        }
        private void ShowReadError(NavFrame frame, string title, string hint, string detail = null)
        {
            VisiblePage = null;
            StopResults();ReadingArea.IsEnabled=true;
            ReadingArea.Children.Clear();
            var retry = Ui.Btn("重试", () =>
            {
                if (Analysis == frame && ReadingArea.IsVisible) RefreshAnalysis();
            });
            retry.MinWidth = 92;
            var message = EmptyArt.Message(EmptySubject.Unsupported, title, hint, retry);
            if (!string.IsNullOrWhiteSpace(detail))
            {
                var details = new Expander
                {
                    Header = "错误详情", HorizontalAlignment = HorizontalAlignment.Center,
                    Content = Ui.PathText(detail).Gap(6)
                };
                details.SetResourceReference(Control.ForegroundProperty, "Sub");
                details.Gap(12).AddTo(message);
            }
            LibraryUi.Scroll(message).AddTo(ReadingArea);
        }

        private async void RefreshAnalysis(bool quiet=false)
        {
            var frame=Analysis;
            if(frame==null || Searching && frame.Mode!="search" || Comparing)return;
            readingDirectory?.Cancel();
            if(frame.Mode=="search" && frame.Query!=Find.Text)return;
            var cts=readingDirectory=new CancellationTokenSource();
            Space.Visibility=Visibility.Collapsed;ReadingArea.Visibility=Visibility.Visible;
            UpdateGlass();
            if (!quiet)
            {
                VisiblePage=null;
                StopResults();ReadingArea.IsEnabled=true;
                ReadingArea.Children.Clear();
                var waiting = Ui.Text("正在读取…", "Hint");
                waiting.HorizontalAlignment = HorizontalAlignment.Center;
                waiting.VerticalAlignment = VerticalAlignment.Center;
                waiting.AddTo(ReadingArea);
                TrailForAnalysis();
            }
            frame.Size=RowsPerChunk;
            frame.Page=(int)(frame.ScrollY/AnalysisPitch(frame))/RowsPerChunk;
            var disk=Host.Data.Drive(frame.Volume);
            var read=frame.Copy();
            var data=Host.Data;
            string stamp=AnalysisPage.ReadStamp(data,read);
            var prefs=frame.Mode=="search"?Host.Prefs.ToDictionary(x=>x.Key,x=>x.Value.Copy(),Info.CI):null;
            try
            {
                var page=await Task.Run(()=>read.Mode=="search"?Host.Index.Search(read,data,prefs,cts.Token,Host.Privacy):
                    disk?.Generation>0?Host.Index.BrowsePage(read,disk,cts.Token,Host.Privacy):LoadPage(read,disk,cts.Token),cts.Token);
                if(cts.IsCancellationRequested || Analysis!=frame || Searching && frame.Mode!="search" || Comparing)return;
                if(quiet && frame.Page!=read.Page){RefreshAnalysis(true);return;}
                frame.Key=read.Key;frame.Path=read.Path;frame.Mode=read.Mode;
                frame.Label=read.Label;frame.Owner=read.Owner;
                frame.Bytes=read.Bytes;frame.Generation=read.Generation;
                if(page.Total<=frame.Page*frame.Size && frame.Page>0)
                {
                    frame.Page=Math.Max(0,(page.Total-1)/frame.Size);
                    frame.ScrollY=frame.Page*(double)frame.Size*AnalysisPitch(frame);
                    RefreshAnalysis(quiet);return;
                }
                page.Start=page.Items.Count==page.Total?0:frame.Page*frame.Size;
                page.Stamp=stamp;
                if (quiet && VisiblePage != null && page.Stamp==VisiblePage.Stamp && page.Start==VisiblePage.Start && page.Total == VisiblePage.Total && page.Note == VisiblePage.Note &&
                    page.Items.Count == VisiblePage.Items.Count && page.Items.Zip(VisiblePage.Items, (x,y) =>
                        x.Token==y.Token && x.Bytes==y.Bytes && x.Role==y.Role && x.Name==y.Name && x.Reason==y.Reason).All(x=>x)) return;
                VisiblePage=page;
                TrailForAnalysis();
                PaintPage(frame,page,!quiet);
                if(!quiet && frame.Mode=="search")Host.ShowResults(ReadingArea);
            }
            catch(OperationCanceledException){}
            catch(Exception ex)
            {
                if(cts.IsCancellationRequested || Analysis!=frame)return;
                if(ex is DirectoryNotFoundException && disk?.Supported==true)
                {
                    // 发布代切换或局部复核暂时缺少路径时，仍可核实的原目录不应被当作已移除。
                    bool present=false;
                    if(!string.IsNullOrEmpty(frame.Key) && Ntfs.IsDrivePath(frame.Path))
                    {
                        try
                        {
                            present=await Task.Run(()=>Ntfs.SafeParents(read.Path,out _) &&
                                Ntfs.VolumeAt(read.Path).Id==disk.Id && Ntfs.TryTag(read.Path)==read.Key,cts.Token);
                        }
                        catch(Exception failure) when(Discovery.Recoverable(failure) || failure is OperationCanceledException){}
                        if(cts.IsCancellationRequested || Analysis!=frame || readingDirectory!=cts)return;
                    }
                    if(present)
                    {
                        disk.NeedsCheck=true;disk.CheckNote="原目录仍在，索引待核对";
                        if(VisiblePage==null)
                        {
                            ShowReadError(frame, "索引尚未同步", "目录仍在原位置。按 F5 更新本盘后重试。");
                        }
                        UpdateStatus();return;
                    }
                    if (quiet)
                    {
                        disk.CheckNote = "目录已移除，已返回上级";
                        if (ancestors.Count > 0) { Analysis=ancestors.Pop(); RefreshAnalysis(true); }
                        else { CloseAnalysis(); Render(false); }
                    }
                    else { Host.Toast("该位置已移除，已返回上一级。"); PopAnalysis(); }
                    return;
                }
                if(quiet && VisiblePage!=null && disk!=null) { disk.CheckNote="部分位置待核对"; UpdateStatus(); return; }
                bool searching = frame.Mode == "search";
                bool index = ex is Microsoft.Data.Sqlite.SqliteException;
                string hint = index ? "无法读取本机索引。请重试，或按 F5 更新扫描结果。" :
                    ex is UnauthorizedAccessException ? "没有读取权限。请检查当前账户是否能打开这个位置。" :
                    "请检查磁盘连接和文件位置，然后重试。";
                ShowReadError(frame, searching ? "搜索未完成" : "暂时无法读取此位置", hint, Info.ShortError(ex));
            }
            finally { if(readingDirectory==cts)readingDirectory=null; cts.Dispose(); }
        }
        private AnalysisPage LoadPage(NavFrame f,Volume disk,CancellationToken ct)
        {
            if(disk?.Supported!=true || !Info.CI.Equals(Ntfs.Root(f.Path),disk.Root) || Ntfs.VolumeAt(f.Path).Id!=f.Volume)
                throw new IOException("所在磁盘已离线或被替换。");
            if(!Ntfs.SafeParents(f.Path,out var why)) throw new IOException(why);
            var fact=Ntfs.Fact(f.Path);
            if(!string.IsNullOrEmpty(f.Key) && fact.TagKey!=f.Key)throw new IOException("此位置已被替换。");
            f.Key=fact.TagKey;
            var all=new List<AnalysisRow>();
            foreach(var item in Ntfs.Enumerate(f.Path))
            {
                ct.ThrowIfCancellationRequested();
                var row=new AnalysisRow {Volume=f.Volume,Path=item.Path,Name=Path.GetFileName(item.Path),Directory=item.Directory,
                    Logical=item.Directory?null:(long?)item.Length,Blocked=item.Indirect,Role=item.Indirect?"链接或占位":item.Directory?"目录":"文件"};
                if(!item.Indirect)
                {
                    try
                    {
                        var stat=Ntfs.Fact(item.Path);
                        row.Key=stat.TagKey;
                        if(!stat.Folder)row.Bytes=stat.Allocated;
                    }
                    catch(Exception) {row.Blocked=true;row.Role="无法核实";}
                }
                if(!Host.Privacy.Path(row.Volume,row.Path,row.Key))all.Add(row);
            }
            var sorted=f.ByName ? all.OrderBy(x=>x.Name,Info.CI) : all.OrderByDescending(x=>x.Directory).ThenByDescending(x=>x.Bytes).ThenBy(x=>x.Name,Info.CI);
            return new AnalysisPage{Total=all.Count, Note="目录全部内容 · 旧快照仅保存分类汇总"+(f.Bytes.HasValue?" · 该分类计入 "+Info.Bytes(f.Bytes):""),
                // 旧快照已枚举并排序整个目录，滑动时复用这次读取，避免每经过边界再扫同一目录。
                Items=sorted.ToList()};
        }
        internal void PaintPage(NavFrame f,AnalysisPage page,bool restoreFocus=true)
        {
            StopResults();resultWidth=WidthClass;
            ReadingArea.Children.Clear();ReadingArea.IsEnabled=true;
            if(f.Mode=="search" && page.Total==0)
            {
                bool ready = string.IsNullOrWhiteSpace(f.Query);
                EmptyArt.Message(EmptySubject.Search, ready ? "搜索应用、项目或文件" : "没有匹配结果",
                    ready ? "按名称查找全部磁盘中已索引的内容。" : "换一个名称，或缩短搜索词。").AddTo(ReadingArea);
                return;
            }
            bool searching=f.Mode=="search";
            var layout=new DockPanel { Margin=new Thickness(4,2,4,0),MaxWidth=searching?1120:double.PositiveInfinity };
            layout.AddTo(ReadingArea);
            if(searching)SearchHeader(layout,f,page);
            else DirectoryHeader(layout,f,page);
            if(page.Total==0)
            {
                EmptyArt.Message(EmptySubject.Folder,"暂无项目",page.Note).AddTo(layout);
                return;
            }
            (FrameworkElement,System.Windows.Controls.Primitives.ButtonBase) BuildRow(int index)
            {
                var row=page.At(index);
                if(row==null)return default;
                var panel=new StackPanel();
                var b=Ui.Btn(row.Name,()=>OpenRow(row),"Quiet");
                b.Height=searching?53:43;b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                b.Padding=new Thickness(13,0,10,0);
                var line=searching?SearchLine(row):DirectoryLine(f,row);
                var marker=ResultMark(row);
                var wrap=new DockPanel();marker.AddTo(wrap);line.AddTo(wrap);
                if(row.Mode=="app" || row.Mode=="places" && row.Category is Kind.Game or Kind.App)
                    Host.AttachArtwork(wrap,row.Owner,marker,21);
                b.Help(string.Join("\n",new[]{row.Path,row.Role,row.Reason,Desk.Amount(row.Bytes)}
                    .Where(v=>!string.IsNullOrWhiteSpace(v))));
                b.Tag=row;
                b.GotKeyboardFocus+=(s,e)=>f.Focus=row.Token;
                BindAnalysisActions(b,row,f);
                if(row.Mode is not ("app" or "places") && !row.Blocked)
                {
                    b.Content=wrap;
                    var details=Ui.Icon(ToolSymbol.Info,"查看用途与影响",()=>Host.InspectLocation(row));
                    details.Width=36;details.Padding=new Thickness(1);details.Height=33;
                    details.Help(row.Name+" · 查看用途与影响");
                    Ui.Pair(b,details).AddTo(panel);
                }
                else
                {
                    var mark=Ui.Glyph(row.Blocked?ToolSymbol.Info:ToolSymbol.Next,16,row.Blocked?"Red":"Dim");
                    mark.Width=36;
                    b.Padding=new Thickness(13,0,0,0);
                    b.Content=Ui.Pair(wrap,mark.Gap(0,0,10));
                    b.AddTo(panel);
                }
                if(index<page.Total-1)
                {
                    var lineRule=Ui.Line();lineRule.Height=1;lineRule.Margin=new Thickness(45,0,12,0);
                    lineRule.SetResourceReference(Border.BackgroundProperty,"Hairline");lineRule.AddTo(panel);
                }
                return (panel,b);
            }
            var list=results=new ScrollingRows(page.Total,AnalysisPitch(f),f.ScrollY,BuildRow);
            var card=Ui.Card(list,4);
            card.MaxHeight=page.Total*(double)AnalysisPitch(f)+10;
            card.VerticalAlignment=VerticalAlignment.Top;
            card.ClipToBounds=true;
            if(!GlassArt.Active)card.Background=Appearance.Raw(Desk.Dark?"#A91B1B20":"#BFFFFFFF");
            card.AddTo(layout);
            list.Changed=()=>ResultsScrolled(list,f,page);
            list.Unloaded+=(s,e)=>{if(list==results)CancelChunk();};
            if(restoreFocus && f.Focus!="" && Host.Current==PageId.Home && !Host.Shade.IsVisible)
                Dispatcher.BeginInvoke(new Action(()=>{
                    if(results!=list || !list.IsVisible || Find.IsKeyboardFocusWithin || Host.Shade.IsVisible)return;
                    list.Buttons.FirstOrDefault(b=>b.Tag is AnalysisRow row && row.Token==f.Focus)?.Focus();
                }),DispatcherPriority.Loaded);
        }
        private void DirectoryHeader(DockPanel layout,NavFrame f,AnalysisPage page)
        {
            bool compact=WidthClass==0;
            var disk=Host.Data.Drive(f.Volume);
            var actions=Ui.Row(OrderButton(f));
            void Command(ToolSymbol icon,string name,Action action)
            {
                if(WidthClass<2)
                    LibraryUi.Tool(icon,name,name,action).AddTo(actions);
                else LibraryUi.Compact(name,action).Gap(0,0,4).AddTo(actions);
            }
            if(f.Owner!="" && !f.Owner.StartsWith("more:",StringComparison.Ordinal) && f.Generation>0)
                Command(ToolSymbol.Info,"归属详情",()=>Host.ShowOwnership(f.Owner,f.Caption));
            if(f.Key!="" && f.Generation>0 && disk?.Supported==true)
                Command(ToolSymbol.Rename,"更正归属",()=>Host.EditOwnership(f.Volume,f.Key,f.Path));
            if(f.Mode!="registered" && f.Path!="" && disk?.Supported==true)
            {
                if(compact)Command(ToolSymbol.Folder,"浏览完整目录",()=>OrganizeHere(f));
                else Ui.Btn("浏览完整目录",()=>OrganizeHere(f),"Flat",ToolSymbol.Folder).Gap(0,0,7,7).AddTo(actions);
            }

            string scope=f.Mode=="registered"?"已登记的包":f.Generation==0?"旧版汇总":
                f.Mode=="places"?"本盘计入":f.Owner!="" || f.Category!=""?"分类计入":"";
            string value=page.Total.ToString("N0")+" 项";
            if(f.Bytes.HasValue || scope!="")value+="   ·   "+scope+(f.Bytes.HasValue?(scope!=""?" ":"")+Info.Bytes(f.Bytes):"");
            string status=disk?.Online==false?"离线":disk?.NeedsCheck==true?"上次结果":"";
            var count=LibraryUi.Trimmed(value,13,"Sub",true);
            count.Help(page.Note);
            var heading=new DockPanel();
            if(status!="")
            {
                var alert=LibraryUi.Trimmed(status,12,"Red",true);
                alert.Gap(0,0,0,9).AddTo(heading);
            }
            count.AddTo(heading);
            var top=Ui.Pair(heading,actions).Gap(0,5,6,0);
            DockPanel.SetDock(top,Dock.Top);top.AddTo(layout);
        }
        private FrameworkElement DirectoryLine(NavFrame f,AnalysisRow row)
        {
            var name=FileNameView.Heading(row.Name,14);
            var hint=LibraryUi.Trimmed(row.Role,12.5,row.Blocked?"Red":"Sub");
            hint.Width=WidthClass==0?90:WidthClass==1?142:176;
            var size=LibraryUi.Trimmed(Desk.Amount(row.Bytes),13,"Ink");
            size.Width=WidthClass==0?94:108;size.TextAlignment=TextAlignment.Right;
            var info=Ui.Row(hint.Gap(0,0,12));
            if(f.Bytes>0 && WidthClass==2)
            {
                double ratio=Math.Min(1,(double)(row.Bytes??0)/f.Bytes.Value);
                var bar=Ui.Meter(ratio,SpaceTile.CategoryPaint(row.Category),4);
                bar.Width=112;bar.VerticalAlignment=VerticalAlignment.Center;
                bar.Visibility=row.Bytes.HasValue?Visibility.Visible:Visibility.Hidden;
                bar.Gap(0,0,6,12).AddTo(info);
                var share=LibraryUi.Trimmed(row.Bytes.HasValue?Desk.Percent(row.Bytes,f.Bytes):"",12,"Dim");
                share.Width=56;share.TextAlignment=TextAlignment.Right;share.AddTo(info);
            }
            size.AddTo(info);
            return Ui.Pair(name,info);
        }
        private void BindAnalysisActions(Button b,AnalysisRow row,NavFrame f)
        {
            if((f.Generation>0 || f.Mode=="search") && row.Key!="" && !row.Blocked)
            {
                var menu=new ContextMenu();
                var ownership=new MenuItem{Header="查看归属与更正…"};
                ownership.Click+=(s,e)=>Host.EditOwnership(row.Volume,row.Key,row.Path);
                menu.Items.Add(ownership);
                var related=new MenuItem{Header="查看关联…"};
                related.Click+=(s,e)=>Host.OpenRowRelations(row);
                menu.Items.Add(related);b.ContextMenu=menu;
            }
            if(!row.Blocked && row.Path!="" && row.Mode!="app" && row.Mode!="places")
            {
                var menu=b.ContextMenu??new ContextMenu();b.ContextMenu=menu;
                var ask=new MenuItem{Header="问 AI 这个"+(row.Directory?"文件夹":"文件")+"有什么用…"};
                ask.Click+=(s,e)=>Host.AskAbout(row.Path,row.Directory,row.Logical??row.Bytes,row.Category,row.Role,row.Key);
                menu.Items.Add(ask);
                var locate=new MenuItem{Header="在文件整理中定位"};
                locate.Click+=(s,e)=>Host.LocateInFolder(row.Path,row.Volume,row.Key);
                menu.Items.Add(locate);
            }
            if(f.Mode!="registered" && (f.Generation>0 || f.Mode=="search"))ConnectRow(b,row);
        }
        internal void PageOffset(int offset)
        {
            if(Analysis==null || VisiblePage==null || !ReadingArea.IsEnabled || results==null)return;
            bool focus=results.RowFocused;
            int current=focus?results.FocusIndex:results.Range.First;
            results.Go(RowRange.Target(VisiblePage.Total,current,Math.Sign(offset)*results.Step),focus);
        }
        internal void OrganizeHere(NavFrame f)
        {
            Host.Try(()=>
            {
                if(f==null || f.Key=="" || Ntfs.VolumeAt(f.Path).Id!=f.Volume || !Ntfs.SafeParents(f.Path,out _) || Ntfs.TryTag(f.Path)!=f.Key)
                    throw new IOException("目录身份已变化，请先刷新。");
                Host.OpenFiles(f.Path,true,f.Volume,scope:Kind.Display(f.Category),parentKey:f.Key);
            });
        }
        internal void OpenRow(AnalysisRow row)
        {
            if(Analysis==null)return;
            Analysis.Focus=row.Token;
            if(row.Blocked){Host.Toast("链接、云占位或受限位置仅展示边界，不继续读取。");return;}
            if(row.Mode=="app")
            {
                if(Host.Data.Get(row.Owner) is Installed app)Host.InspectApp(app);
                return;
            }
            if(row.Mode=="position")
            {
                Browse(new NavFrame{Volume=row.Volume,Label=row.Name,Owner=row.Owner,Category=row.Category,Path=row.Path,Bytes=row.Bytes});
                return;
            }
            if(row.Mode=="places")
            {
                Browse(new NavFrame{Volume=row.Volume,Label=row.Name,Owner=row.Owner,Category=row.Category,Mode="places",Bytes=row.Bytes});
                return;
            }
            if(row.Directory)
            {
                Browse(new NavFrame {Volume=row.Volume,Path=row.Path,Key=row.Key,Category=Analysis.Category,Owner=Analysis.Owner,Mode=row.Mode,Bytes=row.Bytes});
                return;
            }
            var panel=new StackPanel();
            Ui.Text(row.Name,"SectionTitle").AddTo(panel);
            Ui.PathText(row.Path).Gap().AddTo(panel);
            Ui.Text("实际占用   "+Info.Bytes(row.Bytes)+"     文件大小   "+Info.Bytes(row.Logical)).Gap(18).AddTo(panel);
            Ui.Text(Kind.Display(row.Category)+"  ·  "+row.Role,"Body","Sub").Gap().AddTo(panel);
            Ui.Text(row.Reason,"Hint").Gap().AddTo(panel);
            if(Host.Data.Drive(row.Volume)?.Generation>0)
            {
                Ui.Btn("归属、路径与更正",()=>Host.EditOwnership(row.Volume,row.Key,row.Path),"Primary").Gap(18).AddTo(panel);
                Ui.Btn("查看关联",()=>Host.OpenRowRelations(row),"Link").Gap(7).AddTo(panel);
                if(row.Owner!="")Ui.Btn("查看归属对象",()=>Host.ShowOwnership(row.Owner,row.Name),"Link").Gap(10).AddTo(panel);
            }
            if(!row.Blocked && !string.IsNullOrEmpty(row.Path))
            {
                Ui.Btn("在文件整理中定位",()=>Host.LocateInFolder(row.Path,row.Volume,row.Key),"Flat").Gap(12).AddTo(panel);
                Ui.Btn("问 AI 这个文件有什么用",()=>Host.AskAbout(row.Path,false,row.Logical??row.Bytes,row.Category,row.Role,row.Key),"Link").Gap(6).AddTo(panel);
            }
            Host.ShowPanel("文件详情",panel);
        }
    }
}
