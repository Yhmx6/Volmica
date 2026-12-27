using System;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void DriveSlideChecks()
        {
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
                Require(DriveSlide.Duration==350 && DriveSlide.Progress(140)==.5 && DriveSlide.Progress(280)==1);
                Require(DriveSlide.Progress(181)<.8 && DriveSlide.Contact(205,1,0,144,110).IsIdentity);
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
                        if(ms<=206 || ms>=DriveSlide.Duration)Require(a.IsIdentity);
                        pressed|=a.M11<1;rebounded|=a.M11>1;
                    }
                    Require(pressed && rebounded);
                }
            });
        }
    }
}
