using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    // 只从已有的文件名和类型取图形。缩略图在上层显示，不访问路径或调用 Shell。
    public sealed class FileStamp : FrameworkElement
    {
        private static readonly DependencyProperty ThemeProperty=DependencyProperty.Register(
            "Theme",typeof(Brush),typeof(FileStamp),new FrameworkPropertyMetadata(null,FrameworkPropertyMetadataOptions.AffectsRender));
        private static readonly Dictionary<(ToolSymbol,string,SkinKind,bool),DrawingGroup> Cache=
            new Dictionary<(ToolSymbol,string,SkinKind,bool),DrawingGroup>();

        public FileStamp()
        {
            IsHitTestVisible=false;
            SetResourceReference(ThemeProperty,"Ink");
            DataContextChanged+=(s,e)=>InvalidateVisual();
        }
        protected override void OnRender(DrawingContext dc)
        {
            if(DataContext is not FileRow row || ActualWidth<3 || ActualHeight<3)return;
            var symbol=row.Symbol;
            if(SystemParameters.HighContrast)
            {
                ToolGlyph.Draw(dc,symbol,ActualWidth*.5,ActualHeight*.5,Math.Min(ActualWidth,ActualHeight),SystemColors.WindowTextBrush);
                return;
            }
            string color=symbol switch
            {
                ToolSymbol.Folder=>"#1389E9",ToolSymbol.Video=>"#8052CA",ToolSymbol.Sound=>"#C84C7A",
                ToolSymbol.Photo=>"#00847E",ToolSymbol.Archive=>"#C37B1C",ToolSymbol.Code=>"#425AC5",ToolSymbol.Link=>"#506884",
                _=>System.IO.Path.GetExtension(row.Name)?.ToLowerInvariant() switch{
                    ".pdf"=>"#BD4454",".xlsx" or ".xls" or ".csv" or ".ods"=>"#167858",
                    ".ppt" or ".pptx" or ".key"=>"#CB5929",".doc" or ".docx" or ".odt"=>"#205DB7",
                    ".svg" or ".psd" or ".ai" or ".exr"=>"#7651B7",_=>"#516984"
                }
            };
            var key=(symbol,color,Appearance.Skin,Desk.Dark);
            if(!Cache.TryGetValue(key,out var drawing))Cache[key]=drawing=Make(symbol,color);
            double factor=Math.Min(ActualWidth,ActualHeight)/32;
            dc.PushTransform(new ScaleTransform(factor,factor));
            dc.DrawDrawing(drawing);
            dc.Pop();
        }

        private static DrawingGroup Make(ToolSymbol symbol,string shade)
        {
            var item=new DrawingGroup();
            using(var dc=item.Open())
            {
                bool gilt=Appearance.Skin==SkinKind.Gilt;
                var dye=Brush(gilt ? "#B08234" : shade);
                var light=Mix(dye,.40);
                var bottom=Mix(dye,.87);
                var deep=Mix(dye,.81,"#071732");
                var ink=Desk.Dark ? Mix(dye,.54) : deep;
                if(symbol==ToolSymbol.Folder)
                {
                    var back=Shape("M2 9 Q2 5 6 5 H12 L15.6 8 H26 Q30 8 30 12 V22 Q30 26 26 26 H6 Q2 26 2 22 Z");
                    dc.DrawGeometry(deep,null,back);
                    dc.DrawRoundedRectangle(Brush("#EDF7FF"),null,new Rect(4.6,10.4,22.8,9),2,2);
                    var face=Shape("M1.5 15 Q1 12.4 4.5 12.4 H27.5 Q31 12.4 30.5 15 L29 24 Q28.6 27.5 25 27.5 H7 Q3.4 27.5 3 24 Z");
                    dc.DrawGeometry(Fade(light,bottom,79),Outline(Mix(dye,.79),.85),face);
                    dc.DrawGeometry(null,Outline(Brush("#B9FFFFFF"),1.1),Shape("M4.3 13.4 H27.7"));
                }
                else if(symbol==ToolSymbol.Document)
                {
                    var page=Shape("M6 6 Q6 3 9 3 H19 L26 10 V26 Q26 29 23 29 H9 Q6 29 6 26 Z");
                    var fill=Desk.Dark?Mix(dye,.44,"#13213B"):Mix(dye,.12);
                    dc.DrawGeometry(fill,Outline(ink,1.45),page);
                    dc.DrawGeometry(ink,null,Shape("M18.6 3 V8 Q18.6 10.5 21 10.5 H26 Z"));
                    dc.DrawGeometry(null,Outline(ink,1.65),shade=="#167858"?
                        Shape("M10 14 H22 V24 H10 Z M10 19 H22 M15 14 V24"):Shape("M10.5 14.5 H20.8 M10.5 19 H20.8 M10.5 23.5 H16.8"));
                }
                else
                {
                    var box=new Rect(2.5,2.5,27,27);
                    double radius=gilt?2:7;
                    dc.DrawRoundedRectangle(Fade(Mix(dye,.84),deep,75),Outline(Mix(dye,.7),.9),box,radius,radius);
                    if(GlassArt.Active)LiquidFace.Draw(dc,box,radius,false,false);
                    ToolGlyph.Draw(dc,symbol,16,16,19.5,Brushes.White);
                }
            }
            item.Freeze();
            return item;
        }
    }
}
