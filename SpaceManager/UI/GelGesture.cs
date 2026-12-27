using System.Windows;
using System.Windows.Input;

namespace SpaceManager
{
    public partial class VolumeScreen
    {
        internal GelCarry Carry { get; private set; }
        private bool LocalHold => Carry is { Local: true, Returning: false };
        private bool capturedHere;

        // 汇总页的应用没有可投放的卷。这里只接收指针和释放，不构造拖放包。
        private void ConnectLocalHold(SpaceTile tile)
        {
            if (tile.Node.Leaf?.Category is not (Kind.App or Kind.Game)) return;
            tile.PreviewMouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount != 1 || !CanHold(tile)) return;
                armed = tile;
                down = e.GetPosition(this);
            };
            tile.LostMouseCapture += (s, e) => { if (armed == tile) armed = null; };
            tile.PreviewMouseLeftButtonUp += (s, e) => { if (armed == tile) armed = null; };
            tile.PreviewMouseMove += (s, e) =>
            {
                if (armed != tile || !tile.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
                var point = e.GetPosition(this);
                var delta = point - down;
                if (System.Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    System.Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                armed = null;
                if (!CanHold(tile) || !CaptureMouse()) return;
                capturedHere = true;
                e.Handled = true;
                try { StartHold(tile, point); }
                finally { if (!LocalHold) ReleaseHoldCapture(); }
            };
        }

        internal bool CanHold(SpaceTile tile) =>
            GelPane.Active && IsCombined && !Searching && !Comparing && Analysis == null &&
            !Map.Overview && !Host.Busy && !HasDrag && !Host.Shade.IsVisible && IsVisible &&
            tile is { IsVisible: true, Line: false } && !tile.Lifted && Map.IsAncestorOf(tile) &&
            tile.Spot.Square.Width >= 21 && tile.Spot.Square.Height >= 21 &&
            tile.Node.Leaf?.Category is Kind.App or Kind.Game;

        internal void StartHold(SpaceTile tile, Point pointer)
        {
            if (!CanHold(tile)) return;
            BeginCarry(tile, pointer, true);
        }

        private void BeginCarry(SpaceTile tile, Point p, bool local)
        {
            EndCarry(Carry);
            Carry = new GelCarry(this, tile, local);
            DragLayer.Children.Add(Carry);
            Carry.Move(p);
        }

        private void ReleaseHoldCapture()
        {
            if (!capturedHere) return;
            capturedHere = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
        }

        internal void ReturnCarry()
        {
            ReleaseHoldCapture();
            if (Carry != null && !Carry.Return()) EndCarry(Carry);
        }

        internal void EndCarry(GelCarry item)
        {
            if (item == null || Carry != item) return;
            Carry = null;
            item.Finish();
            DragLayer.Children.Remove(item);
            ReleaseHoldCapture();
        }

        internal bool CancelGestureKey(KeyEventArgs e)
        {
            if (Carry == null || (!Carry.Local && !Carry.Returning)) return false;
            bool cancel = e.Key == Key.Escape;
            EndCarry(Carry);
            if (cancel) e.Handled = true;
            return cancel;
        }

        private void InstallGestures()
        {
            PreviewMouseMove += (s, e) =>
            {
                if (!LocalHold) return;
                e.Handled = true;
                if (e.LeftButton == MouseButtonState.Pressed) Carry.Move(e.GetPosition(this));
                else ReturnCarry();
            };
            PreviewMouseLeftButtonUp += (s, e) =>
            {
                if (!LocalHold) return;
                e.Handled = true;
                ReturnCarry();
            };
            LostMouseCapture += (s, e) =>
            {
                if (capturedHere && e.OriginalSource == this) EndCarry(Carry);
            };
            PreviewMouseWheel += (s, e) => EndCarry(Carry);
            IsVisibleChanged += (s, e) => { if (!IsVisible) EndCarry(Carry); };
            Unloaded += (s, e) => EndCarry(Carry);
            Host.PreviewMouseDown += (s, e) => EndCarry(Carry);
            Host.Shade.IsVisibleChanged += (s, e) => { if (Host.Shade.IsVisible) EndCarry(Carry); };
            Host.Deactivated += (s, e) => EndCarry(Carry);
        }
    }
}
