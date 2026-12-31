using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace SpaceManager
{
    public partial class MainWindow
    {
        // 同一窗口只有一条偏好写入链。切盘永远直接使用 Selected，不等 SQLite 的写锁。
        private readonly DispatcherTimer volumeDelay=new DispatcherTimer(DispatcherPriority.Background)
            {Interval=TimeSpan.FromMilliseconds(580)};
        private string volumeToSave;
        private (string volume,string path) folderToSave;
        private Task volumeWrite=Task.CompletedTask;
        internal void RememberFolder(string volume,string path)
        {
            if(shuttingDown)return;
            folderToSave=(volume,path);
            volumeDelay.Stop();
            volumeDelay.Start();
        }
        internal void RememberVolume(string id)
        {
            if(shuttingDown)return;
            volumeToSave=id;
            volumeDelay.Stop();
            volumeDelay.Start();
        }
        private Task SaveLastVolume()
        {
            var id=volumeToSave;
            var folder=folderToSave;
            if(id==null && folder.path==null)return volumeWrite;
            volumeToSave=null;
            folderToSave=default;
            // 出队和串联均在同一个调度器回合内完成，退出能看到最后一笔尚未完成的保存。
            var prior=volumeWrite;
            return volumeWrite=Task.Run(async ()=>
            {
                await prior.ConfigureAwait(false);
                try { Db.SaveBrowsePosition(id,folder.volume,folder.path); }
                catch(Exception ex) when(Discovery.Recoverable(ex) || ex is Microsoft.Data.Sqlite.SqliteException
                    or InvalidOperationException)
                {
                    // 仅此项恢复为上一次成功保存的盘，不影响关机时另行保留的文件变更。
                    SupportSummary.Record(ex,LogArea.Interface);
                }
            });
        }

        private readonly DispatcherTimer preparation=new DispatcherTimer(DispatcherPriority.ApplicationIdle);
        private readonly Stopwatch quiet=Stopwatch.StartNew();
        private bool firstContent,moreDrives,morePages,moreApps,driveTurn;
        private int appSteps;
        private LightingCache lightingCache;
        private void PrepareSession()
        {
            lightingCache=new LightingCache(Db.DirectoryPath);
            if(!IsTest)_=Db.TrayOnClose;
            _=Db.LowSpaceHint;
            volumeDelay.Tick+=async (s,e)=>{
                volumeDelay.Stop();
                if(!shuttingDown)await SaveLastVolume();
            };
            preparation.Tick+=PrepareNext;
            ContentRendered+=(s,e)=>{
                if(firstContent)return;
                firstContent=true;
                QueuePreparation();
            };
            IsVisibleChanged+=(s,e)=>{
                if(!IsVisible)preparation.Stop();
                else if(morePages || moreDrives || moreApps)QueuePreparation();
            };
            StateChanged+=(s,e)=>{
                if(WindowState==WindowState.Minimized)preparation.Stop();
                else if(firstContent && IsVisible && !shuttingDown && (morePages || moreDrives || moreApps))preparation.Start();
            };
            PreviewMouseDown+=(s,e)=>quiet.Restart();
            PreviewMouseWheel+=(s,e)=>quiet.Restart();
            PreviewKeyDown+=(s,e)=>quiet.Restart();
            PreviewTouchDown+=(s,e)=>quiet.Restart();
        }
        internal void QueueAppBands()
        {
            if(!firstContent || shuttingDown || Current!=PageId.Home)return;
            moreApps=true;
            if(!preparation.IsEnabled && IsVisible && WindowState!=WindowState.Minimized)
            {
                preparation.Interval=TimeSpan.FromMilliseconds(150);
                preparation.Start();
            }
        }
        private void QueuePreparation()
        {
            if(!firstContent || shuttingDown)return;
            moreApps=moreDrives=morePages=true;
            appSteps=0;
            driveTurn=false;
            preparation.Stop();
            preparation.Interval=TimeSpan.FromMilliseconds(180);
            if(IsVisible && WindowState!=WindowState.Minimized)preparation.Start();
        }
        private void PrepareNext(object sender,EventArgs e)
        {
            preparation.Stop();
            if(shuttingDown || !IsVisible || !initialized || WindowState==WindowState.Minimized)return;
            var surface=Home.Surface;
            bool pause=Busy || Synchronizing || closeAfter || moreApps && surface.Map.Resizing ||
                !volumeWrite.IsCompleted || volumeToSave!=null || folderToSave.path!=null ||
                quiet.ElapsedMilliseconds<340 || Mouse.Captured!=null || pendingPage!=null || pageArrival.Playing ||
                Shade.IsVisible || RelationHost.IsVisible || surface.IsInteracting || surface.Carry!=null;
            if(!pause)
            {
                try
                {
                    if(moreApps)moreApps=Current==PageId.Home && surface.WarmAppBands();
                    else
                    {
                        if(moreDrives && (driveTurn || !morePages))moreDrives=surface.WarmNextDrive();
                        else if(morePages)morePages=WarmNextPage();
                        driveTurn=!driveTurn;
                    }
                }
                catch(Exception ex) when(Discovery.Recoverable(ex) || ex is InvalidOperationException
                    or Microsoft.Data.Sqlite.SqliteException)
                {
                    if(!moreApps){SupportSummary.Record(ex,LogArea.Interface);return;}
                    moreApps=false;
                    surface.Map.DiscardPreview();
                    SupportSummary.Record(ex,LogArea.Interface);
                }
            }
            if(moreDrives || morePages || moreApps)
            {
                // 仍然每批退出到调度器，让输入和渲染优先。连续三个空闲批次后
                // 留出一次计时器间隔，给首屏图标留出解码时间。其余页面保持原节奏。
                int delay=pause?300:48;
                if(!pause && moreApps)delay=++appSteps%3==0?12:0;
                else appSteps=0;
                preparation.Interval=TimeSpan.FromMilliseconds(delay);
                preparation.Start();
            }
        }
        private void StopPreparation()
        {
            preparation.Stop();
            volumeDelay.Stop();
        }
    }
}
