using System;
using System.Windows;
using System.Windows.Media;

namespace SpaceManager
{
    internal enum SkinKind { Glass, Gel, Gilt }

    internal sealed partial class Store
    {
        internal void SaveAppearance(SkinKind skin, bool dark)
        {
            // 首次切换前保留旧版 night 的选择，并让旧版本始终读到当前明暗。
            Transaction(tx =>
            {
                if (skin != Appearance.Skin) Put("night." + Appearance.Skin, Desk.Dark ? "1" : "0", tx);
                Put("night." + skin, dark ? "1" : "0", tx);
                Put("skin", skin.ToString(), tx);
                Put("night", dark ? "1" : "0", tx);
            });
        }
    }

    internal static class Appearance
    {
        internal static SkinKind Skin { get; private set; }
        internal static bool DefaultDark(SkinKind skin) => skin == SkinKind.Glass;
        internal static bool PreferredDark(Store db, SkinKind skin) =>
            db.Flag("night." + skin, DefaultDark(skin));

        internal static void Load(Store db) => Load(db, false);
        internal static void Load(Store db, bool deferPaper)
        {
            var (skin,dark)=ReadTheme(db);
            Apply(skin,dark,deferPaper);
        }
        internal static (SkinKind Skin,bool Dark) ReadTheme(Store db)
        {
            var skin = db.Get("skin") switch
            {
                nameof(SkinKind.Gel) => SkinKind.Gel,
                nameof(SkinKind.Gilt) => SkinKind.Gilt,
                _ => SkinKind.Glass
            };
            return (skin,db.Flag("night",PreferredDark(db,skin)));
        }

        internal static SolidColorBrush Raw(string color)
        {
            // 主题中重复出现的 #RRGGBB、#AARRGGBB 不需要经过通用的 XAML 类型转换。
            // 简写、命名颜色和其他 WPF 语法仍交给原转换器。
            SolidColorBrush b;
            if(color?.Length is 7 or 9 && color[0]=='#' &&
                uint.TryParse(color.AsSpan(1),System.Globalization.NumberStyles.AllowHexSpecifier,
                    System.Globalization.CultureInfo.InvariantCulture,out uint value))
            {
                byte alpha=color.Length==9?(byte)(value>>24):(byte)255;
                b=new SolidColorBrush(Color.FromArgb(alpha,(byte)(value>>16),(byte)(value>>8),(byte)value));
            }
            else b=(SolidColorBrush)new BrushConverter().ConvertFromString(color);
            b.Freeze();
            return b;
        }

        private static SolidColorBrush Tint(Color original, Color other, double amount)
        {
            var result = new SolidColorBrush(Glass.Blend(original, other, amount, original.A));
            result.Freeze();
            return result;
        }

        // 代码生成的文件类型、警告、应用占位色仍保留各自的色相。
        internal static SolidColorBrush Resolve(string color)
        {
            var source = Raw(color);
            var c = source.Color;
            double level = (.213 * c.R + .715 * c.G + .072 * c.B) / 255;
            if (!Desk.Dark) return level > .8 ? Tint(c, paper, .2) : source;
            if (level > .75) return Tint(c, paper, level > .97 ? .97 : .87);
            return level < .66 ? Tint(c, Colors.White, .60) : source;
        }

        private static Color paper = Colors.White;

        internal static LinearGradientBrush Gradient(double angle, params (double offset, string hex)[] steps)
        {
            var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint =
                new Point(Math.Cos(angle * Math.PI / 180), Math.Sin(angle * Math.PI / 180)) };
            foreach (var (offset, hex) in steps)
                b.GradientStops.Add(new GradientStop(Raw(hex).Color, offset));
            b.Freeze();
            return b;
        }

        private static DrawingBrush BoardPattern(Brush background, Brush dot)
        {
            var tile = new Rect(0, 0, 22, 22);
            var drawing = new DrawingGroup();
            using (var dc = drawing.Open())
            {
                dc.DrawRectangle(background, null, tile);
                dc.DrawEllipse(dot, null, new Point(11, 11), .92, .92);
            }
            var pattern = new DrawingBrush(drawing)
            {
                TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = tile
            };
            pattern.Freeze();
            return pattern;
        }

