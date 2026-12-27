using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Diagnostics;

namespace SpaceManager
{
    internal sealed partial class FileIndex
    {
        internal static void CheckStorage(string directory)
        {
            var volume=Ntfs.VolumeAt(directory);
            if(volume.Available<64L*1024*1024)
                throw new IOException("本机索引所在盘剩余空间不足 64 MiB，暂停更新并保留上次已发布结果。");
        }
        internal static string InputStamp(Snapshot source,string id,Dictionary<string,Preference> prefs,long revision)
        {
            var evidence=new List<string>();
            var known=new List<string>(source.Apps.Count);
            foreach(var a in source.Apps)
            {
                string purpose=AppPurpose.Resolve(a,prefs.TryGetValue(a.Id,out var pref)?pref:null).Name;
                known.Add(string.Join("|",a.Id,a.Name,a.Exe,a.Publisher,a.PackageFamily,a.Version,a.Offline,a.OnlyManual,purpose));
                foreach(var r in a.Roots)
                    if(r.VolId==id && !r.FromIndex && !r.Historical && !r.RequiresReview)
                        evidence.Add(string.Join("\t",a.Id,a.Name,r.Path,r.Role,r.ConfirmedIdentity,a.SteamId,purpose));
            }
            // 保留旧版稳定排序和分隔符，避免升级后产生无意义的整盘重分类。
            return LocalClassifier.Edition+"-"+revision+"-"+Info.Id(string.Join("\n",evidence.OrderBy(x=>x,Info.CI))+
                "\n"+string.Join("\n",known.OrderBy(x=>x,Info.CI)));
        }
        internal bool UpToDate(Snapshot data,Volume disk,Dictionary<string,Preference> prefs)=>
            disk.RulesVersion==InputStamp(data,disk.Id,prefs,store.RuleRevision(disk.Id));
        // 每次只发布一个卷。大扫描写入不可见的代，增量在一个事务中更新路径、硬链接、汇总和水位。
        internal Snapshot Update(Snapshot source,string vol,Dictionary<string,Preference> prefs,CancellationToken token,
            IProgress<ProgressInfo> progress=null,bool full=false,IEnumerable<string> changed=null,string testRoot=null,bool metadataOnly=false, ChangeFeed feed=null, bool allowRebuild=true, PackageCatalog registered=null, ClassificationAreas areas=null, (long Id,long Next)? replayed=null)
        {
            lock(writer)
            {
                token.ThrowIfCancellationRequested();
                var timer=Stopwatch.StartNew();
                var result=source.Copy();
                var target=result.Drive(vol)??throw new IOException("没有目标磁盘。");
                var root=testRoot??target.Root;
                if(testRoot!=null && !Ntfs.IsDrivePath(root))throw new IOException("无效测试目录。");
                CheckStorage(store.DirectoryPath);
                using var sql=ScanWriter(target.Generation==0 && !metadataOnly && allowRebuild);
                using var interruption=sql.CancelOn(token);
                long g=Head(sql,vol);
                if(g==0 || !Ntfs.Same(root,sql.Text("SELECT root FROM scan WHERE g=$0",g)))
                {
                    if(metadataOnly || !allowRebuild)throw new IOException("请先为本盘建立文件索引。");
                    full=true;
                }
                if(!full && (g!=target.Generation || sql.Long("SELECT rev FROM scan WHERE g=$0",g)!=target.Revision))
                    throw new IOException("当前快照与索引不同步，请重新核对本盘。");
                var now=DateTime.UtcNow.Ticks;
                string stamp=InputStamp(source,vol,prefs,store.RuleRevision(vol));
                string last=sql.Text("SELECT stamp FROM scan WHERE g=$0",g);
                var decisions=store.Reviews(vol);
                bool reclassify=full || metadataOnly || last!=stamp;
                // 只有人工规则版本变化时，按身份找到涉及的文件和子树，不重跑整盘分类。
                long previous=0;
                var keys=last.Split('-');
                bool rulesOnly=!full && last!=stamp && keys.Length>=3 && long.TryParse(keys[keys.Length-2],out previous) &&
                    string.Equals(last,InputStamp(source,vol,prefs,previous),StringComparison.Ordinal) &&
                    decisions.Any(x=>x.Seq>previous);
                if(rulesOnly)reclassify=false;
                var tree=new TreeReader(target,root,store.DirectoryPath,token,full?0:sql.Long("SELECT max(n) FROM entry WHERE g=$0",g));
                // 局部通知未必覆盖离线期间的变更。只有完整扫描或成功重放的上界才能推进断点。
                var cursor=(Id:target.Journal,Next:target.Cursor);
                if(!metadataOnly)
                {
                    if(full && testRoot==null)cursor=ChangeJournal.Current(target);
                    else if(!full && replayed.HasValue && replayed.Value.Id==target.Journal &&
                        replayed.Value.Next>=target.Cursor)cursor=replayed.Value;
                }
                tree.Sequential=!metadataOnly && store.Flag("serialScan");
                if(full)
                {
                    tree.BatchMetadata=testRoot==null && !tree.Sequential && !target.Removable && target.Supported && Ntfs.Same(tree.Root,target.Root);
                    target.ScanWorkers=tree.Parallelism;
                    DropOld(sql,vol,token);
                    sql.Exec("INSERT INTO scan(vol,root,full) VALUES($0,$1,$2)",vol,root,now);
                    g=sql.Long("SELECT last_insert_rowid()");
                    tree.Populate(sql,g,progress);
                    if(sql.PendingLookups)
                    {
                        progress?.Report(new ProgressInfo{Stage="建立目录和文件标识索引",Detail="正在核对路径，尚未发布"});
                        token.ThrowIfCancellationRequested();
                        CheckStorage(store.DirectoryPath);
                        sql.EnsureLookups();
                    }
                    progress?.Report(new ProgressInfo{Stage="准备归属分析",Detail="目录读取完毕，正在核对标记与占用"});
                    CheckStorage(store.DirectoryPath);
                }
                token.ThrowIfCancellationRequested();
                sql.Begin();BeginWork(sql);
                VolumeChanges.Begin(sql,full);
                var pending=new List<string>(changed??Array.Empty<string>());
                var deferred=new List<string>();
                if(full && feed!=null)
                {
                    var during=feed.Take(true);
                    if(during.Length>0)deferred=ReplayDuringScan(sql,g,tree,during);
                }
                if(!full && !metadataOnly)
                {
                    sql.Read("SELECT path FROM dirty WHERE vol=$0",r=>pending.Add(r.GetString(0)),vol);
                    var scope = Scope(sql, g, tree, pending);
                    target.LastScopeCount = scope.Length;
                    progress?.Report(new ProgressInfo { Stage = "核对变化的目录", Detail = target.Name + " · " + scope.Length + " 处" });
                    Reconcile(sql, g, tree, scope);
                }
                if (!metadataOnly && registered != null)
                    MergeRegistered(sql,g,tree,registered,progress);
                if(rulesOnly)
                {
                    var paths=new List<(long Id,long Parent,bool Folder)>();
                    foreach(string key in decisions.Where(x=>x.Seq>previous).Select(x=>x.Key).Distinct())
                        sql.Read("SELECT n,p,folder FROM entry INDEXED BY by_identity WHERE g=$0 AND k=$1 AND k<>'' AND skip IS NULL",
                            r=>paths.Add((r.GetInt64(0),r.GetInt64(1),r.GetInt32(2)!=0)),g,key);
                    foreach(var path in paths)
                    {
                        if(path.Folder)TouchBranch(sql,g,path.Id);
                        else sql.Exec("INSERT OR REPLACE INTO work VALUES($0,1)",path.Parent);
                    }
                }
                // 文件监视器常在同一次保存后重复通知。仍需枚举并核对身份，只有已发布的同一版账目完全不变才复用。
                bool reuse=!reclassify && !rulesOnly && registered==null && stamp==target.RulesVersion &&
                    target.Whole && !target.Legacy && target.IndexError==null && target.ScanError==null &&
                    Ntfs.Same(target.IndexRoot,root) && CanReuseTotals(sql,g,target);
                if(!reuse)
                {
                    var classifier=new LocalClassifier(source,target,root,prefs,decisions,areas);
                    var defs=new Definitions(sql,g,!reclassify);
                    Assign(sql,g,classifier,defs,reclassify,full,token,progress,
                        localRefresh:!metadataOnly && !rulesOnly && registered==null && stamp==target.RulesVersion);
                }
                token.ThrowIfCancellationRequested();
                CheckStorage(store.DirectoryPath);
                target.AdoptSpace(tree.CheckVolume());
                if (!metadataOnly)
                {
                    target.SweepTime = DateTime.UtcNow.Ticks;
                    target.LastIncremental = full ? 0 : target.SweepTime;
                    if (full) target.LastScopeCount = 0;
                }
                target.LastFull=sql.Long("SELECT full FROM scan WHERE g=$0",g);
                target.IndexRoot=root;target.RulesVersion=stamp;
                target.Journal=cursor.Id;target.Cursor=cursor.Next;
                target.Revision=sql.Long("SELECT rev FROM scan WHERE g=$0",g)+1;
                target.IndexError=null;
                if(reuse)
                {
                    VolumeLedger.Verify(target);
                    foreach(var app in result.Apps)
                    foreach(var r in app.Roots)
                        if(r.VolId==vol && !r.Historical && !r.RequiresReview)r.Scanned=target.SweepTime;
                }
                else Account(sql,g,result,target,reclassify);
                if(metadataOnly && target.Measured!=source.Drive(vol).Measured)
                    throw new InvalidDataException("分类调整前后的文件占用不一致，保留上一版结果。");
                if(target.WholeVolumeKnown && target.Measured>target.Used)
                {
                    target.AdoptSpace(tree.CheckVolume());
                    if(target.WholeVolumeKnown && target.Measured>target.Used)throw new IOException("计量不一致，文件占用超过卷已用 "+(target.Measured-target.Used).ToString("N0")+" 字节。保留上次结果，请复核。");
                    target.ScanError=null;
                }
                if(!metadataOnly)
                {
                    target.LastMeasuredUsed=target.WholeVolumeKnown ? target.Used : (long?)null;
                    target.LastMeasuredReserve=target.Capacity?.Reserved;
                    target.HistoricalStamp=0;target.HistoricalUsed=null;
                    target.DeferredFolders=deferred.Count;
                    target.NeedsCheck=deferred.Count>0;
                }
                if (!metadataOnly && (full || target.Footprint==null || now-target.Footprint.At>=TimeSpan.TicksPerMinute*2))
                    target.Footprint=MeasureSelf(sql,target,new HashSet<string>(Info.CI),token);
                target.Changes=VolumeChanges.Compare(sql,source.Drive(vol),target,full,metadataOnly);
                if(!metadataOnly && !store.Flag("pauseSpaceHistory"))
                    SpaceHistory.Record(sql,target,g,result,token);
                if(stamp!=InputStamp(source,vol,prefs,store.RuleRevision(vol)))throw new IOException("分类规则已更改，请重试。");
                result.Whole=result.Volumes.Where(x=>x.Supported).All(x=>x.Generation>0);
                result.Saved=DateTime.UtcNow.Ticks;result.DiscoveryOnly=false;result.DurationMs=timer.ElapsedMilliseconds;
                sql.Exec("UPDATE scan SET checked=$1,stamp=$2,rev=$3,doc=$4 WHERE g=$0",g,target.SweepTime,stamp,target.Revision,SnapshotJson.Write(target));
                sql.Exec("INSERT INTO head(vol,g) VALUES($0,$1) ON CONFLICT(vol) DO UPDATE SET g=excluded.g",vol,g);
                if(!metadataOnly)
                {
                    sql.Exec("DELETE FROM dirty WHERE vol=$0",vol);
                    foreach(var path in deferred)
                        sql.Exec("INSERT OR REPLACE INTO dirty(vol,path,seq) VALUES($0,$1,$2)",vol,path,now);
                }
                token.ThrowIfCancellationRequested();
                sql.Commit();
                // 两个数据库各自原子提交，主库缺失的指针在下次启动时按 head 恢复。
                store.SaveSnapshot(result);
                return result;
            }
        }
        private static bool CanReuseTotals(IndexSql sql,long g,Volume v)
        {
            if(sql.Long("SELECT EXISTS(SELECT 1 FROM work) OR EXISTS(SELECT 1 FROM touched)")!=0)return false;
            if(v.Generation!=g || !new VolumeLedger(v).Consistent || v.Breakdown.Sum(p=>p.Files)!=v.Files)return false;
            return sql.Long(@"SELECT coalesce(sum(bytes),0)=$1 AND coalesce(sum(files),0)=$2
 FROM roll WHERE g=$0 AND n=1",g,v.Measured,v.Files)==1 &&
                sql.Long("SELECT count(*) FROM entry INDEXED BY skipped WHERE g=$0 AND skip IS NOT NULL",g)==v.Skipped;
        }
        internal void Restore(Snapshot data)
        {
            try
            {
                if(Exists)
                {
                    using var db=Read();
                    foreach(var v in data.Volumes)
                    {
                        long g=Head(db,v.Id);
                        if(g==0)
                        {
                            if(v.Generation!=0)v.IndexError="缺少索引，需重新核对";
                            else if(db.Long("SELECT count(*) FROM scan WHERE vol=$0 AND checked=0",v.Id)>0)
                            {
                                v.IndexError="上次索引未完成，请按 F5 补齐";
                                v.NeedsCheck=true;
                            }
                            continue;
                        }
                        long rev=db.Long("SELECT rev FROM scan WHERE g=$0",g);
                        if(g!=v.Generation || rev!=v.Revision)
                        {
                            var saved=Info.Read<Volume>(db.Text("SELECT doc FROM scan WHERE g=$0",g));
                            if(saved.Id!=v.Id || saved.Generation!=g || saved.Revision!=rev)throw new InvalidDataException();
                            v.Generation=g;v.Revision=rev;v.Whole=true;v.SweepTime=saved.SweepTime;
                            v.Journal=saved.Journal;v.Cursor=saved.Cursor;
                            v.Packages=saved.Packages?.Copy();v.Changes=saved.Changes?.Copy();v.Footprint=saved.Footprint?.Copy();v.LastMeasuredUsed=saved.LastMeasuredUsed;v.LastMeasuredReserve=saved.LastMeasuredReserve;
                            v.DeferredFolders=saved.DeferredFolders;
                            v.LastFull=saved.LastFull;v.IndexRoot=saved.IndexRoot;v.RulesVersion=saved.RulesVersion;
                            v.ScanWorkers=saved.ScanWorkers;
                            v.LastScopeCount=saved.LastScopeCount;v.LastIncremental=saved.LastIncremental;
                            Account(db,g,data,v,false);
                        }
                        v.NeedsCheck=true;
                        v.CheckNote="需要补充核对";
                        v.ChangeCount=(int)db.Long("SELECT count(*) FROM dirty WHERE vol=$0",v.Id);
                        if(!Ntfs.Same(Ntfs.Root(v.IndexRoot),v.Root) && v.Online)v.IndexError="盘符已变更，请重新核对";
                    }
                }
                else foreach(var v in data.Volumes.Where(x=>x.Generation!=0))v.IndexError="缺少索引，需重新核对";
            }
            catch(Exception)
            {
                foreach(var v in data.Volumes.Where(x=>x.Generation!=0))v.IndexError="索引不可读，保留上次快照";
                data.Warnings.Add("文件索引不可用，可在设置中重建。偏好与操作记录不受影响。");
            }
        }
    }
}
