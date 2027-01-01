using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace SpaceManager
{
    public partial class MainWindow
    {
        internal readonly FileIndex Index;
        private readonly Dictionary<string,string> journalGaps=new(Info.CI);
        private readonly Dictionary<string,ChangeFeed> feeds=new Dictionary<string,ChangeFeed>(Info.CI);
        private const int IdleCheckMs=600,ActiveCheckMs=180;
        private readonly DispatcherTimer changeTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(IdleCheckMs)};
        private int wakeQueued;
        internal async void ShowSkipped(Volume disk)
        {
            try
            {
                var stats=await Task.Run(()=>{using var conn=Index.Read();return FileIndex.Issues(conn,disk.Generation);});
                if(shuttingDown)return;
                var panel=new System.Windows.Controls.StackPanel();
                foreach(var reason in stats)Ui.Text(reason).Gap(10).AddTo(panel);
                Ui.Text("以上是跳过的条目数量。无法读取的目录不按零字节处理，实际占用仍待核实。","Hint").Gap(14).AddTo(panel);
                ShowPanel(disk.Name+" 跳过原因",panel,Ui.Btn("返回报告",ScanReport));
            }
            catch(Exception ex){Alert("无法读取扫描明细",ex);}
        }
        internal async void RebuildIndex()
        {
            if(IsTest || !Idle() || !Ui.Confirm(this,"重新建立本机索引","各在线磁盘会重新扫描。不会移动、删除文件或清空标签、纠正和历史记录。若检测到索引损坏，将保留原文件并另建索引。","开始重建"))return;
            var ok=await Run("检查文件索引",(ct,progress)=>Index.RecoverIfDamaged()?"recovered":"ok");
            if(ok!=null && !shuttingDown)await RefreshAll();
        }
        private Dictionary<string,string> isolatedRoots;
        // 仅供现有离屏测试窗口使用。所有目标都必须是自建子目录，缺失映射时禁止退回卷根。
        internal void IsolateIndex(Dictionary<string,string> roots)
        {
            if(!IsTest || roots.Count==0 || Data.Volumes.Any(v=>v.Supported && !roots.ContainsKey(v.Id)) ||
                roots.Any(p=>p.Value.Length<=3 || !Ntfs.SafeParents(p.Value,out _) || Ntfs.VolumeAt(p.Value).Id!=p.Key))
                throw new InvalidOperationException("隔离范围无效。");
            isolatedRoots=new Dictionary<string,string>(roots,Info.CI);
            SyncFeeds();
        }
        private string ScanRoot(Volume volume)=>IsTest?isolatedRoots[volume.Id]:volume.Root;
        internal void FlushVolumeChanges()=>ChangeTick(this,EventArgs.Empty);
        internal ChangeFeed TestFeed(string id) => IsTest && isolatedRoots != null ? feeds[id] : throw new InvalidOperationException();
        internal async Task CompleteMissing()
        {
            await RefreshCoordinator.CompleteMissing(Data,id=>Data.Drive(id),async disk=>
            {
                if(shuttingDown || closeAfter)return RefreshOutcome.Cancelled;
                var request=updates.AddConfirmed(new Dictionary<string,string>{{disk.Id,disk.Root}},false);
                await ProcessRefresh();
                return request.Outcome;
            });
        }
        internal Task ResumeIndexed()
        {
            if(shuttingDown || closeAfter || !Db.Flag("watchIndex",true) || IsTest && isolatedRoots==null)
                return Task.CompletedTask;
            foreach(var v in Data.Volumes.Where(d=>d.Supported && d.Generation>0 && d.IndexError==null &&
                d.NeedsCheck))
                updates.Add(v.Id,RefreshOrigin.Resume);
            return updates.Count>0?ProcessRefresh():Task.CompletedTask;
        }
        private void SyncFeeds()
        {
            if(IsTest && isolatedRoots==null || shuttingDown)return;
            foreach(var p in feeds.ToArray())
            {
                var disk=Data.Drive(p.Key);
                if(disk?.Supported==true && Ntfs.Same(ScanRoot(disk),p.Value.Root))continue;
                p.Value.Dispose();feeds.Remove(p.Key);journalGaps.Remove(p.Key);
                if(disk!=null)disk.NeedsCheck=true;
            }
            foreach(var v in Data.Volumes.Where(v=>v.Supported && v.Generation>0))EnsureFeed(v);
        }
        private ChangeFeed EnsureFeed(Volume disk)
        {
            if(feeds.TryGetValue(disk.Id,out var feed) && Ntfs.Same(feed.Root,ScanRoot(disk)))return feed;
            feed?.Dispose();
            feed=new ChangeFeed(disk,Db.DirectoryPath,ScanRoot(disk));
            feed.FirstPending+=WakeForChanges;
            return feeds[disk.Id]=feed;
        }
        private void WakeForChanges()
        {
            // 仅合并后的首次唤醒加入输入队列，已排队的按键仍先处理。枚举和写库留在后台。
            if(Dispatcher.HasShutdownStarted || Interlocked.Exchange(ref wakeQueued,1)!=0)return;
            Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>
            {
                Volatile.Write(ref wakeQueued,0);
                if(changeTimer.IsEnabled)ChangeTick(this,EventArgs.Empty);
            }));
        }
        private void ChangeTick(object sender,EventArgs e)
        {
            if(shuttingDown || closeAfter)return;
            if(Busy || Synchronizing || checkingCapacity!=null || IsTest && isolatedRoots==null)
            {
                if(IsTest)Index.Phase?.Invoke(Busy?"tick-busy":Synchronizing?"tick-sync":"tick-check");
                if(changeTimer.Interval.TotalMilliseconds<ActiveCheckMs)
                    changeTimer.Interval=TimeSpan.FromMilliseconds(ActiveCheckMs);
                return;
            }
            // 空闲时不读设置库。等待短时连续写入结束时，按各卷最早的检查时点调整原有定时器。
            bool pending=feeds.Values.Any(feed=>feed.HasPending);
            bool automatic=pending && Db.Flag("watchIndex", true);
            int after=IdleCheckMs;
            foreach(var pair in feeds.ToArray())
            {
                var disk=Data.Drive(pair.Key);
                if(disk?.Supported!=true || disk.Generation==0)continue;
                var feed=pair.Value;
                bool stale = disk.NeedsCheck;
                string note = disk.CheckNote;
                disk.ChangeCount = feed.Count;
                if (!feed.Reliable || feed.HasPending) disk.NeedsCheck = true;
                if (!feed.Reliable && !CheckFailures.ContainsKey(disk.Id))
                    disk.CheckNote = feed.Listening ? "需要补充核对" : "监听中断，需核对";
                if ((stale != disk.NeedsCheck || note != disk.CheckNote) && Current == PageId.Home) Home.Surface.UpdateStatus();
                if (!automatic || disk.IndexError != null || !feed.HasPending) continue;
                var dirs = feed.TakeForPublication(consume:false);
                if(dirs.Length==0)
                {
                    after=feed.DelayUntilCheck(after);
                    if(IsTest)Index.Phase?.Invoke("tick-due-"+after);
                    if(!disk.Removable && disk.Files>=2048 && feed.Reliable && updates.Count==0 &&
                        feed.OfferEarlyRead() is { } early)
                    {
                        if(IsTest)Index.Phase?.Invoke("tick-offer");
                        updates.Offer(early);
                        _=ProcessRefresh();
                    }
                    else if(IsTest)Index.Phase?.Invoke(!feed.Reliable?"tick-gap":updates.Count>0?"tick-queued":
                        disk.Removable || disk.Files<2048?"tick-volume":"tick-no-offer");
                    continue;
                }
                after=Math.Min(after,ActiveCheckMs);
                if(IsTest)Index.Phase?.Invoke("tick-dispatch");
                updates.Add(disk.Id, RefreshOrigin.Watcher, dirs);
                _ = ProcessRefresh();
            }
            var interval=TimeSpan.FromMilliseconds(Math.Max(25,after));
            if(changeTimer.Interval!=interval)changeTimer.Interval=interval;
        }
        private void ShowIndex(Snapshot result)
        {
            if(shuttingDown || closeAfter)return;
            Data=result;
            // 单项来源的身份和资源版本决定图标是否需要刷新。
            SyncFeeds();
            History.Bind(Data,Prefs);
            if(Current==PageId.Home)Home.Reload();
            else if(Current!=PageId.Files && Current!=PageId.Settings) Reload();
            if(panelKey.StartsWith("app:",StringComparison.Ordinal))
            {
                var updated=Data.Get(panelKey.Substring(4));
                if(updated!=null)InspectApp(updated);else HideDrawer();
            }
        }
        // 分类版本升级只重放已发布的卷索引，保留真实扫描时间。由原来的 F5 处理外部变更。
        internal async Task ReclassifyIndexed(bool upgrade=false)
        {
            if(shuttingDown || closeAfter || IsTest && isolatedRoots==null || !Idle())return;
            await WaitForSilent();
            if (shuttingDown || closeAfter || Busy) return;
            // 普通重开时规则通常没有变化，不为一次空检查在 UI 线程复制整份应用、资源和偏好。
            var targets=StartupState.ClassificationTargets(Data,upgrade);
            if(targets.Length==0)
            {
                if(!upgrade)Toast("当前没有可用的索引，请先扫描磁盘。");
                return;
            }
            var initial=Data.Copy();
            var prefs=Prefs.ToDictionary(x=>x.Key,x=>x.Value.Copy(),Info.CI);
            var failed=new List<string>();
            long confirmed=0;
            var outcome=await Run("用已有索引重新分类",(ct,progress)=>
            {
                var working=initial;
                foreach(string id in targets)
                {
                    ct.ThrowIfCancellationRequested();
                    var original=working.Drive(id);
                    try
                    {
                        progress.Report(new ProgressInfo{Stage="更新空间归属",Detail=original.Name+"  ·  只使用本机索引"});
                        working=Index.Update(working,id,prefs,ct,progress,testRoot:IsTest?ScanRoot(original):null,metadataOnly:true);
                        confirmed+=original.PendingBytes-working.Drive(id).PendingBytes;
                        PublishIndexed(working);
                    }
                    catch(OperationCanceledException){throw;}
                    catch(Exception ex){failed.Add(original.Name+" "+Info.ShortError(ex));}
                }
                return working;
            });
            if(outcome==null || shuttingDown)return;
            if(failed.Count!=0)
            {
                Data.Warnings.AddRange(failed);
                Toast("部分磁盘暂未重新分类，已保留原结果。"+failed.First()+" 可按 F5 核对。",true);
            }
            else
            {
                var missing=Data.Volumes.Where(x=>x.Supported && (x.Generation==0 || x.IndexError!=null)).Select(x=>x.Name).ToList();
                Toast("已更新 "+targets.Length+" 个磁盘的本机分类。"+(confirmed>0?"待确认减少 "+Info.Bytes(confirmed)+"。":"")+
                    (missing.Count>0?string.Join("、",missing)+" 索引未完成，可在设置的“扫描与本机数据”中补齐。":"磁盘文件保持原样。"));
            }
        }
        internal async Task Scan(bool whole=false,bool quiet=false)
        {
            if(whole){await RefreshAll();return;}
            if(!Idle() || shuttingDown || IsTest && (!Data.Apps.Any() || Data.Apps.Any(x=>!x.OnlyManual) || Data.Volumes.Any(x=>x.Generation!=0)))return;
            await WaitForSilent();
            if (shuttingDown || closeAfter || Busy) return;
            var before=Data.Copy();
            var prefs=Prefs.ToDictionary(x=>x.Key,x=>x.Value.Copy(),Info.CI);
            var result=await Run("更新应用登记",(token,p)=>
            {
                var found=Discovery.Discover(before,prefs,token,p,manualOnly:IsTest);
                // 快速发现仅核算尚无完整索引的卷。已细分的旧版卷也保留汇总。
                foreach(var v in found.Volumes.Where(x=>x.Supported && !x.Whole).ToArray())
                    found=Scanner.Measure(found,false,token,p,v.Id,Db.DirectoryPath);
                var discovered=found;
                found=RefreshCoordinator.PreserveOtherVolumes(before,discovered.Copy(),null);
                foreach(var v in discovered.Volumes.Where(x=>x.Supported && x.Generation>0).ToArray())
                {
                    token.ThrowIfCancellationRequested();
                    if(v.IndexError!=null)continue;
                    var candidate=RefreshCoordinator.ForVolume(found,discovered,v.Id);
                    if(Index.UpToDate(candidate,v,prefs))continue;
                    found=Index.Update(candidate,v.Id,prefs,token,p,metadataOnly:true);
                    PublishIndexed(found);
                }
                found.DiscoveryOnly=false;found.Saved=DateTime.UtcNow.Ticks;
                found.Whole=found.Volumes.Where(v=>v.Supported).All(v=>v.Whole);
                Db.SaveSnapshot(found,token);
                return found;
            });
            if(result==null)return;
            ShowIndex(result);
            if(!quiet)Toast("已更新 "+result.Apps.Count.ToString("N0")+" 项应用登记，保留已有文件索引。");
        }
        private void PublishIndexed(Snapshot committed)
        {
            var ready=committed.Copy();
            Dispatcher.Invoke(()=>ShowIndex(ready));
        }
        private async Task IndexRequest(RefreshRequest request)
        {
            if(IsTest && isolatedRoots==null || shuttingDown || closeAfter)return;
            var before=Data.Copy();
            var prefs=Prefs.ToDictionary(x=>x.Key,x=>x.Value.Copy(),Info.CI);
            bool all=request.Volume=="*" && request.ConfirmedRoots==null;
            string viewPath=Home.Surface.Analysis?.Path;
            string viewDisk=Home.Surface.Analysis?.Volume;
            var failures=new List<string>();
            var published=new HashSet<string>();
            var touched=new List<ChangeFeed>();
            if(request.Manual)
            {
                try
                {
                    foreach(var volume in before.Volumes.Where(v=>request.Covers(v) && v.Generation==0))
                        Db.Toggle("index.pending."+volume.Id,true);
                }
                catch(Exception ex){Alert("无法记录待扫描范围，未开始扫描",ex);return;}
            }
            var answer=await RunIndex(request,(ct,p)=>
            {
                request.Outcome=RefreshOutcome.Failed;
                using var cancelled=ct.Register(()=>request.Outcome=RefreshOutcome.Cancelled);
                // 自动补查只从独立的 before 取卷号。仅手动核对需要第二份登记结果参与合并。
                var discovered = request.Manual ? (IsTest ? before.Copy() : Discovery.Discover(before,prefs,ct,p)) : before;
                var snap=before;
                var registered = !IsTest && request.Manual ? PackageCatalog.Current(ct) : null;
                var targets = discovered.Volumes.Where(request.Covers).Select(v=>v.Id).Distinct(Info.CI).ToArray();
                if(targets.Length==0 || request.ConfirmedRoots!=null && targets.Length!=request.ConfirmedRoots.Count)
                {
                    request.Outcome=RefreshOutcome.Offline;
                    failures.Add("磁盘已断开或盘符已变化，请重新确认扫描范围。");
                    return snap;
                }
                foreach (string id in targets)
                {
                    ct.ThrowIfCancellationRequested();
                    var candidate=request.Manual ? RefreshCoordinator.ForVolume(snap,discovered,id) : snap;
                    var v=candidate.Drive(id);
                    var feed = Dispatcher.Invoke(()=>EnsureFeed(v));
                    touched.Add(feed);
                    var epoch = feed.Epoch;
                    var folders = new HashSet<string>(Info.CI);
                    bool committed=false;
                    try
                    {
                        if(request.Manual)p.Report(new ProgressInfo{VolumeId=id,Stage="检查索引"});
                        string scope = ScanRoot(v);
                        bool full = request.Full || v.Generation==0 || v.IndexError!=null || !Ntfs.Same(v.IndexRoot,scope);
                        string reason=request.Full?"完整重扫":v.Generation==0?"首次建立索引":v.IndexError!=null?
                            "上次索引异常，完整重扫":full?"索引范围变化，完整重扫":"按目录通知刷新";
                        if (full && !request.Manual)
                            throw new IOException("当前没有可安全增量更新的索引，请按 F5 补齐。");
                        using var prefetch=!full && request.Early is { } ticket && feed.Current(ticket)?
                            Index.StartOverlap(v,ticket,ct):null;
                        if(request.Early is { } early)
                        {
                            if(full || !feed.Current(early)){Index.Phase?.Invoke("early-changed");continue;}
                            if(prefetch==null){Index.Phase?.Invoke("early-ineligible");continue;}
                            Index.Phase?.Invoke("early-accepted");
                            folders.Add(early.Folder);
                        }
                        var initial=feed.Capture();
                        if(request.Manual)folders.UnionWith(initial.Keys);
                        folders.UnionWith(request.Paths.Where(x=>Ntfs.Inside(x,scope)));
                        foreach(string path in request.Objects.Where(x=>Ntfs.Inside(x,scope)))
                        {
                            string parent = Path.GetDirectoryName(path);
                            if(Ntfs.Inside(parent,scope)) folders.Add(parent);
                        }
                        if (request.Manual && viewDisk==id && Ntfs.Inside(viewPath,scope)) folders.Add(viewPath);
                        bool continuous=feed.Reliable;
                        (long Id,long Next)? replayed=null;
                        if(!full && !continuous && (request.Manual || request.Resume))
                        {
                            var journalFolders=new HashSet<string>(Info.CI);
                            string gap="隔离样本不读取卷日志";
                            continuous=!IsTest && ChangeJournal.Replay(v,Index,journalFolders,ct,out replayed,out gap);
                            if(continuous)
                            {
                                reason="按变更日志刷新";
                                folders.UnionWith(journalFolders);
                            }
                            else if(request.Manual){full=true;reason=gap+"，完整重扫";}
                            else
                            {
                                Dispatcher.Invoke(()=>journalGaps[id]=gap);
                                folders.UnionWith(Index.SpotChanges(v,ct));
                                if(folders.Count==0 && Index.Pending(id).Length==0)continue;
                            }
                        }
                        if(!full && request.Manual && folders.Count==0)folders.Add(scope);
                        if(folders.Count>0)Index.MarkDirty(id,folders,request.Sequence,ct);
                        if(request.Manual)p.Report(new ProgressInfo{VolumeId=id,CompleteScan=full,ScanReason=reason,Stage=full?"完整核对 "+v.Name:"更新变化位置",Detail="已完成 "+published.Count+" / "+targets.Length+" 个磁盘"});
                        var watched=request.Origin==RefreshOrigin.Watcher && request.Early==null && continuous &&
                            folders.Count is >0 and <=3 ? initial.Where(x=>folders.Contains(x.Key))
                                .ToDictionary(x=>x.Key,x=>x.Value,Info.CI) : null;
                        var next=Index.UpdateTracked(folders,candidate,id,prefs,ct,p,full,folders,testRoot:IsTest?scope:null,feed:feed,
                            allowRebuild:request.Manual,registered:registered,replayed:replayed,early:request.Early,watched:watched,prefetch:prefetch);
                        if(next==null)continue;
                        committed=true;
                        snap=next;
                        if(!full)feed.Confirm(initial.Where(pair=>folders.Contains(pair.Key))
                            .ToDictionary(pair=>pair.Key,pair=>pair.Value,Info.CI));
                        if (full || continuous) feed.Acknowledge(epoch); else feed.Completed();
                        var active = snap.Drive(id);
                        active.ChangeCount = feed.Count;
                        active.NeedsCheck = active.DeferredFolders>0 || !feed.Reliable || feed.HasPending;
                        active.CheckNote = !feed.Reliable ? "需要补充核对" : active.DeferredFolders>0 ? "部分位置待核对" : "";
                        Icons.ExpireChanged(folders,request.Manual);
                        var ready=snap.Copy();
                        published.Add(id);
                        Dispatcher.Invoke(()=>
                        {
                            CheckFailures.Remove(id);
                            if(full || continuous)journalGaps.Remove(id);
                            if (request.Manual)
                            {
                                if(before.Drive(id)?.Generation==0)
                                    Try(()=>Db.Toggle("index.pending."+id,false));
                                FinishDisk(id,active);
                                ShowIndex(ready);
                            }
                            else PublishQuiet(ready,id,folders.ToArray());
                        }, request.Early!=null?DispatcherPriority.Normal:DispatcherPriority.Background);
                    }
                    catch (OperationCanceledException)
                    {
                        feed.Requeue(folders);
                        request.Outcome=RefreshOutcome.Cancelled;
                        throw;
                    }
                    catch(Exception ex) when(request.Early!=null && !committed &&
                        (Discovery.Recoverable(ex) || ex is Microsoft.Data.Sqlite.SqliteException))
                    {
                        // 文件仍可能正被写入。保留版本与待办，只让正常批次处理错误和退避。
                        SupportSummary.Record(ex,LogArea.BackgroundIndex);
                    }
                    catch (Exception ex)
                    {
                        SupportSummary.Record(ex,request.Manual?(request.Full?LogArea.Scan:LogArea.Refresh):LogArea.BackgroundIndex);
                        feed.Requeue(folders);
                        feed.Lost();
                        string why = Info.ShortError(ex);
                        failures.Add(v.Name+" "+why);
                        Dispatcher.Invoke(()=>
                        {
                            SetCheckNote(id,"部分位置待核对",why);
                            if(request.Manual)FinishDisk(id,null,"需重试 · "+why);
                        });
                        // 卷间相互独立，某盘的失败不丢弃其他已确认目标。
                        if(!request.Manual || ex is not (IOException or UnauthorizedAccessException))break;
                    }
                }
                request.Outcome=failures.Count==0?RefreshOutcome.Completed:RefreshOutcome.Failed;
                if(ct.IsCancellationRequested)request.Outcome=RefreshOutcome.Cancelled;
                return snap;
            });
            if (shuttingDown || closeAfter) return;
            if(request.Origin==RefreshOrigin.Watcher && published.Count==0 && answer!=null && failures.Count==0)WakeForChanges();
            if (answer==null)
            {
                foreach(var feed in touched.Where(x=>!published.Contains(x.Volume)))
                {
                    if(request.Manual)feed.Lost();
                    SetCheckNote(feed.Volume, "需要补充核对", "前一次核对未完成，已保留上次结果。");
                }
                return;
            }
            if (answer.Warnings.Contains(FileIndex.RecoveryWarning))
                Toast(FileIndex.RecoveryWarning,true);
            else if (failures.Count!=0 && request.Manual)
            {
                Toast("未更新的磁盘保留上次结果。"+failures.First(),true);
            }
            else if (request.Manual)
            {
                var completed = Data.Volumes.Where(v => published.Contains(v.Id)).ToArray();
                int deferred = completed.Sum(v=>v.DeferredFolders);
                if(deferred>0)Toast("已保留可读区域的索引，"+deferred+" 个变化目录尚未核对。稍后可按 F5。",true);
                else if(completed.Any(v => v.CheckNote != "")) Toast("已发布可读范围，监听有缺口。请在扫描报告查看需要补充核对的卷。",true);
                else if(!scanReceipt)Toast("已核对 "+string.Join("、",completed.Select(x=>x.Name))+"。"+(all?"不支持或离线的位置见扫描报告。":""));
            }
            if(Current==PageId.Home)
            {
                Home.Surface.UpdateStatus();
                if(request.Manual && published.Count>0 && failures.Count==0)
                    ShowResults(Home.Surface.Map.freeInfo);
            }
        }
    }
}
