using System;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SpaceManager
{
    public partial class VolumeScreen
    {
        private CancellationTokenSource chunkRead;
        private int pendingChunk=-1;
        private void CancelChunk()
        {
            var active=chunkRead;chunkRead=null;pendingChunk=-1;
            active?.Cancel();
        }
        private void StopResults()
        {
            CancelChunk();
            if(results!=null)results.Changed=null;
            results=null;
        }
        private async void ResultsScrolled(ScrollingRows list,NavFrame frame,AnalysisPage page)
        {
            if(results!=list || frame!=Analysis || !ReadingArea.IsEnabled || Comparing ||
               frame.Mode=="search" && frame.Query!=Find.Text)return;
            frame.ScrollY=list.Range.Offset;
            frame.Page=list.Range.First/Math.Max(1,frame.Size);
            int needed=page.Missing(list.Range,RowsPerChunk);
            if(needed<0){CancelChunk();return;}
            list.Notice("正在读取…");
            if(pendingChunk==needed)return;
            CancelChunk();
            using var task=chunkRead=new CancellationTokenSource();
            pendingChunk=needed;
            var read=frame.Copy();read.Page=needed;read.Size=RowsPerChunk;
            try
            {
                // 快速拖动滚动条只读取最终所需的范围，不排队遍历所有中间位置。
                await Task.Delay(45,task.Token);
                if(task.IsCancellationRequested || list!=results || frame!=Analysis || !list.IsVisible)return;
                var data=Host.Data;
                var privacy=Host.Privacy;
                // 即使记录总数没变，也不能把不同发布代的相邻两批拼成一个列表。
                if(page.Stamp!=AnalysisPage.ReadStamp(data,read) || !ReferenceEquals(page.AppliedPrivacy,privacy))
                {RefreshAnalysis(true);return;}
                var disk=data.Drive(read.Volume);
                var prefs=read.Mode=="search"?Host.Prefs.ToDictionary(p=>p.Key,p=>p.Value.Copy(),Info.CI):null;
                var next=await Task.Run(()=>read.Mode=="search"?Host.Index.Search(read,data,prefs,task.Token,privacy):
                    Host.Index.BrowsePage(read,disk,task.Token,privacy),task.Token);
                if(task.IsCancellationRequested || list!=results || frame!=Analysis || !list.IsVisible ||
                   read.Mode=="search" && read.Query!=Find.Text)return;
                if(!ReferenceEquals(privacy,Host.Privacy) || read.ByName!=frame.ByName ||
                   page.Stamp!=AnalysisPage.ReadStamp(Host.Data,read) || next.Total!=page.Total || read.Generation!=frame.Generation ||
                   read.Path!=frame.Path || read.Mode!=frame.Mode || read.Owner!=frame.Owner)
                {
                    RefreshAnalysis(true);return;
                }
                page.Include(next,needed,RowsPerChunk,list.Range);
                chunkRead=null;pendingChunk=-1;
                list.UpdateRows();
            }
            catch(OperationCanceledException)when(task.IsCancellationRequested){}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException ||
                                     Discovery.Recoverable(ex))
            {
                if(!task.IsCancellationRequested && list==results && frame==Analysis)
                    list.Notice("读取未完成，点击重试",()=>RefreshAnalysis(true));
            }
            finally{if(chunkRead==task){chunkRead=null;pendingChunk=-1;}}
        }
    }
}
