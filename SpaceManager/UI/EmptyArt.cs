using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    public enum EmptySubject
    {
        Disk, Scan, Offline, Unsupported, Search, Folder, Collection, History, Apps, Stats
    }

    // 空态复用分类与工具符号。补充操作指引交由提示及辅助功能读取。
    public sealed class EmptyArt : FrameworkElement
    {
        public static readonly DependencyProperty SubjectProperty = DependencyProperty.Register(
            nameof(Subject), typeof(EmptySubject), typeof(EmptyArt),
            new FrameworkPropertyMetadata(EmptySubject.Disk, FrameworkPropertyMetadataOptions.AffectsRender));
        public EmptySubject Subject
        {
            get => (EmptySubject)GetValue(SubjectProperty);
            set => SetValue(SubjectProperty, value);
        }

        public EmptyArt()
        {
            IsHitTestVisible = false;
            Width = Height = 68;
            HorizontalAlignment = HorizontalAlignment.Center;
            // 主题切换时让现有空态重新取色，不重新加载内容。
            SetResourceReference(ThemeProperty, "Dim");
        }
        private static readonly DependencyProperty ThemeProperty = DependencyProperty.Register(
            "Theme", typeof(Brush), typeof(EmptyArt), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        internal static StackPanel Message(EmptySubject subject, string title, string hint, Button action = null)
        {
            var block = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
                MaxWidth = 410, Margin = new Thickness(12)
            };
            new EmptyArt { Subject = subject }.AddTo(block);
            Ui.Text(title, "SectionTitle", "Ink", 17).Help(hint).Gap(12).AddTo(block).TextAlignment = TextAlignment.Center;
            if (action != null)
            {
                action.HorizontalAlignment = HorizontalAlignment.Center;
                action.Gap(18).AddTo(block);
            }
            return block;
        }

        protected override void OnRender(DrawingContext dc) =>
            Draw(dc, Subject, ActualWidth / 2, ActualHeight / 2, Math.Min(ActualWidth, ActualHeight));

        internal static void Draw(DrawingContext dc, EmptySubject subject, double x, double y, double size)
        {
            if (size < 1) return;
            if (size >= 38 && !SystemParameters.HighContrast)
            {
                StateIllustration.Paint(dc,subject,x,y,size);
                return;
            }
            Brush ink = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : Desk.Dim;
            switch (subject)
            {
                case EmptySubject.Search:
                    ToolGlyph.Draw(dc, ToolSymbol.Search, x, y, size * .9, ink);
                    return;
                case EmptySubject.Collection:
                    CategoryMark.Draw(dc, Kind.Project, new Point(x, y), size, ink);
                    return;
                case EmptySubject.Apps:
                    CategoryMark.Draw(dc, Kind.App, new Point(x, y), size, ink);
                    return;
                case EmptySubject.Folder:
                    ToolGlyph.Draw(dc, ToolSymbol.Folder, x, y, size, ink);
                    return;
                case EmptySubject.Scan:
                    ToolGlyph.Draw(dc, ToolSymbol.Scan, x, y, size * .9, ink);
                    return;
                case EmptySubject.Unsupported:
                    ToolGlyph.Draw(dc, ToolSymbol.Info, x, y, size * .9, ink);
                    return;
            }
            double scale = size / 24;
            dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, x - size / 2, y - size / 2));
            void Line(string path, double weight = 1.8) => dc.DrawGeometry(null, Outline(ink, weight), Shape(path));
            switch (subject)
            {
                case EmptySubject.History:
                    dc.DrawEllipse(null, Outline(ink, 1.8), new Point(12, 12), 9, 9);
                    Line("M12 6.9 V12 L16.2 14.7");
                    break;
                case EmptySubject.Stats:
                    Line("M5 12 V19 M12 5 V19 M19 9 V19", 3.5);
                    break;
                case EmptySubject.Offline:
                    dc.DrawEllipse(null, Outline(ink, 1.8), new Point(12, 12), 9, 9);
                    Line("M8.3 12 H15.7");
                    break;
                default:
                    Line(Desk.Drive);
                    break;
            }
            dc.Pop();
        }
    }
}
