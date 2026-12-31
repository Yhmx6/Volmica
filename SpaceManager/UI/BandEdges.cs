using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace SpaceManager
{
    internal sealed partial class SpaceTile
    {
        // 游戏的柔化底色由单个图块独享。应用图标会在多个图块间复用，不能在此并行写入。
        internal Frost GameBacking=>Node.Category==Kind.Game && logo!=null &&
            frost is { FollowIcon:false, Compact:false } ? frost : null;

        internal GlassLens EdgeForBand(out Color tint)
        {
            tint=default;
            if(Line || Overview || Lifted || DeferredFace || PendingApp || appFace!=null || Node.Leaf==null ||
                logo!=null && visualEntry!=null || CanvasOwner?.Expanded==null || CanvasOwner.Resizing)return null;
            bool location=Node.Leaf.Source is StoragePart || Node.Leaf.App==null;
            bool plain=Tail || location && Node.Category is not (Kind.Game or Kind.Project or Kind.App);
            RefreshTint();
            tint=TilePigment(plain,false,false);
            return lens??=new GlassLens();
        }
    }

    internal sealed partial class GlassLens
    {
        // 滚动区的底图由视口统一折射，方块银边只依赖几何、绝对坐标和颜色。
        // 先在 UI 线程取齐这些值，工作线程不访问控件、底片、图标或界面缓存。
        private struct BandEdge
        {
            internal (Rect area,double radius,double scale,Color tint,bool dark,bool crystal) Key;
            internal ImageSource Image;
            internal Frost Backing;
            internal bool HasEdge;
            internal int Bytes;
            internal void Render()
            {
                try
                {
                    if(!HasEdge)Image=CreateEdge(Key.area,Key.radius,Key.scale,Key.tint,Key.dark,null,false,out Bytes);
                    Backing?.Surface(Key.area.Width,Key.area.Height,Key.dark);
                }
                catch(Exception ex) when(ex is ArgumentException or InvalidOperationException or NotSupportedException or
                    System.Runtime.InteropServices.COMException)
                {
                    // 由原有单块绘制路径重试。
                    Image=null;
                }
            }
        }

        internal static void PrepareBand(IList<SpaceTile> tiles,TileSpot[] slots,double dpi)
        {
            var finish=MapFinish.For(tiles[0]);
            if(finish?.Shine==0 || Desk.Dark && finish!=null)return;
            var edges=plainEdges??=new EdgeCache(3*1024*1024,192);
            var jobs=new BandEdge[tiles.Count];
            var targets=new GlassLens[tiles.Count];
            int count=0;
            bool dark=Desk.Dark;
            for(int i=0;i<tiles.Count;i++)
            {
                var area=slots==null?tiles[i].Spot.Square:slots[i].Square;
                if(Math.Min(area.Width,area.Height)<16)continue;
                var tile=tiles[i];
                var target=tile.EdgeForBand(out var tint);
                if(target==null)continue;
                area.Offset(tile.CanvasOwner.Region.Left,tile.CanvasOwner.Region.Top);
                double scale=EdgeScale(area,dpi),radius=GlassArt.Corner(area);
                var key=(area,radius,scale,tint,dark,false);
                bool cached=target.rim!=null && target.cache==(area,radius,scale,tint,dark,null,null) ||
                    edges.TryEdge(key,out _);
                var backing=finish?.Opaque==true?null:tile.GameBacking;
                if(cached && backing==null)continue;
                jobs[count]=new BandEdge{Key=key,Backing=backing,HasEdge=cached};
                targets[count++]=target;
            }
            if(count<6)return;
            int workers=Environment.ProcessorCount>=8?4:2;
            Parallel.For(0,workers,worker=>
            {
                for(int i=worker;i<count;i+=workers)jobs[i].Render();
            });
            for(int i=0;i<count;i++)
            {
                ref var job=ref jobs[i];
                if(job.Image==null || !job.Image.IsFrozen)continue;
                var k=job.Key;
                targets[i].rim=job.Image;
                targets[i].cache=(k.area,k.radius,k.scale,k.tint,k.dark,null,null);
                edges.KeepEdge(k,job.Image,job.Bytes);
            }
        }
    }
}
