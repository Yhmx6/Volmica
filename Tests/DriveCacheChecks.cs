using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void DriveCacheChecks()
        {
            Volume Sample(string id,int count)
            {
                var disk=new Volume{Id=id,Root=id+":\\",Format="NTFS",Online=true,Generation=1,
                    Total=1000,Free=1000-count,Available=1000-count,Measured=count};
                for(int i=0;i<count;i++)disk.Breakdown.Add(new StoragePart{
                    Kind=Kind.App,Owner=id+i,Title="应用 "+i,Bytes=1});
                return disk;
            }
            Case("DC01 • 预热与回访命中，容量、索引、身份、偏好和隐私变化淘汰旧图",()=>{
                var snapshot=new Snapshot{Volumes={Sample("X",26),Sample("Y",28)}};
                var settings=new Dictionary<string,Preference>{{"X0",new Preference{Id="X0"}}};
                var cache=new DriveMapCache();
                DriveData Get(string id)=>cache.Read(snapshot,settings,PrivateSpace.Empty,id);
                var initial=Get("X");
                Require(cache.WarmNext(snapshot,settings,PrivateSpace.Empty,"X"));
                Require(!cache.WarmNext(snapshot,settings,PrivateSpace.Empty,"X"));
                Require(initial==Get("X") && initial.Group(Kind.App).Items.Length==26);
                var combined=Get(VolumeScreen.EveryDisk);
                var unaffected=Get("Y");
                var x=snapshot.Volumes[0];
                x.Free--;
                var current=Get(VolumeScreen.EveryDisk);
                Require(!initial.Reusable && !combined.Reusable && current.Disk.Free==combined.Disk.Free-1);
                Require(unaffected.Reusable && Get("Y")==unaffected && Get(VolumeScreen.EveryDisk)==current);
                var refreshed=Get("X");
                x.Available--;
                Require(Get("Y")==unaffected && !current.Reusable && !refreshed.Reusable);
                refreshed=Get("X");
                x.Total++;
                Require(Get("Y")==unaffected && Get("X")!=refreshed);
                var prior=Get("X");
                x.Revision++;
                x.Free--;
                Require(Get("X")!=prior && Get("Y")!=unaffected);
                prior=Get("X");
                x.Breakdown[0].Title="重命名";
                Require(Get("X")!=prior && Get("X").Group(Kind.App).Items.Any(i=>i.Name=="重命名"));
                prior=Get("X");
                settings["X0"].Tags="自定义";
                Require(Get("X")!=prior);
                var privacy=new PrivateSpace(new[]{new PrivateItem{Owner="X0",Volume="",Key=""}});
                var hidden=cache.Read(snapshot,settings,privacy,"X");
                Require(hidden.Group(Kind.App).Items.Length==25 && Get("X").Group(Kind.App).Items.Length==26);
                prior=Get("X");
                snapshot.Volumes[0]=Sample("X",26);
                Require(Get("X")!=prior);
                cache.Clear();
                Require(!current.Reusable);
            });
            Case("DC02 • 概览和 26 / 28 项同盘回访复用原层，菜单、点击和布局不串盘",()=>{
                var snapshot=new Snapshot{Volumes={Sample("X",26),Sample("Y",28)}};
                var settings=new Dictionary<string,Preference>();
                var cache=new DriveMapCache();
                var map=new DiskCanvas();
                int connections=0,clicks=0;
                SpaceNode opened=null;
                map.Connect=tile=>connections++;
                map.Open=node=>{opened=node;clicks++;};
                PileLayer Go(string id,bool apps)
                {
                    var data=cache.Read(snapshot,settings,PrivateSpace.Empty,id);
                    map.FitAll=apps;map.Automatic=apps;map.ExpandedLayout=apps;
                    if(apps)map.ShowPage(data,Kind.App,data.Group(Kind.App).Items,"",false,false);
                    else{map.PageObjects=null;map.Bind(data,"",false,null,"",false);}
                    map.Measure(new Size(1280,640));
                    map.Arrange(new Rect(0,0,1280,640));
                    return map.Layer;
                }
                var home=Go("X",false);
                Go("Y",false);
                Require(Go("X",false)==home);
                var apps=Go("X",true);
                var tile=map.Tiles[0];
                var slot=tile.Spot.Slot;
                int before=connections;
                var other=Go("Y",true);
                Require(other!=apps && map.Tiles.Count==28);
                Require(Go("X",true)==apps && map.Tiles.Count==26 && map.Tiles[0]==tile);
                Require(connections==before+28 && tile.Spot.Slot==slot);
                tile.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent,tile));
                Require(clicks==1 && opened==tile.Node && opened.Leaf.Id.StartsWith("X"));
                Require(Go("Y",true)==other);
                snapshot.Volumes[1].Free--;
                Require(Go("X",true)==apps && map.Tiles[0]==tile);
                Require(Go("Y",true)!=other);
                snapshot.Volumes[1].Online=false;
                Require(Go("X",true)!=apps);
                map.DropDriveLayers();
                Require(Go("Y",true)!=other);
            });
        }
    }
}
