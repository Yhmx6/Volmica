using System;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace SpaceManager
{
    internal sealed partial class IndexSql
    {
        // 连接按需复用高频写语句。沿用当前连接的事务、触发器、忙等待和中断。
        private sqlite3_stmt insertEntry, assignEntry, insertDecision;
        private const string InsertSql = @"INSERT INTO entry
(g,n,p,depth,name,k,folder,dir,bytes,logical,changed,links,flags,skip,marker)
VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)";
        private const string DecisionSql = @"INSERT INTO decision(g,kind,owner,title,role,why,related,origin)
VALUES(?,?,?,?,?,?,?,?)";
        private const string AssignSql = "UPDATE entry SET tag=?1,bill=?1 WHERE g=?2 AND n=?3";

        private void CheckWrite(int rc)
        {
            if (rc == raw.SQLITE_OK) return;
            cancellation.ThrowIfCancellationRequested();
            SqliteException.ThrowExceptionForRC(rc, Db.Handle);
        }

        private sqlite3_stmt Statement(ref sqlite3_stmt slot, string sql)
        {
            cancellation.ThrowIfCancellationRequested();
            if (slot == null) CheckWrite(raw.sqlite3_prepare_v2(Db.Handle, sql, out slot));
            return slot;
        }

        private void TextValue(sqlite3_stmt stmt, int index, string value) =>
            CheckWrite(value == null ? raw.sqlite3_bind_null(stmt, index) : raw.sqlite3_bind_text(stmt, index, value));

        private void Number(sqlite3_stmt stmt, int index, long? value) =>
            CheckWrite(value.HasValue ? raw.sqlite3_bind_int64(stmt, index, value.Value) : raw.sqlite3_bind_null(stmt, index));

        private void WriteRow(sqlite3_stmt stmt)
        {
            bool completed=false;
            try
            {
                int rc = raw.sqlite3_step(stmt);
                if (rc != raw.SQLITE_DONE) CheckWrite(rc);
                completed=true;
            }
            finally
            {
                // reset 保留旧绑定，下一行必须明确绑定全部列，包含 NULL。
                // 在 step 未完成时，reset 会再次返回相同错误，保留原异常。
                if(completed)CheckWrite(raw.sqlite3_reset(stmt));
                else raw.sqlite3_reset(stmt);
            }
        }

        internal void InsertEntry(long generation, ScanPath row)
        {
            var stmt = Statement(ref insertEntry, HasAlias ? SearchInsert : InsertSql);
            CheckWrite(raw.sqlite3_bind_int64(stmt, 1, generation));
            CheckWrite(raw.sqlite3_bind_int64(stmt, 2, row.Id));
            CheckWrite(raw.sqlite3_bind_int64(stmt, 3, row.Parent));
            CheckWrite(raw.sqlite3_bind_int64(stmt, 4, row.Depth));
            TextValue(stmt, 5, row.Name);
            TextValue(stmt, 6, row.Key);
            CheckWrite(raw.sqlite3_bind_int64(stmt, 7, row.Folder ? 1 : 0));
            TextValue(stmt, 8, row.Directory);
            Number(stmt, 9, row.Bytes);
            Number(stmt, 10, row.Logical);
            CheckWrite(raw.sqlite3_bind_int64(stmt, 11, row.Changed));
            CheckWrite(raw.sqlite3_bind_int64(stmt, 12, row.Links));
            CheckWrite(raw.sqlite3_bind_int64(stmt, 13, row.Flags));
            TextValue(stmt, 14, row.Skip);
            TextValue(stmt, 15, row.Marker);
            if(HasAlias)TextValue(stmt,16,SearchText.Alias(row.Name));
            WriteRow(stmt);
        }

        private const string SearchInsert=@"INSERT INTO entry
(g,n,p,depth,name,k,folder,dir,bytes,logical,changed,links,flags,skip,marker,search_alias)
VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)";

        internal long InsertDecision(long generation, Ownership item)
        {
            var stmt = Statement(ref insertDecision, DecisionSql);
            CheckWrite(raw.sqlite3_bind_int64(stmt, 1, generation));
            TextValue(stmt, 2, item.Category);
            TextValue(stmt, 3, item.Owner);
            TextValue(stmt, 4, item.Title);
            TextValue(stmt, 5, item.Role);
            TextValue(stmt, 6, item.Reason);
            TextValue(stmt, 7, item.Related);
            TextValue(stmt, 8, item.Origin);
            WriteRow(stmt);
            return raw.sqlite3_last_insert_rowid(Db.Handle);
        }

        internal void AssignEntry(long generation, long id, long tag)
        {
            var stmt = Statement(ref assignEntry, AssignSql);
            CheckWrite(raw.sqlite3_bind_int64(stmt, 1, tag));
            CheckWrite(raw.sqlite3_bind_int64(stmt, 2, generation));
            CheckWrite(raw.sqlite3_bind_int64(stmt, 3, id));
            WriteRow(stmt);
        }
    }
}
