using System;
using System.Linq;
using System.Collections.Generic;

namespace SpaceManager
{
    // 生成一次查询的卷内排除条件。实体精确到全部硬链接，归属精确到记账决定，
    // 目录只解析一次。路径回退仅用于无身份对象，搜索候选均要求 k 非空。
    internal static class SearchVisibility
    {
        internal static string Where(IndexSql db,PrivateSpace privacy,Volume disk,string generation,List<object> args)
        {
            if(privacy?.Active!=true)return "";
            var vol=disk.Id;
            var relevant=privacy.Items.Where(x=>x.Volume=="" || Info.CI.Equals(x.Volume,vol)).ToArray();
            if(relevant.Length==0)return "";
            string filter="";
            string Values(object list)
            {
                string name="$"+args.Count;
                args.Add(Info.Json(list));
                return "(SELECT value FROM json_each("+name+"))";
            }

            var keys=relevant.Where(x=>x.Key!="").Select(x=>x.Key).ToArray();
            if(keys.Length!=0)
            {
                // NTFS 的 TagKey 固定为大写十六进制，直接由 by_identity 定位所有名字。
                // 兼容旧格式和非 NTFS 的测试身份，仍沿用 OrdinalIgnoreCase。
                if(keys.All(x=>x.Length==66 && x[16]=='-' && x[49]=='-' && x.All(c=>c=='-' || Uri.IsHexDigit(c))))
                {
                    filter+=" AND e.n NOT IN (SELECT n FROM entry INDEXED BY by_identity WHERE g="+generation+
                        " AND k<>'' AND k IN "+Values(keys.Select(x=>x.ToUpperInvariant()).ToArray())+")";
                }
                else
                {
                    db.Db.CreateCollation("identity_ci",Info.CI.Compare);
                    filter+=" AND e.k COLLATE identity_ci NOT IN "+Values(keys);
                }
            }
            if(!relevant.Any(x=>x.Key==""))return filter;
            var owners=new List<long>();
            db.Read("SELECT t,owner FROM decision WHERE g=$0",r=>
            {
                if(privacy.Owner(r.GetString(1),vol))owners.Add(r.GetInt64(0));
            },disk.Generation);
            if(owners.Count!=0)
                filter+=" AND (CASE WHEN e.bill>0 THEN e.bill ELSE e.tag END) NOT IN "+Values(owners);

            var roots=new HashSet<string>(privacy.RootsOn(vol),Info.CI);
            if(roots.Count==0)return filter;
            var hidden=new List<long>();
            var parents=new Dictionary<string,long>(Info.CI);
            foreach(string root in roots)parents[root.Substring(0,root.LastIndexOf('\\'))]=0;
            db.Read("SELECT n,dir FROM entry INDEXED BY by_level WHERE g=$0 AND folder=1 AND dir IS NOT NULL",r=>
            {
                long n=r.GetInt64(0);
                string path=r.GetString(1),relative=PrivateItem.Relative(path);
                if(privacy.Path(vol,path))hidden.Add(n);
                if(parents.ContainsKey(relative))parents[relative]=n;
                roots.Remove(relative);
            },disk.Generation);
            if(hidden.Count!=0)
            {
                string blocked=Values(hidden);
                filter+=" AND e.n NOT IN "+blocked+" AND e.p NOT IN "+blocked;
            }
            // 归属位置也可直接指向一个文件，仅在其父目录比较文件名，不展开相似前缀。
            var exact=new List<long>();
            foreach(var group in roots.GroupBy(path=>path.Substring(0,path.LastIndexOf('\\')),Info.CI))
            {
                long parent=parents[group.Key];
                if(parent==0)continue;
                var names=new HashSet<string>(group.Select(p=>p.Substring(p.LastIndexOf('\\')+1)),Info.CI);
                db.Read("SELECT n,name FROM entry INDEXED BY by_parent WHERE g=$0 AND p=$1 AND folder=0",r=>
                {
                    if(names.Contains(r.GetString(1)))exact.Add(r.GetInt64(0));
                },disk.Generation,parent);
            }
            if(exact.Count!=0)filter+=" AND e.n NOT IN "+Values(exact);
            return filter;
        }
    }
}
