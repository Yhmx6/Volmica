using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using FilePath=System.IO.Path;

namespace SpaceManager
{
    internal sealed partial class RelationBoard:UserControl
    {
        private readonly MainWindow host;
        private readonly Canvas scene=new Canvas();
        private readonly Grid viewport=new Grid{ClipToBounds=true};
        private readonly Grid body=new Grid();
        private readonly StackPanel inspector=new StackPanel();
        private readonly TextBlock subtitle=LibraryUi.Trimmed("",12.5,"Dim");
        private readonly TextBlock progress=LibraryUi.Trimmed("",12.5,"Dim");
        private readonly ScrollBar scroll=new ScrollBar{Width=14,HorizontalAlignment=HorizontalAlignment.Right,Visibility=Visibility.Collapsed};
        private readonly TextBlock breadcrumb=LibraryUi.Trimmed("",13,"Sub",true);
        private readonly TextBlock badge=LibraryUi.Trimmed("",12.5,"Dim");
        private readonly StackPanel trail=new StackPanel{Orientation=Orientation.Horizontal};
        private readonly Stack<(CatalogEntry item,string folder,double anchor)> history=new Stack<(CatalogEntry,string,double)>();
        private readonly Dictionary<string,CatalogEntry> selected=new Dictionary<string,CatalogEntry>(Info.CI);
        private readonly Dictionary<string,Border> frames=new Dictionary<string,Border>(Info.CI);
        private readonly Dictionary<string,CheckBox> checks=new Dictionary<string,CheckBox>(Info.CI);
        private readonly Border side,foot;
        private readonly DockPanel diagram=new DockPanel();
        private readonly ScrollViewer evidence;
        private readonly Button hide;
        private readonly UniformGrid actions=new UniformGrid{Columns=1};
        private readonly Grid navigation;
        private bool compact;
        private bool syncing;
        private readonly Button organize,add,excluded,zoom,fit,back,resetGroup,refresh;
        private readonly StackPanel moveCommands;
        private readonly MatrixTransform matrix=new MatrixTransform();
        private CancellationTokenSource load;
        private CatalogEntry current;
        private RelationRead state;
        private RelationHit active;
        private string expanded="";
        private bool scrolling;
        private BoardExtent extent;
        private Tile[] tiles=Array.Empty<Tile>();
        private readonly Dictionary<int,Branch> branches=new Dictionary<int,Branch>();
        private Border hub;
        private double savedAnchor;
        private string savedFolder="";
        private double Anchor=>extent.Step>0?ScrollOffset/(Scale*extent.Step):0;
        internal double ScrollOffset=>scroll.Value;
        internal double ScrollLimit=>scroll.Maximum;
        private bool stopped;
        private Point? pinned;
        private Vector origin;
        internal bool Ready=>load==null && state!=null;
        internal int SelectedCount=>selected.Count;
        internal double Scale=>matrix.Matrix.M11;
        internal RelationRead Result=>state;
        internal Canvas Scene=>scene;
        internal string GroupPath=>expanded;
        internal void RefreshPaper()
        {
            if(host.Wallpaper.Visibility==Visibility.Visible)
                Background=new VisualBrush(host.Wallpaper){AutoLayoutContent=false,Stretch=Stretch.Fill};
            else SetResourceReference(BackgroundProperty,"WindowLight");
        }
        internal RelationBoard(MainWindow owner)
        {
            host=owner;
            Focusable=true;
            FocusVisualStyle=null;
            RefreshPaper();
            var surface=new Grid();Content=surface;
            surface.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            surface.RowDefinitions.Add(new RowDefinition());
            surface.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            var close=Ui.Icon(ToolSymbol.Previous,"退出关联画板",()=>host.CloseBoard());
            close.Width=36;close.Height=36;
            var title=new StackPanel();
            Ui.Text("关联画板","SectionTitle","Ink",15).AddTo(title);
            subtitle.Gap(0).AddTo(title);
            var left=new DockPanel();close.Gap(0,0,0,12).AddTo(left);title.AddTo(left);
            refresh=Ui.Icon(ToolSymbol.Refresh,"重新核对关联",Refresh);
            back=LibraryUi.Compact("上个中心",Back);
            back.Visibility=Visibility.Collapsed;
            add=Ui.Btn("添加关联",Manual,"Flat",ToolSymbol.Add);
            organize=Ui.Btn("集中整理",Collect,"Primary");
            var commands=Ui.Row(back,refresh.Gap(0,0,3,10),add,organize.Gap(0,0,10));
            System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(close,true);
            System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(commands,true);
            var head=Ui.Pair(left,commands);
            new FrostPanel{Height=52,Background=Ui.Color("PanelSurface"),BorderBrush=Ui.Color("Hairline"),
                BorderThickness=new Thickness(0,0,0,1),Padding=new Thickness(12,5,152,5),Child=head}.AddTo(surface);
            body.ColumnDefinitions.Add(new ColumnDefinition());body.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            Grid.SetRow(body,1);body.AddTo(surface);
            diagram.AddTo(body);
            viewport.SetResourceReference(Panel.BackgroundProperty,"BoardPattern");
            AutomationProperties.SetName(viewport,"关联画布");
            AutomationProperties.SetHelpText(viewport,"滚轮上下浏览关联，拖动空白处平移。Ctrl 配合滚轮或加减号缩放，Ctrl 0 适应窗口。");
            scene.RenderTransform=matrix;
            scene.HorizontalAlignment=HorizontalAlignment.Left;
            scene.VerticalAlignment=VerticalAlignment.Top;
            scene.AddTo(viewport);
            scroll.AddTo(viewport);
            AutomationProperties.SetName(scroll,"上下浏览关联");
            scroll.ValueChanged+=(s,e)=>{if(!scrolling)ScrollBoard(e.NewValue);};
            resetGroup=Ui.Btn("全部位置",ReturnToGroup,"Quiet",ToolSymbol.Previous);
            resetGroup.AddTo(trail);breadcrumb.Gap(0,0,10).AddTo(trail);
            navigation=Ui.Pair(trail,LibraryUi.Trimmed("滚轮浏览   ·   Ctrl + 滚轮缩放",12,"Dim"));
            navigation.Visibility=Visibility.Collapsed;
            DockPanel.SetDock(navigation,Dock.Top);
            navigation.Gap(0,4,12,12).AddTo(diagram);
            viewport.AddTo(diagram);
            var right=new DockPanel();
            hide=Ui.Icon(ToolSymbol.Close,"收起关联依据",()=>Dismiss());
            var heading=Ui.Pair(Ui.Text("关联依据","SectionTitle","Ink",16),hide);
            DockPanel.SetDock(heading,Dock.Top);heading.Gap(0,9).AddTo(right);
            evidence=LibraryUi.Scroll(inspector);
            evidence.AddTo(right);
            side=new BoardSurface{Width=302,Padding=new Thickness(18,14,16,12),BorderBrush=Ui.Color("PanelEdge"),
                BorderThickness=new Thickness(1),Child=right,Style=Ui.Style("Panel"),Margin=new Thickness(8,0,10,0)};
            side.Visibility=Visibility.Collapsed;
            Grid.SetColumn(side,1);side.AddTo(body);
            var status=new DockPanel();
            var smaller=LibraryUi.Tool(ToolSymbol.Minus,"缩小画板","缩小画板  Ctrl −",()=>ZoomAt(1/1.2,Center));
            var larger=LibraryUi.Tool(ToolSymbol.Add,"放大画板","放大画板  Ctrl +",()=>ZoomAt(1.2,Center));
            zoom=LibraryUi.Compact("100%",()=>SetZoom(1,Center));
            zoom.Width=60;zoom.Padding=new Thickness(2,4,2,4);
            fit=LibraryUi.Tool(ToolSymbol.Fit,"适应窗口","适应窗口  Ctrl 0",Fit);
            var controls=Ui.Row(smaller,zoom,larger,fit.Gap(0,0,5));
            DockPanel.SetDock(controls,Dock.Right);controls.AddTo(status);
            excluded=LibraryUi.Compact("已排除",()=>host.RestoreLinks(state,Reopen),"Link");
            excluded.Visibility=Visibility.Collapsed;
            DockPanel.SetDock(excluded,Dock.Right);excluded.Gap(0,0,0,8).AddTo(status);
            badge.Foreground=Ui.Color("Accent");badge.AddTo(status);
            var clear=LibraryUi.Tool(ToolSymbol.Close,"清除画板选择","清除全部选择",()=>{selected.Clear();UpdateSelection();});
            moveCommands=Ui.Row(clear,LibraryUi.Tool(ToolSymbol.Copy,"复制到…","复制到…",()=>host.MoveSelection(selected.Values.ToArray(),WorkType.Copy)),
                LibraryUi.Tool(ToolSymbol.Move,"移动到…","移动到…",()=>host.MoveSelection(selected.Values.ToArray(),WorkType.Move)));
            moveCommands.Gap(0,0,3,8).AddTo(status);
            progress.AddTo(status);
            foot=new FrostPanel{Background=Ui.Color("PanelSurface"),BorderBrush=Ui.Color("Hairline"),BorderThickness=new Thickness(0,1,0,0),
                Padding=new Thickness(16,6,10,6),Child=status};
            Grid.SetRow(foot,2);foot.AddTo(surface);
            viewport.SizeChanged+=(s,e)=>{
                if(state!=null && viewport.ActualWidth>0 && compact!=(viewport.ActualWidth<810))Draw(null,Anchor);
                else FitAt(Anchor);
            };
            SizeChanged+=(s,e)=>{
                LayoutInspector();
                if(Ready && BatchSize()!=lastBatch)Draw(null,Anchor);
            };
            viewport.PreviewMouseWheel+=(s,e)=>{
                if(e.Delta==0)return;
                if((Keyboard.Modifiers&ModifierKeys.Control)!=0)ZoomAt(e.Delta>0?1.16:1/1.16,e.GetPosition(viewport));
                else if(scroll.Maximum>0)ScrollBoard(scroll.Value-e.Delta/120d*scroll.SmallChange);
                e.Handled=true;
            };
            PreviewKeyDown+=BoardKey;
            viewport.MouseLeftButtonDown+=(s,e)=>{
                if(Ui.Parent<ScrollBar>(e.OriginalSource as DependencyObject)!=null)return;
                if(Ui.Parent<ButtonBase>(e.OriginalSource as DependencyObject)!=null)return;
                pinned=e.GetPosition(viewport);origin=new Vector(matrix.Matrix.OffsetX,matrix.Matrix.OffsetY);
                viewport.CaptureMouse();viewport.Cursor=Cursors.SizeAll;e.Handled=true;
            };
            viewport.MouseMove+=(s,e)=>{
                if(!pinned.HasValue || !viewport.IsMouseCaptured)return;
                Vector delta=e.GetPosition(viewport)-pinned.Value;
                Pan(origin.X+delta.X,origin.Y+delta.Y);
            };
            viewport.MouseLeftButtonUp+=(s,e)=>{if(viewport.IsMouseCaptured)viewport.ReleaseMouseCapture();};
            viewport.LostMouseCapture+=(s,e)=>{viewport.Cursor=null;pinned=null;};
            Loaded+=(s,e)=>{if(host.IsActive)Focus();FitAt(Anchor);};
        }
        private void LayoutInspector()
        {
            bool single=ActualWidth<1020;
            bool detail=single && side.Visibility==Visibility.Visible;
            Grid.SetColumn(side,single?0:1);
            side.Width=single?double.NaN:302;
            side.MaxWidth=single?620:302;
            side.Margin=single?new Thickness(14,2,14,14):new Thickness(8,0,10,0);
            foot.Visibility=diagram.Visibility=Ui.Show(!detail);
            actions.Columns=single && actions.Children.Count>1?2:1;
            if(detail && host.IsActive && !side.IsKeyboardFocusWithin)hide.Focus();
            back.Content=ActualWidth<780?"返回":"上个中心";
        }
        internal bool Dismiss()
        {
            if(side.Visibility!=Visibility.Visible)return false;
            var key=active?.Other.Identity??current?.Identity;
            side.Visibility=Visibility.Collapsed;active=null;
            LayoutInspector();
            UpdateSelection();
            if(!host.IsActive)return true;
            if(key!=null && frames.TryGetValue(key,out var frame) && Ui.FindChild<Button>(frame) is Button source)
                source.Focus();
            else Focus();
            return true;
        }
        private Point Center=>new Point(viewport.ActualWidth/2,viewport.ActualHeight/2);
        internal void Fit()=>FitAt(0);
        private void FitAt(double anchor)
        {
            if(viewport.ActualWidth<24 || viewport.ActualHeight<24 || double.IsNaN(scene.Width) || scene.Width<1)return;
            double visible=scene.Height;
            if(state!=null && extent.Count>lastBatch)
                visible=Math.Min(visible,extent.Step*(lastBatch/2-1)+extent.CardHeight+22);
            double scale=Math.Min(1.2,Math.Min((viewport.ActualWidth-34)/scene.Width,(viewport.ActualHeight-18)/visible));
            scale=Math.Max(.46,scale);
            double limit=state==null?0:extent.Max(scale,viewport.ActualHeight);
            double top=limit>0?9-Math.Min(limit,Math.Max(0,anchor*extent.Step*scale)):(viewport.ActualHeight-scene.Height*scale)/2;
            SetMatrix(scale,(viewport.ActualWidth-(limit>0?14:0)-scene.Width*scale)/2,top);
        }
        internal void ScrollBoard(double position)
        {
            if(state==null || scroll.Maximum<=0)return;
            SetMatrix(Scale,matrix.Matrix.OffsetX,9-Math.Max(0,Math.Min(position,scroll.Maximum)));
        }
        private void BoardKey(object sender,KeyEventArgs e)
        {
            if(e.Handled || Keyboard.Modifiers!=ModifierKeys.None || diagram.Visibility!=Visibility.Visible ||
                side.IsKeyboardFocusWithin || scroll.Maximum<=0)return;
            double target=scroll.Value;
            switch(e.Key)
            {
                case Key.PageDown:target+=scroll.LargeChange;break;
                case Key.PageUp:target-=scroll.LargeChange;break;
                case Key.Home:target=0;break;
                case Key.End:target=scroll.Maximum;break;
                default:return;
            }
            ScrollBoard(target);e.Handled=true;
        }
        private void SetMatrix(double scale,double x,double y)
        {
            double limit=state==null?0:extent.Max(scale,viewport.ActualHeight);
            if(limit>0)y=Math.Min(9,Math.Max(9-limit,y));
            matrix.Matrix=new Matrix(scale,0,0,scale,x,y);
            scrolling=true;
            try
            {
                scroll.Maximum=limit;
                scroll.ViewportSize=viewport.ActualHeight;
                scroll.LargeChange=Math.Max(60,viewport.ActualHeight*.84);
                scroll.SmallChange=Math.Max(34,extent.Step*scale*.8);
                scroll.Value=Math.Max(0,Math.Min(limit,9-y));
                scroll.Visibility=Ui.Show(limit>0);
            }
            finally{scrolling=false;}
            if(state!=null)PaintBranches();
            zoom.Content=scale.ToString("P0",Info.Display);
            zoom.Help("恢复 100%");
            AutomationProperties.SetName(zoom,"缩放 "+zoom.Content+"，恢复 100%");
        }
        internal void Pan(double x,double y)
        {
            if(double.IsNaN(scene.Width))return;
            double pad=Math.Min(90,Math.Min(viewport.ActualWidth,viewport.ActualHeight)/3);
            SetMatrix(Scale,Math.Max(pad-scene.Width*Scale,Math.Min(viewport.ActualWidth-pad,x)),
                Math.Max(pad-scene.Height*Scale,Math.Min(viewport.ActualHeight-pad,y)));
        }
        internal void ZoomAt(double multiplier,Point point)=>SetZoom(Scale*multiplier,point);
        private void SetZoom(double newScale,Point anchor)
        {
            double scale=Math.Max(.35,Math.Min(2.5,newScale)),factor=scale/Scale;
            double left=anchor.X-(anchor.X-matrix.Matrix.OffsetX)*factor;
            double top=anchor.Y-(anchor.Y-matrix.Matrix.OffsetY)*factor;
            SetMatrix(scale,left,top);Pan(left,top);
        }
        internal void Shortcut(KeyEventArgs e)
        {
            if(diagram.Visibility!=Visibility.Visible)return;
            switch(e.Key)
            {
                case Key.D0:case Key.NumPad0:Fit();break;
                case Key.OemPlus:case Key.Add:ZoomAt(1.2,Center);break;
                case Key.OemMinus:case Key.Subtract:ZoomAt(1/1.2,Center);break;
                default:return;
            }
            e.Handled=true;
        }
        internal void Start(CatalogEntry entry)
        {
            history.Clear();current=entry;savedAnchor=0;savedFolder="";
            Open();
        }
        internal void Stop(){stopped=true;load?.Cancel();load=null;}
        internal void Refresh(){if(!stopped){SavePlace();Open(true);}}
        private void SavePlace(){savedFolder=expanded;savedAnchor=Anchor;}
        private void Reopen(){SavePlace();Open();}
        internal void Back()
        {
            if(expanded!=""){ReturnToGroup();return;}
            if(history.Count==0){host.CloseBoard();return;}
            (current,savedFolder,savedAnchor)=history.Pop();Open();
        }
        internal void CenterOn(CatalogEntry entry)
        {
            if(stopped || current.Identity==entry.Identity)return;
            history.Push((current,expanded,Anchor));current=entry;savedFolder="";savedAnchor=0;Open();
        }
        private async void Open(bool force=false)
        {
            load?.Cancel();
            using var work=load=new CancellationTokenSource();
            state=null;active=null;expanded="";hub=null;branches.Clear();tiles=Array.Empty<Tile>();scroll.Visibility=Visibility.Collapsed;
            scene.Children.Clear();inspector.Children.Clear();frames.Clear();checks.Clear();
            navigation.Visibility=side.Visibility=Visibility.Collapsed;
            LayoutInspector();
            back.Visibility=Ui.Show(history.Count>0);
            add.IsEnabled=false;excluded.Visibility=Visibility.Collapsed;
            subtitle.Text="正在核对  "+current.Name;
            progress.SetResourceReference(TextBlock.ForegroundProperty,"Dim");
            progress.Help("");
            progress.Text="正在核对关联…";
            UpdateSelection();
            var source=host.Data;
            try
            {
                var result=await Task.Run(()=>host.Index.Relations(source,current,work.Token,true,force),work.Token);
                if(work!=load || stopped)return;
                Present(result);
            }
            catch(OperationCanceledException){}
            catch(Exception e)
            {
                if(work!=load || stopped)return;
                subtitle.Text=current.Name;progress.Text="核对未完成";
                progress.SetResourceReference(TextBlock.ForegroundProperty,"Red");
                var note=LibraryUi.Blank("暂时无法核对此位置",Info.ShortError(e),Ui.Btn("重试",Refresh));
                note.Width=380;
                scene.Width=420;scene.Height=250;scene.Children.Clear();scene.Children.Add(note);Fit();
            }
            finally{if(load==work){load=null;UpdateSelection();}}
        }
        internal void Present(RelationRead result)
        {
            result.Items.RemoveAll(link=>host.Privacy.Hidden(link.Other));
            result.Hidden.RemoveAll(link=>host.Privacy.Hidden(link.Other));
            state=result;current=result.Center;
            subtitle.Text=state.Items.Count+" 项关联"+(state.CrossDisk>0?"   ·   "+state.CrossDisk+" 项跨盘":"");
            subtitle.Help(current.Path+"\n本次匹配 "+state.Sources+" 份记录，跳过 "+state.Skipped+" 份。");
            add.IsEnabled=!current.Offline;
            excluded.Content="已排除 "+result.Hidden.Count;
            excluded.Visibility=Ui.Show(result.Hidden.Count>0);
            active=null;side.Visibility=Visibility.Collapsed;LayoutInspector();
            expanded=savedFolder;
            Draw(null,savedAnchor);
            savedFolder="";savedAnchor=0;
            progress.Text=state.Missing>0?state.Missing+" 条未定位":state.Limited?"部分关联":state.Skipped>0?"跳过 "+state.Skipped+" 份":"";
            progress.SetResourceReference(TextBlock.ForegroundProperty,"Red");
            progress.Help(progress.Text==""?"":progress.Text+"，选择中心查看详情");
            UpdateSelection();
        }
        private void Manual()
        {
            if(!Ready)return;
            var center=current;
            host.ShowCatalogPicker("添加与“"+center.Name+"”的关联","下一步",true,async (choices,ct)=>{
                if(choices.Single().Identity==center.Identity)throw new InvalidOperationException("请选另一个文件或目录。");
                var data=host.Data;
                var verified=await Task.Run(()=>host.Index.CheckSelection(data,new[]{center,choices.Single()},ct),ct);
                if(ct.IsCancellationRequested || stopped)return;
                host.EditLink(verified[0],verified[1],"manual","我确认这两项有关联",Reopen);
            });
        }
        private void Collect()
        {
            if(!Ready || selected.Count==0)return;
            host.ChooseCollection(selected.Values.ToList(),true);
        }
        private void UpdateSelection()
        {
            organize.IsEnabled=selected.Count>0 && Ready;
            organize.Help("只将勾选的内容加入合集，原件不移动。");
            int outside=selected.Keys.Count(id=>!OnScreen(id));
            badge.Text="已选 "+selected.Count+(outside>0?" · 视野外 "+outside:"");
            badge.Visibility=Ui.Show(selected.Count>0);
            badge.Help(badge.Text);
            moveCommands.Visibility=Ui.Show(selected.Count>0);moveCommands.IsEnabled=Ready;
            syncing=true;
            foreach(var pair in checks)
            {
                pair.Value.IsChecked=selected.ContainsKey(pair.Key);
                if(frames.TryGetValue(pair.Key,out var frame))
                {
                    bool marked=selected.ContainsKey(pair.Key) || active?.Other.Identity==pair.Key;
                    frame.SetResourceReference(Border.BorderBrushProperty,marked?"SelectionEdge":"PanelEdge");
                }
            }
            syncing=false;
        }
        private void Inspect(RelationHit hit)
        {
            active=hit;
            side.Visibility=Visibility.Visible;
            evidence.ScrollToTop();actions.Children.Clear();
            var item=hit?.Other??current;
            inspector.Children.Clear();
            var top=new DockPanel();
            LibraryUi.Symbol(item.Folder?"文件夹":item.Kind,item.Identity,38,item,true).Gap(0,0,0,8).AddTo(top);
            var title=new StackPanel().AddTo(top);
            Ui.Explanation(item.Name,"SectionTitle","Ink",15).AddTo(title);
            string disk=FilePath.GetPathRoot(item.Path)?.TrimEnd('\\')??"";
            LibraryUi.Trimmed((item.Folder?"文件夹":item.Type)+"    ·    "+disk+
                (hit?.Missing==true?"":"    ·    "+Info.Bytes(item.Bytes)),12,"Sub").Gap(4).AddTo(title);
            top.Gap(0,8).AddTo(inspector);
            if(hit!=null)
            {
                bool warning=hit.Uncertain || hit.Missing || item.Offline;
                var flags=Ui.Row(Ui.Badge(hit.Label,"Accent","Pale"),
                    Ui.Badge(hit.State,warning?"Red":"Green",warning?"DangerWash":"Mint").Gap(0,0,6));
                flags.Gap(1,7).AddTo(inspector);
                Ui.Explanation(hit.Reason,"Body","Sub",13).AddTo(inspector);
                if(hit.Source!="")
                {
                    Ui.Text("依据来源","Hint","Dim",12).Gap(11,2).AddTo(inspector);
                    Ui.PathText(hit.Source).AddTo(inspector);
                }
                if(hit.Checked>0 && hit.Checked<=DateTime.MaxValue.Ticks)
                    Ui.Explanation("记录于 "+Info.Time(new DateTime(hit.Checked,DateTimeKind.Utc)),"Hint","Dim",12).Gap(8).AddTo(inspector);
            }
            else
            {
                Ui.Badge("当前中心","Accent","Pale").AddTo(inspector);
                Ui.Fact("关联",state.Items.Count+" 项").Gap(14).AddTo(inspector);
                Ui.Fact("跨盘",state.CrossDisk+" 项").Gap(6).AddTo(inspector);
                if(state.Note!="")Ui.Explanation(state.Note,"Hint").Gap(9).AddTo(inspector);
                if(state.Missing>0)Ui.Explanation(state.Missing+" 条引用未找到可靠目标，可能已改名、未扫描或不在本机。","Hint","Red").Gap(9).AddTo(inspector);
                foreach(var missing in state.Unmatched)
                    Ui.Explanation(missing,"Hint","Sub",12).Gap(5).AddTo(inspector);
                if(state.Missing>state.Unmatched.Count)
                    Ui.Explanation("另有 "+(state.Missing-state.Unmatched.Count)+" 条未定位。","Hint").Gap(4).AddTo(inspector);
                if(state.Limited || state.Skipped>0)Ui.Explanation("已核对 "+state.Sources+" 份结构化记录。"+
                    (state.Limited?"本轮已到读取上限。":"")+(state.Skipped>0?state.Skipped+" 份无法读取或缺少依据。":""),"Hint").Gap(9).AddTo(inspector);
            }
            Ui.Text("实际位置","Hint","Dim",12).Gap(11,2).AddTo(inspector);
            Ui.PathText(item.Path).AddTo(inspector);
            if(item.Offline || hit?.Missing==true)
                Ui.Explanation("仅保留上次位置，暂时不能定位。","Hint","Red").Gap(10).AddTo(inspector);
            actions.Gap(8,0,-4,-4).AddTo(inspector);
            void Offer(Button button)=>button.Gap(4,4,4,4).AddTo(actions);
            if(hit!=null)
            {
                var center=Ui.Btn("设为中心",()=>CenterOn(item),"Primary");
                center.IsEnabled=!hit.Missing;
                Offer(center);
            }
            var locate=Ui.Btn("在文件整理中定位",()=>host.LocateInFolder(item.Path,item.Volume,item.Key));
            locate.IsEnabled=!item.Offline && hit?.Missing!=true;
            Offer(locate);
            if(hit!=null)
            {
                if(hit.Manual)
                {
                    Offer(Ui.Btn("撤销人工记录",()=>host.ConfirmLibrary("撤销人工记录","移除你添加的说明，保留原来仍有依据的自动关联。",
                        "撤销记录",()=>{host.Db.SetLink(current,item,"reset");Reopen();}),"Quiet"));
                }
                else
                {
                    var confirm=Ui.Btn("确认或补充依据",()=>host.EditLink(current,item,"confirm","已核实关联",Reopen),"Quiet");
                    confirm.IsEnabled=!item.Offline && !hit.Missing && !current.Offline;Offer(confirm);
                    Offer(Ui.Btn("排除这条关联",()=>host.ConfirmLibrary("排除关联","今后不在这两个对象之间显示此连线。可以从画板下方恢复，文件与合集保持不变。",
                        "排除关联",()=>{
                            host.Db.SetLink(current,item,"hide");
                            selected.Remove(item.Identity);Reopen();
                        }),"Quiet"));
                }
            }
            LayoutInspector();UpdateSelection();
        }

