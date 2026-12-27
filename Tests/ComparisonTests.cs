using System.Collections.Generic;
using System.Linq;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        internal static void ComparisonDataChecks()
        {
            var snapshot=new Snapshot();
            var prefs=new Dictionary<string,Preference>();
            var disk=new Volume{Id="demo:compare",Root=@"Q:\",Online=true,Format="NTFS",
                Generation=1,Total=1000,Free=100,Measured=900};
            snapshot.Volumes.Add(disk);
            disk.Breakdown.Add(new StoragePart{Kind=Kind.Game,Owner="g1",Title="同名",Bytes=510});
            disk.Breakdown.Add(new StoragePart{Kind=Kind.App,Owner="a1",Title="同名",Bytes=210});
            disk.Breakdown.Add(new StoragePart{Kind=Kind.App,Owner="a2",Title="小工具",Bytes=105});
            disk.Breakdown.Add(new StoragePart{Kind=Kind.App,Owner="a3",Title="输入",Bytes=70});
            disk.Breakdown.Add(new StoragePart{Kind=Kind.Project,Owner="p1",Title="项目",Bytes=5});
            DriveData View()=>new DriveData(disk,snapshot,prefs);
            Case("CMP01 • 分类按标识过滤，尾块和同名项不混入其他品类，根层仍显示整盘",()=>
            {
                var view=View();
                Require(view.PrepareComparison("")=="" && view.Group("")==null && view.Primary.Count==3);
                foreach(string category in new[]{Kind.App,Kind.Game,Kind.Project})
                {
                    Require(view.PrepareComparison(category)=="");
                    var nodes=DriveData.Visible(view.Group(category),2);
                    Require(nodes.SelectMany(n=>n.Items).All(x=>x.Category==category));
                    Eq(nodes.Sum(n=>n.Bytes??0),disk.Breakdown.Where(x=>x.Kind==category).Sum(x=>x.Bytes));
                    if(category==Kind.App)Require(nodes.Last().Key=="tail");
                }
            });
            Case("CMP04 • 分类合计按在线盘去重，不计离线盘、无容量盘或其他分类",()=>
            {
                DriveData Copy(string id,bool online,long total)
                {
                    var other=disk.Copy();
                    other.Id=id;other.Online=online;other.Total=total;
                    return new DriveData(other,snapshot,prefs);
                }
                var page=new[]{View(),View(),Copy("offline",false,1000),Copy("unknown",true,0),Copy("demo:other",true,1000)};
                var (count,bytes,partial)=DriveData.ComparisonTotal(page,Kind.Game);
                Require(count==2 && bytes==1020 && !partial);
                Require(DriveData.ComparisonTotal(page,Kind.Docs).bytes==0);
                Require(DriveData.ComparisonTotal(page.Where(c=>!c.Disk.Online),Kind.Game).bytes==null);
            });
            Case("CMP02 • 空分类保留当前层，离线、待核对、未扫描不视为零占用",()=>
            {
                void Empty(string reason)
                {
                    var view=View();
                    Require(view.PrepareComparison(Kind.Docs).Contains(reason));
                    if(reason!="暂无")Require(DriveData.ComparisonTotal(new[]{view},Kind.Docs).bytes==null);
                    var group=view.Group(Kind.Docs);
                    Require(group!=null && group.Items.Length==0 && DriveData.Visible(group,5).Count==0);
                }
                Empty("暂无");
                disk.Online=false;
                Empty("离线");
                disk.Online=true;disk.IndexError="测试";
                Empty("核对");
                disk.IndexError=null;disk.Generation=0;
                Empty("尚未扫描");
                disk.Generation=2;
                disk.Breakdown.Add(new StoragePart{Kind=Kind.Docs,Owner="d",Title="文档",Bytes=1});
                var refreshed=View();
                Require(refreshed.PrepareComparison(Kind.Docs)=="" && refreshed.Group(Kind.Docs).Bytes==1);
            });
        }
    }
}
