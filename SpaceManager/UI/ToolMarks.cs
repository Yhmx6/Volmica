using System;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SpaceManager
{
    internal static class ToolMarks
    {
        internal static bool IsManager(string owner,string title) =>
            owner==LocalClassifier.ManagerId && (title==Info.Title || title==Info.LegacyTitle);

        internal static BitmapSource ManagerLogo()
        {
            var resource=Application.GetResourceStream(new Uri("pack://application:,,,/Volmica;component/Assets/Mark.png"));
            if(resource==null)return null;
            using var source=resource.Stream;
            var bitmap=BitmapFrame.Create(source,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
            // BitmapFrame 即便已冻结，IsDownloading 仍会回访创建线程的解码器。
            // 在图标线程复制原尺寸像素，只交付独立的只读位图。
            return LocalDecoder.Freeze(bitmap,4096);
        }

        internal static bool HasPixels(BitmapSource source)
        {
            if(source==null || source.PixelWidth<1 || source.PixelHeight<1)return false;
            var pixels=source.Format==PixelFormats.Bgra32 || source.Format==PixelFormats.Pbgra32
                ? source : new FormatConvertedBitmap(source,PixelFormats.Pbgra32,null,0);
            int stride=pixels.PixelWidth*4;
            var buffer=new byte[stride*pixels.PixelHeight];
            pixels.CopyPixels(buffer,stride,0);
            for(int i=3;i<buffer.Length;i+=4)
                if(buffer[i]!=0)return true;
            return false;
        }

        // 只比较本次图标核对中已解码的像素。相同图像不能证明程序相同。
        internal static string Fingerprint(ImageSource image)
        {
            if(image is not BitmapSource bitmap || bitmap.PixelWidth<=0 || bitmap.PixelHeight<=0 ||
                bitmap.PixelWidth>512 || bitmap.PixelHeight>512)return "";
            try
            {
                var converted=new FormatConvertedBitmap(bitmap,PixelFormats.Pbgra32,null,0);
                int stride=converted.PixelWidth*4;
                var pixels=new byte[stride*converted.PixelHeight];
                converted.CopyPixels(pixels,stride,0);
                using var sha=SHA256.Create();
                return stride+"-"+Convert.ToBase64String(sha.ComputeHash(pixels));
            }
            catch(Exception ex)when(ex is InvalidOperationException or NotSupportedException or ArgumentException){return "";}
        }
    }
}
