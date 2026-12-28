using System;
using System.IO;
using System.Linq;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void PrivacyReliabilityChecks()
        {
            Case("R06 • 隐私复核隔离样本",PrivacyReviewCases);
            Case("R07 • 自建目录经改名入口后子文件记录同步",()=>{
                var root=Dir("R07-rename");
                var source=MakeFolder(root,"before");
                var path=Blob(source,"inside.txt",1024);
                var disk=Ntfs.VolumeAt(root);
                var key=Ntfs.TryTag(path);
                using var db=new Store(Dir("R07-rename-db"));
                var data=new Snapshot{Volumes={disk}};
                var sink=new NoBin{Refuse=true};
                var worker=new Transfers(db,new FilePolicy(data,db.DirectoryPath,new CacheBook(Dir("R07-empty"),false)),sink);
                PrivateSpace.Empty.Update(db,data,new PrivateItem{Volume=disk.Id,Key=key,Location=PrivateItem.Relative(path),
                    Category=Kind.Docs,Name="inside.txt"},false);
                db.Tag(key,path,"sample");
                var job=worker.NameChange(root,disk.Id,Ntfs.TryTag(root),"after",source,Ntfs.TryTag(source),default);
                string target=Path.Combine(root,"after","inside.txt");
                Eq(job.State,"已完成");Eq(sink.Calls,0);Eq(Ntfs.TryTag(target),key);
                Eq(PrivateSpace.Read(db.Get(PrivateSpace.Setting),data).Items.Single().Location,PrivateItem.Relative(target));
                Eq(db.TaggedFiles().Single().Path,target);
            });
            Case("R07 • 按工程根身份跟随，数据库事务失败后可重试",()=>{
                using var db=new Store(Dir("R07-project"));
                var project=new PrivateItem{Name="old",Category=Kind.Project,Owner="project:before"};
                PrivateSpace.Empty.Update(db,null,project,false);
                var folder=new CatalogEntry{Volume="from",Path=@"V:\old",Folder=true,Key="before",Kind=Kind.Project};
                var shelf=db.NameCollection("test");
                db.AddMembers(shelf,new[]{folder});
                db.Tag(folder.Key,folder.Path,"sample");
                db.SaveReviews(new[]{new ReviewRule{Key=folder.Key,Volume=folder.Volume,Owner=project.Owner,Kind=Kind.Project}});
                var move=new PlanItem{Source=folder.Path,Target=@"W:\new",SourceVolume=folder.Volume,Submitted=true,
                    Recycled=true,Folder=true,Step=ItemStep.Complete,Files={new ManifestFile{Folder=true,Key=folder.Key,NewKey="after"}}};
                void Script(string sql)
                {
                    using var db2=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{
                        DataSource=Path.Combine(db.DirectoryPath,"space.db"),Pooling=false}.ToString());
                    db2.Open();
                    using var cmd=db2.CreateCommand();cmd.CommandText=sql;cmd.ExecuteNonQuery();
                }
                Script("CREATE TRIGGER pause_review BEFORE INSERT ON review_log BEGIN SELECT RAISE(ABORT,'fixture'); END;");
                try{db.FinishMapping(move,"to");throw new Exception("模拟失败未生效");}
                catch(Microsoft.Data.Sqlite.SqliteException e) when(e.SqliteErrorCode==19){}
                Require(PrivateSpace.Read(db.Get(PrivateSpace.Setting),null).Owner(project.Owner));
                Eq(db.Members(shelf).Single().Identity,folder.Identity);Eq(db.TaggedFiles().Single().Entity,folder.Key);
                Script("DROP TRIGGER pause_review");
                db.FinishMapping(move,"to");
                var privacy=PrivateSpace.Read(db.Get(PrivateSpace.Setting),null);
                Require(privacy.Owner("project:after") && !privacy.Owner(project.Owner));
                Eq(db.Reviews("to").Single().Owner,"project:after");
                Eq(db.Members(shelf).Single().Identity,"to|after");Eq(db.TaggedFiles().Single().Entity,"after");
            });
            Case("R07 • 跨盘父目录移动、重复映射与重启",()=>PrivacyMove(false));
            Case("R07 • 同盘改名更新名称与相对路径",()=>PrivacyMove(true));
        }

        private static void PrivacyReviewCases()
        {
            string root=Dir("R06");
            for(int i=0;i<4;i++)Blob(MakeFolder(root,"set"+i),"sample.txt",8192*(i+1));
            using var db=new Store(Dir("R06-db"));
            var index=new FileIndex(db);
            var disk=Ntfs.VolumeAt(root);
            var data=index.Update(new Snapshot{Volumes={disk}},disk.Id,db.Preferences(),default,full:true,testRoot:root);
            ReviewTarget[] Read(string key=null)=>index.ReviewCandidates(data,disk.Id,"deep",0,15,default,key);
            var all=Read();
            Eq(all.Length,4);
            var first=all[0];
            PrivateItem Hide(ReviewTarget t)=>new PrivateItem{Name=Path.GetFileName(t.Path),Category=Kind.Project,
                Volume=t.Volume,Key=t.Key,Location=PrivateItem.Relative(t.Path)};
            void Set(params PrivateItem[] items)=>db.Set(PrivateSpace.Setting,Info.Json(items));
            Case("R06a • 整页隐藏后仍可找到下一页，单项、异卷与恢复",()=>{
                Set(Hide(first),Hide(all[1]));
                bool more=false;
                ReviewTarget[] Page(int page)=>index.ReviewCandidates(data,disk.Id,"deep",page,2,default,remaining:v=>more=v);
                Eq(Page(0).Length,0);Require(more);
                Eq(Page(1).Length,2);Require(!more);
                Eq(Read(first.Key).Length,0);
                var elsewhere=Hide(first);elsewhere.Volume="other";
                Set(elsewhere);Eq(Read(first.Key).Length,1);
                Set();Eq(Read().Length,4);
            });
            Case("R06b • 隐藏归属、登记根路径及子文件不得贡献摘要",()=>{
                Require(!string.IsNullOrEmpty(first.Owner));
                Set(new PrivateItem{Owner=first.Owner,Volume=disk.Id,Name="样本",Category=Kind.Project});
                Eq(Read(first.Key).Length,0);
                data.Apps.Add(new Installed{Id="sample-app",Name="Steam",Roots={new RootInfo{VolId=disk.Id,Path=first.Path}}});
                Set(new PrivateItem{Owner="sample-app",Name="Steam",Category=Kind.App});
                Eq(Read(first.Key).Length,0);
                Set(new PrivateItem{Volume=disk.Id,Key=Ntfs.TryTag(Path.Combine(first.Path,"sample.txt")),Name="sample.txt",Category=Kind.Docs});
                Eq(Read(first.Key).Length,0);
                Set();Eq(Read(first.Key).Length,1);
            });
            void Check(string name,Action<AnalysisQueue,FakeAi,AiSettings,ReviewTarget> action)=>Case(name,()=>{
                Set();index.ClearAi();
                var mock=new FakeAi();
                var cfg=LocalConfig();cfg.Save(db,"");
                action(new AnalysisQueue(db,index,mock),mock,cfg,Read(first.Key).Single());
            });
            Check("R06c • 确认前隐藏阻断整批，无调用或预扣",(q,m,c,t)=>{
                var plan=q.Preview(c,Read());Set(Hide(t));
                int before=db.Spending().Requests;
                Blocked(()=>q.Execute(c,plan,plan.Permit,default));Eq(m.Calls,0);Eq(db.Spending().Requests,before);
            });
            Check("R06d • 迟到结果丢弃且不写缓存",(q,m,c,t)=>{
                var plan=q.Preview(c,new[]{t});m.Late=()=>Set(Hide(t));
                Blocked(()=>q.Execute(c,plan,plan.Permit,default));Eq(m.Calls,1);
                Require(index.Cached(t.Hash(c))==null && plan.Items.Single().Decision==null);
            });
            Check("R06e • 退避期间隐藏阻止第二次发送",(q,m,c,t)=>{
                var plan=q.Preview(c,new[]{t});m.Codes.Enqueue(429);m.Late=()=>Set(Hide(t));
                Blocked(()=>q.Execute(c,plan,plan.Permit,default));Eq(m.Calls,1);
            });
            Check("R06f • 缓存预览和确认分别检查，恢复后可复用",(q,m,c,t)=>{
                var plan=q.Preview(c,new[]{t});q.Execute(c,plan,plan.Permit,default);
                var cached=q.Preview(c,new[]{t});Eq(cached.Reused,1);
                Set(Hide(t));Blocked(()=>q.Preview(c,new[]{t}));Blocked(()=>q.Execute(c,cached,cached.Permit,default));
                Set();var again=q.Preview(c,Read(first.Key));q.Execute(c,again,again.Permit,default);
                Eq(again.Reused,1);Eq(m.Calls,1);
            });
            Case("R06g • 文件问答确认前隐藏不发送，恢复后允许",()=>{
                Set();
                var cfg=LocalConfig();cfg.Save(db,"");
                var stub=new AnswerStub();
                string path=Path.Combine(first.Path,"sample.txt");
                var file=new FileBrief(path,false,1024,Kind.Docs,"",Ntfs.TryTag(path));
                FileQuestion Ask()=>new FileQuestion(cfg,file,"用途",true);
                var question=Ask();
                Set(new PrivateItem{Volume=disk.Id,Key=file.Key,Name=file.Name,Category=file.Category});
                Blocked(()=>question.Send(db,stub,true,default).GetAwaiter().GetResult());Eq(stub.Calls,0);
                Set();Ask().Send(db,stub,true,default).GetAwaiter().GetResult();Eq(stub.Calls,1);
            });
            Case("R06h • 隐私清单损坏时停止复核，保留原记录",()=>{
                db.Set(PrivateSpace.Setting,"[");
                Blocked(()=>Read());Eq(db.Get(PrivateSpace.Setting),"[");
            });
            Set();Eq(db.Jobs().Count,0);Eq(db.Reviews().Count,0);
        }

        private static void PrivacyMove(bool local)
        {
            var root=Dir(local?"R07-local":"R07-cross");
            string volume=local?"from":"to",key=local?"old":"new";
            var file=new CatalogEntry{Volume="from",Path=local?@"V:\a.txt":@"V:\a\s.txt",Key="old",Kind=Kind.Docs};
            var item=new PlanItem{Submitted=true,SourceVolume=file.Volume,Source=local?file.Path:@"V:\a",
                Target=local?@"V:\b.txt":@"W:\b",Folder=!local};
            if(!local)item.Files.Add(new ManifestFile{Folder=true,Key="parent",NewKey="new-parent"});
            var row=new ManifestFile{Key=file.Key,NewKey=key,Relative=local?"":"s.txt"};
            item.Files.Add(row);
            string path=row.Original(item.Target);
            string shelf;
            using(var db=new Store(root))
            {
                var hidden=new PrivateItem{Name=file.Name,Volume=file.Volume,Key=file.Key,Category=file.Kind,Location=PrivateItem.Relative(file.Path)};
                PrivateSpace.Empty.Update(db,new Snapshot(),hidden,false);
                db.Tag(file.Key,file.Path,"test");
                shelf=db.NameCollection("test");db.AddMembers(shelf,new[]{file});
                db.SetLink(file,new CatalogEntry{Volume=file.Volume,Path=@"V:\other",Key="other"},"manual");
                db.SaveReviews(new[]{new ReviewRule{Key=file.Key,Volume=file.Volume,Kind=file.Kind,Owner="manual",Title="sample"}});
                if(!local)
                {
                    foreach(var step in new[]{ItemStep.Complete,ItemStep.Retained})
                    {
                        item.Step=step;db.FinishMapping(item,volume);
                        var space=PrivateSpace.Read(db.Get(PrivateSpace.Setting),null);
                        Require(space.Entity(file.Volume,file.Key) && !space.Entity(volume,key));
                        Eq(db.Members(shelf).Single().Identity,file.Identity);
                        Eq(db.LinkRules(file.Identity).Count,1);Eq(db.Reviews(volume).Count,0);
                    }
                }
                item.Step=ItemStep.Complete;item.Relocated=local;item.Recycled=!local;
                db.FinishMapping(item,volume);db.FinishMapping(item,volume);
            }
            using var reopened=new Store(root);
            var privacy=PrivateSpace.Read(reopened.Get(PrivateSpace.Setting),null);
            Require(privacy.Entity(volume,key) && (local || !privacy.Entity(file.Volume,file.Key)));
            Eq(privacy.Items.Single().Location,PrivateItem.Relative(path));Eq(privacy.Items.Single().Name,Path.GetFileName(path));
            Require(!privacy.Path(volume,path,"replacement") && !privacy.Path(file.Volume,file.Path,"replacement"));
            Eq(reopened.TaggedFiles().Single().Path,path);Eq(reopened.FileTags()[key],"test");
            Eq(reopened.Members(shelf).Single().LastPath,path);Eq(reopened.LinkRules(volume+"|"+key).Single().From.Path,path);
            Eq(reopened.Reviews(volume).Single().Key,key);Eq(reopened.Integrity(),"ok");
        }
    }
}
