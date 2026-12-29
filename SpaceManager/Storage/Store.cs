using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace SpaceManager
{
    internal sealed class FileLabel
    {
        public string Entity
        {
            get; set;
        }
        public string Path
        {
            get; set;
        }
        public string Tag
        {
            get; set;
        }
        public string Name => System.IO.Path.GetFileName(Path);
    }
    /// <summary>单用户本地数据库。每次写入均在同一连接串行化，跨表更改放入事务。</summary>
    internal sealed partial class Store : IDisposable
    {
        private static readonly Lazy<bool> Native = new Lazy<bool>(() =>
        {
            SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_e_sqlite3());
            SQLitePCL.raw.FreezeProvider();
            return true;
        }, LazyThreadSafetyMode.ExecutionAndPublication);
        private readonly object gate = new object();
        private readonly SqliteConnection db;
        private bool disposed;
        private bool fallbackSnapshot;
        public string DirectoryPath
        {
            get;
        }
        public string SQLiteVersion
        {
            get;
        }
        public Store(string directory)
        {
            _ = Native.Value;
            DirectoryPath = Path.GetFullPath(directory);
            Directory.CreateDirectory(DirectoryPath);
            var mainFile=Path.Combine(DirectoryPath,"space.db");
            bool existed=Ntfs.CheckDatabasePath(mainFile);
            var con = new SqliteConnectionStringBuilder
            {
                DataSource = mainFile,
                Mode = existed ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadWriteCreate,
                Pooling = false,
                DefaultTimeout = 5
            };
            db = new SqliteConnection(con.ToString());
            try
            {
                db.Open();
                SQLiteVersion = (string)Scalar("SELECT sqlite_version()");
                var version=Convert.ToInt64(Scalar("PRAGMA user_version"), System.Globalization.CultureInfo.InvariantCulture);
                Execute("PRAGMA busy_timeout=5000; PRAGMA trusted_schema=OFF; PRAGMA foreign_keys=ON;");
                if (version > 4)
                    throw new NewerProfileException();
                if(version<0 || version==0 && (existed || Convert.ToInt64(Scalar("SELECT count(*) FROM sqlite_master WHERE name NOT LIKE 'sqlite_%'"))>0))
                    throw new InvalidDataException("同名数据文件缺少有效版本标识，未写入。请先核对数据目录。");
                if(version!=0)ValidateProfile(version);
                if(version is 1 or 2 or 3)
                {
                    // 不重写旧快照。只有可独立打开的迁移备份完成后才能更新版本。
                    string prior=Path.Combine(DirectoryPath,"before-v4-"+DateTime.UtcNow.ToString("yyyyMMddHHmmssfff")+"-"+Guid.NewGuid().ToString("N").Substring(0,6)+".db");
                    new VerifiedBackup(default,null,beforeUpgrade:true).Save(DirectoryPath,prior);
                    UpgradeSource=prior;
                }
                Execute("PRAGMA busy_timeout=5000; PRAGMA trusted_schema=OFF; PRAGMA foreign_keys=ON; PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; PRAGMA secure_delete=ON;");
                // 当前格式重开时只核对已有结构。缺表仍由同一事务补齐，不为相同版本重复写文件头。
                Transaction(tx => Execute(@"
CREATE TABLE IF NOT EXISTS meta (k TEXT NOT NULL PRIMARY KEY, v TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS preferences (app TEXT PRIMARY KEY, doc TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS filetags (entity TEXT PRIMARY KEY, path TEXT NOT NULL, tag TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS jobs (id TEXT PRIMARY KEY, stamp INTEGER NOT NULL, state TEXT NOT NULL, doc TEXT NOT NULL);
CREATE INDEX IF NOT EXISTS jobs_by_stamp ON jobs(stamp DESC);
CREATE TABLE IF NOT EXISTS jobparts (job TEXT NOT NULL REFERENCES jobs(id) ON DELETE CASCADE, source TEXT NOT NULL, doc TEXT NOT NULL, PRIMARY KEY(job,source));
CREATE TABLE IF NOT EXISTS counts (app TEXT NOT NULL, day TEXT NOT NULL, zone TEXT NOT NULL, millis INTEGER NOT NULL, launches INTEGER NOT NULL, lastUtc INTEGER NOT NULL, PRIMARY KEY(app,day,zone));
CREATE INDEX IF NOT EXISTS counts_by_day ON counts(day,app);
CREATE TABLE IF NOT EXISTS cover (day TEXT NOT NULL, zone TEXT NOT NULL, recorded INTEGER NOT NULL, inactive INTEGER NOT NULL, missing INTEGER NOT NULL, excluded INTEGER NOT NULL, unknown INTEGER NOT NULL, startMissing INTEGER NOT NULL, PRIMARY KEY(day,zone));
CREATE TABLE IF NOT EXISTS gaps (stamp INTEGER PRIMARY KEY, untilUtc INTEGER NOT NULL, reason TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS review_log (seq INTEGER PRIMARY KEY AUTOINCREMENT,vol TEXT NOT NULL,entity TEXT NOT NULL,doc TEXT NOT NULL);
CREATE INDEX IF NOT EXISTS review_identity ON review_log(vol,entity,seq);
"+CollectionsSchema+RelationSchema+(version==4?"":"PRAGMA user_version=4;"),tx),deferred:version==4);
            }
            catch { db.Dispose(); throw; }
        }

        // user_version 也可能来自其他应用。先只读核对主表，再生成迁移副本或启用 WAL。
        private void ValidateProfile(long version)
        {
            var fields=new Dictionary<string,string>{
                {"meta","k,v"},{"preferences","app,doc"},{"filetags","entity,path,tag"},
                {"jobs","id,stamp,state,doc"}
            };
            if(version>=3)fields.Add("review_log","seq,vol,entity,doc");
            if(version>=4)
            {
                fields.Add("collections","id,name,folded,created,modified");
                fields.Add("members","shelf,vol,entity,path,folder,kind,added");
                fields.Add("link_choices","a,b,doc");
            }
            Query(@"SELECT t.name,group_concat(c.name,',' ORDER BY c.cid)
                FROM sqlite_schema AS t JOIN pragma_table_info(t.name) AS c
                WHERE t.type='table' AND t.name IN ('meta','preferences','filetags','jobs','review_log','collections','members','link_choices')
                GROUP BY t.name",row=>{
                    string table=row.GetString(0);
                    if(fields.TryGetValue(table,out string expected) && row.GetString(1)==expected)fields.Remove(table);
                });
            if(fields.Count!=0)throw new InvalidDataException("缺少对应版本的资料表，未写入。请使用相符的独立副本。");
        }

        private SqliteCommand Command(string sql, SqliteTransaction tx, params object[] args)
        {
            if (disposed)
                throw new ObjectDisposedException("数据文件");
            var cmd = db.CreateCommand();
            cmd.CommandText = sql;
            cmd.Transaction = tx;
            for (int i = 0; i < args.Length; i++)
                cmd.Parameters.AddWithValue("$" + i, args[i] ?? DBNull.Value);
            return cmd;
        }
        private int Execute(string sql, SqliteTransaction tx = null, params object[] args)
        {
            lock (gate)
            {
                using var cmd = Command(sql, tx, args);
                return cmd.ExecuteNonQuery();
            }
        }
        private object Scalar(string sql, params object[] args)
        {
            lock (gate)
            {
                using var cmd = Command(sql, null, args);
                return cmd.ExecuteScalar();
            }
        }
        private void Query(string sql, Action<SqliteDataReader> read, params object[] args)
        {
            lock (gate)
            {
                using var cmd = Command(sql, null, args);
                using var rows = cmd.ExecuteReader();
                while (rows.Read())
                    read(rows);
            }
        }
        private void Transaction(Action<SqliteTransaction> action,bool deferred=false)
        {
            lock (gate)
            {
                using var tx = db.BeginTransaction(deferred);
                action(tx);
                tx.Commit();
            }
        }
        private void Put(string key, string value, SqliteTransaction tx)
        {
            Execute("INSERT OR REPLACE INTO meta(k,v) VALUES ($0,$1)", tx, key, value ?? "");
        }
        // 按钮绘制及关闭路径不等待数据库的写锁。仅缓存本实例的高频选项，成功写入后同步更新。
        private bool? motionDisabled;
        private bool? trayOnClose;
        private bool? lowSpaceHint;
        internal bool LowSpaceHint=>lowSpaceHint??=Flag("lowSpaceHint");
        internal bool TrayOnClose=>trayOnClose??=Flag("historyTrayOnClose");
        internal bool MotionDisabled=>motionDisabled??=Flag("disableMotion");
        public void Set(string key, string value)
        {
            Put(key,value,null);
            if(key=="disableMotion")motionDisabled=value=="1";
            if(key=="historyTrayOnClose")trayOnClose=value=="1";
            if(key=="lowSpaceHint")lowSpaceHint=value=="1";
        }
        public string Get(string key, string fallback = "") => (Scalar("SELECT v FROM meta WHERE k=$0", key) as string) ?? fallback;
        public bool Flag(string key, bool fallback = false) => Get(key, fallback ? "1" : "0") == "1";
        public void Toggle(string key, bool value) => Set(key, value ? "1" : "0");
        internal void SaveBrowsePosition(string selected,string volume,string folder)
        {
            if(folder==null){if(selected!=null)Set("activeVolume",selected);return;}
            Transaction(tx=>
            {
                if(selected!=null)Put("activeVolume",selected,tx);
                Put("lastFolderVolume",volume,tx);
                Put("lastFolder",folder,tx);
            });
        }
        public long Number(string key, long fallback = 0) => long.TryParse(Get(key), out var v) ? v : fallback;

        // 主库、发布副本和单卷恢复记录都会进入相同的界面。所有会转换为日期的读数都要先核对。
        internal static bool ValidVolume(Volume v)
        {
            long max=DateTime.MaxValue.Ticks;
            return v!=null && !string.IsNullOrEmpty(v.Id) && Ntfs.IsDrivePath(v.Root) &&
                v.SweepTime<=max && v.HistoricalStamp<=max && v.LastSeen<=max &&
                v.LastFull<=max && v.LastIncremental<=max &&
                (v.Footprint==null || v.Footprint.At<=max) && (v.Changes==null || v.Changes.ComparedAt<=max) &&
                v.Breakdown!=null && !v.Breakdown.Any(part=>part==null);
        }
        internal static Snapshot DecodeSnapshot(string doc)
        {
            var snap = SnapshotJson.Read(doc);
            if (snap == null || snap.Apps == null || snap.Volumes == null || snap.Warnings == null ||
               snap.Saved==0 && snap.Volumes.Count==0 && snap.Apps.Count==0 &&
                   !Info.Read<Dictionary<string,object>>(doc).ContainsKey("Volumes") ||
               snap.Saved<0 || snap.Saved>DateTime.MaxValue.Ticks || snap.Warnings.Any(w=>w==null) ||
               snap.Apps.Any(a => a == null || string.IsNullOrEmpty(a.Id) || string.IsNullOrEmpty(a.Name) || a.Roots == null || a.Keys==null ||
                  a.Discovered>DateTime.MaxValue.Ticks ||
                  a.Roots.Any(r => r == null || !Ntfs.IsDrivePath(r.Path) || r.Bytes < 0 || r.Scanned>DateTime.MaxValue.Ticks)) ||
               snap.Apps.GroupBy(a => a.Id, Info.CI).Any(g => g.Count() > 1) ||
               snap.Volumes.Any(v => !ValidVolume(v)) ||
               snap.Volumes.GroupBy(v=>v.Id,Info.CI).Any(g=>g.Count()>1))
                throw new InvalidDataException("扫描快照缺失必要信息。");
            return snap;
        }
        public Snapshot ReadSnapshot()
        {
            lock (gate)
            {
                // 只有两条记录都不存在才是初次启动。空值、缺行或非文本都不能挤掉可恢复的上一份。
                object raw=Scalar("SELECT v FROM meta WHERE k='snapshot'");
                try
                {
                    if(raw==null && Scalar("SELECT 1 FROM meta WHERE k='previousSnapshot'")==null)
                        return new Snapshot();
                    if(raw is not string doc || string.IsNullOrWhiteSpace(doc))
                        throw new InvalidDataException("本机快照内容缺失。");
                    return DecodeSnapshot(doc);
                }
                catch (Exception error) when (Discovery.Recoverable(error) || error is InvalidCastException)
                {
                    fallbackSnapshot = true;
                    string previous = Get("previousSnapshot");
                    if (previous == "")
                        throw new InvalidDataException("本机快照格式异常。数据库仍保留，请先备份后进行修复。", error);
                    var restored = DecodeSnapshot(previous);
                    restored.Warnings.Insert(0, "本次快照不可读，已恢复上一份完整结果。建议重新扫描。");
                    return restored;
                }
            }
        }
        public void SaveSnapshot(Snapshot now, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            SaveSnapshotJson(SnapshotJson.Write(now),token);
        }
        internal void SaveSnapshotJson(string json,CancellationToken token=default)
        {
            token.ThrowIfCancellationRequested();
            lock (gate)
            {
                Transaction(tx =>
                {
                    token.ThrowIfCancellationRequested();
                    if (!fallbackSnapshot)
                        Execute("INSERT OR REPLACE INTO meta(k,v) SELECT 'previousSnapshot',v FROM meta WHERE k='snapshot'", tx);
                    Put("snapshot", json, tx);
                    token.ThrowIfCancellationRequested();
                });
                fallbackSnapshot = false;
            }
        }
        private HashSet<string> damagedPreferences;
        private bool unknownPreferenceOwner;
        internal bool HasUnknownPreferenceOwner
        {
            get{lock(gate)return unknownPreferenceOwner;}
        }
        private static bool ValidPreferenceId(string id)=>!string.IsNullOrWhiteSpace(id) && id.IndexOf('\0')<0;
        internal bool PreferenceDamaged(string id)
        {
            lock(gate)
            {
                if(damagedPreferences==null)Preferences();
                return damagedPreferences.Contains(id);
            }
        }
        internal bool HasDamagedPreferences
        {
            get{lock(gate)return unknownPreferenceOwner || damagedPreferences?.Count>0;}
        }
        private static Preference ReadPreference(string id,string doc)
        {
            if(string.IsNullOrEmpty(doc))return null;
            try
            {
                var p=Info.Read<Preference>(doc);
                return p!=null && p.Id==id && p.Folders!=null && p.Folders.All(Ntfs.IsDrivePath) &&
                    p.Anchors?.Any(a=>a==null)!=true ? p:null;
            }
            catch(Exception e)when(Discovery.Recoverable(e) || e is InvalidCastException){return null;}
        }
        public Dictionary<string, Preference> Preferences()
        {
            lock(gate)
            {
                var values=new Dictionary<string,Preference>(Info.CI);
                var damaged=new HashSet<string>(Info.CI);
                bool unknown=false;
                Query("SELECT app,doc FROM preferences", r =>
                {
                    // 旧表允许 NULL 和二进制主键。强转文本或借用正文编号都可能误认另一款应用。
                    string id=r.GetValue(0) as string;
                    if(!ValidPreferenceId(id)){unknown=true;return;}
                    var p=values.ContainsKey(id)?null:ReadPreference(id,r.GetValue(1) as string);
                    if(p==null)
                    {
                        // 身份或内容无法核实，不借用其他应用的目录，也不自动打开使用历史。
                        damaged.Add(id);
                        p=new Preference{Id=id,Excluded=true};
                    }
                    values[id]=p;
                });
                damagedPreferences=damaged;
                unknownPreferenceOwner=unknown;
                return values;
            }
        }
        public void SavePreference(Preference p)
        {
            if (!ValidPreferenceId(p.Id))
                throw new ArgumentException("未识别应用");
            if(PreferenceDamaged(p.Id))throw new InvalidDataException("这条应用偏好异常，已保留原记录。请先核对备份。");
            p.BindAdded();
            p.Tags = string.Join("，", p.TagList);
            Execute("INSERT OR REPLACE INTO preferences(app,doc) VALUES($0,$1)", null, p.Id, Info.Json(p));
        }
        public void RemovePreference(string id)
        {
            if(!ValidPreferenceId(id))throw new ArgumentException("未识别应用");
            if(PreferenceDamaged(id))throw new InvalidDataException("这条应用偏好异常，已保留原记录。请先核对备份。");
            Execute("DELETE FROM preferences WHERE app=$0",null,id);
        }
        // 文件页只按身份查找，不需要标签管理页的 SQL 排序。发布后只读，目录枚举在锁外进行。
        private volatile IReadOnlyDictionary<string,(string Path,string Tag)> folderTags;
        internal IReadOnlyDictionary<string,(string Path,string Tag)> FolderTags()
        {
            lock(gate)
            {
                if(disposed)throw new ObjectDisposedException("数据文件");
                if(folderTags!=null)return folderTags;
                var entries=new Dictionary<string,(string Path,string Tag)>(Info.CI);
                Query("SELECT entity,path,tag FROM filetags",r=>entries.Add(r.GetString(0),(r.GetString(1),r.GetString(2))));
                return folderTags=entries;
            }
        }
        internal bool TagsCurrent(IReadOnlyDictionary<string,(string Path,string Tag)> snapshot)=>
            snapshot!=null && ReferenceEquals(snapshot,folderTags);

        public void Tag(string entity, string path, string text)
        {
            if (string.IsNullOrEmpty(entity))
                throw new InvalidDataException("无法确认文件身份，未保存标签。");
            if (string.IsNullOrWhiteSpace(text))
                Execute("DELETE FROM filetags WHERE entity=$0", null, entity);
            else
                Execute("INSERT OR REPLACE INTO filetags(entity,path,tag) VALUES ($0,$1,$2)", null, entity, path, Info.Clean(text, 180));
            folderTags=null;
        }
        public Dictionary<string, string> FileTags()
        {
            var dict = new Dictionary<string, string>(Info.CI);
            Query("SELECT entity,tag FROM filetags", r => dict[r.GetString(0)] = r.GetString(1));
            return dict;
        }
        public List<FileLabel> TaggedFiles()
        {
            var list = new List<FileLabel>();
            Query("SELECT entity,path,tag FROM filetags ORDER BY tag COLLATE NOCASE,path COLLATE NOCASE",
                r => list.Add(new FileLabel { Entity = r.GetString(0), Path = r.GetString(1), Tag = r.GetString(2) }));
            return list;
        }
        public void ObserveTagLocations(IList<FileLabel> moved)
        {
            if (moved.Count == 0)
                return;
            Transaction(tx =>
            {
                foreach (var item in moved)
                    Execute("UPDATE filetags SET path=$0 WHERE entity=$1", tx, item.Path, item.Entity);
            });
            folderTags=null;
        }
        public void TransferTags(IEnumerable<(string From, string To, string Path, bool RemoveOriginal)> moves)
        {
            var tagged = FileTags();
            if (tagged.Count == 0)
                return;
            Transaction(tx =>
            {
                foreach (var t in moves)
                {
                    if (string.IsNullOrEmpty(t.From) || !tagged.ContainsKey(t.From) || string.IsNullOrEmpty(t.To) || Info.CI.Equals(t.To, t.From))
                        continue;
                    Execute("INSERT OR REPLACE INTO filetags(entity,path,tag) SELECT $0,$1,tag FROM filetags WHERE entity=$2", tx, t.To, t.Path, t.From);
                    if (t.RemoveOriginal)
                        Execute("DELETE FROM filetags WHERE entity=$0", tx, t.From);
                }
            });
            folderTags=null;
        }
        public string Integrity() => Convert.ToString(Scalar("PRAGMA quick_check"), System.Globalization.CultureInfo.InvariantCulture);
        internal string UpgradeSource {get;private set;}="";
        public void BackupTo(string file)=>BackupTo(file,default,null);
        internal void BackupTo(string file,CancellationToken token,IProgress<ProgressInfo> progress)
        {
            lock(gate)
                if(disposed)throw new ObjectDisposedException("本机数据库");
            new VerifiedBackup(token,progress).Save(DirectoryPath,file);
        }
        public void FinishMapping(PlanItem item, string targetVolume)
        {
            // 只对本次清单内确切移动的关联根改写归属。单个文件不会自动认领整个目标父目录。
            if (!item.Submitted || item.Restored || item.Returning || !item.Included) return;
            if (!item.Recycled && !item.Relocated)
            {
                TransferTags(item.Files.Select(f => (f.Key, f.NewKey, f.Original(item.Target), false)));
                return;
            }
            RebindOrganizedItems(item, targetVolume);
        }
        private void RebindFolders(PlanItem item, string targetVolume, Dictionary<string, Preference> prefs, SqliteTransaction tx)
        {
            if (prefs == null) return;
            var mapping = item.Files.Where(f => f.Folder).ToDictionary(f => f.Original(item.Source), f => f, Info.CI);
            foreach (var p in prefs.Values)
            {
                bool changed = false;
                for (int i = 0; i < p.Folders.Count; i++)
                {
                    var anchor = p.Anchors.FirstOrDefault(a => Ntfs.Same(a.Path, p.Folders[i]));
                    if (!mapping.TryGetValue(p.Folders[i], out var file))
                        file = anchor == null ? null : mapping.Values.FirstOrDefault(f => f.Key == anchor.Entity);
                    if (file == null || anchor != null && (anchor.Entity != file.Key || !string.IsNullOrEmpty(anchor.Volume) && anchor.Volume != item.SourceVolume))
                        continue;
                    string dest = file.Original(item.Target);
                    if (anchor != null)
                        p.Anchors.Remove(anchor);
                    p.Anchors.Add(new FolderAnchor { Path = dest, Entity = file.NewKey, Volume = targetVolume });
                    p.Folders[i] = dest;
                    changed = true;
                }
                if (changed)
                    Execute("INSERT OR REPLACE INTO preferences(app,doc) VALUES($0,$1)", tx, p.Id, Info.Json(p));
            }
        }
        public void Dispose()
        {
            lock (gate)
            {
                if (disposed)
                    return;
                try
                {
                    // 旧读快照可能仍在结束。只回写当前可安全合并的页，其余已提交内容保留在 WAL。
                    Execute("PRAGMA wal_checkpoint(PASSIVE)");
                }
                catch (SqliteException) { }
                disposed = true;
                db.Dispose();
            }
        }
    }
}
