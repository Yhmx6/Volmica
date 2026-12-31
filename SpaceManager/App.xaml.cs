using System;
using System.IO;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace SpaceManager
{
    public partial class App : Application
    {
        private Mutex mutex;
        private bool owned;
        private EventWaitHandle activation;
        private RegisteredWaitHandle listener;
        private Store openingStore;
        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            if (!DesktopWindows.CanStart(DesktopWindows.Current, Environment.Is64BitProcess))
            {
                MessageBox.Show("请使用 Windows 10 22H2（19045）或 Windows 11 的 x64 环境。", Info.Title, MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown(2);
                return;
            }
            var sid = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
            string id = @"Local\YhmxSpaceManager." + Info.Id(sid);
            mutex = new Mutex(true, id, out owned);
            if (!owned)
            {
                try
                {
                    using var wake = EventWaitHandle.OpenExisting(id + ".activate");
                    wake.Set();
                }
                catch (WaitHandleCannotBeOpenedException) { }
                Shutdown(0);
                return;
            }
            activation = new EventWaitHandle(false, EventResetMode.AutoReset, id + ".activate");
            var trace=SupportSummary.Begin(LogArea.App);
            try
            {
                // 单实例检查通过后，卷枚举、数据库打开和首屏方法预热互不等待。
                var drives=new StartupVolumes(Ntfs.Drives);
                FirstView.Prepare();
                openingStore=await FirstView.OpenStoreAsync(()=>new Store(Info.DefaultData));
                var main=await SpaceManager.MainWindow.OpenAsync(openingStore,drives);
                if (Array.Exists(e.Args, a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase)))
                {
                    main.ShowActivated = false;
                    main.WindowState = WindowState.Minimized;
                }
                MainWindow = main;
                DispatcherUnhandledException += OnUnhandled;
                listener = ThreadPool.RegisterWaitForSingleObject(activation, (_, timeout) =>
                {
                    if (!timeout && !Dispatcher.HasShutdownStarted)
                        Dispatcher.BeginInvoke(new Action(main.Reveal));
                }, null, Timeout.Infinite, false);
                main.Show();
                openingStore=null; // 窗口已接管，启动异常则在应用退出、窗口关闭后释放。
                trace.End();
            }
            catch (Exception ex)
            {
                trace.End(LogResult.Failed,ex);
                try
                {
                    var report=new SupportSummary.Report();
                    if(MessageBox.Show("没有成功启动。请先保留原数据目录。\n\n"+report.Text+
                        "\n要将以上诊断日志保存到本机吗？不会自动发送。",Info.Title,MessageBoxButton.YesNo,
                        MessageBoxImage.Error,MessageBoxResult.No)==MessageBoxResult.Yes)
                    {
                        string path=DiagnosticExport.Choose(null);
                        if(path!=null)DiagnosticExport.Write(report,path,new FilePolicy(new Snapshot(),Info.DefaultData));
                    }
                }
                catch(Exception saveError)
                {
                    MessageBox.Show(SupportSummary.Describe(ex)+"\n\n"+DiagnosticExport.Explain(saveError),
                        Info.Title,MessageBoxButton.OK,MessageBoxImage.Error);
                }
                Shutdown(1);
            }
        }
        private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            if (e.Exception is OutOfMemoryException || e.Exception is StackOverflowException)
                return;
            if (MainWindow is MainWindow w && w.IsLoaded)
            {
                e.Handled = true;
                w.Alert("当前操作未完成", e.Exception);
            }
        }
        protected override void OnExit(ExitEventArgs e)
        {
            openingStore?.Dispose();
            listener?.Unregister(null);
            activation?.Dispose();
            if (owned)
                mutex?.ReleaseMutex();
            mutex?.Dispose();
            base.OnExit(e);
        }
    }
}
