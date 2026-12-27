using System;
using System.Windows;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void GlassOpticsChecks()
        {
            Case("GL01 • 透光调节不改变底图，镀色层连续减弱",()=>
            {
                foreach(var preset in MapFinish.Backgrounds)
                foreach(int frost in new[]{0,58,100})
                {
                    var finish=new MapFinish{Mode=preset.Key,FrostLevel=frost};
                    double baseVeil=finish.Veil,prior=1.1;
                    for(int i=0;i<=100;i++)
                    {
                        finish.Transparency=i;
                        Require(finish.Veil==baseVeil && finish.Coating>=0 && finish.Coating<=1 && finish.Coating<prior);
                        prior=finish.Coating;
                    }
                    Require(finish.Coating==0);
                }
            });
            Case("GL02 • 照片明暗保护保持渐变次序，正常亮度不变",()=>
            {
                foreach(bool dark in new[]{true,false})
                {
                    double pivot=dark?0:255,previous=-1;
                    for(int channel=0;channel<256;channel++)
                    {
                        double k=Glass.Exposure(channel,dark);
                        double next=pivot+(channel-pivot)*k;
                        Require(next>=previous && k>=0 && k<=1);
                        Require(dark?next<=105:next>=154);
                        if(Math.Abs(channel-pivot)<=60)Require(next==channel);
                        previous=next;
                    }
                }
            });
            Case("GL03 • 滚动时透镜跟随方块，光轴对应原背景坐标",()=>
            {
                var o=new Point(-18,-97);
                var paper=new Size(1510,970);
                foreach(double z in new[]{GlassField.Magnification,GlassField.Shoulder})
                foreach(double scroll in new[]{0,37.6,302,1100.4,26712812.8})
                {
                    var r=new Rect(321,scroll+46.9,258.2,178.4);
                    var viewport=Glass.Project(r,o,paper,z);
                    var x=r.X+r.Width*.5;
                    var y=r.Y+r.Height*.5;
                    Require(Math.Abs((x-viewport.X)/z-(x-o.X))<.00001);
                    Require(Math.Abs((y-viewport.Y-z*scroll)/z-(y-scroll-o.Y))<.00001);
                    Require(viewport.Width>paper.Width && viewport.Height>paper.Height);
                }
            });
        }
    }
}
