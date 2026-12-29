using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace SpaceManager
{
    // 两种宽度复用同一组控件。调整窗口时不重建草稿、滑杆或键盘焦点。
    internal sealed class FinishLayout : Grid
    {
        internal readonly UniformGrid Modes = new UniformGrid { Columns = 2, Rows = 1, Width = 182 };
        internal readonly UniformGrid Presets = new UniformGrid { Columns = 4, Rows = 1 };
        internal readonly UniformGrid Customs = new UniformGrid { Columns = 2, Rows = 1 };
        internal readonly FinishPreview Preview = new FinishPreview();
        internal readonly TextBlock Status = Ui.Text("", "Hint", "Sub", 13);
        internal readonly TextBlock Notice = Ui.Explanation("", "Hint", "Ochre", 13);
        private readonly StackPanel backgroundControls = new StackPanel();
        private readonly StackPanel effects = new StackPanel();

        private FinishAdjustment blur;
        private readonly Border divider = new Border();
        private readonly TextBlock heading = Ui.Text("玻璃效果", "Hint", "Ink", 15);
        private readonly StackPanel adjustments = new StackPanel();
        private readonly Grid source;
        private readonly MainWindow host;

        internal FinishLayout(MainWindow host)
        {
            this.host = host;
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            ColumnDefinitions.Add(new ColumnDefinition());
            ColumnDefinitions.Add(new ColumnDefinition());
            backgroundControls.AddTo(this);
            var switcher = new Border { Style = Ui.Style("SegmentBox"), Child = SelectionRail.Group(Modes) };
            Status.TextTrimming = TextTrimming.CharacterEllipsis;
            Status.TextWrapping = TextWrapping.NoWrap;
            Status.VerticalAlignment = VerticalAlignment.Center;
            Status.Margin = new Thickness(10, 0, 10, 0);
            AutomationProperties.SetLiveSetting(Status, AutomationLiveSetting.Polite);
            var caption = new DockPanel();
            var title = Ui.Text("背景", "Hint", "Ink", 15).AddTo(caption);
            title.FontWeight = FontWeights.SemiBold;
            title.VerticalAlignment = VerticalAlignment.Center;
            Status.AddTo(caption);
            source = Ui.Pair(caption, switcher).AddTo(backgroundControls);
            Presets.AddTo(backgroundControls);
            Customs.AddTo(backgroundControls);
            AutomationProperties.SetLiveSetting(Notice, AutomationLiveSetting.Polite);
            Notice.Visibility = Visibility.Collapsed;
            Notice.Margin = new Thickness(2, 5, 0, 0);
            Notice.AddTo(backgroundControls);
            Preview.AddTo(backgroundControls);
            divider.SetResourceReference(Border.BackgroundProperty, "Hairline");
            divider.Width = 1;
            divider.HorizontalAlignment = HorizontalAlignment.Left;
            SetColumn(divider, 1);
            divider.AddTo(this);
            heading.FontWeight = FontWeights.SemiBold;
            heading.VerticalAlignment = VerticalAlignment.Center;
            heading.AddTo(effects);
            adjustments.AddTo(effects);
            effects.AddTo(this);
            Loaded += (s, e) => { host.SizeChanged += Resize; Fit(); };
            Unloaded += (s, e) => host.SizeChanged -= Resize;
        }

        internal double SheetWidth => host.ActualWidth >= 840 ? 824 : Math.Min(554, host.ActualWidth - 32);
        private void Resize(object sender, SizeChangedEventArgs args) => Fit();

        internal FinishAdjustment AddTrack(string label, int maximum, string suffix, bool background)
        {
            var row = new FinishAdjustment(label, maximum, suffix);
            if (background) blur = row;
            return row.AddTo(background ? backgroundControls : adjustments);
        }

        internal void ShowBlur(bool show)
        {
            blur.Visibility = Ui.Show(show);
            Fit();
        }

        internal void Fit()
        {
            bool wide = host.ActualWidth >= 840;
            bool shortWindow = host.ActualHeight < 555;
            bool picture = blur.Visibility == Visibility.Visible;
            if (host.PaneContent.Content == this)
            {
                // ShowPanel 每次打开弹窗都会重设这三项。只在本面板仍处于前台时调整。
                host.Drawer.Width = SheetWidth;
                host.Drawer.Margin = shortWindow ? new Thickness(16, 4, 16, 8) : new Thickness(16, 10, 16, 18);
                host.PaneScroll.Padding = shortWindow ? new Thickness(17, 3, 17, 4) : new Thickness(22, 14, 22, 18);
            }
            ColumnDefinitions[0].Width = new GridLength(wide ? 1.14 : 1, GridUnitType.Star);
            ColumnDefinitions[1].Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            SetColumn(effects, wide ? 1 : 0);
            SetRow(effects, wide ? 0 : 1);
            divider.Visibility = Ui.Show(wide);
            backgroundControls.Margin = new Thickness(0, 0, wide ? 24 : 0, 0);
            effects.Margin = new Thickness(wide ? 24 : 0, 0, 0, 0);
            source.Margin = new Thickness(0, 0, 0, shortWindow ? 2 : 10);
            Presets.Margin = Customs.Margin = new Thickness(-3, 0, -3, 0);
            bool showHeading = wide || host.ActualHeight >= 650;
            heading.Visibility = Ui.Show(showHeading);
            heading.Margin = wide ? new Thickness(0, 8, 0, 0) : new Thickness(0, 14, 0, 3);
            double gap = shortWindow ? 4 : 14;
            Preview.Margin = new Thickness(0, gap, 0, shortWindow ? 1 : 6);
            // 先留出弹窗边距、来源按钮和 28 DIP 的完整滑杆命中区，余量给预览。
            double spacing = wide ? (shortWindow ? 0 : 13) : Math.Min(13, Math.Max(0, (host.ActualHeight - 565) / 10));
            double room = host.ActualHeight - (shortWindow ? 196 + 77 : 239 + 100);
            double trackHeight = 28 + spacing;
            room -= wide ? trackHeight : 5 * trackHeight + (showHeading ? 39 : 0);
            Preview.Height = Math.Max(40, Math.Min(wide ? 158 : 152, room)) + (picture ? 0 : trackHeight);
            foreach (FinishAdjustment row in adjustments.Children)
                row.Layout(wide, spacing);
            blur.Layout(false, spacing);
        }
    }

    internal sealed class FinishAdjustment : Grid
    {
        internal readonly FinishSlider Track;
        private readonly TextBlock number = Ui.Text("", "Hint", "Sub", 13);

        internal FinishAdjustment(string caption, int maximum, string suffix)
        {
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });
            ColumnDefinitions.Add(new ColumnDefinition());
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var name = Ui.Text(caption, "Hint", "Ink", 14).AddTo(this);
            name.VerticalAlignment = number.VerticalAlignment = VerticalAlignment.Center;
            number.TextAlignment = TextAlignment.Right;
            number.AddTo(this);
            SetColumn(number, 2);
            Track = new FinishSlider
            {
                Style = Ui.Style("FinishSlider"), Minimum = 0, Maximum = maximum, IsMoveToPointEnabled = true,
                TickFrequency = 1, SmallChange = 1, LargeChange = 5, IsSnapToTickEnabled = true,
                VerticalAlignment = VerticalAlignment.Center, MinHeight = 25
            }.AddTo(this);
            AutomationProperties.SetName(Track, caption);
            number.Text = "0" + suffix;
            Track.ValueChanged += (s, e) => number.Text = (int)Track.Value + suffix;
        }

        internal void Layout(bool split, double spacing)
        {
            SetRow(Track, split ? 1 : 0);
            SetColumn(Track, split ? 0 : 1);
            SetColumnSpan(Track, split ? 3 : 1);
            Margin = split ? new Thickness(0, spacing == 0 ? 7 : 19, 0, 3) : new Thickness(0, spacing / 2, 0, spacing / 2);
        }
    }
}
