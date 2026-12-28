using System;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Data.Sqlite;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void RecoveryChecks()
        {
            Case("D07 导出、空目录恢复、重建索引、再次打开",()=>{
                string tree=Dir("restore-files"),original=Dir("restore-original"),dest=Dir("restore-target");
                string file=Path.Combine(Dir("restore-export"),"copy.db");
                string one=Path.Combine(tree,"a.txt"),two=Path.Combine(tree,"b.txt");
                const string payload="SYNTHETIC_FILE_BODY_57291",credential="DUMMY_CREDENTIAL_41926";
                File.WriteAllText(one,payload);
                File.WriteAllText(two,"B");
                string a=Ntfs.TryTag(one);
                var disk=Ntfs.VolumeAt(tree);
                using(var db=new Store(original))
                {
                    db.Set("fixture","normal");
                    db.Toggle("night",true);
                    db.SavePreference(new Preference{Id="demo",Tags="旅行",Keep=true});
                    db.Tag(a,one,"会面");
                    db.SaveReviews(new[]{new ReviewRule{Key=a,Volume=disk.Id,Kind=Kind.Docs,Owner="manual:sample",Title="样本",Role="用户指定",Batch="test"}});
                    var idx=new FileIndex(db);
                    var snap=idx.Update(new Snapshot{Volumes={disk}},disk.Id,db.Preferences(),default,full:true,testRoot:tree);
                    var left=idx.AtPath(snap.Drive(disk.Id),one);
                    var right=idx.AtPath(snap.Drive(disk.Id),two);
                    db.NameCollection("空合集");
                    db.AddMembers(db.NameCollection("计划"),new[]{left,right});
                    db.SetLink(left,right,"manual","同一作品");
                    db.Set(PrivateSpace.Setting,Info.Json(new[]{new PrivateItem{Name="a",Volume=disk.Id,Key=a,Category=Kind.Docs}}));
                    db.SaveJob(new WorkPlan{Id="unresolved",Finished=false,State="需核对",Note="未结样本",
                        Items={new PlanItem{Source=one,Target=two,SourceVolume=disk.Id}}});
                    File.WriteAllText(Path.Combine(original,"model.cred"),credential);
                    foreach(string key in new[]{"aiProfile","aiUsage","credentialProvider","credentialIdentity"})db.Set(key,credential);
                    db.BackupTo(file);
                    Require(db.Get("aiProfile")==credential && idx.Exists);
                }
                byte[] exported=File.ReadAllBytes(file);
                string raw=Encoding.UTF8.GetString(exported);
                Require(!raw.Contains(payload) && !raw.Contains(credential),"原件正文或模型标记泄漏");
                Eq(Directory.GetFiles(Path.GetDirectoryName(file)).Length,1);
                File.Copy(file,Path.Combine(dest,"space.db"));
                for(int pass=0;pass<2;pass++)
                {
                    using var db=new Store(dest);
                    var index=new FileIndex(db);
                    var snap=db.ReadSnapshot();
                    index.Restore(snap);
                    var volume=snap.Drive(disk.Id);
                    if(pass==0)
                    {
                        Require(!index.Exists && volume.IndexError!=null,"应当提示重建索引");
                        snap=index.Update(snap,disk.Id,db.Preferences(),default,full:true,testRoot:tree);
                        volume=snap.Drive(disk.Id);
                    }
                    Require(index.Exists && volume.Files==2 && volume.IndexError==null,"不能重建、重开索引");
                    Eq(index.AtPath(volume,one).Key,a);
                    Require(db.Get("fixture")=="normal" && db.Flag("night") && db.Preferences()["demo"].Tags=="旅行");
                    Eq(db.FileTags()[a],"会面");
                    Require(db.Reviews(disk.Id).Any(x=>x.Key==a && x.Owner=="manual:sample"));
                    Require(db.Collections().Count==2 && db.Collections().Single(x=>x.Name=="计划").Count==2);
                    Eq(db.LinkRules(disk.Id+"|"+a).Single().Reason,"同一作品");
                    Require(PrivateSpace.Read(db.Get(PrivateSpace.Setting),null).Entity(disk.Id,a));
                    Require(db.HasUnresolvedJobs() && db.Job("unresolved").Note=="未结样本" && db.Job("unresolved").Items.Single().Source==one);
                    Eq(db.Integrity(),"ok");
                    Require(!File.Exists(Path.Combine(dest,"model.cred")));
                    foreach(string key in new[]{"aiProfile","aiUsage","credentialProvider","credentialIdentity"})Eq(db.Get(key),"");
                }
                Require(File.ReadAllBytes(file).SequenceEqual(exported) && File.ReadAllText(one)==payload);
            });
            foreach(int version in new[]{-1,0,1,2,3,4,5})
                Case("D07 拒绝异库或不支持的版本 "+version,()=>{
                    string target=Dir("wrong-db-"+version),file=Path.Combine(target,"space.db");
                    using(var c=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Pooling=false}.ToString()))
                    {
                        c.Open();
                        using var cmd=c.CreateCommand();
                        cmd.CommandText="CREATE TABLE unrelated(id INTEGER); PRAGMA user_version="+version;
                        cmd.ExecuteNonQuery();
                    }
                    byte[] previous=File.ReadAllBytes(file);
                    bool rejected=false;
                    try{using var unused=new Store(target);}
                    catch(Exception ex)when(ex is InvalidDataException or InvalidOperationException or IOException){rejected=true;}
                    Require(rejected && previous.SequenceEqual(File.ReadAllBytes(file)),"异库被打开或改写");
                    Eq(Directory.GetFiles(target,"before-v4-*").Length,0);
                });
            Case("D07 额外触发器另存模型信息也不得发布",()=>{
                string home=Dir("extra-trigger"),output=Dir("extra-trigger-copy");
                using var db=new Store(home);
                db.Set("aiProfile","synthetic");
                using(var c=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(home,"space.db"),Pooling=false}.ToString()))
                {
                    c.Open();
                    using var cmd=c.CreateCommand();
                    cmd.CommandText="CREATE TRIGGER extra_copy AFTER DELETE ON meta WHEN OLD.k='aiProfile' BEGIN INSERT INTO meta VALUES('other',OLD.v); END";
                    cmd.ExecuteNonQuery();
                }
                try{db.BackupTo(Path.Combine(output,"copy.db"));throw new Exception("不应发布");}
                catch(IOException e)when(e.Message.Contains("触发器")){}
                Require(!Directory.EnumerateFileSystemEntries(output).Any() && db.Get("aiProfile")=="synthetic" && db.Get("other")=="");
            });
            Case("D07 快照损坏使用上一版，损坏库保留，副本回读",()=>{
                string target=Dir("damaged-store"),recovered=Dir("clean-copy");
                using(var db=new Store(target))
                {
                    db.SaveSnapshot(new Snapshot{Saved=11});db.SaveSnapshot(new Snapshot{Saved=22});
                    db.Set("snapshot","{");
                    Eq(db.ReadSnapshot().Saved,11L);
                    db.BackupTo(Path.Combine(recovered,"space.db"));
                }
                string path=Path.Combine(target,"space.db");
                File.WriteAllText(path,"simulated corruption");
                try{using var unexpected=new Store(target);throw new Exception("未拒绝损坏库");}
                catch(SqliteException){}
                Eq(File.ReadAllText(path),"simulated corruption");
                using var copy=new Store(recovered);
                Eq(copy.ReadSnapshot().Saved,11L);Eq(copy.Integrity(),"ok");
            });
        }
    }
}
