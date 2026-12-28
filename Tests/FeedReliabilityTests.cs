using System;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private sealed class FeedProgress : IProgress<ProgressInfo>
        {
            internal Action<string> Step;
            public void Report(ProgressInfo p) => Step(p.Stage);
        }

        private static void FeedReliabilityChecks()
        {
            Case("R10 • 分类回滚后保留扫描前和期间的深层变更", () =>
            {
                var root = Dir("feed");
                var first = Dir(@"feed\a\b\first");
                var second = Dir(@"feed\a\b\second");
                var volume = Ntfs.VolumeAt(root);
                var id = volume.Id;
                var dbPath = Dir("feed-db");
                using (var db = new Store(dbPath))
                {
                    var index = new FileIndex(db);
                    var data = index.Update(new Snapshot { Volumes = { volume } }, id, db.Preferences(), default,
                        full:true, testRoot:root);
                    using (var sql = index.Write())
                        sql.Exec("CREATE TRIGGER fail_assign BEFORE INSERT ON decision BEGIN SELECT RAISE(ABORT,'R10-assignment'); END");
                    // 只注入确定性的事件，避免系统监听重复投递掩盖丢失。
                    using var feed = new ChangeFeed(new Volume { Id = id }, dbPath, root);
                    feed.Queue(Blob(first, "first.bin"));
                    var before = feed.Take(true);
                    index.MarkDirty(id, before, 1);
                    var progress = new FeedProgress { Step = stage =>
                    {
                        if (stage == "准备归属分析") feed.Queue(Blob(second, "second.bin"));
                    }};
                    try
                    {
                        index.Update(data, id, db.Preferences(), default, progress, true, before, root, feed:feed);
                        throw new Exception("未触发分类失败");
                    }
                    catch (SqliteException ex) when (ex.Message.Contains("R10-assignment")) { feed.Requeue(before); }
                    using (var sql = index.Write())
                    {
                        Eq(FileIndex.Head(sql, id), data.Drive(id).Generation);
                        sql.Exec("DROP TRIGGER fail_assign");
                    }
                    Eq(feed.Count, 2, "回滚后待核对目录");
                    Require(new[] { first, second }.All(feed.Capture().ContainsKey));
                }
                using var reopened = new Store(dbPath);
                var restored = new FileIndex(reopened);
                Eq(restored.Pending(id).Length, 2, "重启后待核对目录");
                var refreshed = restored.Update(reopened.ReadSnapshot(), id, reopened.Preferences(), default, testRoot:root);
                Eq(refreshed.Drive(id).Files, 2L);
                Eq(restored.Pending(id).Length, 0);
                var full = restored.Update(refreshed, id, reopened.Preferences(), default, full:true, testRoot:root);
                Eq(full.Drive(id).Measured, refreshed.Drive(id).Measured);
                Eq(full.Drive(id).Files, refreshed.Drive(id).Files);
            });

            Case("R10 • 归属分析前取消并退出，重启增量补齐", () =>
            {
                var root = Dir("feed-cancel");
                var folder = Dir(@"feed-cancel\a\b\deep");
                var volume = Ntfs.VolumeAt(root);
                var id = volume.Id;
                var dbPath = Dir("cancel-db");
                using (var db = new Store(dbPath))
                {
                    var index = new FileIndex(db);
                    var data = index.Update(new Snapshot { Volumes = { volume } }, id, db.Preferences(), default,
                        full:true, testRoot:root);
                    using var feed = new ChangeFeed(new Volume { Id = id }, dbPath, root);
                    using var cts = new CancellationTokenSource();
                    var progress = new FeedProgress { Step = stage =>
                    {
                        if (stage != "准备归属分析") return;
                        feed.Queue(Blob(folder, "cancel.bin"));
                        cts.Cancel();
                    }};
                    try
                    {
                        index.Update(data, id, db.Preferences(), cts.Token, progress, true, testRoot:root, feed:feed);
                        throw new Exception("未触发取消");
                    }
                    catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
                    Eq(feed.Count, 1);
                }
                using var reopened = new Store(dbPath);
                var restored = new FileIndex(reopened);
                var snap = reopened.ReadSnapshot();
                restored.Restore(snap);
                Require(snap.Drive(id).NeedsCheck);
                Eq(restored.Pending(id).Length, 1, "取消后重启");
                var refreshed = restored.Update(snap, id, reopened.Preferences(), default, testRoot:root);
                Eq(refreshed.Drive(id).Files, 1L);
                Eq(restored.Pending(id).Length, 0);
            });

            Case("R10 • 提交确认只消费借阅版本，同毫秒重复通知与监听缺口仍保留", () =>
            {
                var root = Dir("feed-success");
                var folder = Dir(@"feed-success\a\b\deep");
                var volume = Ntfs.VolumeAt(root);
                var dbPath = Dir("feed-success-db");
                using var db = new Store(dbPath);
                using var feed = new ChangeFeed(new Volume { Id = volume.Id }, dbPath, root, () => 0);
                var index = new FileIndex(db);
                var path = Path.Combine(folder, "success.bin");
                feed.Queue(path);
                var lease = feed.Capture();
                feed.Queue(path);
                feed.Confirm(lease);
                Eq(feed.Count, 1);
                var progress = new FeedProgress { Step = stage =>
                {
                    if (stage == "准备归属分析") feed.Queue(Blob(folder, "success.bin"));
                }};
                var data = index.Update(new Snapshot { Volumes = { volume } }, volume.Id,
                    db.Preferences(), default, progress, true, testRoot:root, feed:feed);
                Eq(data.Drive(volume.Id).Files, 1L);
                Eq(feed.Count, 0);
                Eq(index.Pending(volume.Id).Length, 0);
                using var listener = new ChangeFeed(volume, dbPath, root);
                Require(listener.Listening);
                var epoch = listener.Epoch;
                listener.Acknowledge(epoch);
                Require(listener.Reliable);
                listener.Lost();
                listener.Acknowledge(epoch);
                Require(!listener.Reliable);
            });

            Case("R12 • 启动优先目录不占分页游标", () =>
            {
                var root = Dir("spot");
                for (int i = 1; i < 430; i++) Dir(@"spot\" + i);
                var volume = Ntfs.VolumeAt(root);
                string key = "auditCursor." + volume.Id;
                using var db = new Store(Dir("spot-db"));
                var index = new FileIndex(db);
                var disk = index.Update(new Snapshot { Volumes = { volume } }, volume.Id,
                    db.Preferences(), default, full:true, testRoot:root).Drive(volume.Id);
                using (var sql = index.Write())
                    sql.Exec("UPDATE entry SET changed=1 WHERE n IN (SELECT n FROM entry WHERE folder=1 ORDER BY depth,n LIMIT 12 OFFSET 384)");
                db.Set(key, "384");
                Eq(index.SpotChanges(disk, default).Length, 12);
                Eq(db.Number(key), 396L, "384 + 12");
                Eq(index.Pending(volume.Id).Length, 12);
                Eq(index.SpotChanges(disk, default).Length, 0);
                Eq(db.Number(key), 0L, "尾页");
            });

            Case("R12 • 合集交叠、850 ms 截止、取消及重开库连续覆盖整轮", () =>
            {
                var root = Dir("spot-round");
                for (int i = 1; i < 410; i++) Dir(@"spot-round\" + i);
                var volume = Ntfs.VolumeAt(root);
                var key = "auditCursor." + volume.Id;
                var dbPath = Dir("spot-round-db");
                string[] paths;
                using (var db = new Store(dbPath))
                {
                    var index = new FileIndex(db);
                    var disk = index.Update(new Snapshot { Volumes = { volume } }, volume.Id,
                        db.Preferences(), default, full:true, testRoot:root).Drive(volume.Id);
                    var ordered = new System.Collections.Generic.List<string>();
                    using (var sql = index.Write())
                    {
                        sql.Read("SELECT dir FROM entry WHERE folder=1 ORDER BY depth,n", r=>ordered.Add(r.GetString(0)));
                    }
                    paths = ordered.ToArray();
                    Eq(index.SpotChanges(disk, default, () => 0).Length, 0);
                    Eq(db.Number(key), 384L, "首个完整分页");
                    db.Set(key, "26");
                    Eq(index.SpotChanges(disk, default, () => 0).Length, 0);
                    Eq(db.Number(key), 0L, "正好满 384 项的尾页");
                    using (var sql = index.Write())
                        sql.Exec("UPDATE entry SET changed=1 WHERE n IN (SELECT n FROM entry ORDER BY depth,n LIMIT -1 OFFSET 96)");
                    var shelf = db.NameCollection("抽查");
                    db.AddMembers(shelf, new[] { paths[1], paths[96] }.Select(p =>
                        new CatalogEntry { Volume=volume.Id, Path=p, Key=Ntfs.TryTag(p), Folder=true }));
                    int calls = 0;
                    Eq(index.SpotChanges(disk, default, () => ++calls <= 99 ? 849 : 850).Length, 3);
                    Eq(db.Number(key), 99L, "96 个优先目录和 3 个已查分页目录");
                    using var cts = new CancellationTokenSource();
                    calls = 0;
                    try
                    {
                        index.SpotChanges(disk, cts.Token, () => { if (++calls == 100) cts.Cancel(); return 0; });
                        throw new Exception("取消未生效");
                    }
                    catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
                    Eq(db.Number(key), 99L, "取消不能越过尚未交付的目录");
                    Eq(index.SpotChanges(disk, default, () => 850).Length, 0);
                    Eq(db.Number(key), 99L, "截止前未查一项");
                }
                for (int pass = 0; pass < 32; pass++)
                {
                    using var db = new Store(dbPath);
                    var index = new FileIndex(db);
                    var disk = db.ReadSnapshot().Drive(volume.Id);
                    var start = db.Number(key);
                    var result = index.SpotChanges(disk, default, () => 0);
                    Require(result.Contains(paths[96]));
                    var next = Math.Min(start + 11, paths.Length);
                    Require(paths.Skip((int)start).Take((int)(next-start)).All(result.Contains));
                    Eq(db.Number(key), next == paths.Length ? 0L : next);
                    if (next != paths.Length) continue;
                    Require(paths.Skip(96).All(index.Pending(volume.Id).Contains));
                    db.Set(key, "26");
                    using (var sql = index.Write()) sql.Exec("UPDATE entry SET changed=1 WHERE folder=1");
                    Eq(index.SpotChanges(disk, default, () => 0).Length, 12);
                    Eq(db.Number(key), 26L);
                    Require(index.SpotChanges(disk, default, () => 0).Contains(paths[26]));
                    Eq(db.Number(key), 27L, "优先目录占满预算后，下一次先查分页");
                    return;
                }
                throw new Exception("32 次重开未完成一轮");
            });
        }
    }
}
