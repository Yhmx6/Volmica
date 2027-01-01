using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Threading;

namespace SpaceManager
{
    public partial class MainWindow
    {
        private System.Collections.Generic.Dictionary<string,string> welcomeRoots;
        internal GlassSheet WelcomeCard;
        internal ComboBox WelcomeDisk;
        internal TextBlock WelcomeScope,WelcomeTitle,WelcomeError;
        internal ScrollViewer WelcomeList;
        internal Button WelcomeSave,WelcomeSkip;

        // 已有索引的窗口不解析首次选择磁盘的控件树。模板本身保留原事件和动态主题资源。
        private void EnsureWelcome()
        {
            if(WelcomeCard!=null)return;
            var root=(Grid)((DataTemplate)FindResource("WelcomeContent")).LoadContent();
            T Get<T>(string name) where T:FrameworkElement=>
                root.FindName(name) as T??throw new InvalidOperationException(name);
            WelcomeDisk=Get<ComboBox>(nameof(WelcomeDisk));
            WelcomeScope=Get<TextBlock>(nameof(WelcomeScope));
            WelcomeTitle=Get<TextBlock>(nameof(WelcomeTitle));
            WelcomeError=Get<TextBlock>(nameof(WelcomeError));
            WelcomeList=Get<ScrollViewer>(nameof(WelcomeList));
            WelcomeSkip=Get<Button>(nameof(WelcomeSkip));
            WelcomeSave=Get<Button>(nameof(WelcomeSave));
            WelcomeCard=Get<GlassSheet>(nameof(WelcomeCard));
            WelcomeLayer.Children.Add(root);
        }
        internal bool OfferWelcome()
        {
            if(Data.Volumes.Any(v=>v.Generation>0) || Db.Flag("startedLocal5") || Db.Flag("offeredIndex3"))return false;
            EnsureWelcome();
            LoadWelcomeDrives();
            WelcomeCard.Capture(ContentArea);
            Rail.IsEnabled=ContentArea.IsEnabled=false;
            WelcomeLayer.Visibility=Visibility.Visible;
            // 后台打开的窗口不应因切换欢迎层抢走输入。
            if(IsActive)
            {
                if(WelcomeDisk.Items.Count>0)WelcomeDisk.Focus();else WelcomeSkip.Focus();
            }
            return true;
        }
        private void LoadWelcomeDrives()
        {
            var disks=ScanTargets();
            welcomeRoots=disks.ToDictionary(v=>v.Id,v=>v.Root,Info.CI);
            var names=disks.Select(v=>v.Name+" "+Desk.Label(v)).ToArray();
            bool list=names.Length>3 || names.Sum(text=>text.Length)>25;
            WelcomeScope.TextAlignment=list?TextAlignment.Left:TextAlignment.Center;
            WelcomeScope.Text=string.Join(list?"\n":"　",names);
            WelcomeDisk.Items.Clear();
            foreach(var v in disks)
            {
                var choice=new ComboBoxItem
                {
                    Tag=v.Id,Content=new{Drive=v.Name,Label=Desk.Label(v),Available="可用 "+Desk.Amount(v.Available)},
                    ContentTemplate=(DataTemplate)WelcomeDisk.FindResource("WelcomeChoice")
                };
                var label=v.Name+"  "+Desk.Label(v)+"   ·   可用 "+Desk.Amount(v.Available);
                choice.Help(label);
                TextSearch.SetText(choice,v.Name+" "+Desk.Label(v));
                AutomationProperties.SetName(choice,label);
                WelcomeDisk.Items.Add(choice);
            }
            if(WelcomeDisk.Items.Count>1)
                WelcomeDisk.Items.Add(new System.Windows.Controls.ComboBoxItem{Content="全部在线 NTFS 磁盘",Tag="*"});
            int index=WelcomeDisk.Items.OfType<System.Windows.Controls.ComboBoxItem>().ToList()
                .FindIndex(x=>HostDisk(x)?.Name=="C:");
            WelcomeDisk.SelectedIndex=WelcomeDisk.Items.Count==0?-1:Math.Max(0,index);
            WelcomeDiskChanged(null,null);
        }
        private Volume HostDisk(System.Windows.Controls.ComboBoxItem item)=>Data.Drive(item?.Tag as string??"");
        private void WelcomeDiskChanged(object sender,System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if(WelcomeSave==null)return;
            var choice=WelcomeDisk.SelectedItem as System.Windows.Controls.ComboBoxItem;
            var disk=HostDisk(choice);
            bool all=choice?.Tag as string=="*";
            bool hasOptions=WelcomeDisk.Items.Count>0;
            WelcomeDisk.Visibility=WelcomeSave.Visibility=Ui.Show(hasOptions);
            WelcomeTitle.Text=Info.Title+(hasOptions?" · 选择扫描磁盘":" · 暂无在线 NTFS 磁盘");
            WelcomeTitle.Margin=new Thickness(0,12,0,hasOptions?18:2);
            WelcomeSkip.Content=hasOptions?"稍后":"进入总览";
            WelcomeSkip.Style=Ui.Style(hasOptions?"Flat":"Primary");
            Grid.SetColumnSpan(WelcomeSkip,hasOptions?1:3);
            string scope=all?WelcomeScope.Text:disk==null?"":disk.Name+"  "+Desk.Label(disk)+"   ·   可用 "+Desk.Amount(disk.Available);
            WelcomeDisk.Help(scope+"\n仅在本机建立索引，可取消。不会移动或删除文件。浏览时按需读取预览和关联信息。");
            WelcomeScope.Visibility=Ui.Show(all);
            WelcomeList.ScrollToTop();
            WelcomeSave.Content=all?"后台扫描全部 "+welcomeRoots.Count+" 盘":"开始后台扫描";
            WelcomeSave.IsEnabled=all || disk?.Supported==true;
            WelcomeError.Visibility=Ui.Show(hasOptions && !WelcomeSave.IsEnabled);
            WelcomeError.Text="暂无可扫描的 NTFS 磁盘";
            WelcomeSave.Help("仅在本机建立索引，可随时取消。不会移动或删除文件。");
        }
        private void OpenDeepSeekKeys()
        {
            if(IsTest)return;
            Try(()=>
            {
                using var page=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://platform.deepseek.com/api_keys"){UseShellExecute=true});
            });
        }
        private void SkipWelcome(object sender,RoutedEventArgs e)=>FinishWelcome(false);
        private void SaveWelcome(object sender,RoutedEventArgs e)=>FinishWelcome(true);
        private async void FinishWelcome(bool scan)
        {
            if(!WelcomeLayer.IsVisible||shuttingDown)return;
            var choice=WelcomeDisk.SelectedItem as System.Windows.Controls.ComboBoxItem;
            var disk=HostDisk(choice);
            bool all=choice?.Tag as string=="*";
            if(scan && (all ? !MatchesTargets(welcomeRoots) || ScanTargets().Length!=welcomeRoots.Count :
                disk?.Supported!=true || !welcomeRoots.TryGetValue(disk.Id,out var root) || !Info.CI.Equals(root,disk.Root)))
            {
                LoadWelcomeDrives();
                WelcomeError.Text=WelcomeDisk.Items.Count>0?"磁盘连接已变化，请重新选择。":"磁盘已断开，未开始扫描。";
                WelcomeError.Visibility=Visibility.Visible;
                return;
            }
            try { Db.Toggle("startedLocal5",true);Db.Toggle("offeredIndex3",true); }
            catch {WelcomeError.Text="无法保存启动偏好，请检查本机数据目录。";WelcomeError.Visibility=Visibility.Visible;if(scan)return;}
            WelcomeLayer.Visibility=Visibility.Collapsed;
            WelcomeCard.Release();
            Rail.IsEnabled=ContentArea.IsEnabled=true;
            if(IsActive)Home.Surface.Focus();
            if(!scan)return;
            Home.Surface.SelectDrive(all?VolumeScreen.EveryDisk:disk.Id);
            await ScanConfirmed(all?welcomeRoots:new System.Collections.Generic.Dictionary<string,string>{{disk.Id,disk.Root}},false);
        }
        internal async Task ContinueStartup()
        {
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            if(shuttingDown)return;
            var pending=Data.Volumes.Where(v=>v.Generation==0 && Db.Flag("index.pending."+v.Id)).ToArray();
            if(pending.Length>0)
                Toast("上次未完成："+string.Join("、",pending.Select(v=>v.Name))+"。连接原盘后按 F5 继续。",true);
            if(!Data.Volumes.Any(v=>v.Generation>0) && !Db.Flag("offeredIndex3"))
            {
                if(Current==PageId.Home && !Shade.IsVisible)
                {
                    Home.Surface.OfferScan();
                    Db.Toggle("offeredIndex3",true);
                }
                return;
            }
            if(!IsTest && Db.Flag("scanStartup"))await Scan(false);
            else await ReclassifyIndexed(true);
            if(!shuttingDown && !IsTest)await ResumeIndexed();
        }
    }
}
