using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SpaceManager
{
    public sealed class SymbolImage : Image
    {
        // 让复用的列表行在主题变化时重新判断底色，不换图、不重新解码。
        private static readonly DependencyProperty SurfaceProperty = DependencyProperty.Register(
            "Surface",typeof(Brush),typeof(SymbolImage),new FrameworkPropertyMetadata(null,FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty MonogramProperty = DependencyProperty.Register(
            nameof(Monogram), typeof(string), typeof(SymbolImage), new FrameworkPropertyMetadata(""));

        public string Monogram { get => (string)GetValue(MonogramProperty); set => SetValue(MonogramProperty, value); }

        public SymbolImage()
        {
            Stretch = Stretch.Uniform;
            SetResourceReference(SurfaceProperty,"PanelSurface");
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        }
        protected override void OnRender(DrawingContext dc)
        {
            double r=System.Math.Max(ActualWidth,ActualHeight)*.64;
            if(r>3 && !SystemParameters.HighContrast && IconContrast.Support(Source,Desk.Dark) is Brush light)
                dc.DrawEllipse(light,null,new Point(ActualWidth*.5,ActualHeight*.5),r,r);
            base.OnRender(dc);
        }
    }

    internal static class AppSymbol
    {
        internal static SymbolImage Element(ImageSource source, double side, string monogram = null)
        {
            if (source == null) return null;
            return new SymbolImage { Width = side, Height = side, Source = source, Monogram = monogram, IsHitTestVisible = false };
        }
    }
}
