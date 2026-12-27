using System;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace SpaceManager
{
    public enum ToolSymbol
    {
        More, Settings, Search, Scan, Add, Refresh, Close, Previous, Next, Up, Choose, Favorite,
        Export, Layout, Folder, Info, Rows, Columns, Brand, Check, Down, Trash, Minus, Link, Photo, Video, Document, Sound, Code, Archive, Drive, Move, Copy, Rename, Collection, Locate, Relation, Fit, Back
    }

    // 所有工具图形使用 24 单位网格、相同的笔锋和光学中心。不接管父按钮的命中或辅助名称。
    public sealed class ToolGlyph : FrameworkElement
    {
        static ToolGlyph()
        {
            WidthProperty.OverrideMetadata(typeof(ToolGlyph), new FrameworkPropertyMetadata(20d));
            HeightProperty.OverrideMetadata(typeof(ToolGlyph), new FrameworkPropertyMetadata(20d));
        }
        public ToolGlyph()
        {
            IsHitTestVisible = false;
            SnapsToDevicePixels = false;
        }

        public static readonly DependencyProperty SymbolProperty = DependencyProperty.Register(
            nameof(Symbol), typeof(ToolSymbol), typeof(ToolGlyph),
            new FrameworkPropertyMetadata(ToolSymbol.More, FrameworkPropertyMetadataOptions.AffectsRender));

        public ToolSymbol Symbol
        {
            get => (ToolSymbol)GetValue(SymbolProperty);
            set => SetValue(SymbolProperty, value);
        }

        public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(
            typeof(ToolGlyph), new FrameworkPropertyMetadata(Brushes.Black,
                FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

        public Brush Foreground
        {
            get => (Brush)GetValue(ForegroundProperty);
            set => SetValue(ForegroundProperty, value);
        }

        protected override void OnRender(DrawingContext dc) =>
            Draw(dc, Symbol, ActualWidth / 2, ActualHeight / 2, Math.Min(ActualWidth, ActualHeight), Foreground);

        internal const string FolderPath = "M2.5 7 Q2.5 4.5 5 4.5 H9 L12 7 H19 Q21.5 7 21.5 9.5 V17 Q21.5 19.5 19 19.5 H5 Q2.5 19.5 2.5 17 Z";

        internal static void Draw(DrawingContext dc, ToolSymbol symbol, double x, double y, double size, Brush ink)
        {
            if (size <= 0) return;
            double scale = size / 24;
            dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, x - size / 2, y - size / 2));
            void Stroke(string path, double weight = 1.95) =>
                dc.DrawGeometry(null, MapPaint.Outline(ink, weight), MapPaint.Shape(path));
            void Circle(double u, double v, double radius, double weight) =>
                dc.DrawEllipse(null, MapPaint.Outline(ink, weight), new Point(u, v), radius, radius);
            switch (symbol)
            {
                case ToolSymbol.Brand:
                    dc.DrawRoundedRectangle(ink, null, new Rect(2, 2, 8.6, 20), 2.6, 2.6);
                    dc.DrawRoundedRectangle(ink, null, new Rect(13.4, 2, 8.6, 8.6), 2.6, 2.6);
                    dc.DrawRoundedRectangle(ink, null, new Rect(13.4, 13.4, 8.6, 8.6), 2.6, 2.6);
                    break;
                case ToolSymbol.Check: Stroke("M4 12.4 L9.2 17.6 L20.4 6.4", 2.65); break;
                case ToolSymbol.Down: Stroke("M4.4 8.4 L12 16 L19.6 8.4", 2.35); break;
                case ToolSymbol.Collection:
                    Stroke("M2.8 8 L12 3.2 L21.2 8 L12 12.8 Z M2.8 12.3 L12 17.1 L21.2 12.3 M2.8 16.6 L12 21.4 L21.2 16.6", 1.75);
                    break;
                case ToolSymbol.Locate:
                    Circle(12, 12, 7.6, 1.85);
                    Stroke("M12 1.6 V5.4 M12 18.6 V22.4 M1.6 12 H5.4 M18.6 12 H22.4", 1.85);
                    dc.DrawEllipse(ink, null, new Point(12, 12), 2.3, 2.3);
                    break;
                case ToolSymbol.Fit:
                    Stroke("M3.5 9 V5.5 Q3.5 3.5 5.5 3.5 H9 M15 3.5 H18.5 Q20.5 3.5 20.5 5.5 V9 M20.5 15 V18.5 Q20.5 20.5 18.5 20.5 H15 M9 20.5 H5.5 Q3.5 20.5 3.5 18.5 V15", 1.95);
                    break;
                case ToolSymbol.Relation:
                    Circle(5.7, 12, 3.05, 1.9);
                    Circle(18.1, 5.6, 3.05, 1.9);
                    Circle(18.1, 18.4, 3.05, 1.9);
                    Stroke("M8.45 10.6 L15.35 7 M8.45 13.4 L15.35 17", 1.9);
                    break;
                case ToolSymbol.Move:
                    Stroke("M3 7.3 H19.8 M15.5 3 L20 7.3 L15.5 11.6 M21 16.7 H4.2 M8.5 12.4 L4 16.7 L8.5 21", 1.85);
                    break;
                case ToolSymbol.Copy:
                    dc.DrawRoundedRectangle(null, MapPaint.Outline(ink, 1.85), new Rect(8, 7.7, 12.5, 13.8), 2.65, 2.65);
                    Stroke("M4.8 16.2 Q3.5 15.7 3.5 13.8 V5.1 Q3.5 2.6 6.2 2.6 H13.9 Q15.9 2.6 16.3 4.5", 1.85);
                    break;
                case ToolSymbol.Rename:
                    Stroke("M4 19.7 L5.2 14.6 L16.6 3.2 Q17.7 2.1 18.9 3.3 L20.7 5.1 Q21.9 6.3 20.8 7.4 L9.4 18.8 Z M14.3 5.5 L18.5 9.7 M13.3 20.5 H21", 1.85);
                    break;
                case ToolSymbol.Drive:
                    Stroke("M2.5 13 L5.8 5.8 Q6.3 4.8 7.5 4.8 H16.5 Q17.7 4.8 18.2 5.8 L21.5 13 M7 16.2 H10.2", 1.75);
                    dc.DrawRoundedRectangle(null, MapPaint.Outline(ink, 1.75), new Rect(2.5, 12, 19, 7.8), 2.1, 2.1);
                    dc.DrawEllipse(ink, null, new Point(17.2, 16.1), 1, 1);
                    break;
                case ToolSymbol.Trash: Stroke(Desk.Bin, 1.92); break;
                case ToolSymbol.Minus: Stroke("M3 12 H21", 2.25); break;
                case ToolSymbol.Link: Stroke(MapPaint.IconFor("链接或占位")); break;
                case ToolSymbol.Photo: Stroke(MapPaint.IconFor("图像")); break;
                case ToolSymbol.Video: Stroke(MapPaint.IconFor("视频")); break;
                case ToolSymbol.Document: Stroke(MapPaint.IconFor("文档"), 2.1); break;
                case ToolSymbol.Sound: Stroke(MapPaint.IconFor("音频")); break;
                case ToolSymbol.Code: Stroke(MapPaint.IconFor("工程源码")); break;
                case ToolSymbol.Archive: Stroke(MapPaint.IconFor("压缩包")); break;
                case ToolSymbol.More:
                    for (int i = -1; i <= 1; i++)
                        dc.DrawEllipse(ink, null, new Point(12 + 7 * i, 12), 1.82, 1.82);
                    break;
                case ToolSymbol.Settings:
                    Stroke("M2.5 7 H5 M12 7 H21.5 M2.5 17 H12 M19 17 H21.5", 2);
                    Circle(8.5, 7, 3.15, 1.96);
                    Circle(15.5, 17, 3.15, 1.96);
                    break;
                case ToolSymbol.Search:
                    Circle(10.3, 10.25, 7.1, 2.05);
                    Stroke("M15.45 15.45 L21.1 21.1", 2.4);
                    break;
                case ToolSymbol.Scan:
                    Stroke("M4 12 L5.5 7.8 Q5.9 6.6 7.2 6.6 H9 M19.8 11.8 L19 10.5 M2.5 15 Q2.5 12.3 5 12.3 H19 Q21.5 12.3 21.5 15 V18.5 Q21.5 21 19 21 H5 Q2.5 21 2.5 18.5 Z",1.8);
                    Stroke("M6.2 16.7 H9.5 M17.8 16.7 H18 M12.3 8.4 A4.6 4.6 0 0 1 20.8 5.1 M21.2 2 V5.7 H17.5",1.96);
                    break;
                case ToolSymbol.Back: Stroke("M10.5 4.7 L3.3 12 L10.5 19.3 M3.6 12 H21",2.25); break;
                case ToolSymbol.Add: Stroke("M12 3 V21 M3 12 H21", 2.25); break;
                case ToolSymbol.Refresh: Stroke("M20 4.5 V10 H14.5 M19.7 9.45 A8.3 8.3 0 1 0 19.4 16.3", 2.14); break;
                case ToolSymbol.Close: Stroke("M5.7 5.7 L18.3 18.3 M5.7 18.3 L18.3 5.7", 2.3); break;
                case ToolSymbol.Previous: Stroke("M15.2 4.4 L7.6 12 L15.2 19.6", 2.48); break;
                case ToolSymbol.Next: Stroke("M8.8 4.4 L16.4 12 L8.8 19.6", 2.48); break;
                case ToolSymbol.Up: Stroke("M4.4 11.5 L12 3.9 L19.6 11.5 M12 4 V20.4", 2.14); break;
                case ToolSymbol.Choose:
                    Circle(12, 12, 9.35, 1.91);
                    Stroke("M7.7 12 L10.8 15.1 L16.7 8.95", 2.16);
                    break;
                case ToolSymbol.Favorite:
                    Stroke("M12 2.6 L15.05 8.8 L21.9 9.8 L16.95 14.6 L18.12 21.2 L12 18.03 L5.88 21.2 L7.05 14.6 L2.1 9.8 L8.95 8.8 Z");
                    break;
                case ToolSymbol.Export:
                    Stroke("M12 2.7 V14.7 M7 9.9 L12 15 L17 9.9 M3 14.8 V18.3 Q3 21 5.7 21 H18.3 Q21 21 21 18.3 V14.8");
                    break;
                case ToolSymbol.Layout:
                    Stroke("M7 3 H17 Q21 3 21 7 V17 Q21 21 17 21 H7 Q3 21 3 17 V7 Q3 3 7 3 Z M11 3 V21 M11 11.4 H21");
                    break;
                case ToolSymbol.Folder:
                    Stroke(FolderPath);
                    break;
                case ToolSymbol.Rows:
                    Stroke("M5 3 H19 Q21 3 21 5 V8 Q21 10 19 10 H5 Q3 10 3 8 V5 Q3 3 5 3 Z " +
                        "M5 14 H19 Q21 14 21 16 V19 Q21 21 19 21 H5 Q3 21 3 19 V16 Q3 14 5 14 Z");
                    break;
                case ToolSymbol.Columns:
                    Stroke("M5 3 H8 Q10 3 10 5 V19 Q10 21 8 21 H5 Q3 21 3 19 V5 Q3 3 5 3 Z " +
                        "M16 3 H19 Q21 3 21 5 V19 Q21 21 19 21 H16 Q14 21 14 19 V5 Q14 3 16 3 Z");
                    break;
                case ToolSymbol.Info:
                    Circle(12, 12, 9.6, 1.86);
                    dc.DrawEllipse(ink, null, new Point(12, 7.5), 1.29, 1.29);
                    Stroke("M10.9 11.4 H12 V16.8 M10.5 16.8 H13.5", 1.88);
                    break;
            }
            dc.Pop();
        }
    }
}
