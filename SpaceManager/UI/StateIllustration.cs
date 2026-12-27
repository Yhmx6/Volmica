using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    // 状态图只在空白页使用，颜色取自当前主题，小尺寸及高对比度保留简洁的单色符号。
    internal static class StateIllustration
    {
        private static readonly Dictionary<(EmptySubject,SkinKind,bool),DrawingGroup> Cache=
            new Dictionary<(EmptySubject,SkinKind,bool),DrawingGroup>();

        internal static void Paint(DrawingContext dc,EmptySubject subject,double x,double y,double size)
        {
            var key=(subject,Appearance.Skin,Desk.Dark);
            if(!Cache.TryGetValue(key,out var art))Cache[key]=art=Create(subject);
            double s=size/96;
            dc.PushTransform(new MatrixTransform(s,0,0,s,x-size*.5,y-size*.5));
            dc.DrawDrawing(art);
            dc.Pop();
        }

        private static DrawingGroup Create(EmptySubject subject)
        {
            bool gilt=Appearance.Skin==SkinKind.Gilt,gel=Appearance.Skin==SkinKind.Gel,dark=Desk.Dark;
            var blue=Brush(gilt?"#C59B49":gel?"#048AC8":"#357DEF");
            var violet=Brush(gilt?"#715022":gel?"#A24FCC":"#7856DA");
            var cyan=Brush(gilt?"#EDC46B":"#17B5BD");
            var ink=Brush(gilt?"#76531B":"#204B9A");
            var edge=Outline(Brush(gilt?"#CCBC963F":dark?"#BDCCE4FF":"#A8FFFFFF"),1.6);
            var paper=Appearance.Gradient(61,(0,"#FAFFFFFF"),(.6,"#E8ECF6FF"),(1,"#DDB6CEFB"));
            var body=Fade(Mix(blue,.59),blue,71);
            var film=Fade(Mix(violet,.54),violet,73);
            var art=new DrawingGroup();
            using(var dc=art.Open())
            {
                void Panel(Rect r,Brush color,double radius)
                {
                    double bend=gilt?2:gel?radius*1.28:radius;
                    var floor=r;
                    floor.Offset(0,2.1);
                    dc.DrawRoundedRectangle(Brush("#1F132A57"),null,floor,bend,bend);
                    dc.DrawRoundedRectangle(color,edge,r,bend,bend);
                    if(GlassArt.Active)LiquidFace.Draw(dc,r,bend,false,false);
                }
                void Line(string path,Brush color,double w)=>dc.DrawGeometry(null,Outline(color,w),Shape(path));
                void Sheet()
                {
                    dc.PushTransform(new RotateTransform(-12,42,44));
                    Panel(new Rect(17,12,48,62),body,9);
                    Line("M27 26 H52 M27 36 H44 M27 46 H49",Brush("#DECFE8FF"),3.3);
                    dc.Pop();
                }
                var shadow=new RadialGradientBrush(Brush(dark?"#60040816":"#32436192").Color,Color.FromArgb(0,36,65,121));
                dc.DrawEllipse(shadow,null,new Point(48,83),41,9);
                switch(subject)
                {
                    case EmptySubject.Collection:
                        var sheet=Shape("M11 30 Q6 27 12 24 L43 9 Q48 6.5 53 9 L84 24 Q90 27 85 30 L53 47 Q48 49.5 43 47 Z");
                        void Layer(double offset,Brush fill)
                        {
                            dc.PushTransform(new TranslateTransform(0,offset));
                            dc.DrawGeometry(fill,edge,sheet);
                            Line("M13 31 L43 47 Q48 49.5 53 47 L83 31",Brush("#9EF2F9FF"),1.7);
                            dc.Pop();
                        }
                        Layer(33,film);
                        Layer(17,body);
                        Layer(0,Fade(Mix(cyan,.20),Mix(blue,.56),71));
                        Line("M29 25.8 L47 17 L57 21.7",Brush("#E6FFFFFF"),3);
                        break;
                    case EmptySubject.Search:
                        Sheet();
                        Line("M66 64 L84 82",violet,10);
                        Line("M65 61 L82 79",Mix(violet,.52),3);
                        dc.DrawEllipse(paper,Outline(blue,5),new Point(51,49),24,24);
                        Line("M36 47 Q39 35 50 34",Brushes.White,3.5);
                        break;
                    case EmptySubject.History:
                        Sheet();
                        dc.DrawEllipse(film,edge,new Point(55,53),30,30);
                        dc.DrawEllipse(paper,edge,new Point(55,53),25.5,25.5);
                        Line("M55 37 V53 L67 61",ink,4.4);
                        dc.DrawEllipse(blue,null,new Point(55,53),3.6,3.6);
                        break;
                    case EmptySubject.Folder:
                        dc.DrawGeometry(body,edge,Shape("M10 26 Q10 17 19 17 H37 L47 26 H77 Q86 26 86 34 V66 H10 Z"));
                        Panel(new Rect(17,32,62,39),paper,6);
                        dc.DrawGeometry(Fade(Mix(blue,.28),blue,75),edge,
                            Shape("M7 48 Q6 41 14 41 H82 Q90 41 89 48 L85 72 Q84 80 76 80 H20 Q12 80 11 72 Z"));
                        Line("M33 53 H63",Brush("#BAFFFFFF"),3.4);
                        break;
                    case EmptySubject.Apps:
                        Panel(new Rect(11,12,34,34),body,10);
                        Panel(new Rect(51,12,34,34),paper,16);
                        Panel(new Rect(11,52,34,32),Fade(Mix(cyan,.51),cyan,66),16);
                        Panel(new Rect(51,52,34,32),film,10);
                        break;
                    case EmptySubject.Stats:
                        Panel(new Rect(12,42,19,38),body,6);
                        Panel(new Rect(38,12,19,68),film,6);
                        Panel(new Rect(64,28,19,52),Fade(Mix(cyan,.55),cyan,75),6);
                        break;
                    default:
                        Panel(new Rect(10,21,73,53),body,12);
                        Panel(new Rect(10,47,73,27),paper,10);
                        Line("M20 61 H31",ink,3.5);
                        if(subject==EmptySubject.Disk)dc.DrawEllipse(cyan,null,new Point(70,61),3,3);
                        else
                        {
                            dc.DrawEllipse(film,edge,new Point(69,63),19,19);
                            var mark=subject==EmptySubject.Scan?ToolSymbol.Scan:
                                subject==EmptySubject.Offline?ToolSymbol.Minus:ToolSymbol.Info;
                            ToolGlyph.Draw(dc,mark,69,63,25,Brushes.White);
                        }
                        break;
                }
            }
            art.Freeze();
            return art;
        }
    }
}
