using System;
using System.Windows;
using System.Windows.Media;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void DriveSlideChecks()
        {
            Case("SL11 • 滚动应用只补偿首屏等待，最长等待仍保留完整的收尾段", () =>
            {
                double previous=1;
                for(int ms=0;ms<=800;ms++)
                {
                    double rate=GlassTransition.AppOpeningRate(ms);
                    Require(rate>=previous && rate<=4d/3 && double.IsFinite(rate));
                    double duration=GlassTransition.OpenDuration/rate;
                    Require(Math.Abs(duration-Math.Max(228,283-ms))<1e-7);
                    previous=rate;
                }
            });
            Case("SL10 • 分类首屏迟到时共同调速，普通布局的动效时长不变", () =>
            {
                double previous=1;
                for(int ms=0;ms<=800;ms++)
                {
                    double rate=GlassTransition.OpeningRate(ms);
                    Require(rate>=previous && rate<=4d/3 && double.IsFinite(rate));
                    if(ms<=120)Eq(rate,1d);
                    if(ms>=196)Eq(rate,4d/3);
                    if(ms>120 && ms<196)Require(Math.Abs(ms+GlassTransition.OpenDuration/rate-424)<1e-7);
                    previous=rate;
                }
            });
            Case("SL09 • 迟到的首帧不再重新消耗整个切盘周期，正常帧保持原节奏", () =>
            {
                foreach(double travel in new[]{112d,198d,312d})
                {
                    double duration=DriveSlide.Duration*travel/DriveSlide.Travel;
                    foreach(int hz in new[]{30,60,90,120,144,165,240})
                    {
                        double tick=1000.0/hz;
                        foreach(double wait in new[]{0d,tick,64d,128d,285d,510d,625d,890d})
                        {
                            double last=-1;
                            for(int i=0;i<2*hz;i++)
                            {
                                double frame=i*tick;
                                double ms=DriveSlide.AnimationTime(frame,wait,travel);
                                Require(ms>=last && double.IsFinite(ms));
                                if(wait<=64)Require(Math.Abs(ms-frame*DriveSlide.Travel/travel)<1e-7);
                                if(i==0 && wait<duration+64)Require(ms==0);
                                if(frame+wait>=duration+65)Require(ms>=DriveSlide.Duration);
                                last=ms;
                            }
                        }
                    }
                }
            });
            Case("SL01 • 切盘朝向、进度、画面接缝与终点",()=>{
                double before=0;
                for(int ms=0;ms<=DriveSlide.Duration;ms++)
                {
                    double f=DriveSlide.Progress(ms);
                    Require(f>=before && f<=1);
                    before=f;
                    foreach(int sign in new[]{-1,1})
                    {
                        double a=sign*1370*(1-f),b=a-sign*1370;
                        Require(Math.Abs(a-b-sign*1370)<1e-7);
                    }
                }
                Require(DriveSlide.Progress(-1)==0 && before==1);
                Require(DriveSlide.Travel==312 && DriveSlide.Duration==504);
                Require(DriveSlide.Progress(156)==.5 && DriveSlide.Progress(312)==1);
                Require(DriveSlide.Progress(202)<.8 && DriveSlide.Contact(231,1,0,144,110).IsIdentity);
            });
            Case("SL03 • 进出双方轻甩、短距离折返衰减，只有入场块落位回弹", () =>
            {
                foreach(var size in new[]{new Size(28,24),new Size(155,132),new Size(640,402)})
                foreach(double x in new[]{0,.3,.5,1})
                foreach(bool landing in new[]{false,true})
                {
                    var center=new Point(size.Width/2,size.Height/2);
                    double dx(int t, double strength=1) =>
                        DriveSlide.Sway(t,1,x,size,strength,landing).Transform(center).X-center.X;
                    Require(dx(132)>.25 && Math.Abs(dx(132,.5)*2-dx(132))<1e-8);
                    bool compressed=false, rebound=false;
                    double prev=0;
                    for(int ms=0;ms<=DriveSlide.Duration;ms++)
                    {
                        var a=DriveSlide.Sway(ms,1,x,size,1,landing);
                        var b=DriveSlide.Sway(ms,-1,1-x,size,1,landing);
                        var shift=a.Transform(center)-center;
                        var mirror=b.Transform(center)-center;
                        Require(Math.Abs(shift.X+mirror.X)<1e-7 && Math.Abs(shift.Y)<1e-7);
                        Require(Math.Abs(a.M12+b.M12)<1e-7 && Math.Abs(a.M12)<.017);
                        Require(Math.Abs(shift.X)<=10.501 && Math.Abs(shift.X-prev)<.34);
                        if(ms==0 || ms==DriveSlide.Duration)Require(a.IsIdentity);
                        if(ms>=232 && shift.X<-.15)compressed=true;
                        if(compressed && shift.X>.05)rebound=true;
                        prev=shift.X;
                    }
                    Require(landing==compressed && landing==rebound);
                }
                Require(DriveSlide.Contact(274,1,0,120,90).M11<1 && DriveSlide.Contact(274,1,1,120,90).IsIdentity);
                var large = new Size(620,420);
                double NearEdge(int ms) => DriveSlide.Sway(ms,1,.8,large,1,true,4,8)
                    .Transform(new Point(310,210)).X-310;
                Require(NearEdge(85)<NearEdge(154) && NearEdge(210)<NearEdge(154) && NearEdge(154)<=3.101);
            });
            Case("SL04 • 切盘时保留贴边余量，前冲和反弹均能看清", () =>
            {
                var box = new Size(185,150);
                var center = new Point(92.5,75);
                double X(int ms, double room=20) =>
                    DriveSlide.Sway(ms,1,.5,box,1,true,room,8).Transform(center).X-center.X;
                Require(X(142)>7.5 && X(142)<7.7 && X(142,2.9)<2.001);
                Require(DriveSlide.Sway(142,1,.5,box,1,true,8,8).M12>.016);
                Require(X(310)<-5.9 && X(310)>-6.4);
                Require(X(392)>3.5 && X(392)<3.86);
                Require(X((int)DriveSlide.Duration)==0);
            });
            Case("SL05 • 滑动后方块先压再弹，幅度增加且回程放慢", () =>
            {
                var box = new Size(185,150);
                var center = new Point(92.5,75);
                double Offset(int ms) => DriveSlide.Sway(ms,1,.5,box,1,true,8,8).Transform(center).X - center.X;
                double rebound = 0, fastest = 0;
                int crest = 0;
                for (int t = (int)DriveSlide.Travel; t <= DriveSlide.Duration; t++)
                {
                    double current = Offset(t);
                    if (current > rebound) { rebound = current; crest = t; }
                    fastest = Math.Max(fastest, Math.Abs(current - Offset(t-1)));
                }
                Require(Offset((int)DriveSlide.Travel) < -5.7 && rebound > 3.7 && rebound < 3.86);
                Require(crest >= DriveSlide.Travel + 75 && crest <= DriveSlide.Travel + 90);
                Require(fastest < .130 && Offset(420) > .5 && Offset((int)DriveSlide.Duration) == 0);
                // 最后一列不能把较快的入射速度带到页面停稳之后。
                for (int col=0; col<=20; col++)
                {
                    double X(int t) => DriveSlide.Sway(t,1,col/20d,box,1,true,8,8).Transform(center).X;
                    for (int t=(int)DriveSlide.Travel;t<=DriveSlide.Duration;t++)
                        Require(Math.Abs(X(t)-X(t-1)) < .130);
                }
            });
            Case("SL07 • 落位的前冲和反弹更明显，速度与原行程保持克制", () =>
            {
                var size = new Size(200,160);
                var center = new Point(100,80);
                double X(int t) => DriveSlide.Sway(t,1,.5,size,1,true).Transform(center).X - center.X;
                Require(X(290) < -7 && X(400) > 3.5);
                Require(DriveSlide.Travel == 312 && DriveSlide.Duration == 504);
                foreach (var side in new[] { 28, 85, 180, 620 })
                foreach (int gap in new[] { 3, 5, 8 })
                {
                    double outer = gap/2d;
                    var slot = new Size(side,132);
                    for (int t = 232; t <= 504; t++)
                    {
                        var lead = DriveSlide.Sway(t,1,.1,slot,1,true,400,gap,outer);
                        var tail = DriveSlide.Sway(t,1,.9,slot,1,true,outer,gap,400);
                        Require(lead.Transform(new Point(outer,66)).X >= .29);
                        Require(tail.Transform(new Point(side-outer,66)).X <= side-.29);
                    }
                }
            });
            Case("SL06 • 各列直接衔接挤压，贴边回弹保留可见边缘", () =>
            {
                foreach (double column in new[] { 0, .5, 1 })
                foreach (double gap in new[] { 2, 3, 5, 8 })
                foreach (int sign in new[] { -1, 1 })
                {
                    var size = new Size(180,132);
                    int impact = 232 + (int)(48*column);
                    Matrix At(int ms) => DriveSlide.Sway(ms,sign,sign>0?column:1-column,
                        size,1,true,gap/2,gap,gap/2);
                    Require(At(impact-1).M12!=0 && At(impact).IsIdentity && At(impact+1).M11<1);
                    for (int t=impact;t<=DriveSlide.Duration;t++)
                    {
                        var m=At(t);
                        Require(m.Transform(new Point(gap/2,66)).X>=0);
                        Require(m.Transform(new Point(180-gap/2,66)).X<=180);
                    }
                }
            });
            Case("SL02 • 左右碰撞次序互为镜像，压缩幅度受限，末帧回到原位",()=>{
                foreach(double x in new[]{0,.3,.5,1})
                foreach(int width in new[]{48,130,677})
                {
                    bool pressed=false,rebounded=false;
                    for(int ms=0;ms<=DriveSlide.Duration;ms++)
                    {
                        var a=DriveSlide.Contact(ms,1,x,width,96);
                        var b=DriveSlide.Contact(ms,-1,1-x,width,96);
                        Require(Math.Abs(a.M11-b.M11)<1e-9 && Math.Abs(a.OffsetX+b.OffsetX+(a.M11-1)*width)<1e-6);
                        Require(Math.Abs(a.M11-1)<.04 && Math.Abs(a.M22-1)<.02);
                        if(ms<=232 || ms>=DriveSlide.Duration)Require(a.IsIdentity);
                        pressed|=a.M11<1;rebounded|=a.M11>1;
                    }
                    Require(pressed && rebounded);
                }
            });
        }
    }
}
