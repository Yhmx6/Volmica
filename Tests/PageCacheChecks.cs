namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void PageCacheChecks()
        {
            Case("CACHE01 • 标签快照按身份复用，编辑、迁移和位置更新使旧快照失效",()=>
            {
                using var db=new Store(Dir("标签快照"));
                var empty=db.FolderTags();
                Require(empty.Count==0 && object.ReferenceEquals(empty,db.FolderTags()));
                db.Tag("key1",@"C:\fake\1","草稿");
                var before=db.FolderTags();
                Require(!db.TagsCurrent(empty) && db.TagsCurrent(before));
                Eq(before["key1"].Tag,"草稿");
                db.Tag("key1",@"C:\fake\1","已完成");
                Eq(before["key1"].Tag,"草稿");
                Eq(db.FolderTags()["key1"].Tag,"已完成");
                db.ObserveTagLocations(new[]{new FileLabel{Entity="key1",Path=@"C:\fake\2"}});
                Eq(db.FolderTags()["key1"].Path,@"C:\fake\2");
                db.TransferTags(new[]{("key1","key2",@"D:\fake\3",true)});
                Require(!db.FolderTags().ContainsKey("key1") && db.FolderTags()["key2"].Tag=="已完成");
                db.Tag("key2","","");
                Eq(db.FolderTags().Count,0);
            });
            Case("CACHE02 • 合集清单不因重复添加失效，增删改均更新版本",()=>
            {
                using var db=new Store(Dir("合集版本"));
                int prior=db.CollectionVersion;
                void Changed()
                {
                    Require(db.CollectionVersion!=prior);
                    prior=db.CollectionVersion;
                }
                var id=db.NameCollection("草稿");
                Changed();
                db.NameCollection("成品",id);
                Changed();
                var entry=new CatalogEntry{Volume="vol",Key="key",Path=@"C:\fake\1"};
                Eq(db.AddMembers(id,new[]{entry}),1);
                Changed();
                Eq(db.AddMembers(id,new[]{entry}),0);
                Eq(db.CollectionVersion,prior);
                Eq(db.RemoveMembers(id,db.Members(id)),1);
                Changed();
                db.Dissolve(id);
                Changed();
            });
        }
    }
}
