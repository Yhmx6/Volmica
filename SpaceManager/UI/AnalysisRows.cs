using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SpaceManager
{
    public partial class VolumeScreen
    {
        private ScrollingRows results;
        private int resultWidth;
        private int WidthClass => ActualWidth < 780 ? 0 : ActualWidth < 1020 ? 1 : 2;

        private bool NavigateResults(KeyEventArgs e)
        {
            if(Keyboard.Modifiers!=ModifierKeys.None || !ReadingArea.IsEnabled ||
               !ReadingArea.IsVisible || VisiblePage==null || results==null)return false;
            if(e.Key is not (Key.Up or Key.Down or Key.Home or Key.End))return false;
            if(Searching && Find.IsKeyboardFocusWithin)
            {
                if(e.Key!=Key.Down || Analysis.Query!=Find.Text)return false;
                results.Go(0,true);return true;
            }
            if(!results.RowFocused && !results.IsKeyboardFocusWithin)return false;
            int index=results.RowFocused?results.FocusIndex:results.Range.First;
            if(e.Key==Key.Up && index==0 && Searching)return Find.Focus();
            int delta=e.Key switch{Key.Home=>-VisiblePage.Total,Key.End=>VisiblePage.Total,Key.Up=>-1,_=>1};
            results.Go(RowRange.Target(VisiblePage.Total,index,delta),true);
            return true;
        }

        private Button OrderButton(NavFrame frame)
        {
            var order = LibraryUi.Compact(frame.ByName ? "名称排序" : "占用排序", () =>
            {
                frame.ByName = !frame.ByName;
                frame.Page = 0;
                frame.ScrollY = 0;
                frame.Focus = "";
                RefreshAnalysis();
            });
            order.Content = Ui.Row(Ui.Text(frame.ByName ? "名称" : "占用", "Body", "Sub", 13),
                Ui.Glyph(frame.ByName ? ToolSymbol.Up : ToolSymbol.Down, 14, "Sub").Gap(0, 0, 5));
            order.Help((frame.Mode == "search" ? "先应用和分类，再文件与目录。组内" : "") +
                (frame.ByName ? "按名称排序，切换为按占用" : "按占用排序，切换为按名称"));
            return order;
        }

        private Button AccelerateButton(NavFrame frame,AnalysisPage page) =>
            LibraryUi.Compact("加速搜索",async ()=>
            {
                if(Analysis!=frame || VisiblePage!=page || frame.Query!=Find.Text)return;
                var message=await Host.Run("加速搜索",(token,progress)=>
                    Host.Index.AccelerateSearch(token,progress)==0?"搜索索引已就绪。":"搜索索引已更新。");
                if(message==null || !IsLoaded)return;
                Host.Toast(message);
                if(Analysis==frame && frame.Query==Find.Text)RefreshAnalysis(true);
            }).Help("用本机已保存的名称加速旧索引搜索。需要额外空间，不重新扫描磁盘，可取消。");

        private void SearchHeader(DockPanel layout, NavFrame frame, AnalysisPage page)
        {
            UIElement controls = OrderButton(frame);
            if(page.CanAccelerate)controls=Ui.Row(AccelerateButton(frame,page),controls);
            var heading = LibraryUi.Trimmed("全部磁盘  ·  " + page.Total.ToString("N0") + " 项", 13, "Sub", true);
            heading.Help(page.Note);
            var top = Ui.Pair(heading, controls).Gap(0, 4, 9, 0);
            DockPanel.SetDock(top, Dock.Top);
            top.AddTo(layout);
        }

        private static bool UnchargedLink(AnalysisRow row) => !row.Directory && row.Mode != "app" &&
            row.Role?.EndsWith("硬链接 · 未重复计入", StringComparison.Ordinal) == true;

        private FrameworkElement ResultMark(AnalysisRow row)
        {
            bool app = row.Mode == "app" || row.Mode == "places" && row.Category is Kind.Game or Kind.App;
            var kind = app ? ToolSymbol.Brand : new FileRow { Name = row.Name, Folder = row.Directory, Link = UnchargedLink(row) }.Symbol;
            return Ui.Glyph(kind, app ? 21 : 19, "Sub").Gap(0, 0, 0, 12);
        }

        private FrameworkElement SearchLine(AnalysisRow row)
        {
            bool app = row.Mode == "app";
            bool offline = !app && Host.Data.Drive(row.Volume)?.Online == false;
            bool link = UnchargedLink(row);
            var group = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            FileNameView.Heading(row.Name, 14).AddTo(group);
            string folder = String.IsNullOrEmpty(row.Path) ? "" : Path.GetDirectoryName(row.Path) ?? "";
            string caption = app ? row.Reason : folder;
            if (String.IsNullOrWhiteSpace(caption)) caption = row.Role;
            FileNameView.Subline(caption).Gap(1).AddTo(group);

            string role = (app ? Host.Data.Get(row.Owner)?.Kind ?? row.Role : row.Role) ?? "";
            if (!app)
            {
                int split = role.IndexOf(" · ", StringComparison.Ordinal);
                if (split >= 0) role = role.Substring(split + 3);
            }
            string state = row.Blocked ? "无法核实" : offline ? "离线" : "";
            if (link) state += (state.Length == 0 ? "" : " · ") + "硬链接";
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (WidthClass > 0 || state.Length != 0)
            {
                var type = LibraryUi.Trimmed(state.Length > 0 ? state : role, 12.5,
                    offline || row.Blocked ? "Red" : "Dim");
                type.Width = WidthClass == 2 ? 168 : WidthClass == 1 ? 124 : 87;
                type.Help(row.Role);
                type.Gap(0, 0, 12, 0).AddTo(right);
            }
            var size = LibraryUi.Trimmed(link ? "未重复计入" : Desk.Amount(row.Bytes), 13, link ? "Dim" : "Ink");
            size.Width = WidthClass == 0 ? 90 : 109;
            size.TextAlignment = TextAlignment.Right;
            size.AddTo(right);
            return Ui.Pair(group, right);
        }
    }
}
