using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;

namespace SpaceManager
{
    // 只为可见项量字。完整名称一直留在行数据、路径提示与辅助名称里。
    public sealed class FileNameView : Decorator
    {
        private readonly TextBlock label = new TextBlock { TextTrimming = TextTrimming.None };
        public static readonly DependencyProperty FullNameProperty = DependencyProperty.Register(
            nameof(FullName), typeof(string), typeof(FileNameView),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure,
                (o, e) => AutomationProperties.SetName(((FileNameView)o).label, (string)e.NewValue ?? "")));

        public string FullName { get => (string)GetValue(FullNameProperty); set => SetValue(FullNameProperty, value); }
        public bool TwoLines
        {
            get => label.TextWrapping == TextWrapping.Wrap;
            set
            {
                label.TextWrapping = value ? TextWrapping.Wrap : TextWrapping.NoWrap;
                label.LineHeight = value ? 19 : double.NaN;
                label.LineStackingStrategy = value ? LineStackingStrategy.BlockLineHeight : LineStackingStrategy.MaxHeight;
            }
        }
        internal static FileNameView Subline(string text)
        {
            var label = new FileNameView {FullName = text, ToolTip = text, VerticalAlignment = VerticalAlignment.Center};
            TextElement.SetFontSize(label, 12);
            label.SetResourceReference(TextElement.ForegroundProperty, "Dim");
            return label;
        }

        internal string Displayed => label.Text;

        public FileNameView() { Child = label; }

        internal static FileNameView Heading(string name, double size = 14)
        {
            var title = new FileNameView { FullName = name, VerticalAlignment = VerticalAlignment.Center, ToolTip = name };
            TextBlock.SetFontSize(title, size);
            TextBlock.SetFontWeight(title, FontWeights.SemiBold);
            return title;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double width = Math.Max(0, availableSize.Width - 1);
            bool two = TwoLines;
            var limit = new Size(two ? width : double.PositiveInfinity, double.PositiveInfinity);
            bool Fits(string value)
            {
                if (label.Text != value) label.Text = value;
                label.Measure(limit);
                return two ? label.DesiredSize.Height <= 40 : label.DesiredSize.Width <= width;
            }
            string result = Condense(FullName ?? "", Fits);
            if (label.Text != result) Fits(result);
            return new Size(Math.Min(availableSize.Width, label.DesiredSize.Width + 1), label.DesiredSize.Height);
        }

        internal static string Condense(string name, Func<string, bool> fits)
        {
            if (name.Length == 0 || fits(name)) return name;
            var points = Boundaries(name);
            int n = points.Count - 1;
            int dot = name.LastIndexOf('.');
            if (dot > 0)
            {
                int prior = name.LastIndexOf('.', dot - 1);
                if (prior > 0 && dot - prior <= 6 && name.Length - dot <= 6) dot = prior;
            }
            int dotIndex = dot > 0 ? points.BinarySearch(dot) : -1;
            int suffix = dotIndex > 0 && n - dotIndex <= 14 ? n - dotIndex : 0;
            // 完整后缀优先，另给相似文件名的尾号留位置。过窄时从末尾开始保留。
            string Splice(int keep)
            {
                int tail = Math.Min(keep, Math.Max(suffix == 0 ? 0 : suffix + (keep > suffix + 4 ? 2 : 0), (keep + 2) / 3));
                return name.Substring(0, points[keep - tail]) + "…" + name.Substring(points[n - tail]);
            }
            int low = 0, high = n - 1;
            while (low < high)
            {
                int mid = (low + high + 1) / 2;
                if (fits(Splice(mid))) low = mid;
                else high = mid - 1;
            }
            return Splice(low);
        }

        private static List<int> Boundaries(string name)
        {
            var result = new List<int>();
            int regional = 0;
            foreach (int i in StringInfo.ParseCombiningCharacters(name))
            {
                int cp = char.IsSurrogatePair(name, i) ? char.ConvertToUtf32(name, i) : name[i];
                bool flag = cp >= 0x1F1E6 && cp <= 0x1F1FF;
                regional = flag ? regional + 1 : 0;
                if (i != 0 && (name[i] == '\u200D' || name[i - 1] == '\u200D' ||
                    cp >= 0x1F3FB && cp <= 0x1F3FF || flag && regional % 2 == 0)) continue;
                result.Add(i);
            }
            result.Add(name.Length);
            return result;
        }
    }
}
