using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace SpaceManager
{
    internal sealed partial class IndexSql:IDisposable
    {
        internal readonly SqliteConnection Db;
        private SqliteTransaction tx;
        internal SqliteTransaction Transaction => tx;
        internal bool UsedNameFallback {get;private set;}
        internal void EnableNameSearch(string key)
        {
            // 无查询列的旧库要逐行匹配。查询键在本次只读连接内固定，只传递变化的原名。
            // 仍使用相同的 Unicode 规则，不建立临时结果表，也不主动改写旧库。
            if(key!=null && !HasAlias)
            {
                CheckWrite(raw.sqlite3_create_function(Db.Handle,"legacy_contains",1,key,(context,state,args)=>
                {
                    try
                    {
                        var name=raw.sqlite3_value_text(args[0]).utf8_to_string();
                        raw.sqlite3_result_int(context,SearchText.Contains(name,(string)state)?1:0);
                    }
                    catch(Exception)
                    {
                        // 不能让托管异常越过 SQLite 回调边界，不能将失败计为未命中。
                        raw.sqlite3_result_error(context,"无法匹配原索引名称。");
                    }
                }));
                return;
            }
            Db.CreateFunction<string,string,bool>("name_contains",(name,key)=>
            {
                UsedNameFallback=true;
                return SearchText.Contains(name,key);
            },isDeterministic:true);
        }
        private readonly Dictionary<string,SqliteCommand> prepared=new Dictionary<string,SqliteCommand>();
        internal bool PendingLookups {get;private set;}
        // 仅供本机分段计时，按阶段打点，不记录文件名、路径和文件身份。
        internal Action<string> Phase {get;set;}
        private bool? hasAlias;
        internal bool HasAlias => hasAlias??=Long("SELECT 1 FROM pragma_table_info('entry') WHERE name='search_alias'")!=0;
        internal bool HasSearchIndex => HasAlias && Long("SELECT 1 FROM sqlite_schema WHERE type='index' AND name='by_search_size' AND tbl_name='entry'")!=0;
        internal IndexSql(string file,bool write,bool firstScan=false,bool existingOnly=false,bool searchReader=false)
            :this(file,write,firstScan,existingOnly,searchReader,null){}
        internal static IndexSql OpenSearch(string file,Action afterOpen)=>
            new IndexSql(file,false,false,false,true,afterOpen);
        private IndexSql(string file,bool write,bool firstScan,bool existingOnly,bool searchReader,Action afterOpen)
        {
            if(searchReader && (write || firstScan) || existingOnly && (!write || firstScan))throw new ArgumentException();
            bool existed=Ntfs.CheckDatabasePath(file);
            Db=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=file,Mode=!write?SqliteOpenMode.ReadOnly:
                    existed || existingOnly?SqliteOpenMode.ReadWrite:SqliteOpenMode.ReadWriteCreate,
                Pooling=false,DefaultTimeout=6
            }.ToString());
            try
            {
                Db.Open();
                afterOpen?.Invoke();
                Exec("PRAGMA trusted_schema=OFF; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=6000; PRAGMA cache_size=-32768; PRAGMA temp_store=FILE;");
                if(write)
                {
                    long version=Long("PRAGMA user_version");
                    if(version>1)throw new IOException("文件索引由更高版本创建，已保留原数据。");
                    // 切换 WAL 会改写数据库文件头。先核对来源，旧版索引可以没有 search_alias。
                    if(version<0 || version==0 && (existed || Long("SELECT count(*) FROM sqlite_schema WHERE name NOT LIKE 'sqlite_%'")!=0) ||
                        version==1 && !HasIndexSchema())
                        throw new IOException("同名文件不是可用的空间索引，已停止写入。请在设置中重建。");
                    if(existingOnly)
                    {
                        // 只打开现有库。所有结构和数据改动都由调用方在同一事务内提交。
                        if(version!=1 || !Info.CI.Equals(Text("PRAGMA journal_mode"),"wal"))
                            throw new IOException("当前索引不支持就地更新，已保留原数据。");
                        Exec("PRAGMA synchronous=FULL");
                        return;
                    }
                    Exec("PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; PRAGMA wal_autocheckpoint=2048; PRAGMA journal_size_limit=16777216;");
                    if(version==0)Initialize();
                    // 空库首次导入时在记录写完后顺序建索引。旧库不删除任何索引，普通写入也能补齐中断的首扫。
                    PendingLookups=firstScan && (version==0 || Long("SELECT EXISTS(SELECT 1 FROM head)")==0);
                    if(!PendingLookups)EnsureLookups();
                    Exec(FileIndex.PackageSchema);
                    Exec(FileIndex.LargeIndex);
                    Exec(FileIndex.CatalogSchema);
                    Exec(FileIndex.ReferenceSchema);
                    Exec(SpaceHistory.Init);
                }
                else
                {
                    Exec("PRAGMA query_only=ON;");
                    if(searchReader)TryReadMapping(file);
                    tx=Db.BeginTransaction(deferred:true);
                }
            }
            catch {Db.Dispose();throw;}
        }
        internal bool HasIndexSchema()=>Long(@"SELECT count(*) FROM sqlite_schema AS t
 WHERE t.type='table' AND t.name IN ('scan','head','entry','dirty','decision','roll')
 AND (SELECT group_concat(name,',' ORDER BY cid) FROM pragma_table_info(t.name) WHERE name<>'search_alias') =
 CASE t.name
 WHEN 'scan' THEN 'g,vol,root,full,checked,stamp,rev,doc'
 WHEN 'head' THEN 'vol,g'
 WHEN 'entry' THEN 'g,n,p,depth,name,k,folder,dir,bytes,logical,changed,links,flags,skip,marker,tag,bill'
 WHEN 'dirty' THEN 'vol,path,seq'
 WHEN 'decision' THEN 't,g,kind,owner,title,role,why,related,origin'
 WHEN 'roll' THEN 'g,n,t,bytes,logical,files' END")==6;
        // 仅大索引的独立只读搜索连接使用。通过 SQLite 读取 WAL 和主文件，仍在同一事务内核对版本、总数与页面。
        private void TryReadMapping(string file)
        {
            if(!Environment.Is64BitProcess)return;
            try
            {
                if(new FileInfo(file).Length<16L*1024*1024)return;
                var disk=new DriveInfo(Path.GetPathRoot(file));
                if(disk.DriveType==DriveType.Fixed && Info.CI.Equals(disk.DriveFormat,"NTFS"))
                    Long("PRAGMA mmap_size=536870912"); // 每个搜索连接至多映射 512 MiB，关闭连接即释放。
            }
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or SqliteException or ArgumentException)
            {
                // 可选的读取优化不可用时继续使用普通页面缓存。
            }
        }

        internal void EnsureLookups()
        {
            Exec("CREATE INDEX IF NOT EXISTS by_parent ON entry(g,p,n)");
            Exec("CREATE INDEX IF NOT EXISTS by_identity ON entry(g,k) WHERE k<>''");
            Exec(ProductArtwork.CreateIndex);
            Exec(LocalClassifier.CreatePlatformIndex);
            if(HasAlias)EnsureSearchIndex();
            PendingLookups=false;
        }
        internal void EnsureSearchIndex()=>Exec(@"CREATE INDEX IF NOT EXISTS by_search_size
 ON entry(g,bytes DESC,n,name,search_alias) WHERE n>1 AND skip IS NULL AND k<>'' AND folder=0");

        // 读旧库和零散通知不会发起迁移。完整扫描时只加可空列，旧代和旧程序的写入仍可读。
        internal void PrepareSearchIndex(bool deferLookup=false)
        {
            if(HasAlias)return;
            Exec("ALTER TABLE entry ADD COLUMN search_alias TEXT");
            hasAlias=true;
            if(!PendingLookups && !deferLookup)EnsureSearchIndex();
        }
        private void Initialize()
        {
            if(Long("SELECT count(*) FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'")!=0)
                throw new IOException("同名文件不是空间索引，已停止写入。");
            Begin();
            Exec(@"
CREATE TABLE scan(g INTEGER PRIMARY KEY AUTOINCREMENT,vol TEXT NOT NULL,root TEXT NOT NULL,full INTEGER NOT NULL,
 checked INTEGER DEFAULT 0,stamp TEXT,rev INTEGER DEFAULT 0,doc TEXT);
CREATE TABLE head(vol TEXT PRIMARY KEY,g INTEGER NOT NULL UNIQUE REFERENCES scan(g));
CREATE TABLE dirty(vol TEXT NOT NULL,path TEXT NOT NULL,seq INTEGER NOT NULL,PRIMARY KEY(vol,path)) WITHOUT ROWID;
-- 同一实体可有多个路径。tag 记录路径提供的证据，bill 仅在实际主记账行非零。
-- 文件路径由父目录和名称拼接，避免保存百万次冗长的父路径。
CREATE TABLE entry(g INTEGER NOT NULL,n INTEGER NOT NULL,p INTEGER NOT NULL,depth INTEGER NOT NULL,
 name TEXT NOT NULL,k TEXT NOT NULL,folder INTEGER NOT NULL,dir TEXT,bytes INTEGER,logical INTEGER,
 changed INTEGER,links INTEGER,flags INTEGER,skip TEXT,marker TEXT,tag INTEGER NOT NULL DEFAULT 0,bill INTEGER NOT NULL DEFAULT 0,search_alias TEXT,
 PRIMARY KEY(g,n)) WITHOUT ROWID;
CREATE INDEX skipped ON entry(g,skip) WHERE skip IS NOT NULL;
CREATE INDEX markers ON entry(g,marker) WHERE marker IS NOT NULL;
CREATE INDEX by_directory ON entry(g,dir COLLATE NOCASE) WHERE folder=1;
CREATE INDEX by_level ON entry(g,depth) WHERE folder=1;
CREATE TABLE decision(t INTEGER PRIMARY KEY,g INTEGER NOT NULL,kind TEXT NOT NULL,owner TEXT NOT NULL,title TEXT NOT NULL,
 role TEXT NOT NULL,why TEXT NOT NULL,related TEXT NOT NULL,origin TEXT NOT NULL);
CREATE INDEX by_owner ON decision(g,owner);
CREATE TABLE roll(g INTEGER NOT NULL,n INTEGER NOT NULL,t INTEGER NOT NULL,bytes INTEGER NOT NULL,logical INTEGER NOT NULL,
 files INTEGER NOT NULL, PRIMARY KEY(g,n,t)) WITHOUT ROWID;
CREATE TABLE ai_cache(digest TEXT PRIMARY KEY,doc TEXT NOT NULL,expires INTEGER NOT NULL);
PRAGMA user_version=1;");
            Commit();
        }
        private SqliteCommand Prepare(string sql,object[] values)
        {
            if(!prepared.TryGetValue(sql,out var cmd))
            {
                cmd=Db.CreateCommand();cmd.CommandText=sql;
                for(int i=0;i<values.Length;i++)cmd.Parameters.AddWithValue("$"+i,values[i]??DBNull.Value);
                prepared.Add(sql,cmd);
            }
            else for(int i=0;i<values.Length;i++)cmd.Parameters[i].Value=values[i]??DBNull.Value;
            cmd.Transaction=tx;
            return cmd;
        }
        private CancellationToken cancellation;
        internal CancellationTokenRegistration CancelOn(CancellationToken token)
        {
            cancellation=token;
            var handle=Db.Handle;
            return token.Register(()=>SQLitePCL.raw.sqlite3_interrupt(handle));
        }
        internal int Exec(string sql,params object[] args)
        {
            cancellation.ThrowIfCancellationRequested();
            try{return Prepare(sql,args).ExecuteNonQuery();}
            catch(SqliteException) when(cancellation.IsCancellationRequested){throw new OperationCanceledException(cancellation);}
        }
        internal object Scalar(string sql,params object[] args)
        {
            cancellation.ThrowIfCancellationRequested();
            try{return Prepare(sql,args).ExecuteScalar();}
            catch(SqliteException) when(cancellation.IsCancellationRequested){throw new OperationCanceledException(cancellation);}
        }
        internal long Long(string sql,params object[] args)
        {
            var value=Scalar(sql,args);
            return value==null || value is DBNull ? 0L : Convert.ToInt64(value);
        }
        internal string Text(string sql,params object[] args)=>Scalar(sql,args) as string??"";
        internal void Read(string sql,Action<SqliteDataReader> accept,params object[] args)
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                using var rows=Prepare(sql,args).ExecuteReader();
                while(rows.Read()){cancellation.ThrowIfCancellationRequested();accept(rows);}
            }
            catch(SqliteException) when(cancellation.IsCancellationRequested){throw new OperationCanceledException(cancellation);}
        }
        internal void Begin()
        {
            if(tx!=null)throw new InvalidOperationException("重复的索引事务");
            if(!cancellation.CanBeCanceled){tx=Db.BeginTransaction();return;}

            // sqlite3_interrupt 不能及时唤醒锁等待。先用零行写入取得写锁，只有取得后才执行本批工作。
            // 直接检查原生返回码，避免驱动在内部一直重试到命令超时。未取得锁的事务整体丢弃。
            var elapsed=System.Diagnostics.Stopwatch.StartNew();
            CheckWrite(raw.sqlite3_busy_timeout(Db.Handle,40));
            try
            {
                while(true)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var attempt=Db.BeginTransaction(deferred:true);
                    try
                    {
                        int rc=raw.sqlite3_exec(Db.Handle,"DELETE FROM dirty WHERE 0");
                        if(rc==raw.SQLITE_OK){tx=attempt;return;}
                        if((rc&255)!=raw.SQLITE_BUSY || elapsed.ElapsedMilliseconds>=6000)CheckWrite(rc);
                    }
                    finally{if(tx==null)attempt.Dispose();}
                }
            }
            finally{raw.sqlite3_busy_timeout(Db.Handle,6000);}
        }
        internal void Commit()
        {
            tx.Commit();tx.Dispose();tx=null;
        }
        internal void Checkpoint()=>Exec("PRAGMA wal_checkpoint(PASSIVE)");
        public void Dispose()
        {
            insertEntry?.Dispose();assignEntry?.Dispose();insertDecision?.Dispose();touchEntry?.Dispose();readRoll?.Dispose();
            foreach(var cmd in prepared.Values)cmd.Dispose();
            tx?.Dispose();Db.Dispose();
            Phase?.Invoke("writer-closed");
        }
    }

    internal sealed partial class FileIndex
    {
        private readonly Store store;
        internal string FileName {get; private set;}
        private readonly object writer=new object();
        // 允许扫描失败后在同一线程补记目录，但排队任务的取消不必等待前一个任务结束。
        private readonly struct WriterLease : IDisposable
        {
            private readonly object gate;
            internal WriterLease(object gate,CancellationToken token)
            {
                this.gate=gate;
                if(!token.CanBeCanceled)Monitor.Enter(gate);
                else while(!Monitor.TryEnter(gate,40))token.ThrowIfCancellationRequested();
            }
            public void Dispose()=>Monitor.Exit(gate);
        }
        internal Action<string> Phase {get;set;}
        internal FileIndex(Store store)
        {
            this.store=store;
            string selected=store.Get("indexFile");
            FileName=Path.Combine(store.DirectoryPath,System.Text.RegularExpressions.Regex.IsMatch(selected,@"^index-[0-9a-f]{32}\.db$")?selected:"index.db");
        }
        internal bool RecoverIfDamaged()
        {
            lock(writer)
            {
                if(!Exists)return false;
                try
                {
                    using var check=Read();
                    if(check.Long("PRAGMA user_version")==1 && check.HasIndexSchema() && check.Text("PRAGMA quick_check")=="ok")return false;
                }
                catch(SqliteException ex) when(ex.SqliteErrorCode==11 || ex.SqliteErrorCode==26){}
                // 不覆盖、删除或移动原文件。损坏时另建一个本程序使用的新索引。
                string name="index-"+Guid.NewGuid().ToString("N")+".db";
                string path=Path.Combine(store.DirectoryPath,name);
                using(var fresh=new IndexSql(path,true))fresh.Checkpoint();
                store.Set("indexFile",name);FileName=path;
                return true;
            }
        }
        internal IndexSql Read()=>new IndexSql(FileName,false);
        internal IndexSql Write()=>new IndexSql(FileName,true);
        internal IndexSql ScanWriter(bool firstScan)=>new IndexSql(FileName,true,firstScan){Phase=Phase};
        internal bool Exists=>File.Exists(FileName);
        internal static long Head(IndexSql sql,string vol)=>sql.Long("SELECT g FROM head WHERE vol=$0",vol);
        internal void MarkDirty(string vol,IEnumerable<string> paths,long seq,CancellationToken token=default)=>
            MarkDirty(new Dictionary<string,string[]>{{vol,paths.ToArray()}},seq,token);
        internal void MarkDirty(Dictionary<string,string[]> pending,long seq,CancellationToken token=default)
        {
            using(new WriterLease(writer,token))
            {
                token.ThrowIfCancellationRequested();
                // 只保存待核对目录，不在退出时重建大型搜索索引。
                using var db=Exists?new IndexSql(FileName,true,existingOnly:true):Write();
                using var stop=db.CancelOn(token);
                db.Begin();
                foreach(var pair in pending)
                foreach(var p in pair.Value.Select(Ntfs.Normalize).Where(Ntfs.IsDrivePath).Distinct(Info.CI))
                    db.Exec("INSERT OR REPLACE INTO dirty(vol,path,seq) VALUES($0,$1,$2)",pair.Key,p,seq);
                db.Commit();
            }
        }
        internal string[] Pending(string id)
        {
            if(!Exists)return Array.Empty<string>();
            using var db=Read();
            var set=new List<string>();db.Read("SELECT path FROM dirty WHERE vol=$0",r=>set.Add(r.GetString(0)),id);
            return set.ToArray();
        }
        private static void DropOld(IndexSql sql,string vol,CancellationToken cancel)
        {
            var ids=new List<long>();
            sql.Read("SELECT g FROM scan WHERE vol=$0 AND g NOT IN (SELECT g FROM head)",r=>ids.Add(r.GetInt64(0)),vol);
            foreach(var g in ids)
            {
                foreach(string t in new[]{"entry","roll"})
                {
                    long step=0;
                    while(true)
                    {
                        cancel.ThrowIfCancellationRequested();
                        var limit=sql.Long("SELECT max(n) FROM (SELECT n FROM "+t+" WHERE g=$0 AND n>$1 ORDER BY n LIMIT 12000)",g,step);
                        if(limit==0)break;
                        sql.Begin();
                        sql.Exec("DELETE FROM "+t+" WHERE g=$0 AND n<=$1",g,limit);
                        sql.Commit();
                        step=limit;
                    }
                }
                sql.Begin();
                sql.Exec("DELETE FROM package_root WHERE g=$0;DELETE FROM decision WHERE g=$0;DELETE FROM scan WHERE g=$0;",g);
                sql.Commit();
            }
        }
        internal static string[] Issues(IndexSql sql,long generation)
        {
            var rows=new List<string>();
            sql.Read("SELECT skip,count(*) FROM entry WHERE g=$0 AND skip IS NOT NULL GROUP BY skip ORDER BY count(*) DESC LIMIT 24",
                r=>rows.Add(r.GetString(0)+"  ·  "+r.GetInt64(1).ToString("N0")+" 项"),generation);
            return rows.ToArray();
        }
    }
}
