using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace SpaceManager
{
    public partial class VolumeScreen
    {
        internal bool WarmAppBands()
        {
            if(!IsCombined || !IsVisible || !Map.IsVisible || Map.CategoryOnly || !Map.Overview || Level!="" ||
                Searching || Comparing || Analysis!=null || !GlassArt.Active || SystemParameters.HighContrast ||
                Map.Resizing || FirstViewport() is not Size viewport || Map.Data?.Reusable!=true ||
                Map.Data.Group(Kind.App) is not SpaceNode apps || apps.Items.Length<=ReadableLimit(apps,viewport))
                return false;
            return Map.PrepareApps(apps,viewport,Host.MapStyle);
        }
    }

    internal sealed partial class DiskCanvas
    {
        // 交互事件在 Attach 时已经捕获盘身份。只还原同一个已过滤模型、同一组行的整层，
        // 不跨盘重绑按钮，也不复用滚动器、文件查询、拖放中或带弹出菜单的控件。
        private sealed class DriveLayer
        {
            internal DriveData Model;
            internal SpaceNode Section;
            internal SpaceLeaf[] Rows;
            internal bool Fit;
            internal SpaceTile[] Buttons;
            internal PileLayer Panel;
            internal GlassField Lighting;
            internal bool Matches(DiskCanvas map)=>Model.Reusable && Model==map.Data &&
                Section==map.Group && Rows==map.PageObjects && Fit==map.FitAll;
        }
        private readonly List<DriveLayer> parked=new List<DriveLayer>();
        private DriveLayer attached;
        // 仅给可停放的、小型一屏应用/游戏页复用绘制命令。普通浏览和大视图不增设缓存。
        internal bool HasReusableGrid=>FitAll && attached!=null && attached.Panel==Layer &&
            attached.Model.Reusable && attached.Rows is { Length:<=48 };
        // 只保留最近一次软件分类顶部已排版的几带。滚动器、滚动位置、在途请求和
        // 文件/项目明细都不缓存。回到同一盘、同一份已过滤的对象数组才复用交互控件。
        private sealed class FirstBands
        {
            internal DriveData Model;
            internal SpaceLeaf[] Rows;
            internal Dictionary<int,PileLayer> Layers;
        }
        private FirstBands opening,retained;

        // 只为已过滤的全部磁盘总览预备一个首屏。预量的滚动器与方块都不挂入窗口，
        // 只有实际导航再次核对模型和视口后，才由 Expand 安装交互。
        private sealed class AppPreview
        {
            internal DriveData Model;
            internal SpaceNode Group;
            internal MapFinish Finish;
            internal bool Dark;
            internal Size View;
            internal double Dpi;
            internal TileSpot[] Slots;
            internal ExpandedLayout Layout;
            internal ExpandedMap Viewer;
            internal Dictionary<SpaceLeaf,SpaceTile> Tiles=new();
            internal int Painted,VisibleCount;
            internal bool Matches(DiskCanvas map,SpaceNode group,Size view,double dpi,MapFinish finish)=>
                Model.Reusable && Model==map.Data && Group==group && View==view && Dpi==dpi &&
                Dark==Desk.Dark && Finish==finish && GlassArt.Active && !SystemParameters.HighContrast;
        }
        private AppPreview preview;
        internal void DiscardPreview()=>preview=null;
        internal bool PrepareApps(SpaceNode apps,Size viewport,MapFinish finish)
        {
            if(retained?.Rows==apps.Items && retained.Model==Data)return false;
            if(Data.Disk.Id!=VolumeScreen.EveryDisk || apps.Items.Length==0)return false;
            if(finish.Mode is not ("default" or "picture"))return false;
            var area=Plot(viewport);
            double dpi=VisualTreeHelper.GetDpi(this).PixelsPerDip;
            if(preview?.Matches(this,apps,area.Size,dpi,finish)!=true)
            {
                var layout=new ExpandedLayout(ExpandedMap.InnerWidth(area.Width),apps.Items.Length,apps.Items);
                int last=layout.At(area.Height);
                if(Math.Min((last+1)*layout.PerBand,apps.Items.Length)>96 || area.Width*area.Height*dpi*dpi>4200000)
                {DiscardPreview();return false;}
                var slots=Enumerable.Range(0,last+1).SelectMany(i=>layout.Spots(i)).ToArray();
                // 最后一带可能只露出一行。其余按钮仍有名称和图标请求，像素材质推迟到展开后。
                int visible=layout.FirstViewCount(slots,area.Height);
                preview=new AppPreview{Model=Data,Group=apps,Finish=finish,Dark=Desk.Dark,View=area.Size,Dpi=dpi,
                    Layout=layout,Slots=slots,VisibleCount=visible};
                return true;
            }
            var batch=preview;
            // 单独一个空闲回合展开滚动条模板。容器离树，没有挂到窗口，没有启用计时器或装入
            // 方块。仅限同一应用首屏使用一次，返回时仍只停放顶部的方块。
            if(batch.Viewer==null)
            {
                var viewer=new ExpandedMap(apps.Items.Length,0,null,Tiles,CreateExpandedTile,
                    apps.Items,0,null,0,null,UpdateExpandedTile,null);
                viewer.PrepareViewport(batch.View,batch.Layout);
                batch.Viewer=viewer;
                return true;
            }
            if(batch.Painted==batch.VisibleCount && batch.Tiles.Count==batch.Slots.Length)
            {
                if(batch.Viewer.PrepareBand(batch.Layout,batch.Slots.Length,batch.Tiles))return true;
                // 最后一个空闲回合单独准备侧栏文字。布局变化时按实际尺寸重新绘制。
                double w=area.Left,h=viewport.Height-w;
                if(!Compact && w>=24 && h>=65 && CompareGroup!=null)
                {
                    ReadCategory(null,w,h,dpi,Desk.Ink,apps,DistributionFor(apps));
                    if(Field!=null && !Sliding && !finish.Opaque && finish.Shine>0 && !Desk.Dark)
                    {
                        PreviousField=Field.ShiftDown(RenderSize.Height-viewport.Height,PreviousField);
                        GlassLens.PreparePanelEdge(new Rect(4,4,w-8,h-8),dpi,CategoryGlass.For(Kind.App,false).SolidColor,PreviousField);
                        GlassLens.PreparePanelEdge(new Rect(4,h+4,w-8,w-8),dpi,FreeTint,PreviousField);
                    }
                }
                return false;
            }
            long start=Stopwatch.GetTimestamp();
            // 图标先请求，后续空闲回合再画。到期仍未解码的图标由原有票据机制补齐。
            for(int i=0;i<6 && Stopwatch.GetElapsedTime(start).TotalMilliseconds<5;i++)
            {
                if(batch.Tiles.Count<batch.Slots.Length)
                {
                    int n=batch.Tiles.Count;
                    var row=apps.Items[n];
                    var tile=new SpaceTile(SpaceNode.One(row),Desk.Focus,false,false){Basis=apps.Bytes??0,CanvasOwner=this};
                    tile.Place(batch.Slots[n]);
                    // 预备时沿用目标分类的占比和辅助文字，交互仍在实际展开时绑定。
                    DescribeTile(tile,tile.Node,openingGroup:apps);
                    batch.Tiles.Add(row,tile);
                }
                else if(batch.Painted<batch.VisibleCount)
                    batch.Tiles[apps.Items[batch.Painted++]].PrepareAppFace(dpi,finish);
                else break;
            }
            return true;
        }
        private AppPreview TakePreview(SpaceNode group,Size view,int anchor)
        {
            var prior=preview;
            preview=null;
            if(prior==null || anchor!=0 || Resizing ||
                !prior.Matches(this,group,view,VisualTreeHelper.GetDpi(this).PixelsPerDip,MapFinish.For(this)))return null;
            return prior;
        }
        private void TrackFirstBands(DriveData data,string level,SpaceLeaf[] items)
        {
            if(data.Reusable && items!=null && (level is Kind.App or Kind.Game))
                opening=new FirstBands{Model=data,Rows=items};
        }
        private void ParkFirstBands()
        {
            var prior=opening;
            opening=null;
            if(Expanded==null || prior==null || !prior.Model.Reusable || !Overview || prior.Model!=Data ||
                Expanded.VerticalOffset>.1 || Tiles.Any(t=>t.IsMouseCaptured || t.Lifted || t.IsKeyboardFocusWithin ||
                    t.ContextMenu?.IsOpen==true))return;
            prior.Layers=Expanded.FirstBands();
            if(prior.Layers.Count>0)retained=prior;
        }
        private Dictionary<int,PileLayer> TakeFirstBands(DriveData data,string level,SpaceLeaf[] items,int anchor)
        {
            if(retained==null)return null;
            if(!retained.Model.Reusable){retained=null;return null;}
            if(anchor!=0 || retained.Model!=data || retained.Rows!=items || level is not (Kind.App or Kind.Game))return null;
            var layers=retained.Layers;
            retained=null;
            return layers;
        }
        internal void DropDriveLayers()
        {
            ResetReadings();
            PreviousField=null;
            Expanded?.DropRecent();
            DiscardPreview();
            opening=retained=null;
            attached=null;
            parked.Clear();
        }
        private bool CanKeepLayer()=>Data?.Reusable==true && !CategoryOnly && !Compact && Results==null &&
            Remainder==null && (Overview && PageObjects==null ||
                Group?.Name is Kind.App or Kind.Game && PageObjects==Group.Items && PageObjects.Length<=48);

        private void ParkLayer()
        {
            parked.RemoveAll(item=>!item.Model.Reusable);
            var prior=attached;
            attached=null;
            if(prior==null || !prior.Model.Reusable || Layer!=prior.Panel || Layer.Parent!=this ||
                prior.Buttons.Any(t=>t.IsMouseCaptured || t.Lifted || t.ContextMenu?.IsOpen==true))return;
            prior.Lighting=Field;
            parked.Insert(0,prior);
            if(parked.Count>4)parked.RemoveAt(4);
        }

        private bool RestoreLayer()
        {
            if(motion || !CanKeepLayer())return false;
            int index=parked.FindIndex(item=>item.Matches(this));
            if(index<0)return false;
            attached=parked[index];
            parked.RemoveAt(index);
            Layer=attached.Panel;
            Tiles.AddRange(attached.Buttons);
            if(attached.Lighting!=Field)
                foreach(var tile in Tiles)tile.InvalidateVisual();
            Children.Add(Layer);
            return true;
        }

        private PileLayer CreateLayer()
        {
            // PileLayer 长期引用其按钮列表。为可复用层保留独立数组，避免下一次 Tiles.Clear 改变旧层。
            if(!CanKeepLayer() || Tiles.Count==0)return new PileLayer(Tiles,motion);
            var buttons=Tiles.ToArray();
            var layer=new PileLayer(buttons,motion);
            attached=new DriveLayer{Model=Data,Section=Group,Rows=PageObjects,Fit=FitAll,Buttons=buttons,Panel=layer};
            return layer;
        }
    }
}
