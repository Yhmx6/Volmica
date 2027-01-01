using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace SpaceManager
{
    // 所有状态只在 UI 线程变更。按已提交的卷计数，未知的分母不参与总进度。
    internal sealed class ScanRow
    {
        internal readonly string Id,Name,Root;
        internal readonly ProgressBeam Beam=new ProgressBeam();
        internal readonly Stopwatch Clock=new Stopwatch();
        internal readonly Dictionary<IndexStep,TimeSpan> Started=new();
        internal bool Committed,Full;
        internal long Count,Bytes,Skipped;
        internal string Error,Reason,Caption;
        internal IndexStep Step;
        internal readonly long Previous;
        private double lastRate;
        private int stable;
        private long lastCount;
        private double lastSample;
        internal ScanRow(Volume v)
        {
            Id=v.Id;Name=v.Name;Root=v.Root;Previous=v.Files;
        }
        internal bool Running=>Clock.IsRunning;
        internal static string Time(TimeSpan value)=>value.TotalSeconds<1?"不到 1 秒":value.TotalHours>=1 ?
            $"{(int)value.TotalHours} 时 {value.Minutes} 分":value.TotalMinutes>=1 ?
            $"{(int)value.TotalMinutes} 分 {value.Seconds} 秒":$"{(int)value.TotalSeconds} 秒";
        internal void Report(ProgressInfo info)
        {
            if(Committed || Error!=null)return;
            if(!Running)Clock.Start();
            Full|=info.CompleteScan;
            if(!string.IsNullOrEmpty(info.ScanReason))Reason=info.ScanReason;
            if(info.Step<Step)return;
            Step=info.Step;
            Started.TryAdd(Step,Clock.Elapsed);
            Caption=info.Caption;
            if(Step==IndexStep.Attributes)
            {
                if(!Full){Caption=info.Detail;return;}
                Count=info.Count;Bytes=info.Bytes;Skipped=info.Skipped;
                double now=Clock.Elapsed.TotalSeconds;
                if(now-lastSample<1)return;
                double rate=(Count-lastCount)/(now-lastSample);
                stable=rate>0 && rate>lastRate*.7 && rate<lastRate*1.3 ? stable+1:0;
                lastRate=rate;lastCount=Count;lastSample=now;
            }
            if(Step==IndexStep.Saving)
            {
                Count=info.Count;Skipped=info.Skipped;
                if(info.Detail.Length>0)Reason+=" · "+info.Detail;
            }
        }
        internal string Estimate()
        {
            // 同盘上次的去重项数只是参考。计数已接近旧值、速度波动或停滞时撤回估时。
            if(!Running || Step!=IndexStep.Attributes || !Full || Previous<1000 || Count<500 ||
                Count>=Previous*.95 || stable<3 || Clock.Elapsed.TotalSeconds-lastSample>3)return "";
            double seconds=(Previous-Count)/lastRate;
            if(seconds<5 || seconds>86400)return "";
            return " · 读取预计还需 "+Time(TimeSpan.FromSeconds(seconds*.7))+" 至 "+Time(TimeSpan.FromSeconds(seconds*1.5));
        }
        internal static string Label(IndexStep step)=>step switch
        {
            IndexStep.Attributes=>"读取属性",IndexStep.Lookup=>"建立索引",IndexStep.Ownership=>"识别归属",
            IndexStep.Totals=>"去重汇总",IndexStep.Saving=>"保存结果",_=>"准备中"
        };
        internal string Describe()
        {
            string status=Committed?"✓ 已完成":Running?"● "+Label(Step):Error!=null?"! "+Error:"○ 等待中";
            var line=Name+"  "+status;
            if(Started.Count==0)return line;
            line+=$"  ·  {Count:N0} 项  ·  受限或跳过 {Skipped:N0} 项  ·  "+Time(Clock.Elapsed);
            if(Committed)line+="  ·  已核实 "+Info.Bytes(Bytes);
            else if(Count>0 && Full && Running && Step==IndexStep.Attributes)line+="  ·  暂计 "+Info.Bytes(Bytes)+"，尚未去重";
            if(!string.IsNullOrEmpty(Reason))line+="\n    "+Reason;
            if(Running && !string.IsNullOrWhiteSpace(Caption))line+="  ·  "+Caption;
            var steps=new List<string>();
            for(var step=IndexStep.Attributes;step<=IndexStep.Saving;step++)
            {
                string text=Label(step);
                if(Started.TryGetValue(step,out var at))
                {
                    var end=Started.Where(x=>x.Key>step).Select(x=>x.Value).DefaultIfEmpty(Clock.Elapsed).Min();
                    text=(step<Step || Committed?"✓ ":Running?"● ":"! ")+text+" "+Time(end-at);
                }
                else if(step<Step)text+=step==IndexStep.Lookup?"（已有索引）":"（复用）";
                steps.Add(text);
            }
            return line+"\n    "+string.Join(" → ",steps);
        }
    }

    public partial class MainWindow
    {
        private ScanRow[] scanRows=Array.Empty<ScanRow>();
        private ScanRow scanCurrent;
        private readonly Stopwatch scanClock=new();
        private readonly DispatcherTimer scanTick=new(){Interval=TimeSpan.FromSeconds(1)};
        private bool scanReceipt,retryFull;
        internal bool Calculating(string id)=>scanClock.IsRunning && scanRows.Any(row=>
            !row.Committed && row.Error==null && (id==VolumeScreen.EveryDisk || Info.CI.Equals(row.Id,id)));
        private void StartScanDisplay(RefreshRequest request)
        {
            scanRows=request.ConfirmedRoots!=null
                ? request.ConfirmedRoots.Select(pair=>new ScanRow(Data.Drive(pair.Key) is Volume v && request.Covers(v)?
                    v:new Volume{Id=pair.Key,Root=pair.Value})).ToArray()
                : Data.Volumes.Where(request.Covers).DistinctBy(v=>v.Id,Info.CI).Select(v=>new ScanRow(v)).ToArray();
            if(scanRows.Length==0)return;
            scanCurrent=null;
            retryFull=request.Full;
            scanClock.Restart();
            foreach(var row in scanRows)
            {
                var col=new ColumnDefinition();
                ScanTrack.ColumnDefinitions.Add(col);
                Grid.SetColumn(row.Beam,ScanTrack.ColumnDefinitions.Count-1);
                row.Beam.SetResourceReference(ProgressBeam.FillProperty,"MeterFill");
                row.Beam.Visibility=Visibility.Hidden;
                ScanTrack.Children.Add(row.Beam);
            }
            scanTick.Tick+=ScanTick;
            scanTick.Start();
            if(Current==PageId.Home){Home.Surface.UpdateStatus();Home.Surface.Map.InvalidateVisual();}
        }
        private void ScanTick(object sender,EventArgs e)=>DrawScan();
        private void ClearScanDisplay()
        {
            scanTick.Stop();scanTick.Tick-=ScanTick;
            scanClock.Stop();
            scanReceipt=false;
            scanCurrent=null;
            scanRows=Array.Empty<ScanRow>();
            ScanTrack.Children.Clear();ScanTrack.ColumnDefinitions.Clear();
            ScanPanel.Visibility=ScanDetails.Visibility=ScanDetailButton.Visibility=RetryScan.Visibility=Visibility.Collapsed;
            ScanRows.Text=ScanSummary.Text="";ScanRows.Tag=null;
            ScanDetailButton.Content="详情";
            ProgressStage.MaxWidth=NarrowHeader?88:ActualWidth<900?120:176;
            Bar.Visibility=Visibility.Visible;
            ProgressDetail.Visibility=Ui.Show(ActualWidth>=900);
            CancelWork.Content="取消";CancelWork.ToolTip="安全停止当前任务";
            ProgressArea.Visibility=Visibility.Collapsed;
        }
        private void AdvanceScan(ProgressInfo info)
        {
            if(info.VolumeId!=null)scanCurrent=scanRows.FirstOrDefault(x=>Info.CI.Equals(x.Id,info.VolumeId));
            scanCurrent?.Report(info);
        }
        private void FinishDisk(string id,Volume disk,string error=null)
        {
            var row=scanRows.FirstOrDefault(x=>Info.CI.Equals(x.Id,id));
            if(row==null)return;
            row.Clock.Stop();row.Error=error;
            if(disk!=null)
            {
                row.Committed=true;
                row.Count=disk.Files;row.Bytes=disk.Measured;row.Skipped=disk.Skipped;
            }
            if(scanCurrent==row)scanCurrent=null;
            DrawScan();
        }
        private void DrawScan()
        {
            if(scanRows.Length==0 || ProgressArea.Visibility!=Visibility.Visible && !scanReceipt)return;
            bool stopping=!scanReceipt && activity?.IsCancellationRequested==true;
            int done=scanRows.Count(x=>x.Committed);
            bool success=done==scanRows.Length;
            var current=scanCurrent;
            ScanPanel.Visibility=ScanDetailButton.Visibility=Visibility.Visible;
            ProgressDetail.Visibility=ProgressPercent.Visibility=Bar.Visibility=Visibility.Collapsed;
            ProgressStage.MaxWidth=Math.Min(260,Math.Max(138,ActualWidth-322));
            ProgressStage.Text=stopping?"正在安全停止":success?"已完成 100%":scanReceipt?"未全部完成":
                current==null?"正在核对扫描范围":current.Name+"  "+ScanRow.Label(current.Step);
            ProgressCount.Text=$"{done} / {scanRows.Length} 盘";
            decimal total=success?scanRows.Sum(x=>(decimal)x.Bytes):0;
            ScanSummary.Text=(success && total<=long.MaxValue?"已核实 "+Info.Bytes((long)total)+"  ·  ":
                current!=null && current.Count>0?$"{current.Count:N0} 项  ·  ":"")+
                "已用 "+ScanRow.Time(scanClock.Elapsed)+(current?.Estimate()??"");
            foreach(var row in scanRows)
            {
                row.Beam.IsEnabled=!stopping;
                row.Beam.IsIndeterminate=row.Running;
                row.Beam.Visibility=Ui.Show(row.Running || row.Committed);
            }
            if(ScanDetails.Visibility==Visibility.Visible)
            {
                ScanRows.Text=string.Join("\n",scanRows.Select(x=>x.Describe()));
                if(scanCurrent!=null && ScanRows.ActualHeight>ScanDetails.ViewportHeight && ScanRows.Tag!=scanCurrent)
                {
                    ScanRows.Tag=scanCurrent;
                    ScanDetails.ScrollToVerticalOffset(Array.IndexOf(scanRows,scanCurrent)*ScanRows.LineHeight);
                }
            }
            var label=ProgressStage.Text+"，已完成 "+ProgressCount.Text+"，"+ScanSummary.Text;
            AutomationProperties.SetName(ScanSummary,label);
            ScanSummary.ToolTip=label;
            if(!IsTest && TaskbarItemInfo!=null && !scanReceipt)
            {
                TaskbarItemInfo.ProgressValue=(double)done/scanRows.Length;
                TaskbarItemInfo.ProgressState=done==0?System.Windows.Shell.TaskbarItemProgressState.Indeterminate:
                    System.Windows.Shell.TaskbarItemProgressState.Normal;
            }
        }
        private void EndScanDisplay(RefreshRequest request,bool shown)
        {
            scanClock.Stop();scanTick.Stop();
            foreach(var row in scanRows.Where(x=>!x.Committed))
            {
                row.Clock.Stop();
                row.Error??=request.Outcome==RefreshOutcome.Cancelled?"已取消":
                    request.Outcome==RefreshOutcome.Offline?"已断开或盘符变化，请重新连接":"未提交，需重试";
            }
            scanCurrent=null;
            if(shown && !closeAfter && !shuttingDown && (request.Full || request.ConfirmedRoots!=null || scanRows.Any(x=>x.Full)))
            {
                scanReceipt=true;
                if(scanRows.Any(x=>!x.Committed))ScanDetails.Visibility=Visibility.Visible;
                ScanDetailButton.Content=ScanDetails.Visibility==Visibility.Visible?"收起":"详情";
                CancelWork.IsEnabled=true;CancelWork.Content="关闭";CancelWork.ToolTip="收起扫描结果";
                RetryScan.Visibility=Ui.Show(scanRows.Any(x=>!x.Committed));
                DrawScan();
            }
            else ClearScanDisplay();
            if(!shuttingDown && !closeAfter && Current==PageId.Home){Home.Surface.UpdateStatus();Home.Surface.Map.InvalidateVisual();}
        }
        private void ToggleScanDetails(object sender,RoutedEventArgs e)
        {
            bool open=ScanDetails.Visibility!=Visibility.Visible;
            ScanDetails.Visibility=Ui.Show(open);
            ScanDetailButton.Content=open?"收起":"详情";
            DrawScan();
        }
        private void RetryRemaining(object sender,RoutedEventArgs e)
        {
            if(!scanReceipt || Busy)return;
            var targets=scanRows.Where(x=>!x.Committed).ToDictionary(x=>x.Id,x=>x.Root,Info.CI);
            if(targets.Count>0)_=ScanConfirmed(targets,retryFull);
        }
    }
}
