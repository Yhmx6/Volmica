using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using System.IO;

namespace SpaceManager
{
    // 4 DIP 基线。只规定工作区控件的对齐，空间地图的面积和间距仍由数据布局决定。
    internal static class WorkspaceLayout
    {
        internal const double FormWidth=1024;
        internal const double FormGutter=24;
        internal static double Inset(double width)=>width<760?8:width<1100?12:16;

        // 四枚导航在中窗等距放宽。以紧凑布局的左右留白、返回和更多按钮、
        // 胶囊内距及三段筛选组宽度为基准，尽量不突破中线两侧的可用空间。
        internal static double NavigationWidth(double width)
        {
            const double reserved=2*(8+36+32+8+6)+248;
            return width>=1100?60:Math.Clamp(4*Math.Floor((width-reserved)/32),40,52);
        }

        // 窄窗四列取一列，中窗八列和宽窗十二列各取两列。
        // 限定筛选控件的可读宽度，其余宽度由搜索或地址栏伸缩吸收。
        internal static double FilterWidth(double windowWidth)
        {
            // 页面切换时旧页的 ActualWidth 仍可能是沉浸地图的全宽，统一取窗口的内边距。
            double width=windowWidth-2*Inset(windowWidth);
            return Math.Clamp(Span(width,Columns(width)==4?1:2),128,224);
        }
        private static int Columns(double width)=>width<640?4:width<960?8:12;
        private static double Span(double width,int count)
        {
            double cell=(width+12)/Columns(width);
            return 4*Math.Round((cell*count-12)/4);
        }
        // 合集侧栏在双栏模式约占四分之一。保留可读的搜索框，并给长名称留出上限。
        internal static double ShelfWidth(double width)=>Math.Clamp(Span(width,Columns(width)/4),224,336);
    }

