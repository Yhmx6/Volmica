using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void DensityTests()
        {
            var runtime=IsolatedApp();
            var data=DenseData();
            AttachPreviewIcons(new Snapshot{Apps=data.Apps.Take(23).ToList()});
            const long gb=1L<<30;
            foreach(var disk in data.Volumes)
            {
                disk.IndexRoot=disk.Root;disk.Generation=3;disk.Breakdown.Clear();
                disk.IndexError=null;disk.NeedsCheck=false;disk.Whole=true;
                disk.SweepTime=DateTime.Today.AddHours(12).ToUniversalTime().Ticks;
                foreach(var app in data.Apps.Where(a=>a.On(disk.Id) && a.SizeOn(disk.Id)>0))
                    disk.Breakdown.Add(new StoragePart{Kind=app.Kind=="Steam 游戏"?Kind.Game:Kind.App,Owner=app.Id,
                        Role="应用本体",Title=app.Name,Bytes=app.SizeOn(disk.Id).Value,Files=60,Path=app.Roots.First().Path});
                void Extra(string kind,string name,int amount)
                {
                    disk.Breakdown.Add(new StoragePart{Title=name,Kind=kind,Bytes=amount*gb,Files=42,
                        Path=disk.Root+name,Owner=kind+"|"+disk.Id,Role="示例文件",Reason="演示用量"});
                }
                Extra(Kind.Archive,"归档",5);Extra(Kind.System,"系统组件",10);Extra(Kind.Pending,"待核对目录",3);
                Extra(Kind.Shared,"运行库",2);Extra(Kind.Docs,"项目说明",3);Extra(Kind.Media,"影像库",7);
                Extra(Kind.Project,"样片工程",12);Extra(Kind.Downloads,"下载",4);
                disk.Measured=disk.Breakdown.Sum(x=>x.Bytes);
                disk.Total=Math.Max(256*gb,disk.Measured+65*gb);
                disk.Free=disk.Available=disk.Total-disk.Measured-6*gb;
                disk.Capacity=new DiskCapacity{Reserved=gb,StorageReserve=gb/2};
            }
            var store=new Store(Dir("可用区域与密度"));
            store.Set("tileDensity","99");store.SaveSnapshot(data);
            var win=QAWindow(store);var ui=win.Home.Surface;var map=ui.Map;
            try
            {
                // 仅给离线排版夹具补齐扫描状态。实际 SQLite 读取另在文件滚动用例验证。
                foreach(var d in win.Data.Volumes){d.IndexError=null;d.NeedsCheck=false;d.CheckNote="";}
                var drive=win.Data.Volumes.First();
                void Size(int w,int h){win.Width=w;win.Height=h;Pump(250);}
                void Layout()
                {
                    Pump(140);SpinUntil(()=>!ui.LoadingObjects && map.Expanded?.Reading!=true);
                    CheckMap(ui,3);
                    var b=ui.ExpandAll;
                    Require(b.IsVisible && b.IsEnabled);
                    var pt=b.TranslatePoint(new Point(b.ActualWidth/2,b.ActualHeight/2),win);
                    Require(Ui.Parent<Button>(win.InputHitTest(pt) as DependencyObject)==b,b.Name+" 点击被挡住");
                    Require(ui.MapCaption.ActualWidth>92,"标题区过窄");
                    Require(!Descendants<Button>(ui.PageStrip).Any(x=>x.Content?.ToString().Contains("页")==true));
                }
                Case("T01 • 分类默认滚动，一屏总览无滚动条，名称、身份与用量完整",()=>{
                    Size(1360,800);ui.SelectDrive(drive.Id);Pump(120);
                    Click(map.Tiles.Single(t=>t.Node.Name==Kind.App));Layout();
                    Require(ui.IsExpanded && map.Expanded!=null && map.Expanded.ScrollableHeight>0);
                    Eq((string)ui.ExpandAll.Content,"一屏总览");
                    Click(ui.ExpandAll);Layout();
                    Require(ui.IsFitAll && map.Expanded==null && !Descendants<ScrollViewer>(map).Any());
                    Eq((string)ui.ExpandAll.Content,"滚动浏览");
                    Eq(map.Tiles.Count,map.Group.Items.Length);Eq(map.Tiles.Sum(t=>t.Node.Bytes),map.Group.Bytes);
                    Require(map.Tiles.Select(t=>t.Node.Leaf.Id).SequenceEqual(map.Group.Items.Select(x=>x.Id)));
                    Require(map.Tiles.All(t=>t.Basis==map.Group.Bytes));
                    Shot(win.Frame,"density-1");
                });
                Case("T02 • 小窗、宽窗和换肤始终一屏，后台更新复用原控件",()=>{
                    foreach(var size in new[]{(1360,600),(1360,1010),(840,545),(1920,1080)})
                    {
                        Size(size.Item1,size.Item2);Layout();
                        Eq(map.Tiles.Count,map.Group.Items.Length);Require(map.Expanded==null && ui.IsFitAll);
                    }
                    win.SetAppearance(true);Layout();
                    var initial=map.Tiles.ToArray();
                    ui.Publish(new Dictionary<string,HashSet<string>>{{drive.Id,new HashSet<string>()}});Pump(120);
                    Require(initial.SequenceEqual(map.Tiles),"同一分类不应重建方块");
                    win.SetAppearance(false);Size(1360,800);
                });
                Case("T05 • 键盘连续滚动、切换一屏恢复原位置、个性化往返保持范围",()=>{
                    Size(840,545);Click(ui.ExpandAll);Layout();
                    Require(map.Expanded!=null && ui.IsExpanded);
                    void Press(Key key)
                    {
                        var e=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(win),Environment.TickCount,key)
                            {RoutedEvent=Keyboard.PreviewKeyDownEvent};
                        ui.RaiseEvent(e);Require(e.Handled);Layout();
                    }
                    Press(Key.PageDown);
                    int original=ui.ObjectOffset;Require(original>0);
                    Click(ui.ExpandAll);Layout();Require(ui.IsFitAll);
                    Click(ui.ExpandAll);Layout();
                    Require(map.Expanded.Rendered.Any(r=>r.Id==map.Group.Items[original].Id));
                    win.Navigate(PageId.Personalization);Pump(100);win.Navigate(PageId.Home);Layout();
                    Require(map.Expanded.Rendered.Any(r=>r.Id==map.Group.Items[original].Id));
                    Press(Key.Home);Eq(ui.ObjectOffset,0);
                    Press(Key.End);Eq(map.Expanded.Rendered.Last().Id,map.Group.Items.Last().Id);
                    Press(Key.PageUp);Require(map.Expanded.VerticalOffset<map.Expanded.ScrollableHeight);
                });
                Case("T06 • 浏览阈值考虑字号、长文件名和少量余项，不覆盖旧版设置",()=>{
                    Eq(store.Number("tileDensity",-1),99L);
                    int Read(double scale,double label,int items=0)=>DiskCanvas.ReadableCount(1000,690,true,false,label,items,scale);
                    int n=Read(1,4);Require(n>Read(1.25,4) && n>Read(1,24));
                    Eq(Read(1,4,n+1),n+1);Eq(Read(1,4,n+12),n);
                    Require(DiskCanvas.ReadableCount(3800,1990,false,false,6,300,1)<=180);
                });
                Case("T07 • 跨屏滚动全部可达，一屏总览切盘保留分类，根层没有滚动条",()=>{
                    ui.SelectDrive(drive.Id);Pump();Size(1360,800);
                    Click(map.Tiles.Single(t=>t.Node.Name==Kind.App));Layout();
                    var all=map.Expanded;Eq(all.Total,map.Group.Items.LongLength);
                    Shot(win.Frame,"density-expanded");
                    var unique=new Dictionary<string,long?>();
                    for(int step=0;step<80;step++)
                    {
                        SpinUntil(()=>!all.Reading);foreach(var row in all.Rendered)unique[row.Id]=row.Bytes;
                        if(all.VerticalOffset>=all.ScrollableHeight-1)break;
                        all.PageDown();Pump(170);
                    }
                    Eq(unique.Count,map.Group.Items.Length);Eq(unique.Values.Sum(),map.Group.Bytes);
                    Require(all.Rendered.Last().Id==map.Group.Items.Last().Id);
                    Click(ui.ExpandAll);Layout();
                    Size(1920,1080);Require(map.Expanded==null && ui.IsFitAll);
                    Eq(map.Tiles.Count,map.Group.Items.Length);CheckMap(ui,3);
                    Shot(win.Frame,"density-expanded-wide");
                    ui.SwitchTab(win.Data.Volumes[1].Id);Pump(250);Require(ui.IsFitAll && ui.Level==Kind.App);
                    ui.Back();Pump(110);CheckMap(ui,3);Require(map.Overview && !ui.IsFitAll && !ui.IsExpanded);
                    Size(1360,800);
                });
                Case("T03 • 系统独立且只读，汇总可进入共享和未分类，切盘保留分类并且仍能回到首页",()=>{
                    ui.SelectDrive(VolumeScreen.EveryDisk);Pump(120);
                    Require(map.OtherUsed.ActualHeight>110 && map.OtherUsed.Focusable);
                    var split=map.Data.Split;Eq(split.Other,10*3*gb);Eq(split.Visible+split.Other,split.Used);
                    var system=map.Tiles.Single(t=>t.Node.Name==Kind.System);
                    Eq(system.Node.Bytes,33*gb);Eq(split.Reserved,3*gb);Eq(split.SystemFiles,30*gb);
                    Click(system);Pump(160);Eq(ui.Level,Kind.System);Eq(map.Tiles.Count,6);
                    Shot(win.Frame,"system-all");
                    foreach(var tile in map.Tiles)
                    {
                        Require(MapSelection.FromTile(drive,tile.Node)==null && tile.ContextMenu==null);
                        Click(tile);Pump();Require(win.PaneTitle.Text.Contains("只读"));
                        Require(Descendants<Button>(win.PaneFoot).Single().Content.ToString()=="返回地图");
                        if(tile.Node.Leaf.Source is VolumeReserve)
                        {
                            Shot(win.Frame,"system-reserve");
                            Require(Descendants<TextBlock>(win.PaneContent).Any(t=>t.Text.Contains("没有对应的文件夹")));
                        }
                        win.HideDrawer();
                    }
                    ui.SwitchTab(drive.Id);Pump(150);Eq(map.Tiles.Count,2);
                    Eq(map.Group.Bytes,11*gb);Require(ui.Back());Pump();
                    ui.SelectDrive(VolumeScreen.EveryDisk);Pump();
                    foreach(var key in new[]{Kind.Shared,Kind.Pending})
                    {
                        Click(map.OtherUsed);Pump(120);Require(win.Shade.IsVisible);
                        if(key==Kind.Shared)
                        {
                            Shot(win.Frame,"all-balance");
                            var exact=Descendants<Button>(win.PaneContent).Single(b=>AutomationProperties.GetName(b)=="查看精确字节");
                            Click(exact);Pump(65);
                            Require(Descendants<TextBlock>(win.PaneContent).Any(t=>t.IsVisible && t.Text==split.Other.Value.ToString("N0",Info.Display)+" 字节"));
                            Shot(win.Frame,"all-balance-exact");Click(exact);Pump(65);
                        }
                        var choice=Descendants<Button>(win.PaneContent).Single(b=>AutomationProperties.GetName(b)==Kind.Display(key));
                        Click(choice);Pump(150);Eq(ui.Level,key);Require(ui.IsCombined);Eq(map.Tiles.Count,3);
                        ui.SwitchTab(drive.Id);Pump(120);Eq(ui.Level,key);Eq(map.Tiles.Count,1);
                        Require(ui.Back());Pump(80);Require(map.Overview && !ui.DensityTools.IsVisible);
                        ui.SelectDrive(VolumeScreen.EveryDisk);Pump();
                    }
                    Eq(store.Jobs().Count,0);
                });
                Case("T04 • 小窗口到 4K 的分割压力，极端权重与同大小方块均无覆盖或空洞",()=>{
                    int scenarios=0;
                    foreach(var box in new[]{(480,230),(620,380),(950,640),(1460,930),(2080,1250),(3180,1970),(2450,400)})
                    foreach(int multiple in new[]{2,3})
                    foreach(int mode in new[]{0,1,2})
                    {
                        double w=box.Item1,h=box.Item2;
                        int n=multiple*Math.Max(9,Math.Min(60,(int)Math.Round(5+Math.Min(w,h*3)*Math.Min(h,w*2)/66000d)));
                        var input=Enumerable.Range(1,n).Select(i=>SpaceNode.One(new SpaceLeaf{
                            Id=i.ToString(),Category=Kind.App,Name="样本 "+i,Bytes=mode==0?1:mode==1?(i==1?1099511627776:1):4294967296L/i
                        })).ToArray();
                        double gap=multiple==3?3:5;
                        var tiles=OrderedLayout.Arrange(input,w,h,false,gap,true);
                        Eq(tiles.Length,n);
                        for(int i=0;i<n;i++)
                        {
                            var r=tiles[i].Square;
                            Require(r.Width>=41 && r.Height>=35 && r.Left>=0 && r.Top>=0 && r.Right<=w && r.Bottom<=h,
                                $"{w}×{h} #{i} 方块越界或过小 {r}");
                            for(int j=0;j<i;j++)Require(!r.IntersectsWith(tiles[j].Square));
                        }
                        Require(Math.Abs(tiles.Sum(t=>t.Slot.Width*t.Slot.Height)-w*h)<.01);
                        if(mode==2 && n>=40)
                            Require(tiles[0].Slot.Width*tiles[0].Slot.Height>=2*tiles[n-1].Slot.Width*tiles[n-1].Slot.Height);
                        scenarios++;
                    }
                    Eq(scenarios,42);
                });
            }
            finally{win.ForceExit();Pump();runtime.Shutdown();}
        }
    }
}
