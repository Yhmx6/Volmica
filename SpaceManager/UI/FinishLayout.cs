using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace SpaceManager
{
    // 宽窗对照预览和编辑区。紧凑时只移动原有控件，不重建草稿或改变焦点。
    internal sealed partial class FinishLayout : Grid
    {
        private readonly MainWindow host;
        private readonly Image overview = new Image { Stretch = Stretch.Uniform, Tag = SkinKind.Glass };
        private readonly Viewbox overviewBox = new Viewbox();
        private readonly MapBackdrop overviewPaper = new MapBackdrop { Visibility = Visibility.Collapsed };
        private readonly FinishPreview preview = new FinishPreview();
        private readonly TextBlock status = Ui.Text("", "Hint", "Sub", 13);
        private readonly TextBlock notice = Ui.Explanation("", "Hint", "Ochre", 13);
        private readonly UniformGrid presets = new UniformGrid { Columns = 4, Rows = 1 };
        private readonly UniformGrid customs = new UniformGrid { Columns = 2, Rows = 1 };
        private readonly StackPanel controls = new StackPanel();
        private readonly StackPanel effects = new StackPanel();
        private readonly Grid header, footer;
        private readonly Border previewCard, editorCard, divider = new Border { Height = 1 };
        private readonly TextBlock mapTitle = Title("总览预览"), tileTitle = Title("方块预览"), glassTitle = Title("玻璃效果");
        private readonly Button reset = Ui.Btn("恢复默认", null), cancel = Ui.Btn("取消", null), apply = Ui.Btn("应用", null, "Primary");
        private FinishAdjustment blur;

        private static TextBlock Title(string text)
        {
            var label = Ui.Text(text, "Hint", "Ink", 15);
            label.FontWeight = FontWeights.SemiBold;
            label.VerticalAlignment = VerticalAlignment.Center;
            return label;
        }

        internal FinishLayout(MainWindow owner, FrameworkElement displayMode)
        {
            host = owner;
            for (int i=0; i<4; i++) RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            ColumnDefinitions.Add(new ColumnDefinition());
            ColumnDefinitions.Add(new ColumnDefinition());
            var heading = Ui.Text("个性化", "SectionTitle", "Ink", 20);
            heading.VerticalAlignment = VerticalAlignment.Center;
            header = Ui.Pair(heading, displayMode).AddTo(this);
            SetColumnSpan(header, 2);

            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            mapTitle.AddTo(left);
            AutomationProperties.SetName(overview, "玻璃主题预览");
            overviewBox.Child = new Grid
            {
                Width=424, Height=188, Clip=new RectangleGeometry(new Rect(0,0,424,188),10,10),
                Children={overviewPaper,overview}
            };
            overviewBox.AddTo(left);
            tileTitle.AddTo(left);
            preview.AddTo(left);
            previewCard = Ui.Card(left).AddTo(this);
            SetRow(previewCard, 1);

            status.TextTrimming = TextTrimming.CharacterEllipsis;
            status.TextWrapping = TextWrapping.NoWrap;
            status.VerticalAlignment = VerticalAlignment.Center;
            status.TextAlignment = TextAlignment.Right;
            status.Margin = new Thickness(68,0,0,0);
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            new Grid { Children = { Title("壁纸"), status } }.AddTo(controls);
            presets.AddTo(controls);
            customs.AddTo(controls);
            AutomationProperties.SetLiveSetting(notice, AutomationLiveSetting.Polite);
            notice.Visibility = Visibility.Collapsed;
            notice.Gap(4).AddTo(controls);
            BuildEditor();
            divider.SetResourceReference(BackgroundProperty, "Hairline");
            divider.AddTo(controls);
            glassTitle.AddTo(controls);
            effects.AddTo(controls);
            editorCard = Ui.Card(controls).AddTo(this);
            foreach (var card in new[]{previewCard,editorCard})
            {
                card.SetResourceReference(BackgroundProperty,"GroupSurface");
                card.BorderThickness = new Thickness(0);
            }
            reset.HorizontalAlignment = HorizontalAlignment.Left;
            reset.ToolTip = "恢复默认壁纸和玻璃效果，点应用后保存";
            cancel.ToolTip = "放弃未应用的壁纸和玻璃调整";
            apply.ToolTip = "保存壁纸和玻璃效果";
            cancel.MinWidth = apply.MinWidth = 84;
            footer = Ui.Pair(reset, Ui.Row(cancel.Gap(0,0,0,10), apply)).AddTo(this);
            SetRow(footer, 3);
            SetColumnSpan(footer, 2);
            IsVisibleChanged += (s,e) =>
            {
                if(IsVisible) { host.SizeChanged += Resize; Fit(); }
                else host.SizeChanged -= Resize;
            };
            Fit();
        }

        private void Resize(object sender, SizeChangedEventArgs args) => Fit();
        private void Fit()
        {
            bool wide = host.ActualWidth >= 840;
            bool shortWindow = host.ActualHeight < (wide ? 580 : 700);
            bool medium = host.ActualHeight < (wide ? 650 : 780);
            bool tiny = host.ActualHeight < (wide ? 510 : 570);
            double gap = tiny ? 4 : shortWindow ? 8 : medium ? 10 : 16;
            double padding = shortWindow ? 12 : medium ? 16 : 20;
            ColumnDefinitions[0].Width = new GridLength(44, GridUnitType.Star);
            ColumnDefinitions[1].Width = wide ? new GridLength(56, GridUnitType.Star) : new GridLength(0);
            SetColumn(editorCard, wide ? 1 : 0);
            SetRow(editorCard, wide ? 1 : 2);
            header.Margin = new Thickness(0,shortWindow ? 0 : 6,0,gap);
            footer.Margin = new Thickness(0,gap,0,0);
            previewCard.Margin = new Thickness(0,0,wide ? 16 : 0,wide ? 0 : gap);
            previewCard.Padding = wide ? new Thickness(padding) : new Thickness(0);
            editorCard.Padding = new Thickness(padding, tiny ? 4 : padding, padding, tiny ? 4 : padding);
            mapTitle.Visibility = tileTitle.Visibility = Ui.Show(wide && !shortWindow);
            overviewBox.Visibility = Ui.Show(wide);
            overviewBox.MaxHeight = shortWindow ? 142 : medium ? 166 : 192;
            overviewBox.Margin = new Thickness(0,shortWindow ? 0 : 12,0,shortWindow ? 8 : 20);
            preview.Height = wide ? (shortWindow ? 88 : medium ? 100 : 120) : Math.Clamp(host.ActualHeight-534,40,112);
            preview.Margin = new Thickness(0,wide && !shortWindow ? 10 : 0,0,0);
            presets.Margin = new Thickness(-4,tiny ? 0 : gap*.75,-4,0);
            customs.Margin = new Thickness(-4,tiny ? 2 : 8,-4,0);
            divider.Margin = new Thickness(0,gap,0,gap);
            glassTitle.Visibility = Ui.Show(wide || !tiny);
            glassTitle.Margin = new Thickness(0,0,0,gap/2);
            blur.Layout(shortWindow ? 0 : 8);
            foreach (FinishAdjustment row in effects.Children) row.Layout(shortWindow ? 0 : medium ? 8 : 12);
            foreach (var entry in choices)
            {
                var (button,swatch,_) = entry.Value;
                bool preset = entry.Key is not ("color" or "picture");
                bool large = preset && !shortWindow;
                button.MinHeight = tiny ? 30 : 36;
                button.Padding = new Thickness(2,large ? 6 : 2,2,large ? 6 : 2);
                swatch.Width = large ? 64 : preset ? 20 : 32;
                swatch.Height = large ? 28 : 18;
                swatch.Margin = large ? new Thickness(0,0,0,4) : new Thickness(0,0,6,0);
                ((StackPanel)button.Content).Orientation = large ? Orientation.Vertical : Orientation.Horizontal;
            }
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
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
            var name = Ui.Text(caption, "Hint", "Ink", 14).AddTo(this);
            name.VerticalAlignment = number.VerticalAlignment = VerticalAlignment.Center;
            number.TextAlignment = TextAlignment.Right;
            number.AddTo(this);
            SetColumn(number, 2);
            Track = new FinishSlider
            {
                Style = Ui.Style("FinishSlider"), Minimum = 0, Maximum = maximum, IsMoveToPointEnabled = true,
                TickFrequency = 1, SmallChange = 1, LargeChange = 5, IsSnapToTickEnabled = true,
                VerticalAlignment = VerticalAlignment.Center, MinHeight = 28
            }.AddTo(this);
            SetColumn(Track, 1);
            AutomationProperties.SetName(Track, caption);
            number.Text = "0" + suffix;
            Track.ValueChanged += (s, e) => number.Text = (int)Track.Value + suffix;
        }

        internal void Layout(double spacing) => Margin = new Thickness(0,spacing/2,0,spacing/2);
    }
}
