using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace SpaceManager
{
    internal enum SettingsPage { General, Space, Scan, Privacy, Review, Help }

    // 分类只控制当前窗口的显示，不写入偏好。窄窗复用同一排按钮，保留选择和焦点。
    internal sealed class SettingsMenu : Grid
    {
        private static readonly (string label, string compact, ToolSymbol icon)[] categories =
        {
            ("常规", "常规", ToolSymbol.Settings),
            ("空间分析", "空间", ToolSymbol.Drive),
            ("扫描与索引", "扫描", ToolSymbol.Scan),
            ("数据与隐私", "隐私", ToolSymbol.Folder),
            ("问答与复核", "问答", ToolSymbol.Relation),
            ("帮助与关于", "帮助", ToolSymbol.Info)
        };

        private readonly UniformGrid choices = new UniformGrid();
        private readonly TextBlock title;
        private readonly TextBlock warning = Ui.Explanation("", "Body", "Ochre");
        private readonly Grid navigation = new Grid();
        private readonly ScrollViewer content;
        private readonly StackPanel sections;
        private readonly RadioButton[] buttons = new RadioButton[categories.Length];
        private readonly StackPanel[] pages = new StackPanel[categories.Length];
        private int selected;
        private bool? compact, shortPage;
        internal const string FirstGap = "SettingsFirstGap", GroupGap = "SettingsGroupGap";
        internal const string ToggleHeight = "SettingsToggleHeight";

        private readonly Action<SettingsPage> prepare;
        internal SettingsMenu(StackPanel sections, ScrollViewer scroll, Action<SettingsPage> prepare)
        {
            this.prepare = prepare;
            this.sections = sections;
            content = scroll;
            MaxWidth = WorkspaceLayout.FormWidth;
            Margin = new Thickness(0, 8, 0, 8);
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ColumnDefinitions.Add(new ColumnDefinition());
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition());
            SetRow(content, 1);
            SetColumn(content, 1);
            navigation.VerticalAlignment = VerticalAlignment.Top;
            navigation.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            navigation.RowDefinitions.Add(new RowDefinition());
            navigation.AddTo(this);
            title = Ui.Text("设置", "SectionTitle", "Ink", 20).AddTo(navigation);
            Resources["SettingsHint"] = Visibility.Visible;
            warning.Visibility = Visibility.Collapsed;
            warning.Gap(4, 12, 5, 5).AddTo(sections);
            AutomationProperties.SetLiveSetting(warning, AutomationLiveSetting.Polite);
            var rail = SelectionRail.Group(choices);
            var frame = Ui.Card(rail, 4, "GroupSurface").AddTo(navigation);
            frame.BorderThickness = new Thickness(0);
            SetRow(frame, 1);
            AutomationProperties.SetName(choices, "设置分类");
            KeyboardNavigation.SetDirectionalNavigation(choices, KeyboardNavigationMode.Cycle);
            KeyboardNavigation.SetTabNavigation(choices, KeyboardNavigationMode.Once);
            choices.PreviewKeyDown += NavigateCategory;
            for (int i = 0; i < categories.Length; i++)
            {
                int index = i;
                var option = new RadioButton
                {
                    GroupName = "SettingsCategories",
                    Style = Ui.Style("SettingsCategory"),
                    Content = Ui.Row(Ui.Glyph(categories[i].icon, 20).Gap(0, 0, 0, 12), new TextBlock())
                }.AddTo(choices);
                AutomationProperties.SetName(option, categories[i].label);
                AutomationProperties.SetAutomationId(option, "settings." + (SettingsPage)i);
                option.ToolTip = categories[i].label;
                option.Checked += (s, e) => Select(index);
                buttons[i] = option;
                pages[i] = new StackPanel { Visibility = Ui.Show(i == 0) }.AddTo(sections);
                AutomationProperties.SetName(pages[i], categories[i].label);
            }
            buttons[0].IsChecked = true;
            content.AddTo(this);
            SizeChanged += (s, e) => ArrangeMenu(e.NewSize);
            ArrangeMenu(RenderSize);
        }

        internal StackPanel Page(SettingsPage page) => pages[(int)page];

        internal void ResetPages(string message)
        {
            warning.Text = message;
            warning.Visibility = Ui.Show(!string.IsNullOrEmpty(message));
            // 失效时立即撤下旧资料。当前分类就地刷新，其余动态分类等选中时再构建。
            Page(SettingsPage.Privacy).Children.Clear();
            Page(SettingsPage.Review).Children.Clear();
            prepare((SettingsPage)selected);
        }

        private void NavigateCategory(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers != ModifierKeys.None || e.OriginalSource is not RadioButton option) return;
            int index = Array.IndexOf(buttons, option);
            int next = e.Key switch
            {
                Key.Home => 0,
                Key.End => buttons.Length - 1,
                Key.Up when compact == false => (index + buttons.Length - 1) % buttons.Length,
                Key.Down when compact == false => (index + 1) % buttons.Length,
                Key.Left when compact == true => (index + buttons.Length - 1) % buttons.Length,
                Key.Right when compact == true => (index + 1) % buttons.Length,
                _ => -1
            };
            if (next < 0) return;
            buttons[next].IsChecked = true;
            buttons[next].Focus();
            e.Handled = true;
        }

        private void Select(int index)
        {
            if (selected == index) return;
            prepare((SettingsPage)index);
            pages[selected].Visibility = Visibility.Collapsed;
            selected = index;
            pages[index].Visibility = Visibility.Visible;
            content.ScrollToTop();
        }

        private void ArrangeMenu(Size size)
        {
            bool small = size.Width < 720;
            bool tight = size.Height < (small ? 490 : 436);
            if (shortPage != tight)
            {
                shortPage = tight;
                // 只收起常规页的补充说明，完整内容仍在工具提示和读屏帮助中。
                Page(SettingsPage.General).Resources["SettingsHint"] = Ui.Show(!tight);
                title.Margin = new Thickness(0, 0, 0, tight ? 4 : 12);
                Resources[FirstGap] = title.Margin;
                Resources[GroupGap] = tight ? new Thickness(0, 12, 0, 4) : new Thickness(0, 24, 0, 12);
                Resources[ToggleHeight] = tight ? 44d : 48d;
                sections.Margin = new Thickness(0, 0, 0, tight ? 0 : 16);
            }
            if (compact == small) return;
            compact = small;
            SetRow(navigation, small ? 0 : 1);
            SetColumnSpan(navigation, small ? 2 : 1);
            // 宽窗左三列、右九列，保留 24 DIP 分栏间距。窄窗分类移至顶部，两行共边。
            ColumnDefinitions[0].Width = small ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            ColumnDefinitions[1].Width = new GridLength(3, GridUnitType.Star);
            navigation.Margin = small ? new Thickness(0, 0, 0, 12) : new Thickness(0, 0, WorkspaceLayout.FormGutter, 0);
            title.Visibility = Ui.Show(!small);
            choices.Rows = small ? 1 : categories.Length;
            choices.Columns = small ? categories.Length : 1;
            for (int i = 0; i < buttons.Length; i++)
            {
                var option = buttons[i];
                option.Height = small ? 36 : 44;
                option.Padding = small ? new Thickness(0) : new Thickness(14.5, 0, 8, 0);
                option.HorizontalContentAlignment = small ? HorizontalAlignment.Center : HorizontalAlignment.Left;
                var row = (StackPanel)option.Content;
                row.Children[0].Visibility = Ui.Show(!small);
                ((TextBlock)row.Children[1]).Text = small ? categories[i].compact : categories[i].label;
            }
        }
    }
}
