using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Media;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void ThemePreferences()
        {
            string directory = Dir("旧版外观");
            var db = new Store(directory);
            db.Set("night", "0");
            var win = QAWindow(db);
            try
            {
                Eq(Appearance.Skin, SkinKind.Glass);
                Require(!Desk.Dark, "旧版浅色选择被新库默认值覆盖");
                win.SetAppearance(true);
            }
            finally { win.ForceExit(); Pump(); }

            Appearance.Apply(SkinKind.Glass, false);
            using var reopened = new Store(directory);
            Appearance.Load(reopened);
            Require(Desk.Dark && Appearance.Skin==SkinKind.Glass);
        }

        private static void ThemeInteraction(MainWindow win)
        {
            var previous=Appearance.Skin;
            bool disabled=win.Db.Flag("disableMotion");
            try
            {
                win.Navigate(PageId.Personalization);
                Pump();
                void SelectMode(bool night)
                {
                    var box=Descendants<RadioButton>(win.ContentArea)
                        .Single(b=>b.GroupName=="ModeChoice" && Equals(b.Content,night?"深色":"浅色"));
                    var peer=new RadioButtonAutomationPeer(box);
                    ((ISelectionItemProvider)peer.GetPattern(PatternInterface.SelectionItem)).Select();
                    Require(box.IsChecked==true);
                }
                bool dark=Desk.Dark;
                SelectMode(!dark);
                Eq(Desk.Dark,!dark);
                Eq(win.Db.Flag("night.Glass"),!dark);
                SelectMode(dark);
                Eq(Desk.Dark,dark);
                win.Navigate(PageId.Home);
                Pump();
            }
            finally
            {
                win.Db.Toggle("disableMotion",disabled);
                win.SetSkin(previous);
                if(win.Current!=PageId.Home)win.Navigate(PageId.Home);
            }
        }
        private static void ThemeMap(MainWindow win)
        {
            void ClickTab(RadioButton button)
            {
                Require(button.IsVisible && button.IsEnabled, "导航或主题选项不可用");
                // 只发 Click 会漏掉 RadioButton 的 OnToggle / Checked，UIA Select 又不发 Click。
                typeof(RadioButton).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(button, null);
                Pump(170);
                Require(button.IsChecked == true, "单选项未选中");
            }
            var view = win.Home.Surface;
            var map = view.Map;
            view.SelectDrive("demo:C");
            Click(map.Tiles.Single(t => t.Node.Name == DiskBreakdown.Apps));
            Pump(180);map.Expanded?.PageDown();Pump(220);
            int offset = view.ObjectOffset;
            Require(view.IsExpanded && (map.Expanded?.ScrollableHeight<=1 || map.Expanded==null || map.Expanded.VerticalOffset>0), "未滚动");
            var keys = map.Tiles.Select(t => t.Node.Key).ToArray();
            var tile = map.Tiles.First(t=>{
                var center=t.TranslatePoint(new Point(t.ActualWidth/2,t.ActualHeight/2),map);
                return map.Region.Contains(center);
            });
            var point = tile.TranslatePoint(new Point(tile.ActualWidth / 2, tile.ActualHeight / 2), map);
            bool Lit() => !VisualTreeHelper.GetDescendantBounds(map.Light).IsEmpty;
            try
            {
                map.Light.SetPointer(point);
                Eq(Lit(), !SystemParameters.HighContrast, "玻璃光源和高对比度设置不符");
                var hit = win.InputHitTest(map.TranslatePoint(point, win)) as DependencyObject;
                Require(Ui.Parent<MapButton>(hit) == tile, "光源遮挡了地图按钮");
                foreach (var skin in new[] { SkinKind.Glass })
                {
                    win.SetAppearance(!Desk.Dark);
                    Pump();
                    Eq(Appearance.Skin, skin);
                    Eq(view.Selected, "demo:C");
                    Eq(view.Level, DiskBreakdown.Apps);
                    Eq(view.ObjectOffset, offset);
                    Require(map.Tiles.Select(t => t.Node.Key).SequenceEqual(keys), "换肤后可见对象发生变化");
                    Require(!Lit(), "换肤后残留光源");
                    map.Light.SetPointer(point);
                    Eq(Lit(), skin == SkinKind.Glass && !SystemParameters.HighContrast, "光源启用范围错误");
                }
                map.Light.SetPointer(null);
                Require(!Lit(), "清空指针后仍有光源");
                foreach (var skin in new[] { SkinKind.Glass })
                {
                    win.Navigate(PageId.Personalization);Pump();
                    Eq(win.Current, PageId.Personalization);
                    ClickTab(Descendants<RadioButton>(win.ContentArea)
                        .Single(b => b.GroupName == "ModeChoice" && Equals(b.Content,Desk.Dark?"浅色":"深色")));
                    Eq(Appearance.Skin, skin);
                    ClickTab(win.HomeNav);
                    Eq(win.Current, PageId.Home);
                    Eq(view.Selected, "demo:C");
                    Eq(view.Level, DiskBreakdown.Apps, "从个性化返回时丢失分类");
                    Eq(view.ObjectOffset, offset, "从个性化返回时丢失滚动位置");
                    Require(map.Tiles.Select(t => t.Node.Key).SequenceEqual(keys), "从个性化返回时当前页对象发生变化");
                }
                ClickTab(win.HomeNav);
                Require(map.Overview && view.Level == "" && view.ObjectOffset == 0, "再次点击总览未回到根层");
                Eq(view.Selected, "demo:C");
            }
            finally
            {
                map.Light.SetPointer(null);
                if (win.Current != PageId.Home) win.Navigate(PageId.Home);
                win.SetSkin(SkinKind.Glass);
                view.SelectDrive("demo:C");
            }
        }
    }
}
