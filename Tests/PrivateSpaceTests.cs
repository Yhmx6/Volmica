using System;
using System.Linq;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void PrivateSpaceChecks()
        {
            Case("PV01 • 只按对象身份隐藏，跨盘仍计入原分类",()=>
            {
                SpaceLeaf Leaf(string id,string volume)=>new SpaceLeaf{Category=Kind.Game,Id=id,Name="同名游戏",Origin=volume,
                    Bytes=20,Source=new StoragePart{Owner=id,Title="同名游戏",Kind=Kind.Game,Bytes=20}};
                var a=Leaf("product:a","v1");var b=Leaf("product:a","v2");var c=Leaf("product:c","v1");
                var space=PrivateSpace.Read(Info.Json(new[]{PrivateItem.From(a,"v1")}),new Snapshot());
                Require(space.Active && space.Hidden(a,"v1") && space.Hidden(b,"v2") && !space.Hidden(c,"v1"));
                var group=SpaceNode.Group("demo",Kind.Game,new[]{a,b,c});
                var visible=group.VisibleTo(space,"v1");
                Require(visible.Items.Single()==c && visible.Bytes==60 && group.Items.Length==3 && group.Bytes==visible.Bytes);
                Require(SpaceNode.Group("demo",Kind.Game,new[]{a,b}).VisibleTo(space,"v1").Items.Length==0);
            });
            Case("PV02 • 同名替换、同盘改名和异盘文件分别处理",()=>
            {
                var entry=new CatalogEntry{Volume="volume",Key="identity",Path=@"V:\样本\记录.txt",Kind=Kind.Docs,Owner="area"};
                var item=PrivateItem.From(new SpaceLeaf{Source=entry.ToPart(),Category=Kind.Docs},"volume");
                var space=PrivateSpace.Read(Info.Json(new[]{item,item}),new Snapshot());
                Require(space.Items.Length==1 && space.Hidden(entry));
                Require(space.Path("volume",@"Z:\别处\新记录.txt",entry.Key));
                Require(!space.Path("another",entry.Path,entry.Key) && !space.Path("volume",entry.Path,"new-id"));
                Require(!space.Owner("area","volume"));
            });
            Case("PV03 • 只隐藏登记目录的子树，不匹配前缀相同的其他目录",()=>
            {
                var data=new Snapshot();
                var app=new Installed{Id="app1",Name="演示"};
                app.Roots.Add(new RootInfo{Path=@"V:\tools\reader",VolId="fixed"});
                data.Apps.Add(app);
                var space=new PrivateSpace(new[]{new PrivateItem{Owner=app.Id,Category=Kind.App,Name=app.Name}},data);
                Require(space.Path("fixed",@"Q:\Tools\Reader\logs\data.txt"));
                Require(!space.Path("fixed",@"V:\tools\reader2\logs\data.txt"));
                Require(!space.Path("other",@"V:\tools\reader\test.txt"));
            });
            Case("PV04 • 保护系统项、汇总和已损坏的偏好",()=>
            {
                Require(PrivateItem.From(new SpaceLeaf{Category=Kind.System,Source=new StoragePart{Owner="system"}},"v")==null);
                Require(PrivateItem.From(new SpaceLeaf{Category=Kind.App,Source=new StoragePart{Owner="more:aggregate"}},"v")==null);
                Require(!PrivateSpace.Read("",new Snapshot()).Active && !PrivateSpace.Read("[]",new Snapshot()).Damaged);
                foreach(string raw in new[]{"[","null","[null]","[{}]"})
                    Require(PrivateSpace.Read(raw,new Snapshot()).Damaged);
            });
        }
    }
}
