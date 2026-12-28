using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        // 仅在自建库内构造卷和身份，X:、Y: 均为字段值，无磁盘访问。
        private sealed class SearchSample : IDisposable
        {
            internal readonly Store Store;
            internal readonly FileIndex Index;
            internal readonly Snapshot Data=new Snapshot();
            internal readonly Dictionary<string,Preference> Preferences=new Dictionary<string,Preference>(Info.CI);
            internal SearchSample(string path)
            {
                Store=new Store(path);
                Index=new FileIndex(Store);
                AddDisk(1,@"X:\");
            }
            internal void AddDisk(int g,string path)
            {
                var v=new Volume{Generation=g,Revision=1,Id="vol"+g,Root=path,IndexRoot=path,Online=g==1};
                Data.Volumes.Add(v);
                using var db=Index.Write();
                db.Begin();
                db.Exec("INSERT INTO scan(g,vol,root,full,rev) VALUES($0,$1,$2,1,1)",g,v.Id,path);
                db.Exec("INSERT INTO head(vol,g) VALUES($0,$1)",v.Id,g);
                db.Exec("INSERT INTO decision VALUES($0,$0,'文档',$1,'测试','本地','自建','','')",g,"owner"+g);
                db.Exec("INSERT INTO entry(g,n,p,depth,name,k,folder,dir) VALUES($0,1,0,0,'','root',1,$1)",g,path);
                db.Commit();
            }
            internal void Add(int n,string name,long? bytes=4096,bool folder=false,int g=1,int parent=1,string key=null)
            {
                using var db=Index.Write();
                db.Begin();
                db.Exec(@"INSERT INTO entry(g,n,p,depth,name,k,folder,dir,bytes,logical,tag,bill,changed,flags)
VALUES($0,$1,$2,1,$3,$4,$5,$6,$7,$7,$0,$0,0,0)",g,n,parent,name,key??"id"+n,folder?1:0,
                    folder?Data.Volumes[g-1].Root+name:null,folder?null:bytes);
                if(db.HasAlias)db.Exec("UPDATE entry SET search_alias=$2 WHERE g=$0 AND n=$1",g,n,SearchText.Alias(name));
                if(folder && bytes.HasValue)db.Exec("INSERT INTO roll VALUES($0,$1,$0,$2,$2,1)",g,n,bytes);
                db.Commit();
            }
            internal void Batch(int count)
            {
                using var db=Index.Write();
                db.Exec(@"WITH RECURSIVE seq(n) AS (VALUES(2) UNION ALL SELECT n+1 FROM seq WHERE n<=$0)
INSERT INTO entry(g,n,p,depth,name,k,folder,bytes,logical,tag,bill)
SELECT 1,n,1,1,printf('PrivateProject-%07d.txt',n),'id'||n,0,4096,4096,1,1 FROM seq",count);
                if(db.HasAlias)db.Exec("UPDATE entry SET search_alias='' WHERE n>1");
            }
            internal AnalysisPage Find(string text="PrivateProject",int page=0,PrivateSpace hidden=null,
                bool name=false,CancellationToken token=default,int size=64)=>
                Index.Search(new NavFrame{Query=text,Page=page,Size=size,ByName=name,Mode="search"},Data,Preferences,token,hidden);
            public void Dispose()=>Store.Dispose();
        }

        private static void PerformanceChecks()
        {
            Case("S01 • 同组按实际占用，目录在 4 KiB 文件前",()=>
            {
                using var s=new SearchSample(Dir("order"));
                s.Add(2,"PrivateProject.txt");
                s.Add(3,"PrivateProject",9000000,true);
                var p=s.Find();
                Eq(p.Total,2);
                Console.WriteLine(string.Join(" > ",p.Items.Select(x=>x.Name+"="+x.Bytes)));
                Eq(p.Items[0].Bytes,9000000L);
                Eq(p.Items[1].Bytes,4096L);
            });
            Case("S01 • 跨 64 项，稳定并列，已知零和未知占用分开",()=>
            {
                using var s=new SearchSample(Dir("pages"));
                s.Batch(128);
                s.Add(130,"PrivateProject",9000000,true);
                s.Add(131,"PrivateProject-empty.txt",0);
                s.Add(132,"PrivateProject-unknown",null,true);
                var pages=Enumerable.Range(0,4).Select(i=>s.Find(page:i)).ToArray();
                var rows=pages.SelectMany(p=>p.Items).ToArray();
                Console.WriteLine("pages="+string.Join(",",pages.Select(p=>p.Items.Count))+
                    " folderRank="+(Array.FindIndex(rows,x=>x.Key=="id130")+1)+" unknown="+(rows.Last().Bytes?.ToString()??"null"));
                Require(pages.All(x=>x.Total==131));
                Eq(rows.Length,131);Eq(rows.Select(x=>x.Token).Distinct().Count(),131);
                Eq(rows.First().Key,"id130");
                Require(rows.Skip(1).Take(128).Select(x=>x.Key).SequenceEqual(Enumerable.Range(2,128).Select(i=>"id"+i)));
                Eq(rows[129].Bytes,0L);Require(!rows[130].Bytes.HasValue);
            });
            Case("S02 • 同一组 Unicode 规则，保留原名、路径、各自身份",()=>
            {
                using var s=new SearchSample(Dir("names"));
                s.Add(2,"Écran.txt");
                s.Add(3,"E\u0301cran.txt");
                s.Add(4,"桌面-ЭКРАН_甲%.txt");
                s.Add(5,"桌面-ЭКРАНA甲X.txt");
                s.Data.Apps.Add(new Installed{Id="sample",Name="E\u0301cran"});
                foreach(var q in new[]{"Écran","écran","e\u0301CRAN"})
                {
                    var p=s.Find(q);
                    Eq(p.Total,3,q);Eq(p.Items[0].Mode,"app");
                    Eq(p.Items[1].Name,"Écran.txt");Eq(p.Items[2].Name,"E\u0301cran.txt");
                    Eq(p.Items[1].Key,"id2");Eq(p.Items[2].Key,"id3");
                    Eq(s.Index.BrowseCatalog(s.Data.Volumes,q,0,20,default).Rows.Count,2,q);
                    Eq(s.Index.BrowseCatalog(s.Data.Volumes,@"X:\"+q,0,20,default).Rows.Count,2,q);
                }
                Eq(s.Find("桌").Total,2);Eq(s.Find("面-эк").Total,2);
                Eq(s.Find("_甲%").Total,1);Eq(s.Find("%").Total,1);Eq(s.Find(@"\\").Total,0);
                Eq(s.Find("Ecran").Total,0);Eq(s.Find("  ").Total,0);
            });
            Case("S03 • 先过滤再取页，实体、重名异盘、卷内归属和整组",()=>
            {
                using var s=new SearchSample(Dir("privacy-search"));
                s.Batch(133);s.AddDisk(2,@"Y:\");
                s.Add(2,"PrivateProject-other.txt",4096,g:2);
                var hide=new PrivateSpace(Enumerable.Range(2,64).Select(i=>
                    new PrivateItem{Volume="vol1",Key="ID"+i,Name="hidden",Category=Kind.Docs}).ToArray());
                var p=s.Find(hidden:hide);
                Eq(p.Total,70);Eq(p.Items.Count,64);Eq(p.Items.First().Key,"id66");
                Eq(s.Find(page:1,hidden:hide).Items.Last().Volume,"vol2");
                var owner=new PrivateItem{Name="hidden",Category=Kind.Docs,Owner="OWNER1",Volume="vol1"};
                var one=new PrivateSpace(new[]{owner});
                Eq(s.Find(hidden:one).Items.Single().Volume,"vol2");
                var all=new PrivateSpace(new[]{owner,new PrivateItem{Owner="owner2",Name="hidden",Category=Kind.Docs}});
                Eq(s.Find(hidden:all).Total,0);Eq(s.Find(hidden:all).Items.Count,0);
                Eq(s.Find().Total,134);
            });
            Case("S03 • 隐藏根目录、其下异归属和相似目录名",()=>
            {
                using var s=new SearchSample(Dir("privacy-root"));
                s.Add(2,"PrivateProject",4000,true);
                s.Add(3,"PrivateProject-old",4000,true);
                s.Add(4,"PrivateProject.txt",parent:2);
                s.Add(5,"PrivateProject.txt",parent:3);
                s.Data.Volumes[0].Breakdown.Add(new StoragePart{Owner="hidden",Path=@"X:\PrivateProject"});
                var hide=new PrivateSpace(new[]{new PrivateItem{Owner="hidden",Volume="vol1",Name="hidden",Category=Kind.Docs}},s.Data);
                var p=s.Find(hidden:hide);
                Eq(p.Total,2);Require(p.Items.All(x=>x.Path.StartsWith(@"X:\PrivateProject-old",StringComparison.Ordinal)));
                Eq(s.Index.BrowseCatalog(s.Data.Volumes,"PrivateProject",0,20,default,privacy:hide).Rows.Count,2);
            });
            SearchBoundaryChecks();
            ScanStageChecks();
            ResourceChecks();
            BackupChecks();
        }
    }
}
