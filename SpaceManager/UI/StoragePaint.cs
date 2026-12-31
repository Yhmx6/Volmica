using System.Windows.Input;
using System;
using System.Windows;
using System.Windows.Media;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    internal static class Desk
    {
        internal static bool Dark;
        internal static double UsedRatio(Volume d)=>d!=null&&d.Online&&d.Total>0?Math.Max(0,Math.Min(1,d.Used/(double)d.Total)):0;
        // 地图画笔可以冻结，不能冻结普通控件为动态换色保留的共享画刷。
        private static SolidColorBrush Palette(string key, string fallback) =>
            Application.Current?.TryFindResource(key) as SolidColorBrush ?? Brush(fallback);
        internal static SolidColorBrush Paper=>Palette("Base", Dark?"#0B182B":"#FFFFFF");
        internal static SolidColorBrush Ink=>Palette("Ink",Dark?"#F0F8FF":"#15191F");
        internal static SolidColorBrush Dim=>Palette("Dim",Dark?"#B5B9C2":"#555B65");
        internal static SolidColorBrush Line=>Palette("Edge",Dark?"#34363C":"#DADBDE");
        internal static SolidColorBrush Subtle=>Palette("Pale",Dark?"#191A1E":"#F2F3F5");
        internal static SolidColorBrush Focus=>Palette("Accent",Dark?"#9BB2FF":"#3955AD");
        internal const string Drive="M5 5 H19 Q21 5 21 7 V17 Q21 19 19 19 H5 Q3 19 3 17 V7 Q3 5 5 5 Z M7.5 14.5 H12.5";
        internal const string Bin="M4 6 H20 M10 3 H14 M6 9 L7 19 Q7 21 9 21 H15 Q17 21 17 19 L18 9";
        internal static string Label(Volume d)=> string.IsNullOrWhiteSpace(d.Label)?d.Removable?"移动磁盘":"本地磁盘":d.Label;
        internal static string Amount(long? b)
        {
            if(!b.HasValue)return "待核实";
            var (x,i)=Info.ScaleBytes(Math.Max(0,b.Value));
            return x.ToString(i>=4?"0.##":"0.#",Info.Display)+" "+Info.ByteUnit(i);
        }
        internal static string Percent(long? part,long? total)
        {
            if(!part.HasValue || !total.HasValue || total<=0)return "";
            double pct=100d*part.Value/total.Value;
            return pct>0 && pct<.05?"<0.1%":pct.ToString("0.#",Info.Display)+"%";
        }
        private static double Measure(string text,double size,Typeface type,double ppd)=>
            new FormattedText(text??"",Info.Display,FlowDirection.LeftToRight,type,size,Ink,ppd).WidthIncludingTrailingWhitespace;
        internal static string Fit(string text,double width,double size,Typeface type,double ppd)=>
            Measure(text,size,type,ppd)<=width?text:null;

        // 先根据原始宽度定位，再由 WPF 实测边界。仍用逐次减去 .35 的原字号序列，
        // 不把近似值直接用于绘制。最小字号也放不下时仍用原字号省略。
        internal static double FitTitle(string text,double width,double preferred,double ppd)
        {
            var face=Strong;
            double measured=Measure(text,preferred,face,ppd);
            if(measured<=width)return preferred;
            double floor=Math.Max(11.2,preferred*.84),estimate=preferred*width/measured;
            double candidate=preferred,prior;
            do
            {
                prior=candidate;
                candidate=Math.Max(floor,candidate-.35);
            }
            while(candidate>floor && candidate>estimate);
            if(Measure(text,candidate,face,ppd)>width)
            {
                while(candidate>floor)
                {
                    candidate=Math.Max(floor,candidate-.35);
                    if(Measure(text,candidate,face,ppd)<=width)return candidate;
                }
                return preferred;
            }
            if(prior==preferred || Measure(text,prior,face,ppd)>width)return candidate;
            // 回退字体或取整可能使估算偏小，从原序列起点复核。
            candidate=preferred;
            while(candidate>prior)
            {
                candidate=Math.Max(prior,candidate-.35);
                if(Measure(text,candidate,face,ppd)<=width)break;
            }
            return candidate;
        }
    }

    internal sealed partial class SpaceTile
    {
        internal bool Overview;
        internal bool Inspectable { get; set; }
        internal bool DragSource;
        internal bool Tail=>Node.Key=="tail";
        internal string CardValue=>Node.Bytes==null?"待核实":(Node.Partial&&!Overview?"≥ ":"")+Desk.Amount(Node.Bytes);
        internal static string CategoryIcon(string s)=>s switch {
            Kind.Project=>IconFor(null),
            Kind.Pending=>IconFor(AppPurpose.Other),
            Kind.Archive=>IconFor("压缩包"),
            Kind.Downloads=>"M12 3 V15 M6.5 9.5 L12 15 L17.5 9.5 M5 20 H19",
            Kind.Shared=>"M9 15 L15 9 M10 7 L13 4 A5 5 0 0 1 20 11 L17 14 M7 10 L4 13 A5 5 0 0 0 11 20 L14 17",
            Kind.Residual=>"M12 3 A9 9 0 1 0 21 12 M12 8 V12 M12 15.9 V16",
            DiskBreakdown.Games=>IconFor(AppPurpose.Games),
            DiskBreakdown.Apps=>"M4 4 H10 V10 H4 Z M17 4 A3 3 0 1 0 17.01 4 M4 14 H10 V20 H4 Z M14 14 H20 V20 H14 Z",
            DiskBreakdown.SystemFiles=>"M12 3 A9 9 0 1 0 21 12 M12 9 A3 3 0 1 0 12.01 9",
            DiskBreakdown.Media=>IconFor(AppPurpose.Media),
            DiskBreakdown.Documents=>IconFor(AppPurpose.Office),
            _=>IconFor(null)
        };
        internal static SolidColorBrush CategoryPaint(string name)=> Brush(name switch{
            DiskBreakdown.Games=>"#7977D6",DiskBreakdown.Apps=>"#32999E", DiskBreakdown.SystemFiles=>"#758096",
            Kind.Project=>"#4269CA",Kind.Archive=>"#52895C",Kind.Downloads=>"#2587AE",Kind.Shared=>"#9964AD",
            Kind.Pending=>"#BD8051",Kind.Residual=>"#738297",DiskBreakdown.Media=>"#DE9133", DiskBreakdown.Documents=>"#9167C8",_=>"#647C99"
        });
        private static string Subject(StoragePart p)
        {
            if(p.Kind==Kind.Game)return "游戏";
            if(p.Kind==Kind.App)return "应用";
            string title=p.Reason.Split('·')[0].Trim();
            return title.Length<=8 && (title.Contains("工程")||title.Contains("工作流")||title.Contains("剪辑"))?title:"项目";
        }
        private static string SubjectIcon(string name)=>name switch
        {
            "开发工程" or "网页工程"=>IconFor(AppPurpose.Dev),
            "剪辑工程" or "剪辑归档"=>IconFor(AppPurpose.Media),
            "设计工程"=>IconFor(AppPurpose.Design),
            "建模工程"=>"M12,2 L21,7 L12,12 L3,7 Z M3,7 V17 L12,22 L21,17 V7 M12,12 V22",
            "游戏"=>IconFor(AppPurpose.Games),
            "应用"=>CategoryIcon(Kind.App),
            "AI 工作流"=>IconFor(AppPurpose.Support),
            _=>CategoryIcon(Kind.Project)
        };
        private Frost frost;
        internal DiskCanvas CanvasOwner;
        private GlassLens lens;
        internal Color GlowColor => Overview ? (GelPane.Active ? GelColor(Node.Name) : CategoryPaint(Node.Name).Color) :
            frost != null ? Frost.Paint(frost.Hue, frost.Sat, .54) : (panelTint ?? Desk.Line).Color;
        private void RefreshTint()
        {
            if(panelTint==null || sampled!=logo){panelTint=PanelColor();sampled=logo;frost=null;}
        }
        internal void DrawStorage(DrawingContext dc,double width,double height,double ppd,bool active,bool floating=false)
        {
            double w=Spot.Square.Width,h=Spot.Square.Height;
            if(w<2 || h<2)return;
            double a=Math.Min(w,h),radius=Math.Min(13,Math.Max(4,a*.105));
            if(GlassArt.Active)radius=GlassArt.Corner(Spot.Square);
            if(Appearance.Skin==SkinKind.Gel)radius=Math.Min(46,Math.Max(4,a*.196));
            if(Appearance.Skin==SkinKind.Gilt)radius=1;
            var r=new Rect((width-w)/2,(height-h)/2,w,h);
            if(Lifted && !floating)
            {
                if (GelPane.Active || GlassArt.Active)
                {
                    var tint = Overview ? GelColor(Node.Name) : GlowColor;
                    var well = new SolidColorBrush(Color.FromArgb(Desk.Dark ? (byte)29 : (byte)27, tint.R, tint.G, tint.B));
                    var edge = new SolidColorBrush(Color.FromArgb(Desk.Dark ? (byte)75 : (byte)85, tint.R, tint.G, tint.B));
                    dc.DrawRoundedRectangle(well, Outline(edge, 1.2), r, radius, radius);
                    if (a >= 36)
                    {
                        dc.PushOpacity(.22);
                        double size = Math.Min(38, a * .36);
                        if (Overview) CategoryMark.Draw(dc, Node.Name, new Point(width * .5, height * .5), size, Desk.Ink);
                        else DrawMark(dc, width * .5, height * .5, size, Desk.Ink, ppd);
                        dc.Pop();
                    }
                    return;
                }
                var stroke=new Pen(Desk.Dim,1.3){DashStyle=new DashStyle(new[]{3d,3d},0)};
                dc.DrawRoundedRectangle(Desk.Subtle,stroke,r,radius,radius);
                Write(dc,CardValue,r.X,r.Y+h*.5,w,13,Desk.Dim,ppd,Strong,TextAlignment.Center);
                return;
            }
            bool location=Node.Leaf?.Source is StoragePart || (!Node.IsGroup && Node.Leaf?.App==null);
            bool objectTile=location && !Overview && Node.Category is Kind.Game or Kind.Project or Kind.App;
            bool plain=Overview || Tail || location && !objectTile;
            RefreshTint();
            bool deform = !floating && shell != null && (GlassArt.Active || GelPane.Active);
            if(logo!=null && visualEntry!=null && !Overview && !Tail)
            {
                PaintCover(dc,r,radius,active,ppd,deform);return;
            }
            deform &= GlassArt.Active;
            if(deform)dc.PushTransform(shell);
            Material(dc,r,radius,ppd,plain,floating,out var primary,out var secondary,out var iconTint);
            if(deform)dc.Pop();
            if (active && (!IsMouseOver || IsKeyboardFocused || Linked || Selected || Matched || !GlassArt.Active))
            {
                var focus = SystemParameters.HighContrast ? SystemColors.HighlightBrush : Desk.Focus;
                bool strong = IsKeyboardFocused || Linked || Selected || Matched;
                if (strong && a > 8)
                {
                    var inner = r;
                    inner.Inflate(-1.85, -1.85);
                    double curve = Math.Max(0, radius - 1.85);
                    dc.DrawRoundedRectangle(null, Outline(SystemParameters.HighContrast ? SystemColors.WindowBrush :
                        Brush(Desk.Dark ? "#C00A0B10" : "#E3FFFFFF"), 1.2), inner, curve, curve);
                }
                dc.DrawRoundedRectangle(null, Outline(focus, strong ? 2.3 : 1.25), r, radius, radius);
            }
            Caption(dc,r,ppd,primary,secondary,iconTint,location,objectTile,plain);
        }
        internal void CategoryCaption(DrawingContext dc,Rect area)
        {
            var glass=CategoryGlass.For(Node.Name,Desk.Dark);
            Caption(dc,area,VisualTreeHelper.GetDpi(this).PixelsPerDip,Desk.Ink,glass.Amount,glass.Icon,false,false,true);
        }
        private void LitIcon(DrawingContext dc, double x, double y, double size)
        {
            var surface = CategoryGlass.For(Node.Name, Desk.Dark);
            if (Kind.OnHome(Node.Name)) CategoryMark.Draw(dc, surface, new Point(x, y), size);
            else Icon(dc, CategoryIcon(Node.Name), x, y, size, surface.Icon);
        }

        private void Caption(DrawingContext dc,Rect r,double ppd,SolidColorBrush primary,SolidColorBrush secondary,
            SolidColorBrush iconTint,bool location,bool objectTile,bool plain)
        {
            double w=r.Width,h=r.Height,a=Math.Min(w,h);
            if(Node.Leaf?.Source is OneScreenLayout.Overflow more)
            {
                string label="+"+more.Count.ToString("N0",Info.Display);
                double font=Math.Min(17,Math.Min(h*.33,w/(label.Length*.63+1)));
                if(font>=8)Write(dc,label,r.Left,r.Top+h*.5,w,font,primary,ppd,Strong,TextAlignment.Center);
                else if(a>=8)ToolGlyph.Draw(dc,ToolSymbol.More,r.Left+w*.5,r.Top+h*.5,a*.74,primary);
                return;
            }
            if((CanvasOwner?.FitAll==true || CanvasOwner?.CategoryOnly==true) && !Overview && (w<70 || h<66))
            {
                // 名称放不下时先保留完整占用读数，极小块才单独显示原图。悬停可看完整名称。
                if(a<7)return;
                var center=new Point(r.Left+w*.5,r.Top+h*.5);
                var amount=w>=45 && h>=40 ? FittedQuantity(CardValue,w-6,11.5,10.5,secondary,ppd,Strong):null;
                bool readable=amount!=null && amount.Width<=w-6 && h>=amount.Height+25;
                double edge=readable?Math.Min(36,Math.Min(w*.62,h-amount.Height-9)):Math.Min(38,a*.67);
                double middle=center.Y-(readable?(amount.Height+3)*.5:0);
                if(logo!=null)DrawMark(dc,center.X,middle,edge,primary,ppd);
                else if(location)CategoryMark.Draw(dc,Node.Category,new Point(center.X,middle),edge,iconTint);
                else DrawMark(dc,center.X,middle,edge,primary,ppd);
                if(readable)DrawQuantity(dc,amount,center.X,middle+(edge+amount.Height)*.5+3,ppd);
                return;
            }
            if (Overview && Kind.OnHome(Node.Name) && w >= 44 && h >= 54)
            {
                DrawCategory(dc, r, ppd, primary, secondary, iconTint);
                return;
            }
            if (!Overview && !Tail && w >= 64 && h >= 52 &&
                Node.Leaf != null && Node.Leaf.File == null && (!location || logo != null) &&
                (Node.Leaf.App != null || Node.Category is Kind.App or Kind.Game))
            {
                DrawApplication(dc, r, ppd, primary, secondary);
                return;
            }
            double pad=Math.Min(15,Math.Max(4,w*.043)),tw=w-pad*2;
            double fs=Math.Min(Overview?Math.Min(39,Math.Max(17.7,a*.134)):17,Math.Max(11.2,Math.Min(w*.137,h*.145)));
            if(GlassArt.Active && Overview)fs=Math.Min(25,Math.Max(15,fs*.79));
            double amountFont=Math.Max(10,Math.Min(Overview?GlassArt.Active?21:34:15,fs*.87));
            double logoSize=Tail?0:Math.Min(Overview?Math.Min(121,Math.Max(44,a*.37)):64,Math.Min(w*.411,h*.39));
            if(GlassArt.Active && Overview)logoSize=Math.Min(72,logoSize*.82);
            string val=CardValue;
            while(amountFont>9.6 && Desk.Fit(val,tw,amountFont,Body,ppd)==null)amountFont-=.5;
            string name=Overview ? ShortCategory(Node.Name) : Node.Name;
            if(Node.Leaf?.File is FileRow file)
            {
                val=file.Link?"链接或占位":file.Folder&&!file.Measured?"待核算":CardValue;
                if(file.Protected)name="受保护  "+name;
            }
            string subject = objectTile && Node.Leaf?.Source is StoragePart source ? Subject(source) : "";
            bool balance=Overview&&Node.Name==Kind.Residual;
            if(balance || Overview && Node.Name==Kind.System)
                while(fs>10.4 && Desk.Fit(name,tw,fs,Strong,ppd)==null)fs-=.35;
            if(!Overview && h>=76 && h<=135 && tw>=78 && name.Length<=26 && fs>11.2)
                fs=Desk.FitTitle(name,tw,fs,ppd);
            bool stacked=tw>67 && h>135 && Desk.Fit(name,tw,fs,Strong,ppd)==null;
            string[] lines={name};
            if(balance && h>=75 && Desk.Fit(name,tw,fs,Strong,ppd)==null)lines=new[]{"文件统计","以外的占用"};
            else if(stacked)
            {
                int split=0;
                var breaks=System.Globalization.StringInfo.ParseCombiningCharacters(name);
                foreach(var point in breaks)
                {
                    if(point==0 || Desk.Fit(name.Substring(0,point),tw,fs,Strong,ppd)==null)continue;
                    split=point;
                }
                if(split>1)
                {
                    int space=name.LastIndexOf(' ',split);
                    if(space>0 && (space>split*.55 || Desk.Fit(name.Substring(space+1),tw,fs,Strong,ppd)!=null))split=space;
                    lines=new[]{name.Substring(0,split).Trim(),name.Substring(split).Trim()};
                }
            }
            bool compactCategory=Overview && w>=38 && h>=92 &&
                Desk.Fit(name,tw,fs,Strong,ppd)!=null;
            bool hasName=Tail || (w>=53 && h>=52) || compactCategory;
            bool hasValue=Tail || (h>=72 && w>=49) || (w>=83 && h>=44) || (h>=59 && w>=70);
            bool showIcon=!Tail;
            if (h<76 && w>=105 && !Tail)
            {
                var icon=Math.Min(32,h*.58);
                if(Overview && GlassArt.Active)LitIcon(dc,r.Left+icon*.5+8,r.Top+h*.5,icon);
                else if(Overview || location && logo==null) CategoryMark.Draw(dc,Overview?Node.Name:Node.Category,new Point(r.Left+icon*.5+8,r.Top+h*.5),icon,iconTint);
                else DrawMark(dc,r.Left+icon*.5+8,r.Top+h*.5,icon,primary,ppd);
                double left=r.Left+icon+15;
                Write(dc,name,left,r.Top+h*.5-(h>37?8:0),w-icon-19,11.7,primary,ppd,Strong);
                if(h>37)Write(dc,CardValue,left,r.Top+h*.5+8,w-icon-19,10.8,secondary,ppd);
                return;
            }
            if(!hasName && !hasValue)logoSize=Math.Min(37,a*.68);
            if(Tail && h<48) {hasValue=false;fs=11;}
            double nameH=hasName?lines.Length*fs*1.29:0;
            double valueH=hasValue?amountFont*1.35:0;
            double between=showIcon && (hasValue||hasName)?Math.Min(Overview?18:10,h*.052):0;
            if(GlassArt.Active && Overview && between>0)between=Math.Min(13,h*.046);
            if(GlassArt.Active && !Overview && h>136 && showIcon)between=Math.Min(15,h*.072);
            if (showIcon && (hasName||hasValue))
                logoSize=Math.Min(logoSize, Math.Max(12,h-nameH-valueH-between-9));
            double y=r.Top+(h-logoSize-between-nameH-valueH)/2;
            if(showIcon)
            {
                if(Overview && GlassArt.Active)
                    LitIcon(dc,r.Left+w/2,y+logoSize*.5,logoSize);
                else if(Overview)
                    CategoryMark.Draw(dc,Node.Name,new Point(r.Left+w/2,y+logoSize*.5),logoSize,iconTint);
                else if(location && logo==null)
                    Icon(dc,objectTile?SubjectIcon(subject):CategoryIcon(Node.Category),r.Left+w/2,y+logoSize*.5,logoSize,iconTint,1.85);
                else DrawMark(dc,r.Left+w/2,y+logoSize*.5,logoSize,primary,ppd);
                y+=logoSize+between;
            }
            if(hasName)
            {
                foreach(string label in lines)
                {
                    Write(dc,label,r.Left+pad,y+fs*.64,tw,fs,primary,ppd,Strong,TextAlignment.Center);
                    y+=fs*1.29;
                }
            }
            if (hasValue && Overview && GlassArt.Active)
                WriteQuantity(dc,val,r.Left+w*.5,y+amountFont*.68,tw,amountFont,secondary,ppd);
            else if(hasValue)
                Write(dc,val,r.Left+pad,y+amountFont*.68,tw,amountFont,secondary,ppd,Body,TextAlignment.Center);
        }
    }
}

