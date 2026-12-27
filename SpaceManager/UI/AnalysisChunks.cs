using System;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SpaceManager
{
    // SQL 仍然按固定偏移读取。保留视口相邻的批次，滑过接缝时不清除仍在屏幕上的行。
    internal sealed partial class AnalysisPage
    {
        internal int Start;
        internal string Stamp;
        internal static string ReadStamp(Snapshot data,NavFrame frame)=>
            string.Join("|",data.Volumes.Where(v=>frame.Mode=="search" || v.Id==frame.Volume)
                .Select(v=>v.Id+":"+v.Generation+":"+v.Revision));
        internal AnalysisRow At(int index)=>index>=Start && index-Start<Items.Count ? Items[index-Start] : null;

        internal int Missing(RowRange range,int size)
        {
            if(Items.Count==Total)return -1;
            if(At(range.First)==null)return range.First/size;
            if(range.Start<Start)return (Start-1)/size;
            if((long)range.End+6>Start+Items.Count && Start+Items.Count<Total)
                return (Start+Items.Count)/size;
            return -1;
        }
        internal void Include(AnalysisPage batch,int number,int size,RowRange range)
        {
            int first=number*size;
            if(batch.Total!=Total || batch.Items.Count!=Math.Min(size,Total-first))
                throw new IOException("索引已变化，请刷新后重试。");
            if(first==Start+Items.Count)Items.AddRange(batch.Items);
            else if(first+batch.Items.Count==Start)
            {
                Items.InsertRange(0,batch.Items);
                Start=first;
            }
            else {Start=first;Items=batch.Items;}
            int lower=Math.Max(0,range.Start/size-1)*size;
            int upper=(int)Math.Min(Total,((long)range.End/size+2)*size);
            if(lower>Start)
            {
                Items.RemoveRange(0,lower-Start);
                Start=lower;
            }
            if(upper<Start+Items.Count)Items.RemoveRange(upper-Start,Items.Count-(upper-Start));
        }
    }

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
                // 即使记录总数没变，也不能把不同发布代的相邻两批拼成一个列表。
                if(page.Stamp!=AnalysisPage.ReadStamp(data,read)){RefreshAnalysis(true);return;}
                var disk=data.Drive(read.Volume);
                var prefs=read.Mode=="search"?Host.Prefs.ToDictionary(p=>p.Key,p=>p.Value.Copy(),Info.CI):null;
                var next=await Task.Run(()=>read.Mode=="search"?Host.Index.Search(read,data,prefs,task.Token,Host.Privacy):
                    Host.Index.BrowsePage(read,disk,task.Token,Host.Privacy),task.Token);
                if(task.IsCancellationRequested || list!=results || frame!=Analysis || !list.IsVisible ||
                   read.Mode=="search" && read.Query!=Find.Text)return;
                if(page.Stamp!=AnalysisPage.ReadStamp(Host.Data,read) || next.Total!=page.Total || read.Generation!=frame.Generation ||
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