    internal static class Ui
    {
        // 文件行、统计图、合集等直接绑定 Brush，保持画刷引用才能在切换时保留列表状态。
        private static readonly Dictionary<string, SolidColorBrush> colors = new Dictionary<string, SolidColorBrush>();
        private static Brush ReadColor(string value) => value.StartsWith("#", StringComparison.Ordinal)
            ? Appearance.Resolve(value) : (Brush)Application.Current.FindResource(value);
        public static Brush Color(string value)
        {
            if (Application.Current?.Dispatcher.CheckAccess() != true) return ReadColor(value);
            if (colors.TryGetValue(value, out var current)) return current;
            var source = ReadColor(value);
            if (source is not SolidColorBrush solid) return source;
            return colors[value] = solid.Clone();
        }
        internal static void RefreshColors()
        {
            foreach (var entry in colors.ToArray())
            {
                // 已被自绘 Pen 连带冻结的画刷会在该视图重绘时重新取色。
                if (entry.Value.IsFrozen || ReadColor(entry.Key) is not SolidColorBrush next)
                    colors.Remove(entry.Key);
                else
                    entry.Value.Color = next.Color;
            }
        }
        private static void UseColor(FrameworkElement element, DependencyProperty property, string color)
        {
            if (color.StartsWith("#", StringComparison.Ordinal))
                element.SetValue(property, Color(color));
            else
                element.SetResourceReference(property, color);
        }
        public static Style Style(string name) => (Style)Application.Current.FindResource(name);
        public static Visibility Show(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
        public static T FindChild<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent == null)
                return default;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T ok)
                    return ok;
                if (FindChild<T>(child) is T next)
                    return next;
            }
            return default;
        }
        public static T Parent<T>(DependencyObject node) where T : DependencyObject
        {
            while (node != null)
            {
                if (node is T t)
                    return t;
                node = node is Visual || node is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
            }
            return null;
        }
        internal static void FitListHeight(Window owner, FrameworkElement list, double reserved, double min, double max)
        {
            void Resize()
            {
                list.MaxHeight = Math.Max(min, Math.Min(max, owner.ActualHeight - reserved));
            }
            void Changed(object sender, SizeChangedEventArgs e) { if (e.HeightChanged) Resize(); }
            list.Loaded += (s, e) => { owner.SizeChanged += Changed; Resize(); };
            list.Unloaded += (s, e) => owner.SizeChanged -= Changed;
            Resize();
        }

        internal static void AlignHeader(ListBox list, FrameworkElement header)
        {
            // 页面第一次加载时列表可能仍被折叠，实际视口要等模板显示后才能取得。
            void Align()
            {
                if (!list.IsVisible || FindChild<ScrollContentPresenter>(list) is not ScrollContentPresenter view ||
                    view.ActualWidth < 1) return;
                double gutter = Math.Max(0, list.ActualWidth - view.ActualWidth);
                if (Math.Abs(header.Margin.Right - gutter) > .1) header.Margin = new Thickness(0, 0, gutter, 0);
            }
            list.Loaded += (s, e) => Align();
            list.SizeChanged += (s, e) => Align();
            list.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((s, e) =>
            {
                if (e.ViewportWidthChange != 0) Align();
            }));
        }

        internal static T Help<T>(this T element, string text) where T : FrameworkElement
        {
            element.ToolTip = string.IsNullOrWhiteSpace(text) ? null : text;
            AutomationProperties.SetHelpText(element, text ?? "");
            return element;
        }
        public static T Gap<T>(this T element, double top = 8, double bottom = 0, double left = 0, double right = 0) where T : FrameworkElement
        {
            element.Margin = new Thickness(left, top, right, bottom);
            return element;
        }
        public static T AddTo<T>(this T element, Panel panel) where T : UIElement
        {
            panel.Children.Add(element);
            return element;
        }
        public static TextBlock Text(string text, string style = "Body", string color = null, double? size = null)
        {
            var t = new TextBlock { Text = text ?? "", Style = Style(style) };
            if (size.HasValue)
                t.FontSize = size.Value;
            if (color != null)
                UseColor(t, TextBlock.ForegroundProperty, color);
            return t;
        }
        internal static TextBlock Explanation(string text,string style="Hint",string color=null,double? size=null)
        {
            var t=Text(text,style,color,size);
            t.TextWrapping=TextWrapping.Wrap;t.TextTrimming=TextTrimming.None;
            return t;
        }
        public static ToolGlyph Glyph(ToolSymbol symbol, double size = 16, string color = null)
        {
            var mark = new ToolGlyph { Symbol = symbol, Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
            if (color != null) mark.SetResourceReference(ToolGlyph.ForegroundProperty, color);
            return mark;
        }
        public static TextBox Edit(string text = "", string accessible = null)
        {
            var box = new TextBox { Text = text ?? "", MaxLength = 300 };
            if (accessible != null)
                AutomationProperties.SetName(box, accessible);
            return box;
        }
        // 辅助技术能直接切换 IsChecked，无需触发 Click。只绑定初始化之后的状态变化。
        internal static void OnToggle(this CheckBox box, Action<bool> changed)
        {
            void Notify(object sender, RoutedEventArgs e) => changed(box.IsChecked == true);
            box.Checked += Notify;
            box.Unchecked += Notify;
        }
        public static Button Btn(string label, Action action, string style = "Flat", ToolSymbol? glyph = null)
        {
            var b = new Button { Style = Style(style) };
            if (glyph != null)
                b.Content = Row(Glyph(glyph.Value, 17).Gap(0, 0, 0, 8), new TextBlock { Text = label });
            else
                b.Content = label;
            AutomationProperties.SetName(b, label);
            if (action != null)
                b.Click += (s, e) => { e.Handled = true; action(); };
            return b;
        }
        internal static Button DetailLink(string label, Action action, string value = null)
        {
            var button = Btn(label, action, "PreferenceLink");
            var end = Row(Glyph(ToolSymbol.Next, 14, "Dim").Gap(0, 0, 10));
            if (!string.IsNullOrWhiteSpace(value))
            {
                end.Children.Insert(0, Text(value, "Hint", "Sub", 13));
                AutomationProperties.SetName(button, label + "  " + value);
            }
            button.Content = Pair(Explanation(label, "Body", "Ink", 14), end);
            button.MinHeight = 39;
            button.Padding = new Thickness(9, 4, 9, 4);
            return button;
        }
        internal static DockPanel Fact(string label, string value)
        {
            var line = new DockPanel();
            var key = Text(label, "Body", "Dim", 13).Gap(0, 0, 0, 18).AddTo(line);
            DockPanel.SetDock(key, Dock.Left);
            var data = Explanation(value, "Body", "Ink", 13.5).AddTo(line);
            data.TextAlignment = TextAlignment.Right;
            return line;
        }
        internal static Expander Disclosure(string label, FrameworkElement content, FrameworkElement header = null)
        {
            var panel = new Expander { Style = Style("Disclosure"), Header = header ?? Text(label, "Body", "Ink", 13.5), Content = content };
            AutomationProperties.SetName(panel, label);
            return panel;
        }
        public static Button Icon(ToolSymbol glyph, string tip, Action action)
        {
            var b = Btn(tip, action, "Quiet");
            b.Content = Glyph(glyph, 18);
            b.ToolTip = tip;
            return b;
        }
        public static StackPanel Row(params UIElement[] all)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            foreach (var e in all)
                p.Children.Add(e);
            return p;
        }
        public static Grid Pair(UIElement left, UIElement right)
        {
            var p = new Grid();
            p.ColumnDefinitions.Add(new ColumnDefinition());
            p.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(right, 1);
            p.Children.Add(left);
            p.Children.Add(right);
            return p;
        }
        public static Border Card(UIElement inner, int padding = 16, string fill = null)
        {
            var b = new FrostPanel { Section = fill == null, Style = Style("Panel"), Child = inner, Padding = new Thickness(padding) };
            if (fill != null)
                UseColor(b, Border.BackgroundProperty, fill);
            return b;
        }
        public static Border Badge(string text, string color = "Green", string fill = "Mint")
        {
            var badge = new Border
            {
                Padding = new Thickness(8, 4, 8, 4),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Child = Text(text, "Hint", color, 12)
            };
            badge.SetResourceReference(Border.CornerRadiusProperty, "TagRadius");
            UseColor(badge, Border.BackgroundProperty, fill);
            return badge;
        }
        public static Border Line() => new Border { Style = Style("SeparatorLine") };
        public static TextBlock Section(string text) => Text(text, "SectionTitle").Gap(18, 7);
        public static TextBox PathText(string path)
        {
            var control = new TextBox
            {
                Text = path,
                FontSize = 13,
                Background = Brushes.Transparent,
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 0
            };
            control.SetResourceReference(Control.ForegroundProperty, "Sub");
            AutomationProperties.SetName(control, "路径");
            return control;
        }
        public static Border Meter(double ratio, Brush color, double height = 6)
        {
            var rail = new Grid();
            var full = new Border { CornerRadius = new CornerRadius(height / 2) };
            full.SetResourceReference(Border.BackgroundProperty, "Pale");
            var used = new Border
            {
                Background = color,
                Height = height,
                CornerRadius = new CornerRadius(height / 2),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            double value = Math.Max(0, Math.Min(1, ratio));
            rail.SizeChanged += (s, e) => used.Width = rail.ActualWidth * value;
            rail.Children.Add(full);
            rail.Children.Add(used);
            return new Border { Height = height, Child = rail };
        }
        public static Brush DriveColor(string id)
        {
            int i = string.IsNullOrEmpty(id) ? 0 : Math.Abs(char.ToUpperInvariant(id[0]) - 'C') % 6;
            return Color(new[] { "#168774", "#5276B2", "#BF7B48", "#7869AA", "#28869B", "#A6667B" }[i]);
        }
        public static bool Confirm(Window owner, string title, string message, string accept = "确认", bool danger = false)
            => BuildConfirmation(owner, title, message, accept, danger).ShowDialog() == true;

        internal static Window BuildConfirmation(Window owner, string title, string message, string accept, bool danger)
        {
            var text = Explanation(message, "Body", "Ink", 14);
            var w = Dialog(owner, title, text, 462, out var actions);
            var ok = Btn(accept, () => w.DialogResult = true, danger ? "WarnButton" : "Primary");
            var cancel = DialogButtons(w, actions, ok);
            FocusManager.SetFocusedElement(w, cancel);
            w.ContentRendered += (s, e) => { if (w.IsActive) cancel.Focus(); };
            return w;
        }

        internal static Window Dialog(Window owner, string title, FrameworkElement panel, double width, out WrapPanel actions)
        {
            var dialog = new Window
            {
                Title = title,
                Owner = owner,
                Width = Math.Min(width, SystemParameters.WorkArea.Width - 32),
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false,
                MaxHeight = Math.Min(SystemParameters.WorkArea.Height - 32,
                    owner.ActualHeight > 340 ? owner.ActualHeight - 32 : 600)
            };
            dialog.SetResourceReference(Control.BackgroundProperty, "DialogSurface");
            dialog.SetResourceReference(Control.ForegroundProperty, "Ink");
            if (owner is MainWindow { IsTest: true })
            {
                dialog.WindowStartupLocation = WindowStartupLocation.Manual;
                dialog.ShowActivated = false;
                dialog.Top = owner.Top;
                dialog.Left = owner.Left;
            }
            var frame = DialogFrame(dialog);
            var layout = new Grid();
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.RowDefinitions.Add(new RowDefinition());
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var close = DialogClose(dialog);
            var heading = Explanation(title, "SectionTitle", "Ink", 18).Gap(1, 0, 0, 10);
            heading.Measure(new Size(Math.Max(1, dialog.Width - 78), double.PositiveInfinity));
            if (heading.DesiredSize.Height > 64)
            {
                var complete = new StackPanel();
                Explanation(title, "SectionTitle", "Ink", 15).Gap(0, 8).AddTo(complete);
                panel.AddTo(complete);
                panel = complete;
                heading.Text = "确认操作";
            }
            Pair(heading, close).Gap(13, 7, 21, 13).AddTo(layout);
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(21, 0, 21, 0),
                Content = panel
            }.AddTo(layout);
            scroll.ScrollChanged += (s, e) => scroll.IsTabStop = scroll.ScrollableHeight > 0;
            Grid.SetRow(scroll, 1);
            actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right }.Gap(15, 17, 12, 18).AddTo(layout);
            Grid.SetRow(actions, 2);
            frame.Child = layout;
            dialog.Content = frame;
            return dialog;
        }

        internal static Button DialogClose(Window dialog)
        {
            var close = Icon(ToolSymbol.Close, "关闭", dialog.Close);
            close.Padding = new Thickness(6, 2, 6, 2);
            close.Width = 33;
            close.MinHeight = 32;
            close.VerticalAlignment = VerticalAlignment.Top;
            WindowChrome.SetIsHitTestVisibleInChrome(close, true);
            return close;
        }

        internal static Border DialogFrame(Window dialog, bool resizable = false)
        {
            // 确认、输入、应用登记与操作预览使用独立的 WPF 窗口。
            // 遮罩只负责主窗的视觉反馈，输入与所有权仍由 ShowDialog 管理。
            if(dialog.Owner is MainWindow owner)
            {
                void SyncWash()
                {
                    owner.OwnedDialogWash.Visibility=Show(owner.OwnedWindows.OfType<Window>().Any(w=>w.IsVisible));
                }
                dialog.IsVisibleChanged+=(_,_)=>SyncWash();
                dialog.Closed+=(_,_)=>SyncWash();
            }
            dialog.WindowStyle = WindowStyle.None;
            var corners = (CornerRadius)Application.Current.FindResource("PanelRadius");
            WindowChrome.SetWindowChrome(dialog, new WindowChrome
            {
                CaptionHeight = 44, ResizeBorderThickness = new Thickness(resizable ? 6 : 0), CornerRadius = corners,
                GlassFrameThickness = new Thickness(0), UseAeroCaptionButtons = false
            });
            var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = corners };
            frame.SetResourceReference(Border.BackgroundProperty, "DialogSurface");
            frame.SetResourceReference(Border.BorderBrushProperty, "PanelEdge");
            return frame;
        }

        internal static Button DialogButtons(Window w, WrapPanel actions, Button accept)
        {
            var cancel = Btn("取消", () => w.DialogResult = false, "Quiet").AddTo(actions);
            cancel.IsCancel = true;
            cancel.MinWidth = accept.MinWidth = 76;
            accept.Gap(0, 0, 8).AddTo(actions);
            return cancel;
        }

        public static string AskText(Window owner, string title, string message, string current, string ok = "保存",
            bool blank = true, bool keepExtension = false)
        {
            var window = BuildTextRequest(owner, title, message, current, ok, blank, out var editor, keepExtension);
            return window.ShowDialog() == true ? editor.Text.Trim() : null;
        }

        internal static Window BuildTextRequest(Window owner, string title, string message, string current, string ok,
            bool blank, out TextBox editor, bool keepExtension = false)
        {
            var box = new StackPanel();
            var input = Edit(current, title).AddTo(box);
            if (!string.IsNullOrWhiteSpace(message))
                Explanation(message, "Body", "Sub", 13).Gap(9).AddTo(box);
            var w = Dialog(owner, title, box, 470, out var actions);
            var go = Btn(ok, () =>
            {
                if (blank || !string.IsNullOrWhiteSpace(input.Text)) w.DialogResult = true;
                else input.Focus();
            }, "Primary");
            go.IsDefault = true;
            DialogButtons(w, actions, go);
            PrepareInput(w, input, go, blank, keepExtension);
            editor = input;
            return w;
        }

        internal static void PrepareInput(Window w, TextBox input, Button go, bool blank = false, bool keepExtension = false)
        {
            if (!blank)
            {
                go.IsEnabled = !string.IsNullOrWhiteSpace(input.Text);
                input.TextChanged += (s, e) => go.IsEnabled = !string.IsNullOrWhiteSpace(input.Text);
            }
            FocusManager.SetFocusedElement(w, input);
            w.ContentRendered += (s, e) =>
            {
                if (w.IsActive) input.Focus();
                int dot = keepExtension ? input.Text.LastIndexOf('.') : -1;
                input.Select(0, dot > 0 && dot < input.Text.Length - 1 ? dot : input.Text.Length);
            };
        }
    }

    internal interface ISpaceView
    {
        void Reload();
        void Tick();
        void FocusSearch();
    }
}
