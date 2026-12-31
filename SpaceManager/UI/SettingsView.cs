using System;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace SpaceManager
{
    internal sealed class SettingsView : UserControl, ISpaceView
    {
        private readonly MainWindow host;
        private readonly bool personalization;
        private readonly StackPanel sections;
        private readonly ScrollViewer scroll;
        private readonly SettingsMenu menu;
        private readonly RadioButton[] themes = new RadioButton[3];
        private RadioButton light, night;
        private readonly Image[] previews = new Image[3];
        private FinishPreview finish;
        private TextBlock finishStatus;
        private Button finishButton;
        private bool syncing;
        public SettingsView(MainWindow owner, bool personalization = false)
        {
            host = owner;
            this.personalization = personalization;
            var screen = new DockPanel();
            Content = screen;
            AutomationProperties.SetName(this,personalization ? "个性化" : "设置");
            sections = new StackPanel { MaxWidth = WorkspaceLayout.FormWidth, Margin = new Thickness(0, 8, 0, 24) };
            scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = sections };
            if (personalization) scroll.AddTo(screen);
            else
            {
                menu = new SettingsMenu(sections, scroll, PrepareDynamic);
                menu.AddTo(screen);
            }
            WheelMotion.Attach(scroll);
        }
        public void FocusSearch()
        {
            scroll.Focus();
        }
        public void Tick()
        {
        }
        public void Reload()
        {
            if(personalization && appearanceReady)return;
            double y = scroll.VerticalOffset;
            if (personalization)
            {
                WarmAppearance();
                SyncAppearance();
                appearanceReady = true;
                scroll.ScrollToVerticalOffset(y);
                return;
            }
            string warning = host.History.Paused
                ? host.History.Issue + " 原始偏好已保留。请退出后保留完整数据副本。"
                : host.Db.HasDamagedPreferences
                    ? "部分应用偏好无法核实。已保留原记录，暂停显示相关使用历史。请先备份本机数据，再核对上次完整副本。"
                    : "";
            menu.ResetPages(warning);

            PrepareGeneral();
            PrepareSpace();
            PrepareHelp();
            PrepareScan();
            foreach(var sync in synchronizeChecks.Values)sync();
            scroll.ScrollToVerticalOffset(y);
        }

        private bool? missingIndex;
        private void PrepareScan()
        {
            bool missing = host.Data.Volumes.Any(v => v.Supported && (v.Generation == 0 || v.IndexError != null));
            if(missingIndex == missing)return;
            missingIndex = null;
            menu.Page(SettingsPage.Scan).Children.Clear();
            var scan = Group("磁盘扫描", SettingsPage.Scan);
            Link(scan, "扫描报告", host.ScanReport);
            Command(scan, "全部磁盘的变化", "刷新", host.RequestScan, "优先更新变化的文件，必要时重扫。", "刷新全部磁盘");
            Command(scan, "全部可扫描磁盘", "完整重扫", () => host.RequestScan(true,null),
                "确认范围后，重新读取文件和目录。", "完整重扫全部磁盘");
            Check(scan, "逐项读取文件属性", "serialScan",
                "下次扫描或刷新时逐项读取，减少 CPU 占用。关闭后最多同时读取 2 项，计量规则相同。");
            var index = Group("索引维护", SettingsPage.Scan);
            Check(index, "后台核对目录变化", "watchIndex",
                "优先读取变更日志。日志不完整时抽查已知目录，文件操作后单独复查。");
            if (missing)
                Command(index, "未完成索引的磁盘", "补齐索引", () => _ = host.CompleteMissing(), accessible: "补齐未完成的磁盘索引");
            Link(index, "归属更正与撤销", host.ReviewHistory);
            Command(index, "已有索引中的文件", "重新分类", () => _ = host.ReclassifyIndexed(), accessible: "用已有索引重新分类");
            Command(index, "文件索引", "重建索引", host.RebuildIndex,
                "重新扫描在线磁盘，保留标签、更正和历史记录。", "重建文件索引");

            missingIndex = missing;
        }

        private void PrepareDynamic(SettingsPage page)
        {
            if(menu.Page(page).Children.Count != 0)return;
            if(page == SettingsPage.Privacy)PreparePrivacy();
            else if(page == SettingsPage.Review)PrepareReview();
        }

        private void PreparePrivacy()
        {
            var privacy = Group("隐私与统计", SettingsPage.Privacy);
            Link(privacy,"隐私空间",host.ShowPrivateSpace,hint:"查看或移出在本程序中隐藏的项目。");
            Link(privacy, "使用统计", () => host.RequestPage(PageId.Stats), "Windows",
                "只读当前账户的使用历史。累计前台时间可能包含空闲。");

            var data = Group("本机数据", SettingsPage.Privacy);
            Link(data, "数据位置", DataLocation, Info.Portable ? "便携版" : "当前用户", host.Db.DirectoryPath);
            Command(data, "本机数据副本", "另存备份", Backup,
                "包含应用、标签、合集、关联、更正与操作记录。不含文件索引和模型密钥。", "另存本机备份");
            var excluded = host.Prefs.Values.Where(x => x.Excluded && !host.Privacy.Owner(x.Id) && !host.Db.PreferenceDamaged(x.Id)).ToList();
            if (excluded.Count > 0)
            {
                var hidden = Group("已排除的应用", SettingsPage.Privacy);
                foreach (var item in excluded)
                {
                    string name = host.Data.Get(item.Id)?.Name ?? "未关联的应用";
                    Command(hidden, name, "恢复显示", () =>
                    {
                        var copy = item.Copy();
                        copy.Excluded = false;
                        host.WritePref(copy);
                    }, accessible: name + "，恢复显示").ToolTip = "恢复 " + name + " 的使用记录显示。";
                }
            }
        }

        private void PrepareReview()
        {
            var model = Group("问答与复核", SettingsPage.Review);
            var service = AiSettings.Load(host.Db);
            Link(model, service.ServiceName, host.ConfigureAi, service.Enabled ? "逐批确认" : "已关闭",
                "配置服务、密钥与预算。只发送主动确认的内容，回答不会执行文件操作。");
            bool ready = service.Enabled && host.Data.Volumes.Any(x => x.Generation > 0 && x.Supported);
            var review = Command(model, "目录复核", "选择目录", () => host.SelectForModel(host.Home.Surface.Selected),
                ready ? "选择候选目录并预览请求。" : service.Enabled ? "需要可用的磁盘索引。" : "请先启用模型服务。", "选择目录复核");
            review.IsEnabled = ready;
            ToolTipService.SetShowOnDisabled(review, true);
            Ui.Explanation("只有你逐批确认的内容会发送给模型。回答不会执行文件操作。", "Hint", "Sub", 13)
                .Gap(13, 0, 8, 8).AddTo(menu.Page(SettingsPage.Review));
        }
        // 空闲时每次仅构造一个固定分组。开关初值等到真正打开时再读取，不会触发写入。
        private readonly Dictionary<string,Action> synchronizeChecks=new Dictionary<string,Action>();
        private int preparedGroups;
        internal bool WarmGroup()
        {
            if(preparedGroups>=4)return false;
            switch(preparedGroups++)
            {
                case 0:PrepareGeneral();return true;
                case 1:PrepareSpace();return true;
                case 2:PrepareHelp();return true;
                case 3:PrepareScan();return true;
            }
            return false;
        }
        private void PrepareGeneral()
        {
            if(menu.Page(SettingsPage.General).Children.Count!=0)return;
            var startup = Group("启动与窗口", SettingsPage.General);
            Check(startup, "启动时更新应用登记", "scanStartup", "打开 Volmica 时检查应用列表。");
            Check(startup, "关闭窗口后留在托盘", "historyTrayOnClose", "可从托盘右键菜单退出。查看使用历史无需常驻。");
            var display = Group("界面与操作", SettingsPage.General);
            Check(display, "界面动效", "disableMotion", "切换磁盘、拖动方块和按下按钮时播放动画。", invert: true);
            Check(display, "专业模式", "expertView", "显示文件身份与详细计量。");
            Link(display, "核对应用与游戏图标", () => _ = host.CheckArtwork(), hint: "查看原图、来源和缺失项。自动匹配只使用本机图标。");
        }
        private void PrepareSpace()
        {
            if(menu.Page(SettingsPage.Space).Children.Count!=0)return;
            var changes = Group("空间记录与提醒", SettingsPage.Space);
            Check(changes, "记录空间变化", "pauseSpaceHistory",
                "在本机保存占用摘要、应用名称和目录身份，通常保留 45 天。关闭后仍可查看已有记录。", invert: true);
            Check(changes, "可用空间低于 10% 时提醒", "lowSpaceHint", "在总览提醒剩余空间不足的磁盘。");
            var analysis = Group("关联分析", SettingsPage.Space);
            Check(analysis, "打开详情时核对工程与照片关联", "detailReferences",
                "在本机读取工程引用、XMP 和图片头，缓存 30 天。关闭后仅进入关联画板时核对。");
        }
        private void PrepareHelp()
        {
            if(menu.Page(SettingsPage.Help).Children.Count!=0)return;
            var help = Group("使用帮助", SettingsPage.Help);
            Link(help, "离线使用说明", () => host.Try(Shell.OpenGuide), "F1");
            Link(help, "快捷键", Shortcuts);
            Link(help, "文件处理规则", FileRules);
            var support = Group("诊断与版本", SettingsPage.Help);
            Link(support, "诊断日志", Diagnostics, "预览与导出", "查看本次运行的任务、耗时和错误码。仅在确认后保存到本机。");
            var info = menu.Page(SettingsPage.Help);
            var version = typeof(Info).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? Info.Version;
            var about = Ui.Text(Info.Title + "   v" + version + "   ·   Windows 10 / 11 x64   ·   未签名", "Hint", "Dim", 12.5).Help(
                "当前系统构建 " + DesktopWindows.Current.Build +
                "\n" + System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription +
                "  /  SQLite " + host.Db.SQLiteVersion).Gap(6).AddTo(info);
            about.TextWrapping = TextWrapping.Wrap;
            about.TextAlignment = TextAlignment.Center;
            about.HorizontalAlignment = HorizontalAlignment.Center;
            var conditions=Ui.Text("PolyForm Noncommercial 1.0.0  ·  限非商业使用  ·  Windows 11 待实测", "Hint", "Dim", 12.5)
                .Help("仅在 Windows 10 22H2 x64（19045）验证。许可全文见程序目录中的 LICENSE.txt。").AddTo(info);
            conditions.TextWrapping=TextWrapping.Wrap;
            conditions.TextAlignment=TextAlignment.Center;
            conditions.HorizontalAlignment=HorizontalAlignment.Center;
        }
        private bool appearanceBuilt, appearanceReady;
        // 仅预建固定控件。挂载时再按当时的主题、明暗和壁纸同步，预热不写入偏好。
        internal bool WarmAppearance()
        {
            if(!personalization || appearanceBuilt)return false;
            sections.Children.Clear();
            Heading("个性化", true);
            var row = new UniformGrid { Rows = 1, Columns = themes.Length, Margin = new Thickness(-6, 0, -6, 16) }.AddTo(sections);
            AutomationProperties.SetName(row, "主题");
            void AddSkin(SkinKind skin, string name)
            {
                var tile = new StackPanel();
                var preview = new Image { MaxHeight = 144, Stretch = Stretch.Uniform }.AddTo(tile);
                previews[(int)skin] = preview;
                var label = Ui.Text(name, "SectionTitle", null, 14).Gap(8).AddTo(tile);
                label.HorizontalAlignment = HorizontalAlignment.Center;
                var option = new RadioButton
                {
                    Content = tile, Style = Ui.Style("SkinOption"), Margin = new Thickness(6, 0, 6, 0),
                    GroupName = "SkinChoice", Tag = skin
                }.AddTo(row);
                AutomationProperties.SetName(option, name);
                themes[(int)skin] = option;
                option.Checked += (s, e) => SaveChoice(() => host.SetSkin(skin));
            }
            AddSkin(SkinKind.Glass, "玻璃");
            AddSkin(SkinKind.Gel, "果冻");
            AddSkin(SkinKind.Gilt, "英式印金");
            var display = Group(null);
            var modes = new UniformGrid { Rows = 1, Columns = 2 };
            RadioButton Mode(string label, bool dark)
            {
                var option = new RadioButton
                {
                    Style = Ui.Style("Segment"), Content = label, GroupName = "ModeChoice",
                    MinWidth = 76, MinHeight = 32
                }.AddTo(modes);
                AutomationProperties.SetName(option, label + "模式");
                option.Checked += (s, e) => SaveChoice(() => host.SetAppearance(dark));
                return option;
            }
            light = Mode("浅色", false);
            night = Mode("深色", true);
            var modesBox = new Border { Style = Ui.Style("SegmentBox"), Child = SelectionRail.Group(modes) };
            var caption = Ui.Text("显示模式", "Hint", "Ink", 14.5);
            caption.VerticalAlignment = VerticalAlignment.Center;
            Ui.Pair(caption, modesBox).Gap(8, 8, 16, 16).Help("每套主题分别记住明暗选择。").AddTo(display);
            Divider(display);
            finishButton=Ui.Btn("壁纸设置",host.EditMapStyle,"PreferenceLink")
                .Help("选择预设壁纸、自定义图片或纯色，也可调节玻璃效果。").AddTo(display);
            finishButton.Padding=new Thickness(14.5,12,14.5,12);
            var detail=new Grid();
            detail.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(1,GridUnitType.Star) });
            detail.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(1,GridUnitType.Star) });
            var words=new StackPanel { VerticalAlignment=VerticalAlignment.Center }.AddTo(detail);
            Ui.Text("壁纸设置","Hint","Ink",15).AddTo(words).FontWeight=FontWeights.SemiBold;
            finishStatus=Ui.Text("","Hint","Sub",13).Gap(6).AddTo(words);
            finish=new FinishPreview { Height=112, Margin=new Thickness(12,0,12,0) }.AddTo(detail);
            Grid.SetColumn(finish,1);
            finishButton.Content=Ui.Pair(detail,Ui.Glyph(ToolSymbol.Next,15,"Dim"));
            void FitPreview() => finish.Height=ActualHeight<410 ? 64 : ActualHeight<520 ? 88 : 116;
            SizeChangedEventHandler adapt=(s,e)=>FitPreview();
            detail.Loaded+=(s,e)=>{SizeChanged+=adapt;FitPreview();};
            detail.Unloaded+=(s,e)=>SizeChanged-=adapt;
            appearanceBuilt = true;
            return true;
        }

        internal void SyncFinish()
        {
            if(finish==null)return;
            finish.Paint(host.MapStyle);
            foreach(var option in themes)
            {
                var skin=(SkinKind)option.Tag;
                bool dark=Appearance.Skin==skin?Desk.Dark:Appearance.PreferredDark(host.Db,skin);
                previews[(int)skin].Source=SkinPreview.Draw(skin,dark,host.MapStyle);
            }
            finishStatus.Text=host.MapStyle.Description+(Appearance.Skin==SkinKind.Glass
                ? "\n玻璃磨砂  "+host.MapStyle.FrostLevel+"%" : "");
            AutomationProperties.SetName(finishButton,"壁纸设置，"+finishStatus.Text.Replace("\n","，"));
        }

        private void SaveChoice(Action apply)
        {
            if (syncing) return;
            host.Try(apply);
            if(themes[(int)Appearance.Skin].IsChecked!=true || (Desk.Dark?night:light).IsChecked!=true)SyncAppearance();
        }

        internal void SyncAppearance()
        {
            if (night == null || syncing) return;
            syncing = true;
            try
            {
                (Desk.Dark ? night : light).IsChecked = true;
                themes[(int)Appearance.Skin].IsChecked = true;
                SyncFinish();
            }
            finally { syncing = false; }
        }

        private void Heading(string title, bool first = false, StackPanel owner = null)
        {
            var heading = Ui.Text(title, "SectionTitle", "Ink", first ? 20 : 16);
            if (menu == null) heading.Gap(first ? 0 : 24, 12);
            else heading.SetResourceReference(MarginProperty, first ? SettingsMenu.FirstGap : SettingsMenu.GroupGap);
            heading.AddTo(owner ?? sections);
        }
        private StackPanel Group(string title, SettingsPage? page = null)
        {
            var owner = page.HasValue ? menu.Page(page.Value) : sections;
            if (title != null) Heading(title, owner.Children.Count == 0, owner);
            var content = new StackPanel();
            var panel = Ui.Card(content, 4).AddTo(owner);
            panel.BorderThickness = new Thickness(0);
            panel.SetResourceReference(Border.BackgroundProperty, "GroupSurface");
            return content;
        }
        private static void Divider(StackPanel parent)
        {
            if (parent.Children.Count == 0) return;
            var line = new Border { Height = 1, Margin = new Thickness(16, 0, 16, 0), IsHitTestVisible = false };
            line.SetResourceReference(Border.BackgroundProperty, "Hairline");
            line.AddTo(parent);
        }
        private static CheckBox Toggle(StackPanel parent, string caption, string hint)
        {
            Divider(parent);
            var toggle = new CheckBox { Style = Ui.Style("PreferenceToggle"), Content = caption,
                ContentTemplate = (DataTemplate)Application.Current.FindResource("SettingCaption"), Tag = hint };
            toggle.SetResourceReference(MinHeightProperty, SettingsMenu.ToggleHeight);
            AutomationProperties.SetName(toggle, caption);
            return toggle.Help(hint).AddTo(parent);
        }
        private static Button Link(StackPanel parent, string label, Action action, string value = null, string hint = null)
        {
            Divider(parent);
            var button = Ui.Btn(label, action, "PreferenceLink").Help(hint);
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (!string.IsNullOrEmpty(value))
            {
                Ui.Text(value, "Hint", "Dim", 13.5).Gap(0, 0, 0, 9).AddTo(right);
                AutomationProperties.SetName(button, label + "，" + value);
            }
            var arrow = new ToolGlyph { Symbol = ToolSymbol.Next, Width = 15, Height = 15, Opacity = .72 };
            arrow.SetResourceReference(ToolGlyph.ForegroundProperty, "Dim");
            arrow.AddTo(right);
            button.Content = Ui.Pair(Ui.Text(label, "Hint", "Ink", 14.5).Gap(0, 0, 0, 14), right);
            return button.AddTo(parent);
        }
        // 维护操作只由右侧的明确按钮触发，保留原有确认、取消和错误处理。
        private static Button Command(StackPanel parent, string label, string verb, Action action,
            string hint = null, string accessible = null)
        {
            Divider(parent);
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            Ui.Explanation(label, "Hint", "Ink", 14.5).AddTo(words);
            if (!string.IsNullOrEmpty(hint))
                Ui.Explanation(hint, "Hint", "Sub", 12.5).Gap(3).AddTo(words);
            var command = Ui.Btn(verb, action).Help(hint);
            command.Padding = new Thickness(12, 5, 12, 5);
            command.MinWidth = 96;
            command.FontSize = 13.5;
            command.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetName(command, accessible ?? label);
            Ui.Pair(words.Gap(0, 0, 0, 16), command).Gap(12, 12, 16, 16).AddTo(parent);
            return command;
        }
        private static void SettleSwitches(DependencyObject scope)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(scope); i++)
            {
                var child = VisualTreeHelper.GetChild(scope, i);
                if (child is SwitchTrack track) track.Settle();
                else SettleSwitches(child);
            }
        }

        internal Func<string> DiagnosticDestinationForTest {get;set;}
        private void Diagnostics()
        {
            var panel=new StackPanel();
            var summary=Ui.Explanation("","Body","Ink",14).Gap(4).AddTo(panel);
            Ui.Explanation("仅保留本次运行最近 200 条事件。日志包含版本、任务、时间和错误码，不含文件名、路径、问答、密钥或资料库。不会自动上传。",
                "Body","Dim",13).Gap(12).AddTo(panel);
            Ui.Section("导出预览").AddTo(panel);
            var detail=Ui.Explanation("","Body","Sub",12.5).AddTo(panel);
            AutomationProperties.SetAutomationId(detail,"diagnosticPreview");

            var footer=new StackPanel();
            var feedback=Ui.Explanation("","Hint","Sub",12.5).Gap(0,0,0,8).AddTo(footer);
            AutomationProperties.SetLiveSetting(feedback,AutomationLiveSetting.Polite);
            var refresh=Ui.Btn("刷新",null);
            var clear=Ui.Btn("清空记录",null);
            var export=Ui.Btn("导出日志…",null,"Primary");
            AutomationProperties.SetAutomationId(export,"exportDiagnostics");
            Ui.Pair(Ui.Row(refresh,clear),export).AddTo(footer);
            SupportSummary.Report report=null;
            bool confirming=false;
            CancellationTokenSource writing=null;
            panel.Unloaded+=(s,e)=>writing?.Cancel();
            void ResetClear()
            {
                confirming=false;
                clear.Content="清空记录";
                AutomationProperties.SetName(clear,"清空记录");
            }
            void Preview()
            {
                ResetClear();
                report=new SupportSummary.Report();
                summary.Text=report.Summary;
                detail.Text=report.Details;
                feedback.Text="将保存上述摘要和预览为 UTF-8 文本。新事件需刷新后查看。";
                clear.IsEnabled=report.Count>0;
                if(host.PaneContent.Content==panel)host.PaneScroll.ScrollToTop();
            }
            refresh.Click+=(s,e)=>Preview();
            clear.Click+=(s,e)=>
            {
                if(!confirming)
                {
                    clear.Content="确认清空";
                    AutomationProperties.SetName(clear,"确认清空");
                    confirming=true;
                    feedback.Text="再次点击将清空本次记录，已导出的文件不受影响。";
                    return;
                }
                SupportSummary.Clear();
                Preview();
                feedback.Text="本次诊断记录已清空。";
            };
            export.Click+=async(s,e)=>
            {
                if(writing!=null)return;
                ResetClear();
                using var cancel=writing=new CancellationTokenSource();
                export.IsEnabled=clear.IsEnabled=refresh.IsEnabled=false;
                try
                {
                    string file=host.IsTest?DiagnosticDestinationForTest?.Invoke():DiagnosticExport.Choose(host);
                    if(file==null){feedback.Text="已取消，未保存文件。";return;}
                    var snapshot=report;
                    var policy=new FilePolicy(host.Data,host.Db.DirectoryPath);
                    feedback.Text="正在保存并核对日志…";
                    await Task.Run(()=>DiagnosticExport.Write(snapshot,file,policy,cancel.Token));
                    feedback.Text="诊断日志已保存并核对。分享前请先检查内容。";
                }
                catch(Exception ex)
                {
                    if(!(ex is OperationCanceledException))SupportSummary.Record(ex,LogArea.Export);
                    feedback.Text=DiagnosticExport.Explain(ex);
                }
                finally
                {
                    writing=null;
                    export.IsEnabled=refresh.IsEnabled=true;
                    clear.IsEnabled=report.Count>0;
                }
            };
            Preview();
            host.ShowPanel("诊断日志",panel,footer,578,"sheet:diagnostics");
        }

        private void DataLocation()
        {
            var content = new StackPanel();
            Ui.Text(Info.Portable ? "便携版" : "当前用户", "SectionTitle").AddTo(content);
            Ui.PathText(host.Db.DirectoryPath).Gap(8).AddTo(content);
            if (!string.IsNullOrEmpty(host.Db.UpgradeSource))
            {
                Ui.Section("升级前的副本").AddTo(content);
                Ui.PathText(host.Db.UpgradeSource).AddTo(content);
                Ui.Explanation("副本已通过完整性检查。旧版只能使用升级前的独立副本。", "Body", "Green", 13).Gap(8).AddTo(content);
            }
            var open = Ui.Btn("打开数据文件夹", () => host.Try(() => Shell.ShowLocation(host.Db.DirectoryPath)), "Primary");
            host.ShowPanel("数据位置", content, open, 522);
        }
        private void FileRules()
        {
            var body = new StackPanel();
            Ui.Text("可处理的文件", "SectionTitle").AddTo(body);
            Ui.Text("只处理本机固定 NTFS 卷上的普通文件和独立文件夹。遇到链接、硬链接、占位、附加数据流、特殊属性、过长路径或自定义权限时跳过。含此类文件的整个文件夹也会保留。").Gap().AddTo(body);
            Ui.Section("移动与校验").AddTo(body);
            Ui.Text("同盘移动保留文件身份。跨盘先复制并逐项校验内容及时间，整批目标通过后再把原件放进回收站。副本继承目标目录权限。重名、空间不足或内容变化时不会覆盖原件。").Gap(4).AddTo(body);
            host.ShowPanel("文件处理规则", body, width: 522, key: "sheet:rules");
        }
        private void Shortcuts()
        {
            var body = new StackPanel();
            var tabs = new UniformGrid { Columns = 3, Rows = 1 };
            new Border { Style = Ui.Style("SegmentBox"), Child = SelectionRail.Group(tabs), Padding = new Thickness(2),
                HorizontalAlignment = HorizontalAlignment.Stretch }.Gap(0, 11).AddTo(body);

            var pages = new Grid().AddTo(body);
            (StackPanel left, StackPanel right) Group(string name)
            {
                bool initial = tabs.Children.Count == 0;
                var page = new UniformGrid { Columns = 2, Rows = 1, VerticalAlignment = VerticalAlignment.Top,
                    Visibility = initial ? Visibility.Visible : Visibility.Hidden }.AddTo(pages);
                var first = new StackPanel().Gap(0, 0, 3, 17).AddTo(page);
                var last = new StackPanel().Gap(0, 0, 17, 3).AddTo(page);
                var tab = new RadioButton
                {
                    Style = Ui.Style("Segment"), Content = name, IsChecked = initial, MinHeight = 31,
                    Padding = new Thickness(10, 4, 10, 4)
                }.AddTo(tabs);
                AutomationProperties.SetName(tab, name + "快捷键");
                tab.Checked += (sender, args) =>
                {
                    foreach (var section in pages.Children.OfType<UniformGrid>())
                        section.Visibility = section == page ? Visibility.Visible : Visibility.Hidden;
                    host.PaneScroll.ScrollToTop();
                };
                return (first, last);
            }

            void Row(Panel parent, string label, params string[] keys)
            {
                var caps = Ui.Row();
                foreach (var key in keys)
                {
                    var text = Ui.Text(key, "Body", "Ink", 12.5);
                    text.VerticalAlignment = VerticalAlignment.Center;
                    text.HorizontalAlignment = HorizontalAlignment.Center;
                    var cap = new Border { Child = text, MinWidth = 25, Height = 23, Padding = new Thickness(6, 0, 6, 0),
                        VerticalAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(1) };
                    cap.SetResourceReference(Border.BackgroundProperty, "Pale");
                    cap.SetResourceReference(Border.BorderBrushProperty, "Edge");
                    cap.SetResourceReference(Border.CornerRadiusProperty, "TagRadius");
                    cap.Gap(0, 0, 4).AddTo(caps);
                }
                string spoken = string.Join(" + ", keys);
                var title = Ui.Text(label, "Body", "Ink", 13.5);
                title.VerticalAlignment = VerticalAlignment.Center;
                title.TextWrapping = TextWrapping.Wrap;
                var row = Ui.Pair(title.Gap(0, 0, 0, 5), caps);
                row.MinHeight = 31;
                AutomationProperties.SetName(title, label + "，" + spoken);
                AutomationProperties.SetAcceleratorKey(title, spoken);
                row.AddTo(parent);
            }

            var main = Group("通用");
            Row(main.left, "总览或返回根层", "Ctrl", "1");
            Row(main.left, "文件", "Ctrl", "2");
            Row(main.left, "统计", "Ctrl", "3");
            Row(main.left, "应用", "Ctrl", "4");
            Row(main.left, "记录", "Ctrl", "5");
            Row(main.left, "设置", "Ctrl", "6");
            Row(main.left, "合集", "Ctrl", "7");
            Row(main.right, "搜索", "Ctrl", "F");
            Row(main.right, "扫描或刷新", "F5");
            Row(main.right, "扫描全部磁盘", "Ctrl", "Shift", "R");
            Row(main.right, "返回", "Alt", "←");
            Row(main.right, "关闭或取消", "Esc");
            Row(main.right, "上下文菜单", "Shift", "F10");
            Row(main.right, "离线说明", "F1");

            var files = Group("文件");
            Row(files.left, "输入路径", "Ctrl", "L");
            Row(files.left, "上一级", "Alt", "↑");
            Row(files.left, "后退", "Alt", "←");
            Row(files.left, "前进", "Alt", "→");
            Row(files.left, "打开", "Enter");
            Row(files.left, "全选", "Ctrl", "A");
            Row(files.left, "反选", "Ctrl", "I");
            Row(files.left, "属性", "Alt", "Enter");
            Row(files.right, "新建文件夹", "Ctrl", "Shift", "N");
            Row(files.right, "重命名", "F2");
            Row(files.right, "复制", "Ctrl", "C");
            Row(files.right, "复制路径", "Ctrl", "Shift", "C");
            Row(files.right, "粘贴副本", "Ctrl", "V");
            Row(files.right, "移动", "Ctrl", "M");
            Row(files.right, "预览回收", "Delete");
            Row(files.right, "上下文菜单", "Shift", "F10");

            var views = Group("视图");
            void Caption(Panel panel, string text) => Ui.Text(text, "SectionTitle", "Ink", 14).Gap(5, 4).AddTo(panel);
            Caption(views.left, "分类方块");
            Row(views.left, "一屏总览", "Ctrl", "−");
            Row(views.left, "滚动浏览", "Ctrl", "0");
            Row(views.left, "向上滚动", "PgUp");
            Row(views.left, "向下滚动", "PgDn");
            Caption(views.right, "关联画板");
            Row(views.right, "放大", "Ctrl", "+");
            Row(views.right, "缩小", "Ctrl", "−");
            Row(views.right, "适应窗口", "Ctrl", "0");
            Row(views.right, "刷新画板", "F5");
            Caption(views.left, "文件问答");
            Row(views.left, "预览提问", "Ctrl", "Enter");
            Caption(views.right, "空间变化");
            Row(views.right, "首条记录", "Home");
            Row(views.right, "末条记录", "End");
            host.ShowPanel("快捷键", body, width: 584, key: "sheet:shortcuts");
        }
        private async void Backup()
        {
            if (!host.Idle())
                return;
            if (!Ui.Confirm(host, "备份本机数据", "备份包含私人路径、标签和旧版记录，未加密。请选择只有自己可访问的新位置。备份不含原文件、Windows 系统历史或模型授权。主库和目标盘各需一份副本的空间，可在后台备份时取消。", "选择保存位置"))
                return;
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "保存数据库副本",
                Filter = Info.Title+" 本机备份 (*.db)|*.db",
                FileName = Info.Title+"-备份-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + ".db",
                DefaultExt = ".db",
                AddExtension = true,
                OverwritePrompt = false
            };
            if (dialog.ShowDialog(host) != true)
                return;
            await host.BackupProfile(dialog.FileName);
        }
        private void Check(StackPanel parent, string caption, string key, string hint = null, bool invert = false)
        {
            var c = Toggle(parent, caption, hint);
            AutomationProperties.SetAutomationId(c, key);
            bool saving=false;
            synchronizeChecks[key]=()=>
            {
                bool prior=saving;
                saving=true;
                try{c.IsChecked=host.Db.Flag(key,key is "watchIndex" or "detailReferences")!=invert;}
                finally{saving=prior;}
            };
            void Persist(object sender, RoutedEventArgs e)
            {
                if(saving)return;
                saving=true;
                bool choice=c.IsChecked==true;
                try
                {
                    host.Try(()=>
                    {
                        try
                        {
                            host.Db.Toggle(key, choice != invert);
                            if (key == "disableMotion")
                            {
                                host.MotionPreferenceChanged();
                                if (!choice) SettleSwitches(sections);
                            }
                        }
                        catch { c.IsChecked=!choice; throw; }
                    });
                }
                finally { saving=false; }
            }
            c.Checked += Persist;
            c.Unchecked += Persist;
        }
    }
}
