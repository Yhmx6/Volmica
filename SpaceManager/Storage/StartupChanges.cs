using System;
using System.Collections.Generic;
using System.Threading;
using System.IO;
using System.Diagnostics;

namespace SpaceManager
{
    internal sealed partial class FileIndex
    {
        // 日志不可读时仅比较已发布目录的身份和变更时间。此方法永不声明整个卷已经同步。
        // 每次优先查看浅层目录和用户合集中的位置，再从上次目录游标继续，避免始终检查同一批。
        internal string[] SpotChanges(Volume disk,CancellationToken token,Func<long> elapsedMs=null)
        {
            if(!Exists || disk?.Supported!=true || disk.Generation<=0 || disk.IndexError!=null ||
                !Ntfs.Same(Ntfs.Root(disk.IndexRoot),disk.Root) || !Ntfs.SafeParents(disk.IndexRoot,out _) ||
                Ntfs.VolumeAt(disk.IndexRoot).Id!=disk.Id)return Array.Empty<string>();
            using var db=Read();using var cancel=db.CancelOn(token);
            var g=Active(db,disk);
            var prefix="auditCursor."+disk.Id;
            long start=Math.Max(0,store.Number(prefix,0));
            const int pageSize=384;
            var priority=new List<(long Id,string Path,string Key,long Changed)>();
            var page=new List<(long Id,string Path,string Key,long Changed)>();
            void Fetch(List<(long Id,string Path,string Key,long Changed)> rows,string sql,params object[] args)=>
                db.Read(sql,r=>rows.Add((r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetInt64(3))),args);
            Fetch(priority,@"SELECT n,dir,k,changed FROM entry INDEXED BY by_level WHERE g=$0 AND folder=1 AND depth<=2
AND skip IS NULL AND k<>'' AND changed>0 ORDER BY depth,n LIMIT 96",g);
            foreach(var path in store.MemberFolders(disk.Id))
            {
                token.ThrowIfCancellationRequested();
                if(Ntfs.Inside(path,disk.IndexRoot))Fetch(priority,@"SELECT n,dir,k,changed FROM entry INDEXED BY by_directory
WHERE g=$0 AND folder=1 AND dir=$1 COLLATE NOCASE AND skip IS NULL AND k<>'' AND changed>0",g,path);
            }
            // 多读一个目录辨认正好满页的末页，不将前两组的条数加入 OFFSET。
            Fetch(page,@"SELECT n,dir,k,changed FROM entry INDEXED BY by_level WHERE g=$0 AND folder=1 AND skip IS NULL
AND k<>'' AND changed>0 ORDER BY depth,n LIMIT $2 OFFSET $1",g,start,pageSize+1);
            var result=new HashSet<string>(Info.CI);
            var checkedIds=new HashSet<long>();
            var watch=Stopwatch.StartNew();
            bool Check((long Id,string Path,string Key,long Changed) row)
            {
                token.ThrowIfCancellationRequested();
                if(checkedIds.Contains(row.Id))return true;
                if((elapsedMs?.Invoke()??watch.ElapsedMilliseconds)>=850 || result.Count>=12)return false;
                checkedIds.Add(row.Id);
                if(!Ntfs.Inside(row.Path,disk.IndexRoot) || Ntfs.Inside(row.Path,store.DirectoryPath))return true;
                try
                {
                    if(!Ntfs.SafeParents(row.Path,out _))
                    {
                        if(!Ntfs.Same(row.Path,disk.IndexRoot) && IsMissing(row.Path))result.Add(Path.GetDirectoryName(row.Path));
                        return true;
                    }
                    using var handle=Ntfs.Open(row.Path);
                    var now=Ntfs.Fact(handle,row.Path);
                    if(!now.Folder || !Ntfs.Same(Ntfs.FinalName(handle),row.Path))return true;
                    if(now.TagKey!=row.Key)
                    {
                        if(row.Id==1)throw new InvalidDataException("原索引根的身份变化，需要手动核对。");
                        result.Add(Path.GetDirectoryName(row.Path));
                    }
                    else if(now.Changed!=row.Changed)result.Add(row.Path);
                }
                catch(Exception e) when(Discovery.Recoverable(e) && row.Id!=1){ /* 保留受限位置的旧读数。 */ }
                return true;
            }
            // 上次优先项耗尽了预算时，先查游标位置，避免同一批深层目录长期得不到检查。
            int consumed=0;
            string resume=prefix+".resume";
            bool pageFirst=store.Flag(resume);
            if(page.Count>0 && pageFirst && Check(page[0]))consumed++;
            foreach(var row in priority)if(!Check(row))break;
            while(consumed<page.Count && consumed<pageSize && Check(page[consumed]))consumed++;
            token.ThrowIfCancellationRequested();
            if(result.Count>0)MarkDirty(disk.Id,result,DateTime.UtcNow.Ticks);
            token.ThrowIfCancellationRequested();
            store.Set(prefix,(consumed==page.Count?0:start+consumed).ToString(Info.Display));
            bool stalled=consumed==0 && page.Count!=0;
            if(pageFirst!=stalled)store.Toggle(resume,stalled);
            return new List<string>(result).ToArray();
        }
    }
    internal sealed partial class Store
    {
        internal string[] MemberFolders(string volume)
        {
            var paths=new HashSet<string>(Info.CI);
            Query(@"SELECT path,folder FROM members WHERE vol=$0 ORDER BY added DESC LIMIT 32",r=>{
                var path=r.GetString(0);
                if(Ntfs.IsDrivePath(path))paths.Add(r.GetInt64(1)==1?path:Path.GetDirectoryName(path));
            },volume);
            return new List<string>(paths).ToArray();
        }
    }
}
