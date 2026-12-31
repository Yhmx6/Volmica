using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static IEnumerable<GlyphRunDrawing> TextRuns(DrawingGroup group)
        {
            foreach (var drawing in group.Children)
            {
                if (drawing is GlyphRunDrawing glyph) yield return glyph;
                if (drawing is DrawingGroup child)
                    foreach (var part in TextRuns(child)) yield return part;
            }
        }

        // 固定白底只测试 WPF 自己绘制的材质，不读取系统壁纸或实际桌面。
        private static void CheckDarkMapSurface()
        {
            const int width=320,height=248;
            var area=new Rect(0,0,width,height);
            static BitmapSource Render(Visual visual)
            {
                var result=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
                result.Render(visual);
                result.Freeze();
                return result;
            }
            static byte[] Pixel(BitmapSource image,int x,int y)
            {
                var data=new byte[4];
                image.CopyPixels(new Int32Rect(x,y,1,1),data,4,0);
                return data;
            }
            static void Uniform(BitmapSource image,int x,int y)
            {
                var sample=Pixel(image,x,y);
                var middle=Pixel(image,width/2,height/2);
                Require(sample.Zip(middle,(a,b)=>Math.Abs(a-b)).Max()<=2,"固定底色出现亮带或边角偏色");
            }
            var finish=new MapFinish{Mode="color",Color="#FFFFFF",FrostLevel=0,Shine=100};
            var wall=new MapBackdrop();
            wall.Apply(finish);
            wall.Measure(area.Size);
            wall.Arrange(area);
            var backdrop=Render(wall);
            Uniform(backdrop,160,6);
            Uniform(backdrop,160,98);
            foreach(bool category in new[]{false,true})
            foreach(bool compact in new[]{false,true})
            {
                var visual=new DrawingVisual();
                var crystal=category?CategoryGlass.For(Kind.Game,true):null;
                using(var dc=visual.RenderOpen())
                {
                    dc.DrawRectangle(Brushes.White,null,area);
                    new GlassLens().Draw(dc,area,23,1.25,Colors.SteelBlue,area,null,category,
                        crystal:crystal,finish:finish,compact:compact);
                }
                var tile=Render(visual);
                Require(Pixel(tile,160,124)[1]<120,"亮色壁纸穿透暗色底板");
                foreach(int x in new[]{18,width-18})
                foreach(int y in new[]{18,height-18})Uniform(tile,x,y);
            }
        }
        private static void SurfaceTests(MainWindow window, VolumeScreen screen)
        {
            Case("PC12 • 八类图形与数据字号覆盖高窄、矮宽和常规方块", () =>
            {
                if (!GlassArt.Active) return;
                var kinds = Kind.Main.Concat(new[] { Kind.System }).ToArray();
                var forms = new[] { (44, 54), (44, 126), (65, 148), (108, 61), (108, 126), (146, 90),
                    (312, 107), (270, 160), (510, 692) };
                foreach (bool night in new[] { false, true })
                {
                    var marks = kinds.Select(k => CategoryGlass.For(k, night).Mark).ToArray();
                    Require(marks.Distinct().Count() == 8 && marks.All(m => m.IsFrozen && !m.Bounds.IsEmpty));
                    foreach (var mark in marks)
                        Require(new Rect(0, 0, 48, 48).Contains(mark.Bounds), "图标越过母版 " + mark.Bounds);
                }

                foreach (string kind in kinds)
                foreach (long? bytes in new long?[] { null, 0, 1073741823L, 1125888911726347L })
                {
                    var leaf = new SpaceLeaf { Name = kind, Category = kind, Id = kind, Bytes = bytes };
                    var node = SpaceNode.Group(kind, kind, new[] { leaf });
                    var tile = new SpaceTile(node, Desk.Focus, false, false) { Overview = true };
                    foreach (var (width, height) in forms)
                    {
                        var bounds = new Rect(0, 0, width, height);
                        var group = new DrawingGroup();
                        using (var dc = group.Open()) tile.CategoryCaption(dc, bounds);
                        var runs = TextRuns(group).ToArray();
                        Require(runs.Length >= 2, "缺少分类名称或读数 " + kind);
                        foreach (var run in runs)
                        {
                            Require(bounds.Contains(run.Bounds), $"{kind} {tile.CardValue} 越界 {bounds} {run.Bounds}");
                            Require(run.GlyphRun.FontRenderingEmSize >= 9.5, "字号过小");
                            if (run.GlyphRun.Characters != null)
                                Require(!run.GlyphRun.Characters.Contains('…'), $"{kind} 读数被截断 {tile.CardValue} {bounds}");
                        }
                    }
                }
            });
            Case("PC13 • 左下角占用环标注整盘读数与账户可用量，列表模式不留隐藏焦点", () =>
            {
                screen.SelectDrive(VolumeScreen.EveryDisk);
                Pump();
                var map = screen.Map;
                var disk = map.Data.Disk;
                string name = AutomationProperties.GetName(map.freeInfo);
                Require(map.Free.Left==0 && Math.Abs(map.Free.Bottom-map.ActualHeight)<1 &&
                    Math.Abs(map.Free.Width-map.Free.Height)<.01 && map.Region.Left>=map.Free.Right-.01);
                Require(map.freeInfo.Focusable && name.Contains(Desk.Amount(disk.Available)) &&
                    name.Contains(Desk.Percent(disk.Available, disk.Total)), name);
                Require(map.freeInfo.ToolTip == null && AutomationProperties.GetHelpText(map.freeInfo).Contains("核对状态"),
                    "容量环只保留辅助说明");
                try
                {
                    var results = map.Data.Applications.Take(1).ToList();
                    map.Bind(map.Data, "", false, results, "", false);
                    Pump();
                    Require(map.Lines != null && !map.freeInfo.Focusable);
                }
                finally
                {
                    screen.SelectDrive(VolumeScreen.EveryDisk);
                    Pump();
                }
            });
            Case("PC14 • 玻璃边缘跨缩放和极窄尺寸，复用缓存，保留四角", () =>
            {
                if (!GlassArt.Active) return;
                var face = CategoryGlass.For(Kind.App, Desk.Dark);
                Require(face.Bloom.IsFrozen);
                var lens = new GlassLens();
                ImageSource Rim(Rect area, double scale)
                {
                    var g = new DrawingGroup();
                    using (var dc = g.Open())
                        lens.Draw(dc, area, GlassArt.Corner(area), scale, face.Accent, area, screen.Map.Field, true,
                            crystal: face);
                    var edge = g.Children.OfType<ImageDrawing>().SingleOrDefault();
                    if (Math.Min(area.Width, area.Height) < 16) { Require(edge == null); return null; }
                    Require(edge != null && edge.Rect == area && edge.ImageSource.IsFrozen, "边缘绘制区域不完整");
                    return edge.ImageSource;
                }
                foreach (double scale in new[] { 1, 1.25, 1.5, 2.0 })
                {
                    var area = new Rect(12.8, 7.2, 381.6, 310.4);
                    var rim = Rim(area, scale);
                    Require(ReferenceEquals(rim, Rim(area, scale)), "同一位置重复光栅化");
                    var group = ((DrawingImage)rim).Drawing as DrawingGroup;
                    var parts = group.Children.Cast<ImageDrawing>().ToArray();
                    Require(parts.Length == 4 && parts.All(p => p.ImageSource is BitmapSource && p.ImageSource.IsFrozen));
                    Require(parts.Sum(p => p.Rect.Width * p.Rect.Height) < .4 * rim.Width * rim.Height);
                    foreach (var corner in new[] { group.Bounds.TopLeft, group.Bounds.TopRight, group.Bounds.BottomLeft, group.Bounds.BottomRight })
                        Require(parts.Any(p => p.Rect.Contains(corner)), "缺少角点 " + corner);
                    var shifted = area;
                    shifted.Offset(.8, 1.6);
                    Require(!ReferenceEquals(rim, Rim(shifted, scale)), "位移后没有重新取光");
                    foreach (var (w, h) in new[] { (8, 120), (16, 19), (26, 1110), (2100, 20), (68, 932), (140, 114), (10000, 30) })
                        Rim(new Rect(0, 0, w, h), scale);
                }
            });
            Case("PC15 • 同一张地图复用反光，明暗变化后重新取样", () =>
            {
                if (!GlassArt.Active) return;
                bool original = Desk.Dark;
                try
                {
                    screen.SelectDrive(VolumeScreen.EveryDisk);
                    Pump(120);
                    var map = screen.Map;
                    screen.Diffused.Sample(map);
                    var first = map.Field;
                    Require(first != null);
                    screen.Diffused.Sample(map);
                    Require(ReferenceEquals(first, map.Field));
                    window.SetAppearance(!original);
                    Pump(120);
                    screen.Diffused.Sample(map);
                    Require(map.Field != null && !ReferenceEquals(first, map.Field));
                }
                finally { window.SetAppearance(original); Pump(120); }
            });
            Case("PC16 • 应用名称可换行，完整容量与大于等于符号不被长名称挤掉", () =>
            {
                var cases = new[] { (64, 52), (65, 86), (98, 84), (110, 84), (110, 87), (110, 88), (110, 57), (155, 53),
                    (164, 80), (180, 152), (240, 102), (279, 292) };
                foreach (string title in new[] { "演示工具", "Example Studio Launcher", "工程助手 2026",
                    "Cafe\u0301 Renderer", "F", "VeryLongApplicationNameWithoutWordBreaks0123456789" })
                foreach (var bytes in new long?[] { null, 0, 2469809125L, 1125888911726347L })
                foreach (double density in new[] { 1d, 1.25, 2 })
                {
                    var leaf = new SpaceLeaf
                    {
                        Category = Kind.App, Id = "demo", Name = title, Bytes = bytes, Partial = bytes > 0
                    };
                    var tile = new SpaceTile(SpaceNode.One(leaf), Desk.Focus, false, false) { Basis = 1L << 50 };
                    foreach (var (width, height) in cases)
                    {
                        var box = new Rect(0, 0, width, height);
                        var group = new DrawingGroup();
                        using (var dc = group.Open()) tile.DrawApplication(dc, box, density, Brushes.White, Brushes.Gray);
                        var runs = TextRuns(group).ToList();
                        string Message() => $"{title} {tile.CardValue} {width}×{height} @{density}";
                        foreach (var glyph in runs)
                        {
                            var chars = glyph.GlyphRun.Characters;
                            if (glyph.Bounds.IsEmpty && (chars == null || chars.All(char.IsWhiteSpace))) continue;
                            Require(box.Contains(glyph.Bounds), Message() + " 字形越界 " + glyph.Bounds +
                                (chars == null ? "" : new string(chars.ToArray())));
                        }
                        string Read(Brush color) => string.Concat(runs.Where(g => g.ForegroundBrush == color)
                            .Select(g => g.GlyphRun.Characters == null ? "" : new string(g.GlyphRun.Characters.ToArray()))).Replace(" ", "");
                        Require(Read(Brushes.Gray).Contains(tile.CardValue.Replace(" ", "")),
                            Message() + " 容量不全 " + Read(Brushes.Gray));
                        if (title == "Example Studio Launcher" && width==110 && height>=84)
                                Require(Read(Brushes.White).Contains(height<88?"ExampleStudio…":"ExampleStudioLauncher"),
                                    Message()+" 单行省略或两行换行异常");
                            if (width >= 110 && height >= 88 && title == "Example Studio Launcher")
                            Require(Read(Brushes.White).Contains("ExampleStudioLauncher"), Message() + " 可换行的名称不完整");
                    }
                }
            });
            Case("PC17 • 应用图标保留原色、比例和透明边界，缺失和完全透明时使用占位", () =>
            {
                BitmapSource Sample(int w, int h, Func<int, int, Color> color)
                {
                    var data = new byte[w * h * 4];
                    for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        var c = color(x, y);
                        int p = (y * w + x) * 4;
                        data[p] = c.B;
                        data[p + 1] = c.G;
                        data[p + 2] = c.R;
                        data[p + 3] = c.A;
                    }
                    var source = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, data, 4 * w);
                    source.Freeze();
                    return source;
                }
                byte[] Read(BitmapSource source)
                {
                    var data = new byte[source.PixelWidth * source.PixelHeight * 4];
                    source.CopyPixels(data, source.PixelWidth * 4, 0);
                    return data;
                }
                foreach (Color bg in new[] { Colors.Transparent, Colors.Black, Colors.White })
                {
                    var input = Sample(32, 32, (x, y) => x >= 8 && x < 24 && y >= 8 && y < 24 ? Colors.OrangeRed : bg);
                    var original = Read(input);
                    var image = AppSymbol.Element(input, 32);
                    Require(ReferenceEquals(image.Source, input) && image.Source.IsFrozen);
                    image.Measure(new Size(32, 32));
                    image.Arrange(new Rect(0, 0, 32, 32));
                    var rendered = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
                    rendered.Render(image);
                    byte[] shown = Read(rendered);
                    int center = 16 * (32 + 1) * 4;
                    Require(shown[3] == bg.A && (bg.A == 0 || shown[0] == bg.B) &&
                        shown[center] == 0 && Math.Abs(shown[center + 1] - 69) <= 1 &&
                        shown[center + 2] == 255 && shown[center + 3] == 255, "显示应保留原图颜色和边界");
                    Require(original.SequenceEqual(Read(input)), "显示改变了原图");
                }
                var wide = Sample(64, 32, (x, y) => Colors.White);
                var mark = AppSymbol.Element(wide, 32);
                Require(ReferenceEquals(mark.Source, wide) && mark.Stretch == Stretch.Uniform);
                Require(ToolMarks.HasPixels(wide) && !ToolMarks.HasPixels(Sample(32, 32, (x, y) => Colors.Transparent)));
                Require(AppSymbol.Element(null, 32) == null);
            });
            Case("PC18 • 空白页只显示必要状态和操作，辅助信息仍可读取", () =>
            {
                foreach (EmptySubject subject in Enum.GetValues(typeof(EmptySubject)))
                {
                    var block = EmptyArt.Message(subject, "未扫描", "按 F5", null);
                    var labels = block.Children.OfType<System.Windows.Controls.TextBlock>().ToArray();
                    Require(labels.Length == 1 && labels[0].Text == "未扫描" && AutomationProperties.GetHelpText(labels[0]) == "按 F5");
                    var art = new DrawingGroup();
                    using (var dc = art.Open()) EmptyArt.Draw(dc, subject, 24, 24, 44);
                    Require(!art.Bounds.IsEmpty && new Rect(0, 0, 48, 48).Contains(art.Bounds), subject.ToString());
                }
            });
            Case("PC19 • 应用表头与可见行同步，切页、窄窗和滚动条变更时不会错列", () =>
            {
                var home = window.Home;
                double width = window.Width, height = window.Height;
                double minWidth = window.MinWidth, minHeight = window.MinHeight;
                void CheckColumns()
                {
                    var row = Descendants<System.Windows.Controls.ListBoxItem>(home.Rows).First(c => c.IsVisible);
                    var labels = Descendants<System.Windows.Controls.TextBlock>(row).ToList();
                    double Edge(FrameworkElement label, bool right) =>
                        label.TranslatePoint(new Point(right ? label.ActualWidth : 0, 0), home).X;
                    void Match(string name, FrameworkElement header, bool right)
                    {
                        var text = labels.Single(t => t.Name == name);
                        var offset = Math.Abs(Edge(header, right) - Edge(text, right));
                        Require(offset < 2.2, $"{name} 表头相差 {offset:0.00} DIP，窗口宽 {window.ActualWidth}");
                    }
                    Match("RowName", home.NameCaption, false);
                    Match("RowDrive", home.DriveCaption, false);
                    Match("RowUse", home.DurationCaption, true);
                    Match("RowSize", home.AmountCaption, true);
                }
                try
                {
                    window.Navigate(PageId.Apps);
                    home.ChooseDrive("");
                    window.MinWidth = 620;
                    window.MinHeight = 455;
                    home.FilterBox.SelectedIndex = 0;
                    home.FindBox.Clear();
                    foreach (int target in new[] { 620, 875, 1320 })
                    {
                        window.Width = target;
                        window.Height = target < 700 ? 465 : 710;
                        Pump(285);
                        Require(Math.Abs(window.ActualWidth - target) < 1, "窗口未达到目标宽度 " + target);
                        CheckColumns();
                    }
                    home.FindBox.Text = ((AppRow)home.Rows.Items[0]).Name;
                    Pump(310);
                    CheckColumns();
                }
                finally
                {
                    home.FindBox.Clear();
                    window.MinWidth = minWidth;
                    window.MinHeight = minHeight;
                    window.Width = width;
                    window.Height = height;
                    window.Navigate(PageId.Home);
                    Pump(200);
                }
            });
            Case("PC20 • 设置开关保留原键和正反含义，界面状态、读屏与存储同步", () =>
            {
                window.Navigate(PageId.Settings);
                Pump(220);
                var categories = Descendants<RadioButton>(window.ContentArea)
                    .Where(b => b.GroupName == "SettingsCategories").ToDictionary(AutomationProperties.GetAutomationId);
                Require(categories.Count == 6);
                var switches = Descendants<System.Windows.Controls.CheckBox>(window.ContentArea)
                    .Where(b => !string.IsNullOrEmpty(AutomationProperties.GetAutomationId(b)))
                    .ToDictionary(AutomationProperties.GetAutomationId);
                foreach (string key in new[] { "disableMotion", "pauseSpaceHistory", "scanStartup", "historyTrayOnClose",
                    "expertView", "lowSpaceHint", "serialScan", "detailReferences", "watchIndex" })
                {
                    bool invert = key == "disableMotion" || key == "pauseSpaceHistory";
                    bool Read() => window.Db.Flag(key, key == "detailReferences" || key == "watchIndex");
                    var box = switches[key];
                    var page = key switch
                    {
                        "scanStartup" or "historyTrayOnClose" or "disableMotion" or "expertView" => SettingsPage.General,
                        "serialScan" or "watchIndex" => SettingsPage.Scan,
                        _ => SettingsPage.Space
                    };
                    categories["settings." + page].IsChecked = true;
                    Pump(50);
                    Require(box.IsVisible, key + " 不在指定分类内");
                    bool original = Read();
                    var track = Ui.FindChild<SwitchTrack>(box);
                    Require(track != null && box.IsChecked == (original != invert) && track.On == box.IsChecked, key + " 初始状态不符");
                    Require(AutomationProperties.GetName(box) == box.Content.ToString());
                    var peer = new System.Windows.Automation.Peers.CheckBoxAutomationPeer(box);
                    var toggle = (System.Windows.Automation.Provider.IToggleProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Toggle);
                    try
                    {
                        toggle.Toggle();
                        Pump(26);
                        Require(Read() != original && box.IsChecked == (Read() != invert) && track.On == box.IsChecked, key + " 切换后不符");
                        toggle.Toggle();
                        Pump(26);
                        Require(Read() == original && box.IsChecked == (original != invert) && track.On == box.IsChecked, key + " 恢复后不符");
                    }
                    finally { if (Read() != original) window.Db.Toggle(key, original); }
                }
                window.Navigate(PageId.Home);
            });
            Case("PC21 • 果冻按压复用曲面，移动更新光源，小块与极端长宽可渲染", () =>
            {
                var gel = new GelSurface();
                var surface = typeof(GelSurface).GetField("surface",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                DrawingGroup Render(double w, double h, Point origin, bool down, double dpi)
                {
                    var drawing = new DrawingGroup();
                    using (var dc = drawing.Open())
                        gel.Draw(dc, new Rect(3, 6, w, h), Math.Min(46, Math.Min(w, h) * .196),
                            Color.FromRgb(211, 151, 23), down, dpi, origin);
                    var face = surface?.GetValue(gel) as DrawingGroup;
                    Require(face != null && face.IsFrozen && face.Bounds.Contains(new Point(w / 2, h / 2)));
                    return face;
                }
                foreach (double dpi in new[] { 1, 1.25, 1.5, 2 })
                {
                    var point = new Point(128.2, 32);
                    foreach (var (w, h) in new[] { (8, 80), (21, 20), (59, 79), (112, 92),
                        (143, 554), (714, 351), (52, 2715), (10000, 33) })
                    {
                        var first = Render(w, h, point, false, dpi);
                        Require(ReferenceEquals(first, Render(w, h, point, true, dpi)), "按压重新计算果冻表面");
                        Require(ReferenceEquals(first, Render(w, h, point, false, dpi)), "释放重新计算果冻表面");
                        Require(!ReferenceEquals(first, Render(w, h, new Point(400, 20), false, dpi)), "移动未更新光源");
                    }
                }
            });
            Case("PC22 • 三张外观预览独立读取各自的明暗偏好", () =>
            {
                window.Navigate(PageId.Personalization);
                Pump(120);
                var choices = Descendants<System.Windows.Controls.RadioButton>(window.ContentArea)
                    .Where(b => b.Tag is SkinKind).ToArray();
                Require(choices.Length == 3);
                foreach (var button in choices)
                {
                    var skin = (SkinKind)button.Tag;
                    var night = Appearance.PreferredDark(window.Db, skin);
                    var image = Descendants<System.Windows.Controls.Image>(button).Single().Source;
                    Require(image.IsFrozen && image == SkinPreview.Draw(skin, night), skin + " 预览没有同步");
                    Require(image != SkinPreview.Draw(skin, !night), skin + " 未区分明暗");
                }
                window.Navigate(PageId.Home);
            });
            Case("PC23 • 详情窄窗直接读数、图标按需核对、管理操作和系统历史状态隔离", () =>
            {
                var app = window.Data.Apps.First(a => a.SizeOn() > 0 && !a.OnlyManual && string.IsNullOrEmpty(a.SteamId));
                var initial = window.GetPref(app.Id);
                double width = window.Width, height = window.Height, minW = window.MinWidth, minH = window.MinHeight;
                try
                {
                    window.Navigate(PageId.Apps);
                    window.MinWidth = 620;
                    window.MinHeight = 455;
                    window.Width = 620;
                    window.Height = 465;
                    Pump(180);
                    window.InspectApp(app);
                    Pump(155);
                    var panel = window.PaneContent;
                    var footer = window.PaneFoot;
                    var art = Descendants<Expander>(panel).Single(x => AutomationProperties.GetName(x) == "图标与来源");
                    var header = Descendants<ToggleButton>(art).First(x => x.Name == "HeaderSite");
                    Require(!art.IsExpanded && header.IsVisible && header.IsTabStop && header.Focusable, "入口不可用");
                    Require(!footer.IsVisible && Math.Abs(window.ActualWidth - 620) < 1, "默认出现管理操作或宽度不符");
                    var total = Descendants<TextBlock>(panel).First(t => t.IsVisible && t.Text.Contains(Info.Bytes(app.SizeOn(), 2)));
                    var viewport = Ui.FindChild<ScrollContentPresenter>(window.PaneScroll);
                    var pos = total.TranslatePoint(new Point(0, total.ActualHeight), viewport);
                    Require(pos.Y > 0 && pos.Y <= viewport.ActualHeight + 1, "首屏容量被遮挡 " + pos);
                    var original = new ExpanderAutomationPeer(art);
                    var disclosure = (IExpandCollapseProvider)original.GetPattern(PatternInterface.ExpandCollapse);
                    disclosure.Expand();
                    Pump(65);
                    var tools = Descendants<Button>(art).Where(b => b.IsVisible).ToArray();
                    Require(tools.Any(b => AutomationProperties.GetName(b) == "重试图标") &&
                        tools.Any(b => AutomationProperties.GetName(b) == "更换图标…"), "展开后缺少图标操作");
                    disclosure.Collapse();
                    Pump(55);
                    Require(tools.All(b => !b.IsVisible && !b.IsKeyboardFocusWithin), "折叠后仍有可见或聚焦的工具");
                    var tabs = Descendants<RadioButton>(panel).Where(t => t.IsVisible).ToArray();
                    Require(tabs.Length == 4, "分段数 " + tabs.Length);
                    void Select(int index)
                    {
                        var peer = new RadioButtonAutomationPeer(tabs[index]);
                        ((ISelectionItemProvider)peer.GetPattern(PatternInterface.SelectionItem)).Select();
                        Pump(70);
                        Require(tabs[index].IsChecked == true && tabs.Count(t => t.IsChecked == true) == 1, "选中项 " + index);
                        Require(footer.IsVisible == (index == 3) && window.PaneScroll.VerticalOffset < 1, "管理操作或滚动偏移 " + index);
                    }
                    Select(1);
                    Select(2);
                    Select(3);
                    var uninstall = Descendants<Button>(footer).Single(b => AutomationProperties.GetName(b) == "系统卸载入口");
                    Require(uninstall.IsVisible, "缺少系统入口");
                    var toggle = Descendants<CheckBox>(panel).Single(b => AutomationProperties.GetName(b) == "显示使用记录");
                    Require(toggle.IsChecked == !initial.Excluded, "初始显示状态");
                    var input = (IToggleProvider)new CheckBoxAutomationPeer(toggle).GetPattern(PatternInterface.Toggle);
                    foreach (bool next in new[] { !initial.Excluded, initial.Excluded })
                    {
                        input.Toggle();
                        Pump(70);
                        Require(window.GetPref(app.Id).Excluded == next && toggle.IsChecked != next, $"期望隐藏 {next} 已保存 {window.GetPref(app.Id).Excluded} 显示开关 {toggle.IsChecked}");
                    }
                    Select(0);
                    Require(!uninstall.IsVisible && !uninstall.IsKeyboardFocusWithin, "管理操作未收起");
                    window.Width = 1240;
                    window.Height = 800;
                    Pump(140);
                    Require(window.Drawer.ActualWidth <= 475 && window.PaneScroll.ScrollableWidth < 1, "面板宽度 " + window.Drawer.ActualWidth);
                }
                finally
                {
                    window.HideDrawer();
                    if (window.GetPref(app.Id).Excluded != initial.Excluded) window.WritePref(initial);
                    window.MinWidth = minW;
                    window.MinHeight = minH;
                    window.Width = width;
                    window.Height = height;
                    window.Navigate(PageId.Home);
                }
            });
            Case("PC24 • 详情随窗口恢复宽度，报告折叠时保留错误与只读状态", () =>
            {
                double width = window.Width, height = window.Height, minW = window.MinWidth, minH = window.MinHeight;
                var disk = window.Data.Volumes.First();
                string before = disk.IndexError;
                long generation = disk.Generation, scan = disk.SweepTime, skip = disk.Skipped;
                bool removable = disk.Removable;
                try
                {
                    window.MinWidth = 620;
                    window.MinHeight = 455;
                    window.Width = 620;
                    window.Height = 465;
                    Pump(150);
                    window.ShowPanel("测试", new StackPanel(), null, 655, "sheet:object");
                    foreach (int w in new[] { 620, 1360, 620 })
                    {
                        window.Width = w;
                        Pump(135);
                        double expected = Math.Min(655, window.ActualWidth - 64);
                            Require(Math.Abs(window.Drawer.MaxWidth-(window.ActualWidth-64))<.01,"详情应保留两侧总计 64 个逻辑像素");
                        Require(Math.Abs(window.Drawer.ActualWidth - expected) < 1,
                            $"窗口 {w}，详情 {window.Drawer.ActualWidth}，预期 {expected}");
                    }
                    window.HideDrawer();
                    disk.Generation = 9;
                    disk.IndexError = "索引更新中断";
                    disk.Removable = true;
                    disk.SweepTime = DateTime.UtcNow.Ticks;
                    disk.Skipped = 102;
                    window.ScanReport();
                    Pump(135);
                    var panel = window.PaneContent;
                    bool Has(string text) => Descendants<TextBlock>(panel).Any(t => t.IsVisible && t.Text.Contains(text));
                    Require(Has("索引更新中断") && Has("移动设备只读") && Has("跳过或受限项"));
                    var detail = Descendants<Expander>(panel).First(x => AutomationProperties.GetName(x).Contains("计量明细"));
                    Require(!detail.IsExpanded && !Has("占用差额"));
                    var peer = new ExpanderAutomationPeer(detail);
                    var control = (IExpandCollapseProvider)peer.GetPattern(PatternInterface.ExpandCollapse);
                    double collapsed = window.PaneScroll.ExtentHeight;
                    control.Expand();
                    Pump(100);
                    Require(Has("占用差额") && window.PaneScroll.ExtentHeight > collapsed + 50);
                    control.Collapse();
                    Pump(80);
                    Require(!Has("占用差额") && Math.Abs(window.PaneScroll.ExtentHeight - collapsed) < 1);
                }
                finally
                {
                    window.HideDrawer();
                    disk.Generation = generation;
                    disk.IndexError = before;
                    disk.Removable = removable;
                    disk.SweepTime = scan;
                    disk.Skipped = skip;
                    window.MinWidth = minW;
                    window.MinHeight = minH;
                    window.Width = width;
                    window.Height = height;
                    Pump(130);
                }
            });
            Case("PC25 • 玻璃应用地图按原图取色，保留多色方向并过滤黑白边缘杂色", () =>
            {
                BitmapSource Sample(Color left, Color right)
                {
                    var pixels = new byte[24 * 24 * 4];
                    for (int i = 0; i < pixels.Length / 4; i++)
                    {
                        var c = i % 24 < 12 ? left : right;
                        pixels[i * 4] = c.B;
                        pixels[i * 4 + 1] = c.G;
                        pixels[i * 4 + 2] = c.R;
                        pixels[i * 4 + 3] = c.A;
                    }
                    var source = BitmapSource.Create(24, 24, 96, 96, PixelFormats.Bgra32, null, pixels, 96);
                    source.Freeze();
                    return source;
                }
                var green = new Frost(Sample(Colors.LimeGreen, Color.FromArgb(0, 255, 0, 0)), Colors.Red, true);
                var neutral = new Frost(Sample(Color.FromRgb(8, 1, 1), Colors.White), Colors.Red, true);
                var split = new Frost(Sample(Colors.Red, Colors.Blue), Colors.Black, true);
                foreach (bool dark in new[] { true, false })
                {
                    var tint = green.Pigment(dark) as GradientBrush;
                        Require(dark ? tint is LinearGradientBrush && tint.GradientStops.Count==3 : tint is RadialGradientBrush && tint.GradientStops.Count==4);
                    Require(tint != null && tint.IsFrozen && tint.GradientStops.All(s =>
                        s.Color.G > s.Color.R && s.Color.G > s.Color.B));
                    Require(ReferenceEquals(tint, green.Pigment(dark)));
                    Require(neutral.Sat == 0 && neutral.Ray(dark) == null && (dark ? neutral.Pigment(dark) is LinearGradientBrush : neutral.Pigment(dark) is RadialGradientBrush));
                    var field = split.Pigment(dark) as ImageBrush;
                    Require(field != null && field.IsFrozen && ReferenceEquals(field, split.Pigment(dark)));
                    var image = (BitmapSource)field.ImageSource;
                    var row = new byte[image.PixelWidth * 4];
                    image.CopyPixels(new Int32Rect(0, image.PixelHeight / 2, image.PixelWidth, 1), row, row.Length, 0);
                    Require(row[2] > row[0] && row[row.Length - 4] > row[row.Length - 2]);
                }
            });
            Case("PC26 • 纯色背景无标题渐变，深色普通与密集方块四角均匀",()=>
            {
                if(!GlassArt.Active)return;
                bool prior=Desk.Dark;
                try
                {
                    if(!prior){window.SetAppearance(true);Pump();}
                    CheckDarkMapSurface();
                }
                finally
                {
                    if(!prior){window.SetAppearance(false);Pump();}
                }
            });
        }
    }
}
