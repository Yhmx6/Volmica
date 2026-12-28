using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void UpgradeExistingSearch(FileIndex index)
        {
            Require(index.AccelerateSearch(default)>0);
            using var check=index.Read();
            Require(check.HasSearchIndex);
        }

        // 测试驱动按顺序在前、后两版程序集上执行，只允许自己创建的目录和固定样本名。
        private static int CheckIndexCompatibility(string mode)
        {
            string root=Path.Combine(Environment.CurrentDirectory,"qa-compat");
            string tree=Path.Combine(root,"tree"),data=Path.Combine(root,"profile");
            string proof=Path.Combine(root,"synthetic.txt");
            string before=Path.Combine(tree,"Écran-1.txt");
            var version=FileVersionInfo.GetVersionInfo(typeof(FileIndex).Assembly.Location).ProductVersion;
            bool older=mode is "compat-create" or "compat-older";
            Require(version.EndsWith(older?".24":".25",StringComparison.Ordinal));
            if(mode=="compat-create")
            {
                Require(!Directory.Exists(root));
                Directory.CreateDirectory(tree);Directory.CreateDirectory(data);
                using(var output=new FileStream(before,FileMode.CreateNew,FileAccess.Write))output.Write(new byte[4096],0,4096);
                Require(CreateHardLinkW(Path.Combine(tree,"alias.txt"),before,IntPtr.Zero));
                File.WriteAllText(proof,"only-interop-24-25");
            }
            Require(Ntfs.SafeParents(tree,out _) && Ntfs.SafeParents(data,out _) &&
                File.ReadAllText(proof)=="only-interop-24-25");
            var disk=Ntfs.VolumeAt(tree);
            using var store=new Store(data);
            var index=new FileIndex(store);
            var state=mode=="compat-create"?new Snapshot{Volumes={disk}}:store.ReadSnapshot();
            if(mode=="compat-create")
            {
                store.SavePreference(new Preference{Id="demo",Tags="sample"});
                store.SaveJob(new WorkPlan{Id="pending",Finished=false,State="需核对"});
            }
            else
            {
                Require(state.Volumes.Count==1 && Ntfs.Same(state.Drive(disk.Id).IndexRoot,tree));
                index.Restore(state);
                Require(state.Drive(disk.Id).IndexError==null);
            }
            Eq(store.Preferences()["demo"].Tags,"sample");
            Require(store.HasUnresolvedJobs());
            bool HasKey()
            {
                using var sql=index.Read();
                return sql.Long("SELECT 1 FROM pragma_table_info('entry') WHERE name='search_alias'")!=0;
            }
            int Count(string query)=>index.Search(new NavFrame{Size=64,Query=query},state,store.Preferences(),default).Total;
            var areas=new ClassificationAreas(tree+"-demo",tree+"-common",tree+"-tools");
            void Refresh(bool full)=>state=index.Update(state,disk.Id,store.Preferences(),default,full:full,
                changed:new[]{tree},testRoot:tree,areas:areas);
            void More(string file)
            {
                using var output=new FileStream(Path.Combine(tree,file),FileMode.CreateNew,FileAccess.Write);
                output.Write(new byte[4096],0,4096);
            }
            switch(mode)
            {
                case "compat-create":
                    Refresh(true);Require(!HasKey());Eq(Count("Écran"),1);break;
                case "compat-incremental":
                    Require(!HasKey());Eq(Count("écran"),1);
                    More("e\u0301cran-2.txt");Refresh(false);Require(!HasKey());Eq(Count("ÉCRAN"),2);break;
                case "compat-rebuild":
                    Require(!HasKey());Refresh(true);Require(HasKey());Eq(Count("écran"),2);break;
                case "compat-accelerate":
                    Require(!HasKey());UpgradeExistingSearch(index);Require(HasKey());Eq(Count("écran"),2);break;
                case "compat-older":
                    Require(HasKey());Eq(Count("-2.txt"),1);
                    More("écran-3.txt");Refresh(false);Eq(Count("-3.txt"),1);break;
                case "compat-final":
                    Require(HasKey());Eq(Count("ÉCRAN"),3);
                    using(var sql=index.Read())
                        Eq(sql.Long("SELECT count(*) FROM entry WHERE g=$0 AND n>1 AND search_alias IS NULL",state.Drive(disk.Id).Generation),1L);
                    break;
                default:throw new ArgumentException();
            }
            var current=state.Drive(disk.Id);
            using var read=index.Read();
            Eq(read.Long("PRAGMA user_version"),1L);Eq(read.Text("PRAGMA integrity_check"),"ok");Eq(store.Integrity(),"ok");
            Eq(current.Files,mode=="compat-create"?1L:mode is "compat-older" or "compat-final"?3L:2L);
            Eq(current.Measured,current.Files*Ntfs.Fact(before).Allocated);
            Eq(Count("alias"),1);
            Console.WriteLine($"INTEROP {mode} version={version} generation={current.Generation} revision={current.Revision} aliases={HasKey()} files={current.Files} bytes={current.Measured} pending=True preference=True integrity=ok");
            return 0;
        }
    }
}
