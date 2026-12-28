using System;
using System.IO;
using System.Threading;

namespace SpaceManager
{
    internal sealed partial class FileIndex
    {
        // 用户主动选择后才更新。只读现存文件名，不接触实际目录、卷游标、计量和归属。
        internal long AccelerateSearch(CancellationToken token,IProgress<ProgressInfo> progress=null)
        {
            using(new WriterLease(writer,token))
            {
                void Stage(string name)
                {
                    progress?.Report(new ProgressInfo{Stage=name,Detail="仅更新本机索引，不扫描磁盘。提交前可取消。"});
                    token.ThrowIfCancellationRequested();
                    CheckStorage(store.DirectoryPath);
                }
                Stage("检查已有索引");
                if(!Exists)throw new IOException("找不到原索引，未创建新文件。");
                using var db=new IndexSql(FileName,true,existingOnly:true);
                using var stop=db.CancelOn(token);
                db.Begin();
                if(db.Long("SELECT 1 FROM sqlite_schema WHERE type='trigger' AND tbl_name='entry'")!=0 ||
                   db.Long("SELECT 1 FROM head LIMIT 1")==0)
                    throw new IOException("索引结构异常或没有可用的记录，已取消加速。");
                db.PrepareSearchIndex(deferLookup:true);
                const string pending="g IN (SELECT g FROM head) AND n>1 AND skip IS NULL AND k<>'' AND search_alias IS NULL";
                Stage("更新名称匹配");
                db.Db.CreateFunction<string,string>("search_key",SearchText.Alias,isDeterministic:true);
                db.Exec("UPDATE entry SET search_alias=search_key(name) WHERE "+pending);
                long updated=db.Long("SELECT changes()");
                Stage("建立搜索索引");
                db.EnsureSearchIndex();
                Stage("核验搜索索引");
                if(!db.HasSearchIndex || db.Long("SELECT 1 FROM entry WHERE "+pending+" LIMIT 1")!=0 ||
                    db.Text("PRAGMA quick_check")!="ok")
                    throw new IOException("搜索索引核验失败，已保留原索引。");
                Stage("提交搜索索引");
                db.Commit();
                return updated;
            }
        }
    }
}
