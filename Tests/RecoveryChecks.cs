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
            SnapshotRecoveryChecks();
            DatabaseIdentityChecks();
            PublicationRecoveryChecks();
            ProfileOpenChecks();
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

        private static void SnapshotRecoveryChecks()
        {
            foreach(string scenario in new[]{"empty","missing","duplicate","stamp","warning","scan-time","parts","keys","empty-object","empty-parts",
                "seen","full","incremental","footprint","changes","discovered","root-time"})
                Case("D07 中断或异常快照保留最后完整版本 "+scenario,()=>{
                    string path=Dir("snapshot-"+scenario);
                    using var db=new Store(path);
                    Eq(db.ReadSnapshot().Volumes.Count,0);
                    db.SaveSnapshot(new Snapshot{Saved=11});
                    db.SaveSnapshot(new Snapshot{Saved=22});
                    string previous=db.Get("previousSnapshot");
                    if(scenario=="missing")
                    {
                        using var con=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(path,"space.db"),Pooling=false}.ToString());
                        con.Open();
                        using var clear=con.CreateCommand();
                        clear.CommandText="DELETE FROM meta WHERE k='snapshot'";
                        clear.ExecuteNonQuery();
                    }
                    else db.Set("snapshot",scenario switch{
                        "duplicate"=>Info.Json(new Snapshot{Saved=22,Volumes={
                            new Volume{Id="v",Root=@"X:\"},new Volume{Id="V",Root=@"Y:\"}}}),
                        "stamp"=>Info.Json(new Snapshot{Saved=long.MaxValue}),
                        "warning"=>Info.Json(new Snapshot{Saved=22,Warnings={null}}),
                        "scan-time"=>Info.Json(new Snapshot{Saved=22,Volumes={new Volume{Id="v",Root=@"X:\",SweepTime=long.MaxValue}}}),
                        "seen"=>Info.Json(new Snapshot{Saved=22,Volumes={new Volume{Id="v",Root=@"X:\",LastSeen=long.MaxValue}}}),
                        "full"=>Info.Json(new Snapshot{Saved=22,Volumes={new Volume{Id="v",Root=@"X:\",LastFull=long.MaxValue}}}),
                        "incremental"=>Info.Json(new Snapshot{Saved=22,Volumes={new Volume{Id="v",Root=@"X:\",LastIncremental=long.MaxValue}}}),
                        "footprint"=>Info.Json(new Snapshot{Saved=22,Volumes={new Volume{Id="v",Root=@"X:\",Footprint=new ManagerFootprint{At=long.MaxValue}}}}),
                        "changes"=>Info.Json(new Snapshot{Saved=22,Volumes={new Volume{Id="v",Root=@"X:\",Changes=new VolumeChanges{ComparedAt=long.MaxValue}}}}),
                        "discovered"=>Info.Json(new Snapshot{Saved=22,Apps={new Installed{Id="app",Name="sample",Discovered=long.MaxValue}}}),
                        "root-time"=>Info.Json(new Snapshot{Saved=22,Apps={new Installed{Id="app",Name="sample",Roots={
                            new RootInfo{Path=@"X:\app",Historical=true,Scanned=long.MaxValue}}}}}),
                        "parts"=>Info.Json(new Snapshot{Saved=22,Volumes={new Volume{Id="v",Root=@"X:\",Breakdown={null}}}}),
                        "keys"=>Info.Json(new Snapshot{Saved=22,Apps={new Installed{Id="missing",Name="bad",Keys=null}}}),
                        "empty-parts"=>Info.Json(new Snapshot{Saved=22,Volumes={new Volume{Id="v",Root=@"X:\",Breakdown=null}}}),
                        "empty-object"=>"{}",
                        _=>""
                    });
                    var restored=db.ReadSnapshot();
                    Eq(restored.Saved,11L);
                    Require(restored.Warnings.Any(w=>w.Contains("已恢复上一份")));
                    db.SaveSnapshot(new Snapshot{Saved=33});
                    Eq(db.Get("previousSnapshot"),previous);
                    db.Set("snapshot","{");
                    Eq(db.ReadSnapshot().Saved,11L);
                    Eq(db.Integrity(),"ok");
                });
            Case("D07 仅有一个空白损坏快照时保留原记录并报告",()=>{
                using var db=new Store(Dir("invalid-only"));
                db.Set("snapshot","");
                try{db.ReadSnapshot();throw new Exception("空白记录误作初次启动");}
                catch(InvalidDataException){}
                Eq(db.Get("snapshot","missing"),"");
            });
        }

        private static void ProfileOpenChecks()
        {
            Case("D07 已是当前格式的库重开不产生新日志帧",()=>{
                string home=Dir("reopen-profile");
                using(var db=new Store(home))db.Set("key","unchanged");
                string main=Path.Combine(home,"space.db");
                var prior=File.ReadAllBytes(main);
                using(var db=new Store(home))
                {
                    Eq(db.Get("key"),"unchanged");
                    Eq(LengthOrZero(main+"-wal"),0L);
                }
                Require(File.ReadAllBytes(main).SequenceEqual(prior));
            });
            Case("S07 主库有未提交写入时重开只读取上次提交",()=>{
                string home=Dir("profile-inuse");
                using var db=new Store(home);
                db.Set("key","committed");
                using var con=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(home,"space.db"),Pooling=false}.ToString());
                con.Open();
                using var hold=con.BeginTransaction();
                using var cmd=con.CreateCommand();
                cmd.Transaction=hold;
                cmd.CommandText="UPDATE meta SET v='staged' WHERE k='key'";
                cmd.ExecuteNonQuery();
                var task=System.Threading.Tasks.Task.Run(()=>new Store(home));
                bool ready=task.Wait(700);
                hold.Rollback();
                using var second=task.GetAwaiter().GetResult();
                Require(ready,"重开无故等待写锁");
                Eq(second.Get("key"),"committed");
            });
            foreach(string damage in new[]{"invalid","identity","null","folders","duplicates"})
                Case("D07 单条应用偏好异常不影响其他记录，保留原文 "+damage,()=>{
                    string home=Dir("bad-pref-"+damage);
                    using var db=new Store(home);
                    db.SavePreference(new Preference{Id="a",Tags="原标签",Excluded=true});
                    db.SavePreference(new Preference{Id="b",Tags="保留"});
                    using var con=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(home,"space.db"),Pooling=false}.ToString());
                    con.Open();
                    using var cmd=con.CreateCommand();
                    cmd.CommandText=damage switch{
                        "identity"=>"UPDATE preferences SET doc=(SELECT doc FROM preferences WHERE app='b') WHERE app='a'",
                        "null"=>"UPDATE preferences SET doc='null' WHERE app='a'",
                        "folders"=>"UPDATE preferences SET doc=json_set(doc,'$.Folders',null) WHERE app='a'",
                        "duplicates"=>"INSERT INTO preferences VALUES('A',json_object('Id','A'))",
                        _=>"UPDATE preferences SET doc='{' WHERE app='a'"
                    };
                    cmd.ExecuteNonQuery();
                    cmd.CommandText="SELECT group_concat(app||doc,'|' ORDER BY app) FROM preferences WHERE lower(app)='a'";
                    var before=cmd.ExecuteScalar();
                    var state=new StartupState(db,new FileIndex(db));
                    var a=state.Preferences["a"].Copy();
                    Require(a.Excluded && a.Tags=="" && a.Folders.Count==0);
                    Eq(state.Preferences["b"].Tags,"保留");
                    foreach(Action write in new Action[]{()=>db.SavePreference(a),()=>db.RemovePreference("a")})
                    {
                        try{write();throw new Exception("未阻止覆盖异常记录");}
                        catch(InvalidDataException){}
                    }
                    db.SavePreference(new Preference{Id="b",Tags="允许更新"});
                    Eq(db.Preferences()["b"].Tags,"允许更新");
                    Eq(cmd.ExecuteScalar(),before);
                });
            foreach(string damage in new[]{"null","binary","empty","spaces","embedded-nul"})
                Case("D07 应用编号不可用时仍可启动，保留原始内容与其他偏好 "+damage,()=>{
                    string home=Dir("pref-key-"+damage);
                    using var db=new Store(home);
                    db.SavePreference(new Preference{Id="b",Tags="保留"});
                    using var con=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(home,"space.db"),Pooling=false}.ToString());
                    con.Open();
                    using var cmd=con.CreateCommand();
                    string key=damage switch{
                        "null"=>"NULL", "binary"=>"x'62'", "empty"=>"''", "spaces"=>"'  '", _=>"'b'||char(0)||'other'"
                    };
                    // 正文里的编号不能让异常行取得健康记录的身份。
                    cmd.CommandText="INSERT INTO preferences(app,doc) VALUES("+key+",json_object('Id','b','Tags','不应采用'))";
                    Eq(cmd.ExecuteNonQuery(),1);
                    cmd.CommandText="SELECT typeof(app)||hex(app)||hex(doc) FROM preferences WHERE rowid=last_insert_rowid()";
                    var before=cmd.ExecuteScalar();
                    var state=new StartupState(db,new FileIndex(db));
                    Require(db.HasDamagedPreferences && db.HasUnknownPreferenceOwner && !db.PreferenceDamaged("b"),"未隔离未知编号");
                    Eq(state.Preferences.Count,1);
                    Eq(state.Preferences["b"].Tags,"保留");
                    db.SavePreference(new Preference{Id="b",Tags="可更新"});
                    Eq(db.Preferences()["b"].Tags,"可更新");
                    Eq(cmd.ExecuteScalar(),before,"保留未知编号原文");
                });
            Case("D07 不允许保存内含空字符的应用编号",()=>{
                using var db=new Store(Dir("pref-invalid-save"));
                try{db.SavePreference(new Preference{Id="b\0different"});throw new Exception("写入了无效编号");}
                catch(ArgumentException){}
                try{db.RemovePreference("b\0different");throw new Exception("接受了无效编号");}
                catch(ArgumentException){}
                Eq(db.Preferences().Count,0);
            });
        }
        private static void DatabaseIdentityChecks()
        {
            foreach(string name in new[]{"space.db","index.db"})
            foreach(string suffix in new[]{"-journal","-wal","-shm"})
                Case("D07 保留只有日志的目录 "+name+suffix,()=>{
                    string home=Dir("orphan-"+name+suffix);
                    string file=Path.Combine(home,name);
                    File.WriteAllText(file+suffix,"keep");
                    bool refused=false;
                    try
                    {
                        using var db=new Store(home);
                        if(name=="index.db")using(new FileIndex(db).Write()){}
                    }
                    catch(IOException){refused=true;}
                    Require(refused && !File.Exists(file) && File.ReadAllText(file+suffix)=="keep");
                });
            Case("D07 已有资料库不借用其他文件的日志硬链接",()=>{
                string home=Dir("linked-log");
                using(var db=new Store(home))db.Set("original","ok");
                string other=Blob(Dir("linked-log-source"),"outside.bin",4096);
                byte[] before=File.ReadAllBytes(other);
                Require(CreateHardLinkW(Path.Combine(home,"space.db-wal"),other,IntPtr.Zero));
                try{using var db=new Store(home);throw new Exception("接受了外部日志");}
                catch(IOException){}
                Require(File.ReadAllBytes(other).SequenceEqual(before));
            });
            Case("D07 不写入通过硬链接指向另一份资料的主库",()=>{
                string source=Dir("linked-source"),dest=Dir("linked-dest");
                using(var own=new Store(source))own.Set("original","only");
                string path=Path.Combine(source,"space.db");
                var before=File.ReadAllBytes(path);
                Require(CreateHardLinkW(Path.Combine(dest,"space.db"),path,IntPtr.Zero));
                bool refused=false;
                try{using var other=new Store(dest);other.Set("original","changed");}
                catch(IOException){refused=true;}
                Require(refused && before.SequenceEqual(File.ReadAllBytes(path)),"已改动另一目录的主库");
            });
            foreach(int version in new[]{-1,0,1,2})
                Case("D07 不改变同名异库的日志模式及内容 "+version,()=>{
                    using var db=new Store(Dir("unrelated-index-"+version));
                    var index=new FileIndex(db);
                    using(var con=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=index.FileName,Pooling=false}.ToString()))
                    {
                        con.Open();
                        using var cmd=con.CreateCommand();
                        cmd.CommandText="CREATE TABLE unrelated(note TEXT); INSERT INTO unrelated VALUES('sample'); PRAGMA user_version="+version;
                        cmd.ExecuteNonQuery();
                    }
                    byte[] original=File.ReadAllBytes(index.FileName);
                    bool refused=false;
                    try{using var other=index.Write();}
                    catch(Exception e)when(e is IOException or SqliteException){refused=true;}
                    Require(refused && original.SequenceEqual(File.ReadAllBytes(index.FileName)),"同名库内容或日志模式已变动");
                });
            Case("D07 不占用预先存在的空索引文件，显式重建另选位置",()=>{
                using var db=new Store(Dir("zero-index"));
                var index=new FileIndex(db);
                string original=index.FileName;
                File.WriteAllBytes(original,Array.Empty<byte>());
                try{using var writer=index.Write();throw new Exception("空文件被占用");}
                catch(IOException){}
                Require(index.RecoverIfDamaged() && index.FileName!=original && new FileInfo(original).Length==0);
                using var fresh=index.Read();
                Eq(fresh.Text("PRAGMA integrity_check"),"ok");
            });
        }

        private static void PublicationRecoveryChecks()
        {
            foreach(string scenario in new[]{"time","batch","account","valid","legacy"})
                Case("R09 单卷恢复仅在校验和重新核算成功后生效 "+scenario,()=>{
                    string tree=Dir("scan-doc-tree-"+scenario);
                    var disk=Ntfs.VolumeAt(tree);
                    Blob(tree,"before.txt");
                    using var db=new Store(Dir("scan-doc-"+scenario));
                    var index=new FileIndex(db);
                    var first=index.Update(new Snapshot{Volumes={disk}},disk.Id,db.Preferences(),default,full:true,testRoot:tree);
                    var previous=db.Get("snapshot");
                    Blob(tree,"after.txt");
                    var next=index.Update(first,disk.Id,db.Preferences(),default,changed:new[]{tree},testRoot:tree);
                    var newer=next.Drive(disk.Id);
                    Eq(newer.Files,2L);
                    if(scenario=="batch")newer.LastFull++;
                    if(scenario=="time")newer.SweepTime=long.MaxValue;
                    if(scenario=="legacy")newer.LastFull=0;
                    db.Set("snapshot",previous);
                    using(var sql=index.Write())
                    {
                        sql.Exec("DELETE FROM publication");
                        sql.Exec("UPDATE scan SET doc=$1 WHERE g=$0",newer.Generation,SnapshotJson.Write(newer));
                        if(scenario=="account")sql.Exec("DROP INDEX markers");
                    }
                    var saved=db.ReadSnapshot();
                    var original=saved.Drive(disk.Id);
                    var stamp=original.SweepTime;
                    var revision=original.Revision;
                    index.Restore(saved);
                    var current=saved.Drive(disk.Id);
                    if(scenario is "valid" or "legacy")
                    {
                        Require(current.IndexError==null);
                        Eq(current.Revision,newer.Revision);Eq(current.Files,2L);
                        VolumeLedger.Verify(current);
                    }
                    else
                    {
                        Require(current.IndexError!=null,"不应接受损坏的单卷恢复副本");
                        Eq(current.Revision,revision);Eq(current.SweepTime,stamp);Eq(current.Files,1L);
                    }
                    Eq(db.Get("snapshot"),previous);
                });
            foreach(bool moreChanges in new[]{false,true})
                Case("R09 两库代号相同，另一批扫描不能替换或混入结果 "+moreChanges,()=>{
                    string path=Dir("scope-"+moreChanges),tree=Dir("same-tree-"+moreChanges);
                    var volume=Ntfs.VolumeAt(tree);
                    Blob(tree,"one.txt");
                    using var db=new Store(path);
                    var original=new FileIndex(db).Update(new Snapshot{Volumes={volume}},volume.Id,db.Preferences(),default,full:true,testRoot:tree);
                    Blob(tree,"foreign-only.txt");
                    using var other=new Store(Dir("independent-"+moreChanges));
                    var unrelated=new FileIndex(other);
                    var second=unrelated.Update(new Snapshot{Volumes={volume}},volume.Id,other.Preferences(),default,full:true,testRoot:tree);
                    if(moreChanges)second=unrelated.Update(second,volume.Id,other.Preferences(),default,changed:new[]{tree},testRoot:tree);
                    var prior=original.Drive(volume.Id);
                    Eq(prior.Generation,second.Drive(volume.Id).Generation);
                    Require(prior.LastFull!=second.Drive(volume.Id).LastFull);
                    string file="index-"+Guid.NewGuid().ToString("N")+".db";
                    File.Copy(unrelated.FileName,Path.Combine(path,file));
                    db.Set("indexFile",file);
                    var switched=new FileIndex(db);
                    bool refused=false;
                    try{switched.Search(new NavFrame{Volume=volume.Id,Query="foreign-only",Size=64},original,db.Preferences(),default);}
                    catch(IOException){refused=true;}
                    var saved=db.ReadSnapshot();
                    switched.Restore(saved);
                    var current=saved.Drive(volume.Id);
                    Console.WriteLine($"SWITCH refused={refused} files={current.Files} rev={current.Revision} blocked={current.IndexError!=null}");
                    Require(refused && current.NeedsCheck && current.IndexError!=null,"不应接受另一批扫描");
                    Eq(current.LastFull,prior.LastFull);Eq(current.Files,1L);
                    var repaired=switched.Update(saved,volume.Id,db.Preferences(),default,full:true,testRoot:tree);
                    Require(repaired.Drive(volume.Id).IndexError==null && repaired.Drive(volume.Id).Generation>prior.Generation);
                    Eq(repaired.Drive(volume.Id).Files,2L);
                });
            Case("R09 重建后代、修订重号且主库写入中断，恢复新索引",()=>{
                string home=Dir("republish"),tree=Dir("republish-files");
                var disk=Ntfs.VolumeAt(tree);
                Blob(tree,"before.txt");
                using(var db=new Store(home))
                {
                    var old=new FileIndex(db).Update(new Snapshot{Volumes={disk}},disk.Id,db.Preferences(),default,full:true,testRoot:tree);
                    db.Set("indexFile","index-"+Guid.NewGuid().ToString("N")+".db");
                    Blob(tree,"after.txt");
                    using var con=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(home,"space.db"),Pooling=false}.ToString());
                    con.Open();
                    using var fail=con.CreateCommand();
                    fail.CommandText="CREATE TRIGGER stop_publish BEFORE INSERT ON meta WHEN NEW.k='snapshot' BEGIN SELECT RAISE(ABORT,'R09-stop'); END";
                    fail.ExecuteNonQuery();
                    var updated=new FileIndex(db).Update(old,disk.Id,db.Preferences(),default,full:true,testRoot:tree);
                    Require(updated.Warnings.Contains(FileIndex.RecoveryWarning));
                    Eq(updated.Drive(disk.Id).Files,2L);
                    Eq(db.ReadSnapshot().Drive(disk.Id).Files,1L);
                }
                using var reopened=new Store(home);
                var state=new StartupState(reopened,new FileIndex(reopened));
                Eq(state.Data.Drive(disk.Id).Files,2L);
                Require(state.Data.Drive(disk.Id).IndexError==null);
                VolumeLedger.Verify(state.Data.Drive(disk.Id));
            });
            Case("R09 旧索引副本不能替换更新的主库快照",()=>{
                string home=Dir("stale"),tree=Dir("stale-files");
                var disk=Ntfs.VolumeAt(tree);
                Blob(tree,"before.txt");
                using var db=new Store(home);
                var index=new FileIndex(db);
                var one=index.Update(new Snapshot{Volumes={disk}},disk.Id,db.Preferences(),default,full:true,testRoot:tree);
                string stale="index-"+Guid.NewGuid().ToString("N")+".db";
                File.Copy(index.FileName,Path.Combine(home,stale));
                Blob(tree,"after.txt");
                var two=index.Update(one,disk.Id,db.Preferences(),default,changed:new[]{tree},testRoot:tree);
                Eq(two.Drive(disk.Id).Files,2L);
                db.Set("indexFile",stale);
                var current=new StartupState(db,new FileIndex(db)).Data.Drive(disk.Id);
                Eq(current.Revision,two.Drive(disk.Id).Revision);
                Eq(current.Files,2L);
                Require(current.IndexError!=null && current.NeedsCheck);
            });
        }
    }
}
