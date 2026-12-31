using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace SpaceManager
{
    public partial class MainWindow
    {
        internal PrivateSpace Privacy {get;private set;}=PrivateSpace.Empty;
        internal void AddPrivacy(ContextMenu menu,Func<PrivateItem> resolve)
        {
            if(resolve()?.Valid!=true)return;
            if(menu.Items.Count>0)menu.Items.Add(new Separator());
            var entry=new MenuItem{Header="移入隐私空间",ToolTip="仅在 Volmica 内隐藏。原文件不动，可在设置中移出。"};
            entry.Click+=(s,e)=>Try(()=>{
                var item=resolve();
                if(item?.Valid!=true){Toast("此项目已变化，请重新选择。",true);return;}
                ChangePrivacy(item,false);
            });
            menu.Items.Add(entry);
        }
        internal void ChangePrivacy(PrivateItem item,bool remove)
        {
            if(!Idle())return;
            var updated=Privacy.Update(Db,Data,item,remove);
            if(updated==Privacy)return;
            ApplyPrivacy(updated);
            if(remove)ShowPrivateSpace();
            Toast(remove?"已恢复显示":"已隐藏，可在“设置”里的“隐私空间”移出。");
        }
        private void RefreshMappedPrivacy()
        {
            if(!Privacy.Active || shuttingDown || closeAfter)return;
            var current=Db.Get(PrivateSpace.Setting);
            if(current!=Info.Json(Privacy.Items))ApplyPrivacy(PrivateSpace.Read(current,Data));
        }
        private void ApplyPrivacy(PrivateSpace updated)
        {
            Privacy=updated;
            Index?.ClearSearchCache();
            GlassLens.ClearEdges();
            InvalidatePages();
            // 数据及扫描结果完整保留。停止可能显示旧图像的转场，再重建当前视图。
            StopTransitions();
            if(views.TryGetValue(PageId.Home,out var map))
                ((HomeView)map).Surface.PrivacyChanged();
            if(views.TryGetValue(PageId.Files,out var files))((FilesView)files).PrivacyChanged();
            Reload();
        }
        internal void ShowPrivateSpace()
        {
            HideToast();
            var body=new StackPanel();
            Ui.Explanation("仅在本程序中隐藏。原文件不移动、不加密，无需验证。","Body","Ink",14)
                .Gap(2,10).AddTo(body);
            if(Privacy.Damaged)
                Ui.Explanation("暂时无法读取隐藏清单，原记录已保留。","Body","Ochre").Gap(16).AddTo(body);
            else if(!Privacy.Active)
            {
                var note=Ui.Text("还没有隐藏的项目","SectionTitle","Ink",16).Gap(36,6).AddTo(body);
                note.TextAlignment=TextAlignment.Center;
                Ui.Explanation("右键点击具体方块，选择“移入隐私空间”。").AddTo(body).TextAlignment=TextAlignment.Center;
            }
            else
            {
                var query=Ui.Edit("","搜索隐私空间");
                LibraryUi.Search(query,"搜索隐私空间").Gap(5,8).AddTo(body);
                AutomationProperties.SetName(query,"搜索隐私空间");
                var list=new StackPanel().AddTo(body);
                void Fill()
                {
                    list.Children.Clear();
                    string text=SearchText.Key(query.Text.Trim());
                    foreach(var item in Privacy.Items.Where(i=>text=="" ||
                        SearchText.Contains(i.Name,text) || SearchText.Contains(Kind.Display(i.Category),text)))
                    {
                        var words=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
                        var name=Ui.Text(item.Name,"Hint","Ink",14).AddTo(words);
                        name.FontWeight=FontWeights.SemiBold;
                        name.TextWrapping=TextWrapping.NoWrap;
                        name.TextTrimming=TextTrimming.CharacterEllipsis;
                        name.ToolTip=item.Name;
                        var disk=Data.Drive(item.Volume);
                        string detail=Kind.Display(item.Category);
                        if(item.Volume!="")detail+="  ·  "+(disk?.Online==true?disk.Name:"原盘离线");
                        if(item.Bytes.HasValue)detail+="  ·  "+Desk.Amount(item.Bytes);
                        var sub=Ui.Text(detail,"Hint","Dim",12.5).Gap(4,0).AddTo(words);
                        if(item.Location!="")sub.ToolTip=item.Location;
                        var restore=Ui.Btn("移出",()=>Try(()=>ChangePrivacy(item,true)),"Quiet").Gap(0,0,10,0);
                        restore.MinWidth=70;restore.VerticalAlignment=VerticalAlignment.Center;
                        AutomationProperties.SetName(restore,"移出 "+item.Name);
                        var row=new DockPanel();
                        var material=CategoryGlass.For(item.Category,Desk.Dark);
                        var symbol=new Image{Width=22,Height=22,Source=new DrawingImage(material.Mark),
                            Stretch=Stretch.Uniform};
                        var badge=new Border{Width=40,Height=40,CornerRadius=new CornerRadius(12),
                            Margin=new Thickness(0,0,12,0),Background=material.Body,Child=symbol};
                        badge.AddTo(row);words.AddTo(row);
                        Ui.Card(Ui.Pair(row,restore),12).Gap(6,0).AddTo(list);
                    }
                    if(list.Children.Count==0)Ui.Explanation("没有匹配的项目").Gap(12).AddTo(list);
                }
                query.TextChanged+=(s,e)=>Fill();Fill();
            }
            ShowPanel("隐私空间",body,width:470,key:"privacy");
        }
    }

    public partial class VolumeScreen
    {
        internal void PrivacyChanged()
        {
            Reveal.Stop();Slide.Stop();Zoom.Stop();
            StopObjectPage();
            // 即便当前正在设置页，旧的滚动分带也不能继续加载或在返回时复用。
            objectPrivacy=null;
            Map.Expanded?.Stop();
            readingDirectory?.Cancel();
            positions.Clear();
            if(Analysis!=null && (Host.Privacy.Owner(Analysis.Owner,Analysis.Volume) ||
                Host.Privacy.Path(Analysis.Volume,Analysis.Path,Analysis.Key)))
            {CloseAnalysis();Level="";tail=false;}
        }
        private void PrivacyMenu(SpaceTile tile,string scope)
        {
            // 常规应用方块在右击或键盘菜单事件中即时构造完整的应用菜单。
            // 只有比较图与非应用对象需要在自己的菜单上追加这个入口。
            if(tile.Node.Leaf==null || tile.Node.Leaf.App!=null && tile.CanvasOwner?.CategoryOnly!=true)return;
            PrivateItem Item()=>PrivateItem.From(tile.Node.Leaf,scope);
            if(Item()?.Valid!=true)return;
            tile.ContextMenu??=new ContextMenu();
            Host.AddPrivacy(tile.ContextMenu,Item);
        }
    }
}
