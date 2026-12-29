using System.Collections.Generic;
using System.Linq;

namespace SpaceManager
{
    internal sealed partial class DiskCanvas
    {
        // 交互事件在 Attach 时已经捕获盘身份。只还原同一个已过滤模型、同一组行的整层，
        // 不跨盘重绑按钮，也不复用虚拟滚动、文件查询、拖放中或带弹出菜单的控件。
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
        internal void DropDriveLayers()
        {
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
