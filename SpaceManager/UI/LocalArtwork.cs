using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using Microsoft.Win32;

namespace SpaceManager
{
    internal static partial class Icons
    {
        private static Dictionary<string,IconCandidate> manual=new Dictionary<string,IconCandidate>(Info.CI);
        internal static void UseProfile(Store db)
        {
            try
            {
                var saved=db.Get("localArtwork");
                manual=string.IsNullOrEmpty(saved) || saved=="{}" ? new Dictionary<string,IconCandidate>(Info.CI) :
                    new Dictionary<string,IconCandidate>(Info.Read<Dictionary<string,IconCandidate>>(saved),Info.CI);
            }
            catch {manual=new Dictionary<string,IconCandidate>(Info.CI);}
            ContentPreview.Reset();
            Invalidate();
        }
        internal static bool HasChoice(string id)=>manual.ContainsKey(id);
        internal static void SetChoice(Store db,string id,IconCandidate source)
        {
            if(string.IsNullOrWhiteSpace(id))throw new InvalidOperationException("缺少所属对象。");
            var choices=new Dictionary<string,IconCandidate>(manual,Info.CI);
            if(source==null)choices.Remove(id);else choices[id]=source;
            db.Set("localArtwork",Info.Json(choices));manual=choices;
            InvalidateOne(id);
        }
        private static ImageSource ReadImage(IconCandidate item, int pixels, out string reason, out FileFact stamp)
        {
            IntPtr icon=IntPtr.Zero;
            reason="资源格式或尺寸不支持"; stamp=default;
            try
            {
                string path=Ntfs.Normalize(item.Path);
                if(!Ntfs.IsDrivePath(path) || !Ntfs.SafeParents(path,out _)){reason="资源缺失、受限或不是本地普通文件";return null;}
                string ext=Path.GetExtension(path).ToLowerInvariant();
                if (ext is not (".exe" or ".dll" or ".ico" or ".png" or ".jpg" or ".jpeg"))return null;
                if(item.Volume!="" && Ntfs.VolumeAt(path).Id!=item.Volume){reason="资源所在磁盘已替换";return null;}
                // 读取期间保持句柄并禁止替换。仅提取图标资源，不启动任何可执行文件。
                using var source=Ntfs.Open(path,Ntfs.ReadAttributes,Ntfs.ShareRead|Ntfs.ShareWrite);
                var fact=Ntfs.Fact(source,path);stamp=fact;
                if(fact.Folder || fact.Size<=0 || item.Key!="" && fact.TagKey!=item.Key ||
                   !Ntfs.Same(Ntfs.FinalName(source),path) || (fact.Flags&Ntfs.Encrypted)!=0){reason="文件身份、属性或实际位置已变化";return null;}
                if(ext==".ico")
                {
                    if(fact.Size>4194304)return null;
                    // 有些厂商把 PNG 以 .ico 名保存。仅对完整 PNG 文件头改用受限图片解码。
                    using var header=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                    var magic=new byte[8];
                    if(header.Read(magic,0,8)==8 && BitConverter.ToUInt64(magic,0)==0x0a1a0a0d474e5089UL)ext=".png";
                }
                if(ext is ".exe" or ".ico" or ".dll")
                {
                    if(item.Number is <-65535 or >65535)return null;
                    if(!LargeIcon(path,item.Number,out icon,pixels))
                    {
                        if(item.Number==0)return null;
                        if(icon!=IntPtr.Zero)DestroyIcon(icon);
                        icon=IntPtr.Zero;
                        if(!LargeIcon(path,0,out icon,pixels))return null;
                    }
                    var result=Imaging.CreateBitmapSourceFromHIcon(icon,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
                    result.Freeze();
                    if(!ToolMarks.HasPixels(result)){reason="图标完全透明";return null;}
                    return result;
                }
                if(fact.Size>4194304)return null;
                using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                var preview=BitmapFrame.Create(file,BitmapCreateOptions.DelayCreation|BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None);
                if(preview.PixelWidth<1 || preview.PixelHeight<1 || preview.PixelWidth>4096 || preview.PixelHeight>4096 ||
                   preview.PixelHeight>3*preview.PixelWidth || preview.PixelWidth>3*preview.PixelHeight)return null;
                if((item.Source=="Steam 游戏库" || item.Source=="当前应用包清单" || item.Source=="应用包统一标志") && Math.Abs(preview.PixelWidth-preview.PixelHeight)>2){reason="已排除非方形资源";return null;}
                file.Position=0;
                var logo=new BitmapImage();
                logo.BeginInit();logo.StreamSource=file;
                logo.CacheOption=BitmapCacheOption.OnLoad;
                if(preview.PixelWidth>=preview.PixelHeight)logo.DecodePixelWidth=Math.Min(Math.Max(128,pixels),preview.PixelWidth);
                else logo.DecodePixelHeight=Math.Min(Math.Max(128,pixels),preview.PixelHeight);
                logo.EndInit();logo.Freeze();
                if(!ToolMarks.HasPixels(logo)){reason="图标完全透明";return null;}
                return logo;
            }
            catch(Exception){reason="文件受限或图像解码失败";return null;}
            finally{if(icon!=IntPtr.Zero)DestroyIcon(icon);}
        }
        internal static IconCandidate LocalChoice(string path)
        {
            var file=Ntfs.Normalize(path);
            if(!Ntfs.SafeParents(file,out _) || !Ntfs.VolumeAt(file).Supported)
                throw new IOException("请选择本机 NTFS 卷中的普通图片、图标或程序。");
            var fact=Ntfs.Fact(file);
            if(fact.Folder)throw new IOException("请选择图标文件。");
            return new IconCandidate{Path=file,Key=fact.TagKey,Volume=Ntfs.VolumeAt(file).Id,Source="手动指定",Rank=250,Changed=fact.Changed};
        }
    }

