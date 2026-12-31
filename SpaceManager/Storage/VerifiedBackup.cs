using System;
using System.IO;
using System.ComponentModel;
using System.Threading;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace SpaceManager
{
    internal sealed class BackupStageException : IOException
    {
        internal BackupStageException(string path,Exception prior,Exception cleanup)
            :base((prior is OperationCanceledException?"操作已取消。":"")+"未生成本次备份。无法核实或移除本机暂存，请在数据目录核对 "+
                Path.GetFileName(path)+"。",prior==null?cleanup:new AggregateException(prior,cleanup)){}
    }

    // 导出与升级前恢复点共用复制、校验、同目录提交。未移除设置的副本只在主库目录临时存在。
    internal sealed class VerifiedBackup
    {
        private readonly CancellationToken token;
        private readonly IProgress<ProgressInfo> progress;
        private readonly bool beforeUpgrade;
        private int percent=-1;
        internal VerifiedBackup(CancellationToken token,IProgress<ProgressInfo> progress,bool beforeUpgrade=false)
        {
            this.token=token;
            this.progress=progress;
            this.beforeUpgrade=beforeUpgrade;
        }

        private void Report(string stage,double ratio)
        {
            token.ThrowIfCancellationRequested();
            int next=(int)(ratio*100);
            if(progress==null || percent==next)return;
            percent=next;
            progress.Report(new ProgressInfo{Stage=stage,Progress=ratio,Detail="完成核验后保存，不覆盖已有文件"});
            token.ThrowIfCancellationRequested();
        }

        internal static void CheckSpace(long bytes,long local,long destination,bool same)
        {
            if(bytes<=0 || local<bytes || destination<bytes || same && local-bytes<bytes)
                throw new IOException("空间不足，备份需要本机暂存和目标副本。原数据库与已有备份不变。");
        }

        private static SqliteConnection Connect(string file,bool readOnly)
        {
            var db=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=file,Mode=readOnly?SqliteOpenMode.ReadOnly:SqliteOpenMode.ReadWrite,Pooling=false,DefaultTimeout=2
            }.ToString());
            try
            {
                db.Open();
                using var cmd=db.CreateCommand();
                cmd.CommandText="PRAGMA trusted_schema=OFF; PRAGMA busy_timeout=500;";
                cmd.ExecuteNonQuery();
                return db;
            }
            catch{db.Dispose();throw;}
        }

        internal void Save(string profile,string file)
        {
            token.ThrowIfCancellationRequested();
            string dest=FilePolicy.CleanInput(file);
            if(!dest.EndsWith(".db",StringComparison.OrdinalIgnoreCase) || !FilePolicy.OrdinaryName(Path.GetFileName(dest)))
                throw new IOException("请选择有效的 .db 文件名。");
            string folder=Path.GetDirectoryName(dest);
            using var parent=Ntfs.HoldBackupDirectory(folder);
            Ntfs.CheckNewBackup(dest);
            var disk=Ntfs.VolumeAt(folder);
            if(!disk.CanChange)throw new IOException("请将备份存入本机 NTFS 固定卷。");
            string main=Path.Combine(profile,"space.db");
            if(!Ntfs.SafeParents(main,out var reason) || Ntfs.Fact(main).Links!=1)
                throw new IOException("无法核实本机数据库。"+reason);
            string temp=Ntfs.NewBackupStage(profile);
            using var localFolder=Ntfs.HoldBackupDirectory(profile);
            var local=Ntfs.VolumeAt(profile);
            Report("核对备份位置",0);
            string identity=null;
            void FinishStage(Exception failure)
            {
                string expected=identity;
                if(expected==null)return;
                identity=null;
                try{Ntfs.RemoveBackupStage(temp,expected);}
                catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or Win32Exception)
                {
                    if(failure==null && token.IsCancellationRequested)failure=new OperationCanceledException(token);
                    throw new BackupStageException(temp,failure,ex);
                }
            }
            try
            {
                using var scratch=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.ReadWrite);
                identity=Ntfs.Fact(scratch.SafeFileHandle,temp).TagKey;
                if(!Ntfs.Same(Ntfs.FinalName(scratch.SafeFileHandle),temp))throw new IOException("本机暂存位置变化。");
                long version;
                // 专用只读连接固定起始时的 WAL 快照。复制期间不占用界面的 Store 锁。
                using(var source=Connect(main,true))
                using(var read=source.BeginTransaction(deferred:true))
                {
                    long Value(string statement)
                    {
                        using var cmd=source.CreateCommand();
                        cmd.Transaction=read;cmd.CommandText=statement;
                        return Convert.ToInt64(cmd.ExecuteScalar());
                    }
                    version=Value("PRAGMA user_version");
                    long bytes=checked(Value("PRAGMA page_size")*Value("PRAGMA page_count"));
                    CheckSpace(bytes,local.Available,disk.Available,Info.CI.Equals(local.Id,disk.Id));
                    using var destination=Connect(temp,false);
                    CopyPages(source,destination);
                }
                Report("核验备份内容",.72);
                Verify(temp,version);
                scratch.Flush(true);
                Report("保存备份",.80);
                Ntfs.PublishBackup(dest,parent,scratch,token,(done,total)=>
                    Report(done<=total/2?"保存备份":"复读备份",.80+.19*done/total),
                    ()=>{scratch.Dispose();FinishStage(null);});
            }
            catch(SqliteException)when(token.IsCancellationRequested)
            {
                var cancel=new OperationCanceledException(token);
                FinishStage(cancel);
                throw cancel;
            }
            catch(Exception error)
            {
                FinishStage(error);
                throw;
            }
        }

        private void CopyPages(SqliteConnection source,SqliteConnection destination)
        {
            using var copy=raw.sqlite3_backup_init(destination.Handle,"main",source.Handle,"main");
            if(copy==null || copy.IsInvalid)throw new IOException("无法准备数据库副本。");
            int finish,waits=0;
            try
            {
                while(true)
                {
                    token.ThrowIfCancellationRequested();
                    int rc=raw.sqlite3_backup_step(copy,64);
                    if(rc==raw.SQLITE_DONE)break;
                    if(rc is raw.SQLITE_BUSY or raw.SQLITE_LOCKED)
                    {
                        if(++waits>80)throw new IOException("数据库正在使用，请稍后再备份。");
                        token.WaitHandle.WaitOne(25);
                        continue;
                    }
                    if(rc!=raw.SQLITE_OK)throw new IOException("备份写入未完成，SQLite 错误 "+rc+"。");
                    waits=0;
                    int total=raw.sqlite3_backup_pagecount(copy);
                    if(total>0)Report("复制本机数据",.01+.69*(total-raw.sqlite3_backup_remaining(copy))/total);
                }
            }
            finally{finish=raw.sqlite3_backup_finish(copy);}
            if(finish!=raw.SQLITE_OK)throw new IOException("数据库副本未完成。");
        }

        private void Verify(string temp,long expectedVersion)
        {
            using var db=Connect(temp,false);
            raw.sqlite3_progress_handler(db.Handle,4096,_=>token.IsCancellationRequested?1:0,null);
            try
            {
                using var cmd=db.CreateCommand();
                object Read(string sql)
                {
                    token.ThrowIfCancellationRequested();
                    cmd.CommandText=sql;return cmd.ExecuteScalar();
                }
                void Write(string sql)
                {
                    token.ThrowIfCancellationRequested();
                    cmd.CommandText=sql;cmd.ExecuteNonQuery();
                }
                if(!Info.CI.Equals(Read("PRAGMA journal_mode=DELETE") as string,"delete"))
                    throw new IOException("无法分离备份日志。");
                Write("PRAGMA synchronous=FULL");
                if(Convert.ToInt64(Read("PRAGMA user_version"))!=expectedVersion ||
                   Convert.ToInt64(Read("SELECT count(*) FROM sqlite_schema WHERE type='table' AND name='meta'"))!=1)
                    throw new IOException("副本与主库版本不符。");
                if(!beforeUpgrade)
                {
                    Write("PRAGMA secure_delete=ON");
                    using(var tx=db.BeginTransaction())
                    {
                        cmd.Transaction=tx;
                        Write("UPDATE meta SET v='0' WHERE k IN ('tracking','paused')");
                        Write("UPDATE meta SET v='disabled' WHERE k='collectorState'");
                        Write("DELETE FROM meta WHERE k IN ('aiProfile','credentialIdentity','credentialProvider','aiUsage')");
                        tx.Commit();
                    }
                    cmd.Transaction=null;
                    if(Convert.ToInt64(Read(@"SELECT EXISTS(SELECT 1 FROM meta WHERE
 k IN ('aiProfile','credentialIdentity','credentialProvider','aiUsage')
 OR (k IN ('tracking','paused') AND v<>'0') OR (k='collectorState' AND v<>'disabled'))"))!=0)
                        throw new IOException("未能排除模型设置或历史采集开关，已停止导出。");
                    // 即便删除本身成功，额外触发器也可能把旧值另存到其他表。
                    if(Convert.ToInt64(Read("SELECT EXISTS(SELECT 1 FROM sqlite_schema WHERE type='trigger')"))!=0)
                        throw new IOException("副本中存在额外的数据触发器，未导出。");
                }
                if(!Info.CI.Equals(Read("PRAGMA integrity_check") as string,"ok"))
                    throw new IOException("备份未通过数据库完整性检查。");
            }
            finally{raw.sqlite3_progress_handler(db.Handle,0,null,null);}
        }
    }
}
