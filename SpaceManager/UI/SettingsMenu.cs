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

        internal SettingsMenu(StackPanel sections, ScrollViewer scroll)
        {
            this.sections = sections;
            content = scroll;
            MaxWidth = 1016;
            Margin = new Thickness(16, 10, 16, 10);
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
            var frame = Ui.Card(rail, 5, "GroupSurface").AddTo(navigation);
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
                    Content = Ui.Row(Ui.Glyph(categories[i].icon, 18).Gap(0, 0, 0, 11), new TextBlock())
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
            // 常规、空间、帮助的控件结构固定。开关由 SettingsView 同步，动态页按当前数据重建。
            Page(SettingsPage.Scan).Children.Clear();
            Page(SettingsPage.Privacy).Children.Clear();
            Page(SettingsPage.Review).Children.Clear();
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
                Resources[FirstGap] = tight ? new Thickness(5, 0, 0, 4) : new Thickness(5, 4, 0, 10);
                Resources[GroupGap] = tight ? new Thickness(5, 9, 0, 4) : new Thickness(5, 22, 0, 10);
                Resources[ToggleHeight] = tight ? 44d : 48d;
                sections.Margin = new Thickness(1, 0, 8, tight ? 0 : 18);
                title.Margin = tight ? new Thickness(10, 0, 0, 4) : new Thickness(10, 3, 0, 10);
            }
            if (compact == small) return;
            compact = small;
            SetRow(navigation, small ? 0 : 1);
            SetColumnSpan(navigation, small ? 2 : 1);
            navigation.Width = small ? double.NaN : 202;
            navigation.Margin = small ? new Thickness(0, 0, 0, 8) : new Thickness(0, 0, 24, 0);
            title.Visibility = Ui.Show(!small);
            choices.Rows = small ? 1 : categories.Length;
            choices.Columns = small ? categories.Length : 1;
            for (int i = 0; i < buttons.Length; i++)
            {
                var option = buttons[i];
                option.Height = small ? 34 : 44;
                option.Padding = small ? new Thickness(1) : new Thickness(14, 0, 10, 0);
                option.HorizontalContentAlignment = small ? HorizontalAlignment.Center : HorizontalAlignment.Left;
                var row = (StackPanel)option.Content;
                row.Children[0].Visibility = Ui.Show(!small);
                ((TextBlock)row.Children[1]).Text = small ? categories[i].compact : categories[i].label;
            }
        }
    }
}
