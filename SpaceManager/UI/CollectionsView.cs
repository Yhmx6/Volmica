using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SpaceManager
{
    internal static class LibraryUi
    {
        internal static TextBlock Trimmed(string text,double size=14,string role="Ink",bool strong=false)
        {
            var t=Ui.Text(text,"Body",role,size);
            t.TextWrapping=TextWrapping.NoWrap;t.TextTrimming=TextTrimming.CharacterEllipsis;
            t.VerticalAlignment=VerticalAlignment.Center;t.ToolTip=text;
            if(strong)t.FontWeight=FontWeights.SemiBold;
            return t;
        }
        internal static Grid Search(TextBox box,string label)
        {
            var view=new Grid();
            box.MinHeight=36;
            box.Padding=new Thickness(32,6,32,6);
            box.AddTo(view);
            var icon = new ToolGlyph { Symbol = ToolSymbol.Search, Width = 16, Height = 16 };
            icon.SetResourceReference(ToolGlyph.ForegroundProperty, "Dim");
            icon.IsHitTestVisible=false;icon.VerticalAlignment=VerticalAlignment.Center;icon.HorizontalAlignment=HorizontalAlignment.Left;
            icon.Gap(0,0,12).AddTo(view);
            var placeholder=Trimmed(label,13,"Dim");
            placeholder.IsHitTestVisible=false;placeholder.Gap(0,0,33,8).AddTo(view);
            var clear=Ui.Icon(ToolSymbol.Close,"清空搜索",()=>{box.Clear();box.Focus();});
            clear.Content = new ToolGlyph { Symbol = ToolSymbol.Close, Width = 17, Height = 17 };
            clear.Width=28;clear.MinHeight=28;clear.Height=28;clear.Padding=new Thickness(0);
            clear.HorizontalAlignment=HorizontalAlignment.Right;
            clear.Gap(0,0,0,4).AddTo(view);
            void Update()
            {
                placeholder.Visibility=Ui.Show(box.Text.Length==0);
                clear.Visibility=Ui.Show(box.Text.Length!=0);
            }
            box.TextChanged+=(s,e)=>Update();Update();
            return view;
        }
        internal static ScrollViewer Scroll(UIElement child)=>new ScrollViewer{Content=child,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
            CanContentScroll=false,PanningMode=PanningMode.VerticalOnly};
        internal static Button Tool(ToolSymbol symbol, string label, string tip, Action action)
        {
            var b = Ui.Btn(label, action, "ToolIcon");
            b.Content = Ui.Glyph(symbol, 18, "Sub");
            b.Height = b.Width = 34;
            b.Help(tip);
            return b;
        }
        internal static Border Symbol(string type,string key,double side=40,CatalogEntry item=null,bool plain=false)
        {
            if (type == "合集")
                return new Border { Width = side, Height = side, Child = Ui.Glyph(ToolSymbol.Collection, 22, "Sub"),
                    VerticalAlignment = VerticalAlignment.Center };
            bool folder=item?.Folder==true || type=="文件夹";
            string identity=item?.Type switch{
                "WAV" or "MP3" or "M4A" or "OGG" or "AIF" or "FLAC" or "AAC"=>"音频",
                "JPEG" or "PNG" or "JPG" or "TIFF" or "DNG" or "BMP" or "HEIC" or "WEBP"=>"图像",
                "AVI" or "M4V" or "MOV" or "MP4" or "MTS" or "MKV" or "WMV"=>"视频",
                "TXT" or "MD" or "PDF" or "DOCX" or "DOC"=>"文档",_=>null};
            string spec = folder ? ToolGlyph.FolderPath : identity != null ? MapPaint.IconFor(identity) : SpaceTile.CategoryIcon(type);
            var tone = plain ? Ui.Color("Sub") : folder ? Ui.Color("#A7680E") : identity != null ? MapPaint.Tone(identity) : SpaceTile.CategoryPaint(type);
            var icon=new System.Windows.Shapes.Path{Data=Geometry.Parse(spec),Width=side*.52,Height=side*.52,
                Stretch=Stretch.Uniform,Stroke=tone,StrokeThickness=1.7,StrokeLineJoin=PenLineJoin.Round,
                StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
                HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
            var tile=new Border{CornerRadius=new CornerRadius(side*.24),Width=side,Height=side,Child=icon,
                Background=plain ? Brushes.Transparent : folder?Ui.Color("#FFF1D7"):Ui.Color("Pale"),
                VerticalAlignment=VerticalAlignment.Center};
            if(item!=null && (!folder || item.Poster!=null))
            {
                var background=tile.Background;
                int revision=0;
                tile.Loaded+=async (s,e)=>{
                    int mine=++revision;
                    var host=Window.GetWindow(tile) as MainWindow;
                    var preview=await ContentPreview.Visible(host,item.Poster??item,160);
                    if(mine!=revision || !tile.IsLoaded)return;
                    if(preview==null){tile.Child=icon;tile.Background=background;return;}
                    tile.Child=null;tile.Background=new ImageBrush(preview){Stretch=Stretch.UniformToFill};
                };
            }
            return tile;
        }
        internal static FrameworkElement Blank(string title, string body, Button action = null, EmptySubject subject = EmptySubject.Collection) =>
            EmptyArt.Message(subject, title, body, action);
        internal static Button Compact(string label,Action method,string style="Quiet")
        {
            var b=Ui.Btn(label,method,style);
            b.Padding=new Thickness(10,5,10,5);b.MinHeight=30;b.VerticalAlignment=VerticalAlignment.Center;
            return b;
        }
        internal static TextBlock ParentPath(string path)
        {
            string location=path??"";
            int cut=location.LastIndexOf('\\');
            var text=Trimmed(cut>2?location.Substring(0,cut):cut==2?location.Substring(0,3):location,12,"Dim");
            text.Help(location);
            return text;
        }
        internal static bool Match(string value,string term)=>string.IsNullOrEmpty(term) ||
            value?.IndexOf(term,StringComparison.CurrentCultureIgnoreCase)>=0;
        internal static Border Bordered(UIElement inner,int inset=16)=>new Border{Style=Ui.Style("Panel"),
            Padding=new Thickness(inset),Child=inner};
    }

    internal sealed partial class CollectionsView:UserControl,ISpaceView
    {
        private readonly MainWindow host;
        private readonly TextBox filter=Ui.Edit("","搜索合集");
        private readonly TextBox find=Ui.Edit("","搜索合集成员的名称或路径");
        private readonly StackPanel shelves=new StackPanel();
        private readonly Dictionary<string,CatalogEntry> chosenItems=new Dictionary<string,CatalogEntry>(Info.CI);
        private FrameworkElement selectionBar;
        private TextBlock choosing;
        private readonly DockPanel detail=new DockPanel();
        private readonly Grid content=new Grid();
        private readonly Grid body=new Grid();
        private readonly StackPanel readingList=new StackPanel { HorizontalAlignment=HorizontalAlignment.Center, VerticalAlignment=VerticalAlignment.Center, Visibility=Visibility.Collapsed };
        private int listVersion=-1;
        private (int version,List<CollectionInfo> rows,string selected) prepared;
        private bool requested;
        // 空闲时只准备清单与计数，不加载成员或路径。真正访问仍然核对本实例版本。
        internal async void PrepareList()
        {
            int version=host.Db.CollectionVersion;
            try
            {
                var db=host.Db;
                var result=await Task.Run(()=>(version,db.Collections(),db.Get("selectedCollection")));
                if(!requested && version==db.CollectionVersion)prepared=result;
            }
            catch(Exception ex) when(Discovery.Recoverable(ex) || ex is InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
            {
                // 预取失败不影响导航。实际访问时仍走可重试的正常查询。
            }
        }
        private readonly TextBlock summary=LibraryUi.Trimmed("",13,"Dim");
        private TextBlock count, warning;
        private StackPanel matchInfo;
        private readonly Grid memberSearch;
        private readonly ColumnDefinition left=new ColumnDefinition();
        private readonly Border sidebar, mainPane;
        private readonly StackPanel start = new StackPanel { VerticalAlignment=VerticalAlignment.Center, HorizontalAlignment=HorizontalAlignment.Center };
        private readonly HashSet<string> shown = new HashSet<string>(Info.CI);
        private Button back;
        private bool showShelves;
        private bool Compact => ActualWidth < 800;
        private readonly ScrollViewer shelfScroll;
        private List<CollectionInfo> list=new List<CollectionInfo>();
        private List<CollectionMember> members=new List<CollectionMember>();
        private CancellationTokenSource loading;
        private string active;
        private double offset;
        private const double MemberHeight=64;
        internal CollectionInfo Selected=>list.FirstOrDefault(x=>x.Id==active);
        internal List<CollectionMember> VisibleMembers=>members;
        internal bool Loading=>loading!=null;
        internal CollectionsView(MainWindow main)
        {
            host=main;
            memberSearch=LibraryUi.Search(find,"搜索成员");
            var root=new Grid();Content=root;
            var shelfTools=new DockPanel();
            var create=LibraryUi.Tool(ToolSymbol.Add,"新建合集","新建合集",()=>host.NameShelf(null,Activate));
            body.AddTo(root);
            body.ColumnDefinitions.Add(left);
            body.ColumnDefinitions.Add(new ColumnDefinition());
            var side=new DockPanel();
            DockPanel.SetDock(shelfTools,Dock.Top);
            DockPanel.SetDock(create,Dock.Right);
            shelfTools.Gap(0,12).AddTo(side);
            create.Height=create.Width=36;
            create.Gap(0,0,8).AddTo(shelfTools);
            LibraryUi.Search(filter,"搜索合集").AddTo(shelfTools);
            summary.Gap(8).AddTo(side);
            DockPanel.SetDock(summary,Dock.Bottom);
            shelfScroll=LibraryUi.Scroll(shelves).AddTo(side);
            sidebar=LibraryUi.Bordered(side,12).Gap(0,0,0,12).AddTo(body);
            mainPane=LibraryUi.Bordered(detail,12).AddTo(body);
            Grid.SetColumn(mainPane,1);
            start.AddTo(root);
            readingList.AddTo(root);
            new EmptyArt { Subject=EmptySubject.Collection, Width=82, Height=82 }.Gap(0,10).AddTo(start);
            Ui.Text("还没有合集","SectionTitle","Ink",17).AddTo(start);
            Ui.Btn("新建合集",()=>host.NameShelf(null,Activate),"Primary",ToolSymbol.Add).Gap(16).AddTo(start);
            SizeChanged+=(s,e)=>Adapt();
            filter.TextChanged+=(s,e)=>ShowShelfList();
            find.TextChanged+=(s,e)=>{offset=0;Fill();host.ShowResults(content);};
            Unloaded+=(s,e)=>{if(host.Current!=PageId.Collections || !IsLoaded)Stop();};
            Loaded+=(s,e)=>{if(Selected?.Count>0 && members.Count==0 && !Loading)ShowSelection();};
        }
        private void Adapt()
        {
            if(readingList.Visibility==Visibility.Visible)return;
            bool blank=list.Count==0;
            bool browse=Compact && showShelves;
            start.Visibility=Ui.Show(blank);
            sidebar.Visibility=Ui.Show(!blank && (!Compact || browse));
            mainPane.Visibility=Ui.Show(!blank && !browse);
            sidebar.Margin=new Thickness(0,0,Compact ? 0 : 12,0);
            left.Width=new GridLength(blank || Compact && !browse ? 0 : browse ? Math.Max(0,ActualWidth) : WorkspaceLayout.ShelfWidth(ActualWidth)+12);
            if(back!=null)back.Visibility=Ui.Show(Compact);
            if(browse && find.IsKeyboardFocusWithin)filter.Focus();
            else if(!browse && Compact && filter.IsKeyboardFocusWithin)find.Focus();
        }
        private void Browse()
        {
            showShelves=true;
            Adapt();
            filter.Focus();
            filter.SelectAll();
            shelves.Children.OfType<Button>().FirstOrDefault(b=>b.Tag is CollectionInfo item && item.Id==active)?.BringIntoView();
        }
        public void FocusSearch()
        {
            if(readingList.Visibility==Visibility.Visible)return;
            if(list.Count==0){start.Children.OfType<Button>().First().Focus();return;}
            var box=(Compact && showShelves) || !memberSearch.IsVisible ? filter : find;
            if(!box.IsVisible && back?.IsVisible==true){Browse();return;}
            box.Focus();box.SelectAll();
        }
        public void Tick(){}
        internal void Stop(){loading?.Cancel();loading=null;}
        internal bool CanResume()
        {
            if(Loading || Selected?.Count>0 && members.Count==0)return false;
            return listVersion==host.Db.CollectionVersion && readingList.Visibility!=Visibility.Visible;
        }
        // 热返回只看版本。发生增删改时在后台统计，不展示失效的旧成员或旧操作。
        internal async void OpenPage()
        {
            Stop();
            var version=host.Db.CollectionVersion;
            requested=true;
            var warm=prepared;
            prepared=default;
            if(warm.rows!=null && warm.version==version)
            {
                list=warm.rows;
                listVersion=version;
                active??=warm.selected;
                ShowList();
                return;
            }
            if(listVersion==version && readingList.Visibility!=Visibility.Visible)
            {
                ShowSelection();Adapt();return;
            }
            using var source=loading=new CancellationTokenSource();
            start.Visibility=body.Visibility=Visibility.Collapsed;
            readingList.Children.Clear();
            LibraryUi.Trimmed("正在读取合集…",13,"Dim").AddTo(readingList);
            readingList.Visibility=Visibility.Visible;
            try
            {
                var result=await Task.Run(()=>
                {
                    var shelves=host.Db.Collections();
                    source.Token.ThrowIfCancellationRequested();
                    return (shelves,selected:host.Db.Get("selectedCollection"));
                },source.Token);
                if(loading!=source || host.Current!=PageId.Collections)return;
                loading=null;
                if(version!=host.Db.CollectionVersion){OpenPage();return;}
                list=result.shelves;
                listVersion=version;
                active??=result.selected;
                ShowList();
            }
            catch(OperationCanceledException)when(source.IsCancellationRequested){}
            catch(Exception error)
            {
                if(loading!=source || host.Current!=PageId.Collections)return;
                readingList.Children.Clear();
                Ui.Explanation("无法读取合集。"+Info.ShortError(error),"Body","Ochre").AddTo(readingList);
                Ui.Btn("重试",OpenPage,"Flat").Gap(12).AddTo(readingList);
            }
            finally{if(loading==source)loading=null;}
        }
        internal void Activate(string id)
        {
            showShelves=false;active=id;host.Db.Set("selectedCollection",id??"");offset=0;filter.Clear();find.Clear();Reload();
        }
        public void Reload()
        {
            if(host.Current!=PageId.Collections)return;
            Stop();
            var version=host.Db.CollectionVersion;
            list=host.Db.Collections();
            listVersion=version;
            active??=host.Db.Get("selectedCollection");
            ShowList();
        }
        private void ShowList()
        {
            readingList.Visibility=Visibility.Collapsed;
            readingList.Children.Clear();
            body.Visibility=Visibility.Visible;
            if(Selected==null)active=list.FirstOrDefault()?.Id;
            summary.Text=list.Count+" 个合集";
            summary.ToolTip="跨盘访问原件，不复制文件";
            summary.Visibility=Ui.Show(list.Count>0);
            ShowShelfList();ShowSelection();Adapt();
        }
        private void ShowShelfList()
        {
            shelves.Children.Clear();
            string term=filter.Text.Trim();
            foreach(var c in list.Where(x=>LibraryUi.Match(x.Name,term)))
            {
                var row=new DockPanel();
                LibraryUi.Symbol("合集",c.Id,27).Gap(0,0,0,9).AddTo(row);
                var description=new StackPanel();
                LibraryUi.Trimmed(c.Name,14,"Ink",true).AddTo(description);
                LibraryUi.Trimmed(c.Count==0?"空合集":c.Count+" 项  ·  "+c.Volumes+" 块磁盘",12,"Dim")
                    .Gap(2).AddTo(description);
                description.AddTo(row);
                var b=Ui.Btn(c.Name,()=>{
                    showShelves=false;
                    Adapt();
                    if(active==c.Id){if(back?.IsVisible==true)back.Focus();return;}
                    active=c.Id;host.Db.Set("selectedCollection",active);offset=0;
                    find.Clear();ShowShelfList();ShowSelection();
                    if(back?.IsVisible==true)back.Focus();
                },"Quiet");
                b.Tag=c;b.ToolTip=c.Name;b.Content=row;b.Padding=new Thickness(8,10,8,10);
                b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                if(c.Id==active){b.SetResourceReference(BackgroundProperty,"Mint");AutomationProperties.SetItemStatus(b,"当前合集");}
                b.Gap(0,4).AddTo(shelves);
            }
            if(shelves.Children.Count==0 && list.Count>0)Ui.Explanation("没有匹配的合集").Gap(10,0,5).AddTo(shelves);
        }
        private async void ShowSelection()
        {
            Stop();detail.Children.Clear();content.Children.Clear();members.Clear();
            chosenItems.Clear();shown.Clear();selectionBar=null;back=null;
            var chosen=Selected;
            if(chosen==null)return;
            var leading=new DockPanel();
            back=LibraryUi.Tool(ToolSymbol.Previous,"合集列表","返回合集列表",Browse).Gap(0,0,0,8).AddTo(leading);
            back.Visibility=Ui.Show(Compact);
            var heading=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            LibraryUi.Trimmed(chosen.Name,19,"Ink",true).AddTo(heading);
            count=LibraryUi.Trimmed("",12.5,"Dim");
            count.Text=chosen.Count==0?"空合集":chosen.Count+" 项  ·  正在核对位置";
            warning=LibraryUi.Trimmed("",12.5,"Ochre");
            warning.Visibility=Visibility.Collapsed;
            var line=new DockPanel{HorizontalAlignment=HorizontalAlignment.Left};
            DockPanel.SetDock(warning,Dock.Right);
            warning.Gap(0,0,10).AddTo(line);
            count.AddTo(line);
            line.Gap(3).AddTo(heading);
            heading.Gap(0,0,0,8).AddTo(leading);
            var rename=LibraryUi.Tool(ToolSymbol.Rename,"改名","重命名合集",()=>host.NameShelf(chosen,Activate));
            var dissolve=LibraryUi.Compact("解散",()=>Dissolve(chosen)).Gap(0,0,4,8);
            dissolve.Help("解散当前合集，原文件留在原处");
            var actions=Ui.Row(rename,dissolve,Ui.Btn("添加",()=>Add(chosen),"Flat",ToolSymbol.Add));
            var header=Ui.Pair(leading,actions).Gap(0,12).AddTo(detail);DockPanel.SetDock(header,Dock.Top);
            header.MinHeight=36;
            memberSearch.Visibility=Ui.Show(chosen.Count>0);
            var fields=new DockPanel().Gap(0,8).AddTo(detail);
            fields.Visibility=memberSearch.Visibility;
            DockPanel.SetDock(fields,Dock.Top);
            matchInfo=Ui.Row().AddTo(fields);
            DockPanel.SetDock(matchInfo,Dock.Right);
            if(memberSearch.Parent is Panel previous)previous.Children.Remove(memberSearch);
            memberSearch.AddTo(fields);
            choosing=LibraryUi.Trimmed("已选 0 项",13,"Ink",true);
            var commands=Ui.Row(LibraryUi.Compact("取消选择",()=>{chosenItems.Clear();Fill();UpdateSelectionBar();}),
                LibraryUi.Compact("复制到…",()=>host.MoveSelection(chosenItems.Values.ToArray(),WorkType.Copy),"Flat").Gap(0,0,6),
                LibraryUi.Compact("移动到…",()=>host.MoveSelection(chosenItems.Values.ToArray(),WorkType.Move),"Primary").Gap(0,0,6));
            selectionBar=Ui.Card(Ui.Pair(choosing,commands),8,"Mint").Gap(8).AddTo(detail);
            DockPanel.SetDock(selectionBar,Dock.Bottom);UpdateSelectionBar();
            content.AddTo(detail);
            if(chosen.Count==0){Fill();return;}
            using var source=loading=new CancellationTokenSource();
            var data=host.Data;
            try
            {
                LibraryUi.Trimmed("正在核对本机位置…",13,"Dim").AddTo(content);
                var next=await Task.Run(()=>{
                    var result=host.Db.Members(chosen.Id);
                    host.Index.ResolveMembers(data,result,source.Token);
                    source.Token.ThrowIfCancellationRequested();
                    host.Db.RememberLocations(result);
                    return result;
                },source.Token);
                if(loading!=source || host.Current!=PageId.Collections || active!=chosen.Id)return;
                if(data!=host.Data || listVersion!=host.Db.CollectionVersion){OpenPage();return;}
                loading=null;BindMembers(next);
            }
            catch(OperationCanceledException){}
            catch(Exception e)
            {
                if(source!=loading || host.Current!=PageId.Collections)return;
                count.Text="位置待核对";content.Children.Clear();
                var state=new StackPanel{VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center,MaxWidth=440};
                Ui.Text("无法核对成员","SectionTitle").AddTo(state).TextAlignment=TextAlignment.Center;
                Ui.Explanation(Info.ShortError(e),"Body","Ochre",13).Gap(6).AddTo(state).TextAlignment=TextAlignment.Center;
                Ui.Btn("重试",Reload,"Flat").Gap(12).AddTo(state).HorizontalAlignment=HorizontalAlignment.Center;
                state.AddTo(content);
            }
            finally{if(loading==source)loading=null;}
        }
        internal void BindMembers(List<CollectionMember> rows)
        {
            members=rows.Where(m=>!host.Privacy.Hidden(m.Entry) && !host.Privacy.Path(m.Volume,m.Location,m.Key)).ToList();
            Fill();
        }
        private void Add(CollectionInfo target)=>host.PickMembers(target,Reload);
        private void Dissolve(CollectionInfo target)
        {
            host.ConfirmLibrary("解散合集","解散“"+target.Name+"”并移出其中的 "+target.Count+
                " 项。原文件、其他合集和磁盘统计均保持不变。","解散合集",()=>{
                host.Db.Dissolve(target.Id);Activate(null);
            });
        }
        private void Fill()
        {
            if(loading!=null || Selected==null)return;
            content.Children.Clear();
            shown.Clear();
            matchInfo.Children.Clear();
            warning.Visibility=Visibility.Collapsed;
            memberSearch.Visibility=Ui.Show(members.Count>0);
            if(memberSearch.Parent is DockPanel fields)fields.Visibility=memberSearch.Visibility;
            if(members.Count==0)
            {
                count.Text="空合集";
                count.Visibility=Visibility.Collapsed;
                UpdateSelectionBar();
                LibraryUi.Blank("还没有成员","").AddTo(content);
                return;
            }
            var term=find.Text.Trim();
            var visible=members.Where(m=>LibraryUi.Match(m.Location,term)||LibraryUi.Match(m.LastPath,term)).ToList();
            int drives=members.Select(x=>x.Volume).Distinct(Info.CI).Count(),issues=members.Count(x=>!x.Ready);
            count.Visibility=Visibility.Visible;
            count.Text=members.Count+" 项  ·  "+drives+" 块磁盘";
            warning.Text=issues+" 项待核对";
            warning.Visibility=Ui.Show(issues>0);
            count.Help(count.Text+(issues>0?"  ·  "+warning.Text:""));
            if(visible.Count==0)
            {
                UpdateSelectionBar();
                LibraryUi.Blank("没有匹配的成员", "", Ui.Btn("清空搜索",()=>{find.Clear();find.Focus();},"Link"),EmptySubject.Search).AddTo(content);
                return;
            }
            if(term!="")
                LibraryUi.Trimmed(visible.Count+" 项匹配",12.5,"Dim").Gap(0,0,12,5).AddTo(matchInfo);
            var rows=new ScrollingRows(visible.Count,MemberHeight,offset,i=>MemberRow(visible[i]));
            rows.Changed=()=>{
                if(rows.Parent!=content)return;
                offset=rows.Range.Offset;
                shown.Clear();
                int end=Math.Min(visible.Count,(int)Math.Ceiling((offset+rows.ViewportHeight)/MemberHeight));
                for(int i=rows.Range.First;i<end;i++)shown.Add(visible[i].Identity);
                UpdateSelectionBar();
            };
            rows.AddTo(content);
            UpdateSelectionBar();
        }
        private void UpdateSelectionBar()
        {
            if(selectionBar==null)return;
            selectionBar.Visibility=Ui.Show(chosenItems.Count>0);
            int other=chosenItems.Keys.Count(key=>!shown.Contains(key));
            choosing.Text="已选 "+chosenItems.Count+" 项"+(other>0?"  ·  "+other+" 项在视野外":"");
            choosing.Help(choosing.Text+"。复制或移动会包含本次勾选的全部成员。");
        }
        private (FrameworkElement,System.Windows.Controls.Primitives.ButtonBase) MemberRow(CollectionMember member)
        {
            var line=new DockPanel();
            var shell=new Border{Padding=new Thickness(6,7,4,7),Child=line,Background=Brushes.Transparent,Tag=member};
            shell.SetResourceReference(Border.CornerRadiusProperty,"TagRadius");
            var file=member.Entry;
            var check=new CheckBox{IsChecked=chosenItems.ContainsKey(member.Identity),VerticalAlignment=VerticalAlignment.Center,
                IsEnabled=member.Ready,Width=22,ToolTip=member.Ready?"选择此成员进行复制或移动":"位置尚未核实",Tag=member};
            AutomationProperties.SetName(check,"选择成员 "+member.Name);
            void Mark()
            {
                bool selected=check.IsChecked==true;
                bool over=shell.IsMouseOver || shell.IsKeyboardFocusWithin;
                check.Opacity=selected || over ? 1 : .5;
                if(selected || over)shell.SetResourceReference(BackgroundProperty, selected ? "Mint" : "Hover");
                else shell.Background=Brushes.Transparent;
            }
            shell.MouseEnter+=(s,e)=>Mark();shell.MouseLeave+=(s,e)=>Mark();
            shell.IsKeyboardFocusWithinChanged+=(s,e)=>Mark();
            Mark();
            check.OnToggle(selected=>{
                if(!member.Ready)return;
                if(selected)chosenItems[member.Identity]=file;else chosenItems.Remove(member.Identity);
                Mark();UpdateSelectionBar();
            });
            check.Gap(0,0,0,8).AddTo(line);
            FrameworkElement mark=file==null && !member.Folder
                ? new Border { Width=36, Height=36, Child=Ui.Glyph(new FileRow{Name=member.Name}.Symbol,20,"Sub") }
                : LibraryUi.Symbol(member.Folder?"文件夹":member.Kind,member.Key,36,file,true);
            mark.Gap(0,0,0,8).AddTo(line);
            var actions=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            if(member.Ready)
            {
                var space=LibraryUi.Trimmed(Info.Bytes(file.Bytes),12.5,"Sub");
                space.ToolTip=member.Folder?"目录主账合计":"文件实际占用";
                space.Gap(0,0,7,10).AddTo(actions);
            }
            var locate=LibraryUi.Tool(ToolSymbol.Locate,"打开实际位置","在文件整理中定位",()=>host.LocateInFolder(file.Path,file.Volume,file.Key));
            locate.IsEnabled=member.Ready;
            locate.Tag=member;
            locate.AddTo(actions);
            ExtraMemberActions(member,actions);
            var remove=LibraryUi.Tool(ToolSymbol.Minus,"从合集移出","仅从当前合集移出，原文件留在原处",()=>{
                host.ConfirmLibrary("移出成员","从“"+Selected.Name+"”中移出“"+member.Name+"”。文件仍在原位置，其他合集不受影响。","移出",()=>{
                    host.Db.RemoveMembers(member.CollectionId,new[]{member});Reload();
                });
            });
            remove.AddTo(actions);
            DockPanel.SetDock(actions,Dock.Right);actions.AddTo(line);
            var text=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            FileNameView.Heading(member.Name).AddTo(text);
            var sub=new DockPanel();
            if(member.State!=MemberState.Present)
                LibraryUi.Trimmed(member.Explanation,12,member.Ready?"Green":"Red").Gap(0,0,0,8).AddTo(sub);
            var path=LibraryUi.ParentPath(member.Location);
            path.Help(member.State==MemberState.Moved?"上次位置  "+member.LastPath+"\n现在  "+member.Location:member.Location);
            path.AddTo(sub);sub.Gap(4).AddTo(text);
            text.Gap(0,0,0,8).AddTo(line);
            return (shell,check);
        }
        partial void ExtraMemberActions(CollectionMember member,Panel actions);
    }
}