        private sealed class Tile
        {
            internal RelationHit Link;
            internal string Folder="";
            internal int Count;
            internal bool Group=>Count>0;
            internal string Label=>Group?"按位置分组":Link.Label;
        }
        private static string ParentOf(CatalogEntry item)=>FilePath.GetDirectoryName(item.Path)??"";
        private int lastBatch=8;
        private int BatchSize()=>host.ActualHeight<630?4:host.ActualHeight<750?6:8;
        private void ReturnToGroup()
        {
            string folder=expanded;
            expanded="";Draw(folder);
        }
        private void Draw(string returning=null,double anchor=0)
        {
            if(state==null)return;
            scene.Children.Clear();frames.Clear();checks.Clear();branches.Clear();hub=null;
            var rows=new List<Tile>();
            int batch=lastBatch=BatchSize();
            if(expanded!="" && !state.Items.Any(r=>Info.CI.Equals(ParentOf(r.Other),expanded)))expanded="";
            if(expanded!="")
            {
                rows.AddRange(state.Items.Where(r=>Info.CI.Equals(ParentOf(r.Other),expanded)).Select(r=>new Tile{Link=r}));
            }
            else if(state.Items.Count>batch)
            {
                foreach(var group in state.Items.GroupBy(x=>ParentOf(x.Other),Info.CI))
                {
                    if(group.Count()>=3 && group.Key!="")
                        rows.Add(new Tile{Folder=group.Key,Count=group.Count(),Link=group.First()});
                    else rows.AddRange(group.Select(x=>new Tile{Link=x}));
                }
            }
            else rows.AddRange(state.Items.Select(x=>new Tile{Link=x}));
            compact=viewport.ActualWidth>0 && viewport.ActualWidth<810;
            tiles=rows.OrderByDescending(t=>t.Link.Incoming).ToArray();
            extent=new BoardExtent(tiles.Length,compact);
            if(!string.IsNullOrEmpty(returning))
            {
                int index=Array.FindIndex(tiles,it=>Info.CI.Equals(it.Group?it.Folder:ParentOf(it.Link.Other),returning));
                if(index>=0)anchor=index/2;
            }
            trail.Visibility=Ui.Show(expanded!="");
            breadcrumb.Text=expanded==""?"":FilePath.GetFileName(expanded)+"   ·   "+tiles.Length+" 项";
            breadcrumb.MaxWidth=285;breadcrumb.ToolTip=expanded;
            navigation.Visibility=Ui.Show(tiles.Length>batch || expanded!="");
            scene.Width=extent.Width;scene.Height=extent.Height;
            if(tiles.Length==0)
            {
                var note=LibraryUi.Trimmed("暂无关联",14,"Sub");
                note.Width=extent.Inner;note.TextAlignment=TextAlignment.Center;
                Put(note,(extent.Width-extent.Inner)/2,extent.Height/2+extent.Half+10);
            }
            FitAt(anchor);
            UpdateSelection();
        }
        private sealed class Branch
        {
            internal FrameworkElement Card;
            internal System.Windows.Shapes.Path Wire;
            internal Border Label;
            internal PathFigure Curve;
            internal BezierSegment Arc;
            internal double CenterY=double.NaN;
        }
        private bool OnScreen(string key)
        {
            if(!frames.TryGetValue(key,out var frame))return false;
            var box=matrix.TransformBounds(new Rect(Canvas.GetLeft(frame),Canvas.GetTop(frame),frame.Width,frame.Height));
            return box.IntersectsWith(new Rect(viewport.RenderSize));
        }
        private void PaintBranches()
        {
            if(viewport.ActualHeight<1 || extent.Width<1)return;
            var middle=extent.Center(matrix.Matrix.OffsetY,Scale,viewport.ActualHeight);
            if(hub==null)hub=Card(current,null,middle);
            else Canvas.SetTop(hub,middle.Top);
            var (start,end)=extent.Visible(matrix.Matrix.OffsetY,Scale,viewport.ActualHeight);
            foreach(int i in branches.Keys.Where(index=>index<start || index>=end).ToArray())
            {
                var branch=branches[i];
                scene.Children.Remove(branch.Card);scene.Children.Remove(branch.Wire);scene.Children.Remove(branch.Label);
                if(!tiles[i].Group)
                {
                    string id=tiles[i].Link.Other.Identity;
                    frames.Remove(id);checks.Remove(id);
                }
                branches.Remove(i);
            }
            for(int i=start;i<end;i++)
            {
                var tile=tiles[i];var box=extent.Box(i);
                bool left=i%2==0;
                var edge=new Point(left?box.Right:box.Left,box.Y+box.Height*.5);
                if(!branches.TryGetValue(i,out var branch))
                {
                    branch=Connector(tile,left);
                    branch.Card=tile.Group?(FrameworkElement)GroupCard(tile,box):Card(tile.Link.Other,tile.Link,box);
                    branches.Add(i,branch);
                }
                if(branch.CenterY==middle.Y)continue;
                branch.CenterY=middle.Y;
                double u=(edge.Y-(middle.Y+middle.Height*.5))/extent.Step;
                double ratio=.5+Math.Atan(u*.57)*.28;
                var origin=new Point(left?middle.Left:middle.Right,middle.Y+middle.Height*ratio);
                double span=edge.X-origin.X;
                branch.Curve.StartPoint=origin;
                branch.Arc.Point1=new Point(origin.X+span*.37,origin.Y);
                branch.Arc.Point2=new Point(edge.X-span*.37,edge.Y);
                branch.Arc.Point3=edge;
                Canvas.SetLeft(branch.Label,(origin.X+edge.X-branch.Label.Width)/2);
                Canvas.SetTop(branch.Label,(origin.Y+edge.Y-branch.Label.Height)/2);
            }
            UpdateSelection();
        }
        private void Put(UIElement child,double x,double y)
        {
            Canvas.SetLeft(child,x);Canvas.SetTop(child,y);scene.Children.Add(child);
        }
        private static Brush AccentFor(RelationHit hit)=>hit.Manual?Ui.Color("#0F6D60"):
            hit.Uncertain || hit.Missing?Ui.Color("#93510D"):
            hit.Type is "版本来源" or "创建工具"?Ui.Color("#744B9F"):
            hit.Type is "代理媒体" or "程序归属" or "项目依赖"?Ui.Color("#086A65"):Ui.Color("#345BA6");
        private Branch Connector(Tile item,bool left)
        {
            Brush color=item.Group?Ui.Color("#52627E"):AccentFor(item.Link);
            var path=new PathGeometry();
            var figure=new PathFigure{IsClosed=false,IsFilled=false};
            var arc=new BezierSegment{IsStroked=true};
            figure.Segments.Add(arc);path.Figures.Add(figure);
            var line=new System.Windows.Shapes.Path{Stroke=color,StrokeThickness=1.55,StrokeDashCap=PenLineCap.Round,
                Data=path,IsHitTestVisible=false,Opacity=.80};
            if(item.Group || item.Link.Uncertain || item.Link.Missing)line.StrokeDashArray=new DoubleCollection{4,3};
            Put(line,0,0);
            Panel.SetZIndex(line,-1);
            // 正文样式有固定行高。这里用自然行高，箭头独占一列，按实际宽度居中。
            var tag=new FrostPanel{BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(14),
                Height=28,IsHitTestVisible=false,Background=Ui.Color("MenuSurface"),BorderBrush=Ui.Color("PanelEdge")};
            var row=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,
                VerticalAlignment=VerticalAlignment.Center};
            var text=Ui.Text(item.Label,"Hint",null,compact?11.5:12);
            text.Foreground=SystemParameters.HighContrast?SystemColors.WindowTextBrush:color;
            text.FontWeight=FontWeights.Medium;
            text.VerticalAlignment=VerticalAlignment.Center;
            text.AddTo(row);
            if(!item.Group)
            {
                bool arrowLeft=left!=item.Link.Incoming;
                var arrow=new System.Windows.Shapes.Path{
                    Data=Geometry.Parse(arrowLeft?"M11,5 H1 M5,1 L1,5 5,9":"M1,5 H11 M7,1 L11,5 7,9"),
                    Width=12,Height=10,Stroke=text.Foreground,StrokeThickness=1.3,StrokeLineJoin=PenLineJoin.Round,
                    StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
                    VerticalAlignment=VerticalAlignment.Center,Margin=arrowLeft?new Thickness(0,0,5,0):new Thickness(5,0,0,0)};
                row.Children.Insert(arrowLeft?0:1,arrow);
            }
            tag.Child=row;
            row.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            tag.Width=Math.Min(compact?98:116,Math.Max(78,Math.Ceiling(row.DesiredSize.Width)+20));
            AutomationProperties.SetName(tag,item.Label);
            Put(tag,0,0);
            return new Branch{Wire=line,Label=tag,Curve=figure,Arc=arc};
        }
        // 整张卡只绘制一次玻璃边缘，缩放时与内容一起变换，不创建逐卡壁纸快照。
        private sealed class BoardSurface : ReflectiveBorder
        {
            private readonly GlassLens lens=new GlassLens();
            internal bool CenterCard;
            protected override void RenderSurface(DrawingContext dc)
            {
                if(ActualWidth<4 || ActualHeight<4)return;
                var area=new Rect(1,1,ActualWidth-2,ActualHeight-2);
                double radius=CornerRadius.TopLeft;
                if(!GlassArt.Active)
                {
                    dc.DrawRoundedRectangle(SystemColors.WindowBrush,MapPaint.Outline(IsKeyboardFocusWithin?
                        SystemColors.HighlightBrush:SystemColors.WindowTextBrush,1.5),area,radius,radius);
                    return;
                }
                // 画板已经用整张壁纸作底。和地图一样只保留一层浅色文字保护。
                var tint=Desk.Dark?(CenterCard?"#BA3B3B3B":"#B3222222"):(CenterCard?"#85D6EBFF":"#86F7FCFF");
                dc.DrawRoundedRectangle(MapPaint.Brush(tint),null,area,radius,radius);
                lens.Draw(dc,area,radius,VisualTreeHelper.GetDpi(this).PixelsPerDip,
                    Desk.Dark?Color.FromRgb(80,80,80):Color.FromRgb(126,172,218),area,null,true,finish:MapFinish.For(this),compact:true,projected:true);
                dc.DrawRoundedRectangle(null,MapPaint.Outline(IsKeyboardFocusWithin?Desk.FocusEdge:BorderBrush,
                    IsKeyboardFocusWithin?1.8:.8),area,radius,radius);
            }
            internal BoardSurface()
            {
                SetResourceReference(CornerRadiusProperty,"PanelRadius");
                SetResourceReference(BorderBrushProperty,"PanelEdge");
                IsKeyboardFocusWithinChanged+=(_,_)=>InvalidateVisual();
            }
        }
        private Border GroupCard(Tile item,Rect box)
        {
            var block=new StackPanel();
            var title=LibraryUi.Trimmed(FilePath.GetFileName(item.Folder).Length>0?FilePath.GetFileName(item.Folder):item.Folder,15,"Ink",true);
            Ui.Pair(title,Ui.Badge(FilePath.GetPathRoot(item.Folder).TrimEnd('\\'),"Accent","Pale")).AddTo(block);
            Ui.Pair(Ui.Text(item.Count+" 项","Hint","Sub",13),Ui.Glyph(ToolSymbol.Next,15,"Dim")).Gap(10).AddTo(block);
            var button=Ui.Btn("展开 "+item.Folder,()=>{
                expanded=item.Folder;Draw();if(host.IsActive)resetGroup.Focus();
            },"BoardAction");
            button.GotKeyboardFocus+=(s,e)=>Reveal(box);
            button.Padding=new Thickness(12,6,12,6);
            button.Content=block;button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            button.ToolTip=item.Folder;
            var panel=new BoardSurface{Width=box.Width,Height=box.Height,Child=button};
            Put(panel,box.Left,box.Top);return panel;
        }
        private void Reveal(Rect box)
        {
            var bounds=matrix.TransformBounds(box);
            double Shift(double min,double max,double limit)
            {
                if(max-min>limit-16)return (limit-max-min)/2;
                return min<8?8-min:max>limit-8?limit-8-max:0;
            }
            double dx=Shift(bounds.Left,bounds.Right,viewport.ActualWidth);
            double dy=Shift(bounds.Top,bounds.Bottom,viewport.ActualHeight);
            if(dx!=0 || dy!=0)Pan(matrix.Matrix.OffsetX+dx,matrix.Matrix.OffsetY+dy);
        }
        private Border Card(CatalogEntry item,RelationHit link,Rect box)
        {
            bool main=link==null;
            var border=new BoardSurface{Width=box.Width,Height=box.Height,CenterCard=main,Tag=item};
            var card=new Grid();
            var body=new StackPanel();
            var line=new DockPanel();
            var kind=LibraryUi.Symbol(item.Folder?"文件夹":item.Kind,item.Key,compact?27:main?38:32,item,true);
            var icon=new FrostPanel{Background=Ui.Color("ControlSurface"),CornerRadius=new CornerRadius(12),
                Padding=new Thickness(compact?2:4),Child=kind,VerticalAlignment=VerticalAlignment.Center};
            icon.Gap(0,0,0,compact?7:10).AddTo(line);
            var intro=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            string disk=Ntfs.Root(item.Path).TrimEnd('\\');
            string type=item.Offline?"离线":main?"当前中心":link.Missing || link.Uncertain?"待核实":
                item.Folder?(item.Kind==Kind.Project?"项目":"文件夹"):item.Type;
            string ink=item.Offline || link?.Missing==true?"Red":main?"Accent":link.Uncertain?"Ochre":"Sub";
            var state=Ui.Text(disk+"  "+type,"Hint",ink,compact?11.5:12.5);
            state.FontWeight=FontWeights.Medium;
            state.TextTrimming=TextTrimming.CharacterEllipsis;
            state.AddTo(intro);
            Ui.Text(link?.Missing==true?"最后位置":Info.Bytes(item.Bytes,2),"Hint","Sub",12).Gap(3).AddTo(intro);
            intro.Gap(0,0,0,17).AddTo(line);
            line.AddTo(body);
            var heading=FileNameView.Heading(item.Name,compact?13.5:main?17:15);
            heading.ToolTip=null;
            heading.Gap(compact?7:main?12:9).AddTo(body);
            var select=Ui.Btn("查看依据 "+item.Name,()=>Inspect(link),"BoardAction");
            select.Padding=new Thickness(compact?10:15,5,compact?10:15,5);
            select.Content=body;
            select.Help(item.Path+"\n"+(main?"当前中心":link.Label+" · "+link.State)+(item.Offline?" · 离线":"")+
                (link?.Missing==true?"":" · "+Info.Bytes(item.Bytes,2)));
            select.ToolTip=new ToolTip{Content=select.ToolTip,Placement=PlacementMode.Bottom,PlacementTarget=select,
                VerticalOffset=6,Background=Ui.Color("MenuSurface"),Foreground=Ui.Color("Ink")};
            select.Tag=item;select.AddTo(card);
            var check=new CheckBox{IsChecked=selected.ContainsKey(item.Identity),HorizontalAlignment=HorizontalAlignment.Right,
                VerticalAlignment=VerticalAlignment.Top,Tag=item,ToolTip="选中后可加入合集",Width=21,Height=22,Padding=new Thickness(0)};
            check.IsEnabled=link?.Missing!=true;
            AutomationProperties.SetName(check,"选择 "+item.Name);
            check.OnToggle(value=>{
                if(syncing)return;
                if(value)selected[item.Identity]=item;
                else selected.Remove(item.Identity);
                UpdateSelection();
            });
            check.Gap(10,0,0,9).AddTo(card);
            border.GotKeyboardFocus+=(s,e)=>Reveal(new Rect(Canvas.GetLeft(border),Canvas.GetTop(border),box.Width,box.Height));
            border.Child=card;
            frames[item.Identity]=border;checks[item.Identity]=check;
            Put(border,box.Left,box.Top);return border;
        }
    }
}
