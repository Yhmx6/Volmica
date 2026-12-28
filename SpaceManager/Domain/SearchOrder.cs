using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace SpaceManager
{
    // 应用和分类始终在第一组。第二组可从最近的边界向内读，展示方向保持不变。
    internal static class SearchOrder
    {
        internal static (bool Reverse,long Skip,int Take) Slice(long total,long skip,int size)
        {
            if(total<0 || skip<0 || size<0)throw new ArgumentOutOfRangeException();
            if(skip>=total || size==0)return (false,0,0);
            int take=(int)Math.Min(size,total-skip);
            long fromEnd=total-skip-take;
            return fromEnd<skip?(true,fromEnd,take):(false,skip,take);
        }

        internal static List<AnalysisRow> Objects(NavFrame f,Snapshot snapshot,Dictionary<string,Preference> prefs,
            PrivateSpace privacy,string query,CancellationToken token)
        {
            bool Matches(string text)=>SearchText.Contains(text,query);
            var hits=new List<AnalysisRow>();
            var apps=new HashSet<string>(Info.CI);
            foreach(var a in snapshot.Apps)
            {
                token.ThrowIfCancellationRequested();
                apps.Add(a.Id);
                if(privacy?.Owner(a.Id)==true)continue;
                if(!Matches(a.Name) && !Matches(a.Publisher) && !(prefs.TryGetValue(a.Id,out var pref) && Matches(pref.Tags)))continue;
                hits.Add(new AnalysisRow{Volume=f.Volume,Name=a.Name,Category=Kind.App,Role=a.Kind+" · 应用",Owner=a.Id,Mode="app",Bytes=a.SizeOn(),Reason=a.Publisher});
            }
            foreach(var disk in snapshot.Volumes.Where(v=>v.Generation>0 && v.IndexError==null))
            foreach(var group in disk.Breakdown)
            {
                token.ThrowIfCancellationRequested();
                if(apps.Contains(group.Owner) || !Matches(group.Title) || privacy?.Hidden(group,disk.Id)==true)continue;
                hits.Add(new AnalysisRow{Volume=disk.Id,Name=group.Title,Mode="places",Directory=true,Owner=group.Owner,Category=group.Kind,
                    Role=disk.Name+" · "+group.Kind,Path=group.Path,Bytes=group.Bytes,Reason=group.Reason});
            }
            var sorted=f.ByName?hits.OrderBy(x=>x.Name,Info.CI):hits.OrderByDescending(x=>x.Bytes);
            return sorted.ThenBy(x=>x.Volume,Info.CI).ThenBy(x=>x.Owner,Info.CI).ToList();
        }
    }
}
