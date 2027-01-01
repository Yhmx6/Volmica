using System;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace SpaceManager
{
    public partial class MainWindow
    {
        // 父页保持在同一棵可视树上，不重建列表、滚动位置或正在加载的关联。
        private sealed record ObjectParent(Grid Root,GlassSheet Sheet,Border Shadow,ContentControl Content,
            Border Footer,ScrollViewer Scroll,TextBlock Title,Button Close,CancellationTokenSource Token,
            IInputElement Focus,string Owner);
        private ObjectParent objectParent;

        private void OpenObjectLayer(Installed app,string owner,string name)
        {
            if(objectParent!=null || panelKey!="sheet:object" || !Shade.IsVisible || Privacy.Owner(owner))return;
            var root=drawerRoot;
            EndFade();
            objectParent=new(root,Drawer,SheetShadow,PaneContent,PaneFoot,PaneScroll,PaneTitle,Dismiss,
                sheetToken,Keyboard.FocusedElement,owner);
            root.IsEnabled=false;
            sheetToken=null;
            PaneContent=NewPane();
            Drawer=null;
            try
            {
                EnsureDrawer();
                var overlay=drawerRoot;
                ((Border)overlay.FindName("PanelWash")).Background=MapPaint.Brush(Desk.Dark?"#62000000":"#23152D49");
                KeyboardNavigation.SetTabNavigation(overlay,KeyboardNavigationMode.Cycle);
                KeyboardNavigation.SetControlTabNavigation(overlay,KeyboardNavigationMode.Cycle);
                if(app!=null)InspectApp(app,Index.Exists?4:3);
                else ShowOwnership(owner,name);
                if(PaneContent.Content==null){RestoreObjectLayer(true);return;}
                Drawer.Capture(RelationHost.IsVisible?RelationHost:ContentArea);
                FadeView(Drawer);
            }
            catch
            {
                RestoreObjectLayer(true);
                throw;
            }
        }

        private void LayoutObjectLayer()
        {
            if(objectParent is not { } parent || Drawer==null)return;
            double width=ActualWidth;
            parent.Sheet.MaxWidth=DrawerLimit;
            // 宽窗并排，同时保留空间计量作对照。窄窗保留母页左缘，关闭后原位继续。
            bool beside=width>=parent.Sheet.Width+Drawer.Width+54;
            double inset=beside?(width-parent.Sheet.Width-Drawer.Width-16)/2:12;
            parent.Sheet.HorizontalAlignment=parent.Shadow.HorizontalAlignment=HorizontalAlignment.Left;
            parent.Sheet.Margin=new Thickness(inset,12,0,20);
            if(Drawer.HorizontalAlignment==HorizontalAlignment.Right)
            {
                Drawer.MaxWidth=Math.Min(DrawerLimit,width-54);
                Drawer.Margin=new Thickness(0,8,inset,12);
                Dismiss.ToolTip="返回空间详情   Esc";
                AutomationProperties.SetName(Dismiss,"返回空间详情");
            }
        }

        private bool RestoreObjectLayer(bool focus)
        {
            if(objectParent is not { } parent)return false;
            objectParent=null;
            Wheel.Stop();EndFade();
            StopSheet();
            if(panelKey.StartsWith("verify:",StringComparison.Ordinal))checkingCapacity?.Cancel();
            if(Drawer!=null)
            {
                Drawer.Release();
                PaneContent.Content=null;
                PaneFoot.Child=null;
                CancelQuestion();StopSpaceTool();
                Shade.Children.Remove(drawerRoot);
            }
            drawerRoot=parent.Root;
            Drawer=parent.Sheet;SheetShadow=parent.Shadow;PaneContent=parent.Content;PaneFoot=parent.Footer;
            PaneScroll=parent.Scroll;PaneTitle=parent.Title;Dismiss=parent.Close;sheetToken=parent.Token;
            panelKey="sheet:object";
            Drawer.HorizontalAlignment=SheetShadow.HorizontalAlignment=HorizontalAlignment.Center;
            Drawer.Margin=new Thickness(16,12,16,20);
            parent.Root.IsEnabled=true;
            if(focus && IsActive)
            {
                if(parent.Focus is UIElement {IsVisible:true,IsEnabled:true} element)element.Focus();
                else Dismiss.Focus();
            }
            return true;
        }
    }
}
