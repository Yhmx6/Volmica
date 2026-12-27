using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace SpaceManager
{
    public partial class MainWindow
    {
        private readonly RefreshCoordinator updates=new RefreshCoordinator();
        private Task batch;
        internal Task RefreshDisk(Volume disk,string[] paths=null,RefreshOrigin origin=RefreshOrigin.Operation)
        {
            if(disk?.Supported!=true)
            {
                Toast("请选择在线 NTFS 磁盘。",true);
                return Task.CompletedTask;
            }
            if(paths!=null && disk.Generation==0 && !disk.Whole)
            {
                if(!IsTest && !Busy && Data.Apps.Any(a=>a.Roots.Any(r=>paths.Any(p=>Ntfs.Inside(p,r.Path)))))return Scan(false,true);
                return Task.CompletedTask;
            }
            updates.Add(disk.Id, paths == null ? RefreshOrigin.User : origin, paths);
            if (paths == null && silentIndex != null)
            {
                disk.CheckNote = "已排队，稍后刷新";
                if (Current == PageId.Home) Home.Surface.UpdateStatus();
            }
            return ProcessRefresh();
        }
        private Volume[] ScanTargets()=>Data.Volumes.Where(v=>v.Supported && !string.IsNullOrEmpty(v.Id))
            .GroupBy(v=>v.Id,Info.CI).Select(g=>g.First()).OrderBy(v=>v.Name,Info.CI).ToArray();

        private bool MatchesTargets(IReadOnlyDictionary<string,string> roots)=>roots.Count>0 &&
            roots.All(p=>Data.Drive(p.Key) is Volume v && v.Supported && Info.CI.Equals(p.Value,v.Root));

        private Task ScanConfirmed(IReadOnlyDictionary<string,string> roots,bool full=true)
        {
            if(!MatchesTargets(roots))
            {
                Toast("磁盘已断开或盘符已变化，请重新确认。",true);
                return Task.CompletedTask;
            }
            updates.AddConfirmed(roots,full);
            return ProcessRefresh();
        }
        // 多盘确认只对列出的卷生效。首次设置直接展示范围，避免随后再弹一次确认。
        internal void RequestScan()=>RequestScan(false,null);
        internal void RequestScan(bool full,string target)
        {
            var disks=ScanTargets().Where(v=>target==null || Info.CI.Equals(v.Id,target)).ToArray();
            if(disks.Length==0){Toast("没有可扫描的在线 NTFS 磁盘。",true);return;}
            var roots=disks.ToDictionary(v=>v.Id,v=>v.Root,Info.CI);
            void Start()
            {
                HideDrawer();
                _=ScanConfirmed(roots,full);
            }
            if(disks.Length==1 && !full){Start();return;}
            var body=new StackPanel();
            foreach(var v in disks)
            {
                var name=Ui.Text(v.Name+"   "+Desk.Label(v),"SectionTitle","Ink",15);
                name.TextWrapping=TextWrapping.NoWrap;name.TextTrimming=TextTrimming.CharacterEllipsis;
                name.ToolTip=name.Text;
                var amount=Ui.Text(v.Total>0?Info.Bytes(v.Total):"容量待核对","Hint","Sub",13);
                Ui.Pair(name,amount).Gap(6,9).AddTo(body);
            }
            var start=Ui.Btn(full?"完整重扫":"开始扫描",Start,"Primary")
                .Help("在本机更新文件索引，可随时取消。不会移动或删除文件。");
            ShowPanel((full?"完整重扫这 ":"扫描这 ")+disks.Length+" 块磁盘？",body,
                Ui.Pair(Ui.Btn("取消",HideDrawer,"Quiet"),start),412,"sheet:scan");
        }
        internal Task RefreshAll()
        {
            updates.Add("*", RefreshOrigin.FullScan);
            return ProcessRefresh();
        }
        internal void DirectoryRefreshed(string id,string path)
        {
            var disk=Data.Drive(id);
            if((!IsTest || isolatedRoots!=null) && disk?.Supported==true && disk.Whole)
                _ = RefreshDisk(disk,new[]{path},RefreshOrigin.Directory);
        }
        private Task ProcessRefresh()
        {
            if(batch==null || batch.IsCompleted)batch=DrainRefresh();
            return batch;
        }
        private async Task DrainRefresh()
        {
            await Dispatcher.Yield(DispatcherPriority.Background);
            while(!shuttingDown && !closeAfter && updates.Count>0)
            {
                if(Busy){await Task.Delay(125);continue;}
                var item=updates.Take();
                if(IsTest && isolatedRoots==null)continue;
                await IndexRequest(item);
            }
        }
    }
}
