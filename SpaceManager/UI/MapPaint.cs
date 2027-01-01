using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SpaceManager
{
    internal static class MapPaint
    {
        private static readonly Typeface sans = new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI, Microsoft YaHei"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private static readonly Typeface semibold = new Typeface(sans.FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        internal static Typeface Body => sans;
        internal static Typeface Strong => semibold;
        internal static readonly Typeface Symbols = new Typeface("Segoe MDL2 Assets");
        private static readonly Dictionary<string, SolidColorBrush> cache = new Dictionary<string, SolidColorBrush>(StringComparer.Ordinal);
        internal static SolidColorBrush Brush(string hex)
        {
            if (!cache.TryGetValue(hex, out var paint))
                cache.Add(hex, paint = Appearance.Raw(hex));
            return paint;
        }
        internal static SolidColorBrush Mix(Brush accent, double opacity, string paper = "#FFFFFF")
        {
            Color c = ((SolidColorBrush)accent).Color, b = Brush(paper).Color;
            byte Blend(byte x, byte y) => (byte)Math.Round(x * opacity + y * (1 - opacity));
            var p = new SolidColorBrush(Color.FromRgb(Blend(c.R, b.R), Blend(c.G, b.G), Blend(c.B, b.B)));
            p.Freeze();
            return p;
        }
        internal static LinearGradientBrush Fade(SolidColorBrush a, SolidColorBrush b, double angle = 90)
        {
            var value = new LinearGradientBrush(a.Color, b.Color, angle);
            value.Freeze();
            return value;
        }
        internal static Pen Outline(Brush color, double line = 1)
        {
            var p = new Pen(color, line) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            if(color.IsFrozen)p.Freeze();
            return p;
        }
        private static readonly Dictionary<string, Geometry> vector = new Dictionary<string, Geometry>();
        internal static Geometry Shape(string spec)
        {
            if (!vector.TryGetValue(spec, out var shape))
            {
                shape = Geometry.Parse(spec);
                shape.Freeze();
                vector.Add(spec, shape);
            }
            return shape;
        }
        internal static void Icon(DrawingContext dc, string spec, double cx, double cy, double size, Brush color, double thickness = 1.65)
        {
            double s = size / 24;
            dc.PushTransform(new MatrixTransform(s, 0, 0, s, cx - size / 2, cy - size / 2));
            dc.DrawGeometry(null, Outline(color, thickness), Shape(spec));
            dc.Pop();
        }
        internal static string IconFor(string category) => category switch
        {
            "图像" => "M3 17 L9 10 L14 15 L17.5 11 L21 15 M16 5 A1.5 1.5 0 1 0 16.01 5",
            "音频" => "M4 10 V14 M9.3 4 V20 M14.7 7 V17 M20 10 V14",
            "文件夹" => ToolGlyph.FolderPath,
            "链接或占位" => "M7 5 H19 V17 M19 5 L5 19",
            "压缩包" => "M7 4 H17 M5 8 H19 M3 12 H21 V20 H3 Z M10 15.5 H14",
            "工程源码" => IconFor(AppPurpose.Dev),
            "程序" => IconFor(AppPurpose.Support),
            "视频" => IconFor(AppPurpose.Media),
            "文档" or "其他文件" => IconFor(AppPurpose.Office),
            AppPurpose.Design => "M4 15 L15 4 Q17 2 20 5 Q22 7 20 9 L9 20 L3 21 Z M13 6 L18 11",
            AppPurpose.Dev => "M7 6 L2 12 L7 18 M17 6 L22 12 L17 18 M14 3 L10 21",
            AppPurpose.Games => "M3 12 H11 M7 8 V16 M15.4 14.5 h.6 M19.4 10 h.6",
            AppPurpose.Office => "M5 6 H19 M5 12 H19 M5 18 H14",
            AppPurpose.Net => "M12 3 A9 9 0 1 0 12.01 3 M3 12 H21 M12 3 Q6 12 12 21 Q18 12 12 3",
            AppPurpose.Media => "M7 5 Q7 3 9 4 L20 11 Q21.5 12 20 13 L9 20 Q7 21 7 19 Z",
            AppPurpose.Tools => "M3 7 H6 M11 7 H21 M3 17 H13 M18 17 H21 M8.5 4.5 A2.5 2.5 0 1 0 8.51 4.5 M15.5 14.5 A2.5 2.5 0 1 0 15.51 14.5",
            AppPurpose.Support => "M4 4 H20 V20 H4 Z M10 12 H14",
            AppPurpose.Other => "M8 8 A4 4 0 1 1 14.2 11.4 Q12 12.6 12 14.5 M12 19 V19.1",
            _ => "M3 8 L12 3 L21 8 L12 13 Z M3 12.5 L12 17 L21 12.5 M3 16.5 L12 21 L21 16.5"
        };
        internal static SolidColorBrush Tone(string category) => Brush(category switch
        {
            "图像" => "#178374",
            "视频" => "#7651AC",
            "音频" => "#A14676",
            "文档" => "#3873AF",
            "文件夹" => "#BA782B",
            "程序" => "#586D8F",
            "工程源码" => "#5563B4",
            "压缩包" => "#986030",
            AppPurpose.Design => "#CF5F68",
            AppPurpose.Dev => "#5964C6",
            AppPurpose.Games => "#6A75BE",
            AppPurpose.Office => "#3278C5",
            AppPurpose.Net => "#078991",
            AppPurpose.Media => "#CE8C32",
            AppPurpose.Tools => "#247E6E",
            AppPurpose.Support => "#506D8D",
            AppPurpose.Other => "#76868F",
            _ => "#32766F"
        });
        // 只改变末尾的容量单位，数值和单位共用基线。「待核实」等状态始终使用正文大小。
        internal static FormattedText Quantity(string text, double size, Brush ink, double ppd, Typeface face = null)
        {
            var line = new FormattedText(text ?? "", Info.Display, FlowDirection.LeftToRight,
                face ?? Body, size, ink, ppd) { TextAlignment = TextAlignment.Center };
            int split = text?.LastIndexOf(' ') ?? -1;
            if (size >= 14 && split > 0 && text.Length - split <= 4 &&
                (text.EndsWith("B", StringComparison.Ordinal) || text.EndsWith(" G", StringComparison.Ordinal) ||
                 text.EndsWith(" T", StringComparison.Ordinal)))
            {
                int count = text.Length - split - 1;
                line.SetFontSize(Math.Max(11.5, size * .64), split + 1, count);
                line.SetFontWeight(FontWeights.Normal, split + 1, count);
            }
            return line;
        }

        internal static FormattedText FittedQuantity(string text, double width, double preferred,
            double minimum, Brush ink, double ppd, Typeface face = null)
        {
            var line = Quantity(text, preferred, ink, ppd, face);
            // 单位有最小字号，缩小整行的比例不一定等于实际宽度变化。
            while (line.Width > width && preferred > minimum)
            {
                preferred = Math.Max(minimum, preferred * width / line.Width - .2);
                line = Quantity(text, preferred, ink, ppd, face);
            }
            return line;
        }

        internal static void DrawQuantity(DrawingContext dc, FormattedText line, double x, double y, double ppd)
        {
            dc.DrawText(line, new Point(x, Math.Round((y - line.Height * .5) * ppd) / ppd));
        }

        internal static void WriteQuantity(DrawingContext dc, string text, double centerX, double centerY, double width,
            double size, Brush ink, double ppd, Typeface face = null)
        {
            if (width < 3 || size < 2 || string.IsNullOrEmpty(text)) return;
            var line = FittedQuantity(text, width, size, 9.5, ink, ppd, face);
            if (line.Width > width)
            {
                Write(dc, text, centerX - width * .5, centerY, width, 9.5, ink, ppd, face, TextAlignment.Center);
                return;
            }
            DrawQuantity(dc, line, centerX, centerY, ppd);
        }

        public static void Write(DrawingContext dc, string text, double x, double centerY, double width, double size,
            Brush paint, double ppd, Typeface face = null, TextAlignment align = TextAlignment.Left)
        {
            if (string.IsNullOrEmpty(text) || width < 3 || size < 2)
                return;
            var line = new FormattedText(text, Info.Display, FlowDirection.LeftToRight, face ?? Body, size, paint, ppd)
            {
                MaxTextWidth = Math.Max(1, width),
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis,
                TextAlignment = align
            };
            // WPF 绘制时会同时产生排版指标。先记录字形，复用这次的实际行高做垂直居中。
            var offset=new TranslateTransform();
            dc.PushTransform(offset);
            dc.DrawText(line,new Point(x,0));
            dc.Pop();
            offset.Y=Math.Round((centerY-line.Height*.5)*ppd)/ppd;
            offset.Freeze();
        }
    }

    // Native Button automation and keyboard handling, with a custom drawing
    // surface. Visual-only annotations cannot intercept the button's hit area.
    internal class MapButton : Button
    {
        private static readonly ControlTemplate surface = new ControlTemplate(typeof(Button))
        {
            VisualTree = new FrameworkElementFactory(typeof(Border))
        };
        public Action<DrawingContext, double, double, double> Draw;
        // 摘要和容量卡仍是按钮。只缩放绘制内容，命中矩形与布局保持不变。
        internal PressFeedback TileFeedback {get;private set;}
        internal void UseTileFeedback()=>TileFeedback??=new PressFeedback(this,true);
        internal ToolbarFeedback Lens {get;private set;}
        internal void UseLens()=>Lens??=new ToolbarFeedback(this,this);
        internal bool Magnify(DrawingContext dc,double w,double h)
        {
            double factor=Lens?.Draw(dc,w,h)??1;
            if(factor==1)return false;
            dc.PushTransform(new ScaleTransform(factor,factor,w*.5,h*.5));
            return true;
        }
        // 自绘盘签没有 TextBlock 来监听前景变化。换肤时让 WPF 丢弃旧的字形绘制命令。
        static MapButton() => ForegroundProperty.OverrideMetadata(typeof(MapButton),
            new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender));
        public MapButton()
        {
            SetResourceReference(ForegroundProperty, "Ink");
            // 方块由 OnRender 完整绘制并命中检测。保留 Button 的键盘及自动化语义，
            // 在每个滚动区内不再为它额外实例化空 Border。
            Template = this is SpaceTile ? null : surface;
            Style = null;
            MinHeight = 0;
            MinWidth = 0;
            Cursor = Cursors.Hand;
            FocusVisualStyle = null;
            UseLayoutRounding = false;
            SnapsToDevicePixels = false;
            ToolTipService.SetInitialShowDelay(this, 320);
            ToolTipService.SetShowDuration(this, 30000);
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        }
        public void Describe(string name, string info, bool showTip = true)
        {
            AutomationProperties.SetName(this, name);
            AutomationProperties.SetHelpText(this, info);
            ToolTip = showTip ? info : null;
        }
        protected override void OnRender(DrawingContext dc)
        {
            if (ActualWidth < 1 || ActualHeight < 1)
                return;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            if(TileFeedback!=null)dc.PushTransform(TileFeedback.Scale);
            Draw?.Invoke(dc, ActualWidth, ActualHeight, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            if(TileFeedback!=null)dc.Pop();
        }
        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs args)
        {
            base.OnPropertyChanged(args);
            if(!IsLoaded)return;
            if(args.Property==IsPressedProperty)InvalidateVisual();
            if(args.Property==IsPressedProperty || args.Property==IsMouseOverProperty)
                TileFeedback?.Aim(IsMouseOver,IsPressed);
        }
        protected override void OnMouseEnter(MouseEventArgs e) { base.OnMouseEnter(e); InvalidateVisual(); }
        protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); InvalidateVisual(); }
        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnGotKeyboardFocus(e); InvalidateVisual(); }
        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnLostKeyboardFocus(e); InvalidateVisual(); }
    }
}

