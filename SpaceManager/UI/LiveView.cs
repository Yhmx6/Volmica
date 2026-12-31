using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace SpaceManager
{
    public partial class HomeView
    {
        private readonly Dictionary<string, HashSet<string>> affected = new Dictionary<string, HashSet<string>>(Info.CI);
        private readonly DispatcherTimer settle = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(240)
        };

        private void SetupLiveView()
        {
            settle.Tick += (s, e) => FlushVisible();
            Unloaded += (s, e) => { settle.Stop(); affected.Clear(); };
        }
        internal void Incremental(string id, string[] paths)
        {
            if (!affected.TryGetValue(id, out var folders))
                affected.Add(id, folders = new HashSet<string>(Info.CI));
            if (folders.Count < 4096) folders.UnionWith(paths);
            else { folders.Clear(); folders.Add(host.Data.Drive(id)?.Root ?? ""); }
            if (IsMap) Surface.UpdateStatus();
            // 同一批多盘变更只合并一次。首个事件启动计时，后续事件不推迟更新。
            if(IsMap && (Surface.IsExpanded || Surface.IsFitAll))
            {
                if(!settle.IsEnabled)settle.Start();
                return;
            }
            FlushVisible();
        }

        // 数量和顺序未变时只替换发生变化的行，避免列表重建后重新取图和重新定位滚动条。
        private bool RefreshInPlace(List<AppRow> next)
        {
            if(changing || lastScope!=ActiveVolume+"|"+Limit || Rows.ItemsSource is not ObservableCollection<AppRow> live ||
                live.Count!=next.Count)return false;
            var changed=new List<int>();
            for(int i=0;i<live.Count;i++)
            {
                var a=live[i];var b=next[i];
                if(a.Id!=b.Id)return false;
                if(a.Bytes!=b.Bytes || a.Size!=b.Size || a.DriveSummary!=b.DriveSummary || a.DriveLabel!=b.DriveLabel ||
                    a.FullText!=b.FullText || a.SizeHint!=b.SizeHint || a.TagText!=b.TagText || a.Subtitle!=b.Subtitle ||
                    a.Name!=b.Name || a.Hint!=b.Hint || a.Tags!=b.Tags || a.VolumeId!=b.VolumeId || a.Parts.Count!=b.Parts.Count ||
                    !Software && a.Use!=b.Use)
                    changed.Add(i);
                if(changed.Count>24)return false;
            }
            int replacement=0;
            for(int i=0;i<live.Count;i++)
            {
                if(replacement<changed.Count && i==changed[replacement])
                {
                    live[i]=next[i];replacement++;
                }
                else
                {
                    live[i].Adopt(next[i]);
                    if(Software)live[i].UpdateUsage(host.History,host.Prefs);
                }
            }
            if(Software)UpdateHistoryStatus();
            UpdateListTotals(next,host.Data.Drive(ActiveVolume));
            return true;
        }

        private void FlushVisible()
        {
            settle.Stop();
            if (host.Current is not (PageId.Home or PageId.Apps) || !IsVisible) { affected.Clear(); return; }
            if (host.Shade.IsVisible || host.Wheel.Playing || draggingApp || Surface.IsInteracting ||
                Mouse.LeftButton == MouseButtonState.Pressed || Mouse.Captured != null ||
                FilterBox.IsDropDownOpen || SortBox.IsDropDownOpen || Rows.IsKeyboardFocusWithin)
            {
                settle.Start();
                return;
            }
            if (IsMap)
            {
                Surface.Publish(affected);
            }
            else if (Software || ActiveVolume == "" || affected.ContainsKey(ActiveVolume))
            {
                var old = (Rows.SelectedItem as AppRow)?.Id;
                var next = For(ActiveVolume);
                if(!RefreshInPlace(next))RenderRows(prepared:next);
                if(old!=null && (Rows.SelectedItem as AppRow)?.Id!=old)
                    Rows.SelectedItem=Rows.Items.Cast<AppRow>().FirstOrDefault(a=>a.Id==old);
                RefreshDriveNumbers();
            }
            affected.Clear();
        }
    }

    public partial class VolumeScreen
    {
        internal bool IsInteracting => HasDrag || Reveal.Playing || Slide.Playing || Zoom.Playing ||
            Map.Layer?.Playing == true || Map.Expanded?.Reading==true ||
            ReadingArea.IsKeyboardFocusWithin || (Searching && Find.IsKeyboardFocusWithin && delay.IsEnabled);
        internal void UpdateStatus()
        {
            if (Host == null) return;
            foreach (var tab in DiskTabs.Children.OfType<MapButton>())
            {
                var d = Host.Data.Drive((tab.Tag as Volume)?.Id);
                if (d == null) continue;
                tab.Tag = d;
                DescribeTab(tab,d);
                tab.InvalidateVisual();
            }
            if (comparison.Visibility==Visibility.Visible) ComparisonUsage(); else UpdateUsage();
        }
        private void ComparisonUsage()
        {
            comparisonSum=null;
            if(comparisonCategory!="")
            {
                string label=Kind.Display(comparisonCategory);
                var (count,bytes,partial)=DriveData.ComparisonTotal(compareMaps.Select(c=>c.Data),comparisonCategory);
                if(!partial && bytes>0)comparisonSum=bytes;
                string amount=count==0?"暂无在线读数":!bytes.HasValue?"待核实":
                    Desk.Amount(bytes)+(partial?" · 待核对":"");
                Usage.Text="当前组"+label+"  ·  "+amount;
                Usage.ToolTip=Usage.Text+"\n仅合计当前组在线且容量已知磁盘的已计量"+label+"。各盘方块按本盘该分类占比排布。"+
                    (comparisonSum.HasValue?"\n盘名下的横条表示该盘占本组"+label+"总量的比例。":"");
            }
            else
            {
                var all=DriveData.Online(Host.Data);
                var split=new UsageSplit(all);
                string scope=all.Length+" 块在线";
                string amount=all.Length==0?"暂无在线读数":split.Used.HasValue?
                    "已用 "+Desk.Amount(split.Used)+" / "+Desk.Amount(all.Sum(v=>v.Total)):
                    "账户可用 "+Desk.Amount(all.Sum(v=>v.Available));
                Usage.Text=all.Length==0?amount:scope+"  ·  "+amount;
                Usage.ToolTip=Usage.Text+"\n各盘按本盘占比排布。合计包括所有在线且容量已知的磁盘。"+
                    (all.Length>0 && !split.Used.HasValue?"\n整卷已用待核实。":"");
            }
            foreach(var canvas in compareMaps)
                if(canvas.Parent is Grid group && group.Children[0] is MapButton title)
                    DescribeComparison(title,Host.Data.Drive(canvas.Data.Disk.Id)??canvas.Data.Disk,canvas.Group);
        }
        internal void Publish(Dictionary<string, HashSet<string>> affected)
        {
            if (comparison.Visibility==Visibility.Visible)
            {
                foreach (var canvas in compareMaps)
                {
                    var d = Host.Data.Drive(canvas.Data.Disk.Id);
                    if (d == null || !affected.ContainsKey(d.Id)) continue;
                    BindComparison(canvas,d,true);
                }
                ComparisonUsage();
                return;
            }
            if (Analysis != null)
            {
                var frame = Analysis;
                if (frame.Mode == "search" || (affected.TryGetValue(frame.Volume, out var dirs) &&
                    (frame.Mode == "places" || frame.Path == "" || dirs.Count == 0 ||
                        dirs.Any(p => Ntfs.Inside(p, frame.Path) || Ntfs.Inside(frame.Path, p)))))
                    RefreshAnalysis(true);
                return;
            }
            // 项目带的查询捕获了发布时的快照。其他盘发布也要换成新的查询，否则滚到新的一带时旧结果会被拒收。
            if(Level!="" && (IsCombined || Level==Kind.Project || affected.ContainsKey(Selected))){Render(false);return;}
            if (IsCombined)
            {
                var combined=ScopeData();
                if(Level!="" && combined.Group(Level)==null){Level="";tail=false;Render(false);return;}
                Map.Patch(combined,Level);
                if(Map.Overview)Host.QueueAppBands();
                UpdateUsage();return;
            }
            if (Drive == null) return;
            if (!affected.ContainsKey(Selected))
            {
                // 其他盘的同一产品更新时，只复核当前可见方块的图标，不重排当前盘。
                foreach(var tile in Map.Tiles)tile.RefreshProductImage(Host.Data,affected.Keys);
                return;
            }
            var current = new DriveData(Drive, Host.Data, Host.Prefs).VisibleTo(Host.Privacy);
            if (Level != "" && current.Group(Level) == null)
            {
                Level = ""; tail = false;
                Render(false);
                return;
            }
            Map.Patch(current, Level);
            tail = Map.Remainder != null;
            UpdateUsage();
        }
    }
}