    public partial class MainWindow
    {
        private readonly HashSet<string> dirtyArtwork=new HashSet<string>(Info.CI);
        private event Action<HashSet<string>> ArtworkUpdated;

        private void OnArtworkInvalidated(string owner)
        {
            if(Dispatcher.HasShutdownStarted)return;
            lock(dirtyArtwork)
            {
                if(!dirtyArtwork.Add(owner) || dirtyArtwork.Count>1)return;
            }
            Dispatcher.BeginInvoke(new Action(()=>{
                HashSet<string> owners;
                lock(dirtyArtwork){owners=new HashSet<string>(dirtyArtwork,Info.CI);dirtyArtwork.Clear();}
                if(initialized && !shuttingDown)RefreshArtwork(owners);
            }));
        }
        private void RefreshArtwork(HashSet<string> owners)
        {
            if(views.TryGetValue(PageId.Home,out var view))
            {
                var home=(HomeView)view;
                home.Surface?.Map.DropDriveLayers();
                home.DiscardWarmRows();
            }
            fresh.Remove(PageId.Home);
            fresh.Remove(PageId.Apps);
            fresh.Remove(PageId.Stats);
            if(Current==PageId.Apps)
                foreach(AppRow row in Home.Rows.Items)
                {
                    if(owners==null || owners.Contains(row.OwnerId))row.RefreshImage(Data);
                }
            else if(Current==PageId.Stats && views.TryGetValue(Current,out var stats))
                ((StatsView)stats).RefreshImages(owners);
            else if(Current==PageId.Home)
                foreach(var tile in Home.Surface.Map.Tiles)tile.RefreshOwner(Data,owners);
            ArtworkUpdated?.Invoke(owners);
        }
        private void TrackArtwork(FrameworkElement view,string owner,Action refresh)
        {
            void Update(HashSet<string> set){if(set==null||set.Contains(owner))refresh();}
            view.Loaded+=(s,e)=>ArtworkUpdated+=Update;
            view.Unloaded+=(s,e)=>ArtworkUpdated-=Update;
        }
        private Expander ArtworkControls(string id,FrameworkElement heading,Action reopen)
        {
            void Apply(IconCandidate item)
            {
                Icons.SetChoice(Db,id,item);
                HideDrawer();Reload();reopen();
            }
            var choose=Ui.Btn("更换图标…",async()=>
            {
                var dialog=new OpenFileDialog{Title="选择本机图标或提取程序图标",CheckFileExists=true,Multiselect=false,
                    Filter="图标与图片|*.ico;*.png;*.jpg;*.jpeg|提取程序图标（不会运行）|*.exe;*.dll",DereferenceLinks=false};
                if(dialog.ShowDialog(this)!=true)return;
                var card=PaneContent.Content;
                try
                {
                    var candidate=Icons.LocalChoice(dialog.FileName);
                    var image=await Icons.Resolve(null,new[]{candidate});
                    if(shuttingDown||card!=PaneContent.Content)return;
                    if(image==null){Toast("无法读取此图标。图片限 4 MiB，请使用常规图标或图片。",true);return;}
                    Apply(candidate);
                }
                catch(Exception e){Alert("没有保存图标",e);}
            },"Link");
            choose.ToolTip="只记录本机选择。不会上传图片或启动所选程序。";
            var buttons = new WrapPanel();
            choose.AddTo(buttons);
            if(Icons.HasChoice(id))Ui.Btn("恢复自动匹配",()=>Try(()=>Apply(null)),"Link").Gap(0,0,8).AddTo(buttons);
            Ui.Btn("重试图标", ()=>
            {
                Icons.InvalidateOne(id);
                Reload();
                reopen();
            },"Link").Gap(0,0,8).AddTo(buttons);
            var badge = Ui.Text("图标", "Hint", "Sub", 13).Gap(0, 0, 10);
            badge.VerticalAlignment = VerticalAlignment.Center;
            var status = Ui.Explanation("正在核对图标…", "Hint", "Sub", 12.5);
            var original = new Image { Width = 42, Height = 42, Stretch = Stretch.Uniform, IsHitTestVisible = false };
            System.Windows.Automation.AutomationProperties.SetName(original, "原始图标");
            var body = new DockPanel();
            var sample = new Border { Child = original, Padding = new Thickness(6), CornerRadius = new CornerRadius(11),
                VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(sample, Dock.Left);
            sample.Gap(0, 0, 0, 10).AddTo(body);
            var tools = new StackPanel { VerticalAlignment = VerticalAlignment.Center }.AddTo(body);
            status.Gap(0, 1, 5).AddTo(tools);
            buttons.AddTo(tools);
            var panel = Ui.Disclosure("图标与来源", Ui.Card(body, 12).Gap(6, 2), Ui.Pair(heading, badge));
            int revision = 0;
            async void Describe()
            {
                int mine = ++revision;
                var ticket = Icons.Ticket(id);
                var source = await Icons.ForOwner(id, Data);
                if (shuttingDown || mine != revision || Icons.Ticket(id) != ticket) return;
                var info = Icons.InfoFor(id);
                status.Text = info?.Label ?? "未找到可信图标，正在使用占位图";
                status.Help(info?.Path);
                original.Source = source;
                sample.Background = IconContrast.OriginalBacking(source);
                sample.Visibility = Ui.Show(source != null);
                bool expired = Icons.HasChoice(id) && !string.IsNullOrWhiteSpace(info?.Note);
                badge.Text = expired ? "图标待核对" : "图标";
                badge.SetResourceReference(TextBlock.ForegroundProperty, expired ? "Accent" : "Sub");
                panel.Help(status.Text);
            }
            Describe();
            TrackArtwork(panel, id, Describe);
            return panel;
        }
        internal async void AttachArtwork(Panel area,string id,FrameworkElement fallback,int width=20)
        {
            var snapshot=Data;
            var ticket=Icons.Ticket(id);
            var source=await Icons.ForOwner(id,snapshot);
            if(ticket!=Icons.Ticket(id))return;
            if(source==null || shuttingDown || !area.Children.Contains(fallback))return;
            int pos=area.Children.IndexOf(fallback);
            var image=AppSymbol.Element(source,width);
            if(image==null)return;
            image.Margin=fallback.Margin;
            area.Children.RemoveAt(pos);area.Children.Insert(pos,image);
        }
    }
}