        public static void Apply(bool dark) => Apply(Skin, dark);
        internal static void Apply(SkinKind skin, bool dark) => Apply(skin, dark, false);
        internal static void Apply(SkinKind skin, bool dark, bool deferPaper)
        {
            Skin = skin;
            Desk.Dark = dark;
            bool gel = skin == SkinKind.Gel, gilt = skin == SkinKind.Gilt;
            var resources = Application.Current.Resources;
            void Set(string key, string value) => resources[key] = Raw(value);
            void Alias(string key, string names)
            {
                foreach (string name in names.Split(' ')) resources[name] = resources[key];
            }

            // Base、Paper、Ink 等也是地图绘制直接取色的纯色画刷。
            void Palette(string background, string surface, string ink, string sub, string dim, string edge,
                string pale, string accent, string mint, string hover, string trim, string action, string actionHover)
            {
                Set("Base", background);
                Set("Paper", surface);
                Set("Ink", ink);
                Set("Sub", sub);
                Set("Dim", dim);
                Set("Edge", edge);
                Set("Pale", pale);
                Set("Accent", accent);
                Set("Mint", mint);
                Set("Hover", hover);
                Set("Trim", trim);
                Set("Action", action);
                Set("ActionHover", actionHover);
                paper = Raw(surface).Color;
            }

            if (gel && !dark)
                Palette("#EAF1FA", "#FCFDFF", "#12253D", "#304965", "#49637D", "#C5D4E7",
                    "#DEE9F5", "#005A80", "#D5EDF9", "#DEF2FF", "#0084A4", "#00698F", "#005580");
            else if (gel)
                Palette("#101929", "#1D2A40", "#EFF8FF", "#D2E5F7", "#B6CFE7", "#3F526C",
                    "#293950", "#7CE2FF", "#184664", "#2B425C", "#44CAEB", "#04628C", "#037399");
            else if (gilt && !dark)
                Palette("#F2EDE3", "#FFFCF5", "#172442", "#334062", "#5F5F67", "#D7C9AF",
                    "#F0EADC", "#1F335A", "#EBDFBD", "#F7F0DE", "#AA812D", "#1F335A", "#304975");
            else if (gilt)
                Palette("#101932", "#1C2948", "#FFF7E6", "#E8E0CE", "#CEC8C1", "#5A5770",
                    "#293755", "#F2D58A", "#423B36", "#333953", "#DAB562", "#304772", "#405988");
            else if (dark)
                Palette("#000000", "#171719", "#FAFAFB", "#DDDEE0", "#C0C2C7", "#434347",
                    "#232326", "#75DEFF", "#184354", "#343439", "#56D2EF", "#176688", "#1A7890");
            else
                Palette("#FFFFFF", "#FFFFFF", "#131417", "#35383C", "#51555C", "#C7C8CC",
                    "#F1F1F3", "#006186", "#DBEFF6", "#EEEEF1", "#157C96", "#155D83", "#0D4A72");

            resources["BoardPattern"] = BoardPattern((Brush)resources["Base"], (Brush)resources["Edge"]);
            Set("SpaceDecrease", dark ? "#86E0AE" : "#197053");
            Set("ModalWash", dark ? "#82051021" : gilt ? "#5215213D" : gel ? "#48203A5B" : "#50162F4D");
            Set("WelcomeWash", dark ? "#AD051022" : gilt ? "#76162241" : gel ? "#6A1B3759" : "#72152F4D");
            Set("ModalShadow", gilt ? "#50152546" : gel ? "#49204A78" : "#4E0D243F");
            resources["ShadowColor"] = Raw(gilt ? "#151F3B" : gel ? "#234B72" : "#0B1C34").Color;
            Set("Red", dark ? "#FFB7AD" : "#A33028");
            Set("DangerWash", dark ? "#45282D" : "#FFF2EE");
            Set("DangerEdge", dark ? "#AE6964" : "#DCA49D");
            Set("Ochre", dark ? "#FFD899" : "#884C10");
            Set("ToastSurface", gilt ? "#23345A" : gel ? "#16476B" : "#123855");
            Set("ToastWarning", "#883C2A");
            Set("ToastInk", gilt ? "#FFF6E3" : "#FFFFFF");
            Set("Thumb", dark ? (gilt ? "#878084" : "#60809C") : (gilt ? "#B6A990" : "#93ACC3"));
            resources["ButtonRadius"] = new CornerRadius(gilt ? 1 : gel ? 17 : 7);
            resources["PanelRadius"] = new CornerRadius(gilt ? 2 : gel ? 18 : 11);
            resources["TagRadius"] = new CornerRadius(gilt ? 0 : gel ? 8 : 4);
            resources["HeadingFont"] = gilt ? new FontFamily("Cambria, SimSun, Microsoft YaHei UI") : resources["UiFont"];

            resources["PanelSurface"] = gilt
                ? Gradient(35, (0, dark ? "#1F2C4D" : "#FFFCF6"), (1, dark ? "#18233F" : "#F9F4E8"))
                : gel
                ? Gradient(63, (0, dark ? "#27354D" : "#FEFFFF"), (.5, dark ? "#1C2A41" : "#F6FAFF"), (1, dark ? "#1B283F" : "#F4F8FE"))
                : Gradient(65, (0, dark ? "#E61C3550" : "#FAFFFFFF"), (1, dark ? "#D413243D" : "#D9EFF8FE"));
            // 对话框下方可能有高饱和度的地图，使用不透底的表面保证文字对比度。
            resources["DialogSurface"] = skin == SkinKind.Glass
                ? Gradient(65, (0, dark ? "#1C3550" : "#FFFFFF"), (1, dark ? "#13243D" : "#EFF8FE"))
                : resources["PanelSurface"];
            resources["PanelEdge"] = gilt
                ? Gradient(35, (0, "#B48A3D"), (.35, "#E0C68C"), (.7, "#A98444"), (1, "#D3BB85"))
                : gel
                ? Gradient(61, (0, dark ? "#7589AFC9" : "#DDFFFFFF"), (.45, dark ? "#394171A3" : "#474091B6"), (1, dark ? "#3E9394C4" : "#3E747FB0"))
                : Gradient(90, (0, dark ? "#506D86" : "#FFFFFF"), (1, dark ? "#294460" : "#B6CDDE"));
            resources["ControlSurface"] = gel
                ? Gradient(72, (0, dark ? "#C8425069" : "#DBFFFFFF"), (.55, dark ? "#A936465B" : "#D1F6FAFF"), (1, dark ? "#A82C4058" : "#CEE9F3FF"))
                : resources["Paper"];
            resources["ActionSurface"] = gel
                ? Gradient(73, (0, "#0C7699"), (.52, "#006A95"), (1, "#00578A"))
                : resources["Action"];
            resources["ActionEdge"] = gilt ? resources["PanelEdge"] : resources["Action"];
            resources["ActionStripe"] = gilt ? resources["Trim"] : Brushes.Transparent;
            resources["WindowLight"] = resources["Base"];
            resources["MenuSurface"] = resources["Paper"];
            resources["Field"] = resources["Sheet"] = resources["Paper"];
            resources["Hairline"] = resources["Edge"];
            resources["FocusFill"] = resources["Mint"];
            resources["MeterFill"] = resources["Accent"];
            resources["ReviewSurface"]=Raw(dark?"#2BDB982F":"#26F5A31B");
            resources["ReviewIcon"]=Raw(dark?"#36FFB349":"#4DFFCE68");
            resources["StepFill"] = resources["StepEdge"] = resources["Accent"];
            resources["StepInk"] = resources["Base"];
            if (GlassArt.Active)
            {
                GlassArt.Apply(resources, dark);
                if(!deferPaper)resources["WindowLight"]=FrostedPaper.Get(dark);
                resources["BoardPattern"] = BoardPattern(Brushes.Transparent,(Brush)resources["Hairline"]);
            }
            resources["QuietInk"]=resources[GlassArt.Active?"Ink":"Sub"];
            resources["SegmentSurface"]=GlassArt.Active?Brushes.Transparent:resources["Paper"];
            resources["SegmentEdge"]=GlassArt.Active?Brushes.Transparent:resources["Edge"];
            resources["FileFace"]=resources[GlassArt.Active?"PanelSurface":"Paper"];
            resources["ContentEdge"]=GlassArt.Active?Brushes.Transparent:resources["PanelEdge"];
            resources["FileEdge"]=GlassArt.Active?Brushes.Transparent:resources["Edge"];
            resources["SegmentRail"]=GlassArt.Active?Raw(dark?"#AB192F49":"#97DBE8F8"):resources["Pale"];
            resources["GroupSurface"] = gel || gilt || SystemParameters.HighContrast ? resources["Paper"] :
                resources["PanelSurface"];
            Set("SwitchOn", gilt ? (dark ? "#8E6727" : "#23395F") : gel ? (dark ? "#057C9E" : "#007996") : dark ? "#1479ED" : "#0867D7");
            resources["FileRadius"]=new CornerRadius(GlassArt.Active || GelPane.Active ? 15 : gilt ? 2 : 10);
            Alias("Accent", "Green Edge_428BD4 Text_2059AB Text_206CE0 Edge_92C1B7 Edge_319981 Edge_338A7C");
            Alias("Ink", "Text_283D55 Text_1E344D");
            Alias("Sub", "Text_3C5875");
            Alias("Dim", "Text_83999E Text_8A9DA1 Text_80AC9F Text_79A89D");
            Alias("Ochre", "Text_AA711F");
            Alias("Base", "Fill_F4F7F7");
            Alias("Paper", "Fill_FFFFFF Fill_D6FFFFFF Fill_96FFFFFF Fill_FBFCFB");
            Alias("Pale", "Fill_22506C9B");
            Alias("Mint", "Fill_83CCDEFF Fill_E3F4ED Fill_E6F2ED");
            Alias("Hover", "Fill_AAFFFFFF Fill_F1F7F5");
            Alias("Edge", "Edge_C3D2E1 Edge_E0FFFFFF Edge_DBE7E5 Edge_CEDDDD Edge_EEF2F3 Edge_DAE6E4 Edge_E2EBEA");
            Alias("DangerWash", "Fill_FFF7F4 Fill_FFF4EF");
            Alias("DangerEdge", "Edge_EACBC3 Edge_E1BFB2");
            Alias("Red", "Text_8B4931");
            Ui.RefreshColors();
        }
    }
}
