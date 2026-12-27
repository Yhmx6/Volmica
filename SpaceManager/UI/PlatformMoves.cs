using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;

namespace SpaceManager
{
    public partial class MainWindow
    {
        internal Func<string,string,CancellationToken,PlatformObservation> PlatformForTest {get;set;}
        internal Action<string> OpenOfficialForTest {get;set;}
        private PlatformObservation ObservePlatform(string provider,string identity,CancellationToken token)
        {
            if(!IsTest)return PlatformTransfer.Observe(provider,identity,token);
            if(PlatformForTest==null)throw new IOException("没有指定隔离的平台样本。");
            return PlatformForTest(provider,identity,token);
        }
        private void OfficialTool(string uri)
        {
            if(IsTest)
            {
                if(OpenOfficialForTest==null)throw new IOException("隔离窗口不允许启动实际平台。");
                OpenOfficialForTest(uri);return;
            }
            using var process=Process.Start(new ProcessStartInfo(uri){UseShellExecute=true});
        }
        internal static string OfficialSteps(string provider)=>provider==PlatformTransfer.SteamClient?
            "在 Steam 的“设置 → 存储空间”选择来源盘，勾选游戏后点“移动”，指定目标游戏库。若没有目标库，先在 Steam 添加。":
            "在 Windows 的应用列表找到此应用。如果“移动”可用，选择目标磁盘并按系统提示操作。没有可用的“移动”按钮则暂不支持。";
        private static Expander PlatformSection(string label,FrameworkElement content,string target="")
        {
            var title=Ui.Text(label,"Body","Ink",13.5);
            var fold=target==""?Ui.Disclosure(label,content,title):
                Ui.Disclosure(label+"，目标 "+target,content,Ui.Pair(title,Ui.Text("目标  "+target,"Hint","Sub",13)));
            fold.Expanded+=(s,e)=>fold.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(()=>
            {
                if(fold.IsExpanded && fold.IsVisible)fold.BringIntoView();
            }));
            return fold;
        }
        private static Expander PlatformHelp(string provider,string target="")=>PlatformSection(provider+" 迁移步骤",
            Ui.Explanation(OfficialSteps(provider),"Body","Sub",13).Gap(2,7),target);
        internal async void PlatformOptions(Installed app)
        {
            if(!Idle())return;
            var provider=PlatformTransfer.Provider(app);
            if(provider==""){Toast("此程序尚无已核实的官方迁移入口，保留当前安装位置。",true);return;}
            var body=new StackPanel();
            var amount=Ui.Text("","SectionTitle","Ink",16);
            Ui.Pair(Ui.Explanation(app.Name,"SectionTitle","Ink",18).Gap(0,0,0,10),amount).AddTo(body);
            var pending=Ui.Explanation("正在核对本机登记、位置和实际占用…").Gap(12).AddTo(body);
            ShowPanel("官方工具搬家",body,null,628,"sheet:official");
            var token=sheetToken.Token;
            var identifier=PlatformTransfer.Identifier(app);
            try
            {
                var before=await Task.Run(()=>ObservePlatform(provider,identifier,token),token);
                if(token.IsCancellationRequested || shuttingDown)return;
                body.Children.Remove(pending);
                amount.Text=Info.Bytes(before.Allocated,2);
                Ui.PathText(before.Path).Help("当前安装位置").Gap(4,11).AddTo(body);
                var candidates=Data.Volumes.Where(v=>v.CanChange && v.Id!=before.Volume).GroupBy(v=>v.Id,Info.CI).Select(x=>x.First()).ToArray();
                if(candidates.Length==0){Ui.Explanation("需要另一块在线的本机固定 NTFS 磁盘。").AddTo(body);return;}
                var estimate=Ui.Explanation("","Hint","Sub",13);
                estimate.VerticalAlignment=VerticalAlignment.Center;
                Ui.Pair(Ui.Text("目标磁盘","SectionTitle","Ink",15),estimate).AddTo(body);
                var disks=new ComboBox{MinHeight=35};
                AutomationProperties.SetName(disks,"平台迁移目标卷");
                AutomationProperties.SetLiveSetting(estimate,AutomationLiveSetting.Polite);
                foreach(var v in candidates)disks.Items.Add(v.Name+"　"+Info.Bytes(v.Available)+" 可用　·　"+Desk.Label(v));
                var selector=new Grid().Gap(6,9).AddTo(body);
                disks.AddTo(selector);
                var prompt=Ui.Text("选择磁盘","Hint","Sub",13).Gap(0,0,13).AddTo(selector);
                prompt.VerticalAlignment=VerticalAlignment.Center;
                prompt.IsHitTestVisible=false;
                Ui.Explanation("请先退出应用并备份配置和存档。平台可能需要额外空间。","Body","Ink",13).AddTo(body);
                Ui.Explanation("这里只保存记录并打开官方工具。完成后请回到操作记录核对。","Hint","Sub",13).Gap(3).AddTo(body);
                PlatformHelp(provider).Gap(5,0,-6,-6).AddTo(body);
                var error=Ui.Explanation("","Hint","Red",13).Gap(0,8);
                error.Visibility=Visibility.Collapsed;
                AutomationProperties.SetLiveSetting(error,AutomationLiveSetting.Assertive);
                var launch=Ui.Btn("记录并打开 "+provider,null,"Primary");
                launch.IsEnabled=false;
                var foot=new StackPanel();
                error.AddTo(foot);
                Ui.Pair(Ui.Btn("取消",HideDrawer,"Quiet"),launch).AddTo(foot);
                PaneFoot.Child=foot;
                PaneFoot.Visibility=Visibility.Visible;
                disks.SelectionChanged+=(s,e)=>{
                    error.Visibility=Visibility.Collapsed;
                    disks.Help(disks.SelectedItem as string);
                    prompt.Visibility=Ui.Show(disks.SelectedIndex<0);
                    if(disks.SelectedIndex<0)
                    {
                        launch.IsEnabled=false;estimate.Text="";estimate.Help("");estimate.Foreground=Ui.Color("Sub");return;
                    }
                    var selected=candidates[disks.SelectedIndex];
                    launch.IsEnabled=selected.Available>=before.Allocated;
                    estimate.Text=launch.IsEnabled?"预计可用 "+Info.Bytes(selected.Available-before.Allocated):
                        "还需 "+Info.Bytes(before.Allocated-selected.Available);
                    estimate.Help(launch.IsEnabled?"按当前安装目录估算。源盘释放量以平台处理后的实际读数为准。":"目标空间不足，请选择其他磁盘。");
                    estimate.Foreground=Ui.Color(launch.IsEnabled?"Sub":"Red");
                };
                launch.Click+=async (s,e)=>{
                    if(disks.SelectedIndex<0 || !launch.IsEnabled)return;
                    var target=candidates[disks.SelectedIndex];
                    error.Visibility=Visibility.Collapsed;
                    launch.IsEnabled=disks.IsEnabled=false;
                    try
                    {
                        var plan=await Task.Run(()=>{
                            var latest=ObservePlatform(provider,identifier,token);
                            if(latest.Key!=before.Key || latest.Version!=before.Version || latest.Allocated!=before.Allocated)
                                throw new IOException("安装信息发生变化，请重新核实。");
                            return PlatformTransfer.Prepare(app,latest,target);
                        },token);
                        if(token.IsCancellationRequested || shuttingDown)return;
                        PlatformTransfer.Begin(plan,Db,OfficialTool);
                        PlatformDetail(plan);
                    }
                    catch(OperationCanceledException){}
                    catch(Exception failure)
                    {
                        if(token.IsCancellationRequested)return;
                        error.Text=Info.ShortError(failure);error.Visibility=Visibility.Visible;
                        launch.IsEnabled=disks.IsEnabled=true;
                    }
                };
            }
            catch(OperationCanceledException){}
            catch(Exception e)
            {
                if(token.IsCancellationRequested)return;
                pending.Text="暂不能核实此应用。"+Info.ShortError(e)+"\n未执行任何文件操作。";pending.Foreground=Ui.Color("Red");
            }
        }

        internal void PlatformDetail(WorkPlan plan)
        {
            var ticket=plan.Platform;
            if(ticket==null){Toast("未找到完整的平台核对记录。",true);return;}
            var body=new StackPanel();
            Ui.Pair(Ui.Explanation(ticket.Title,"SectionTitle","Ink",18).Gap(0,0,0,10),Ui.Badge(plan.State)).AddTo(body);
            if(!string.IsNullOrWhiteSpace(plan.Note))
                Ui.Explanation(plan.Note,"Body","Sub",13).Gap(4).AddTo(body);
            bool verified=ticket.VerifiedLocation;
            bool pending=ticket.ConfirmedAt==0 && !ticket.Abandoned;
            var data=verified?new StackPanel():body;
            Ui.Pair(Ui.Text("迁移前","Body","Ink",14),Ui.Text(Info.Bytes(ticket.Before,2),"Body","Ink",14)).Gap(10).AddTo(data);
            Ui.PathText(ticket.PreviousPath).Gap(3).AddTo(data);
            Ui.Explanation(ticket.Provider+"  ·  "+ticket.Identifier,"Hint","Sub",12.5).Gap(3).AddTo(data);
            if(ticket.Observed!="")
            {
                Ui.Pair(Ui.Text("最近登记位置","Body","Ink",14),Ui.Text(Info.Bytes(ticket.Current,2),"Body","Ink",14)).Gap(7).AddTo(body);
                Ui.PathText(ticket.Observed).Gap(2).AddTo(body);
                Ui.Explanation("上次核对  ·  "+LocalTime(ticket.CheckedAt),"Hint").Gap(3).AddTo(data);
            }
            if(verified)
            {
                foreach(var d in plan.Readings)
                    Ui.Fact(d.Name+" 可用空间",Info.Bytes(d.Before)+"  →  "+Info.Bytes(d.After)).Gap(7).AddTo(data);
                if(ticket.VersionBefore!="" || ticket.VersionAfter!="")
                    Ui.Fact("版本",ticket.VersionBefore+"  →  "+ticket.VersionAfter).Gap(6).AddTo(data);
                PlatformSection("迁移明细",data.Gap(0,9),ticket.TargetRoot).Gap(0,0,-6,-6).AddTo(body);
            }
            else if(pending)
                PlatformHelp(ticket.Provider,ticket.TargetRoot).Gap(3,0,-6,-6).AddTo(body);
            else
                Ui.Fact("所选目标",ticket.TargetRoot).Gap(10).AddTo(body);
            var foot=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
            if(verified && pending)
            {
                var save=Ui.Btn("保存核对结果",null,"Primary");
                save.IsEnabled=false;
                var boxes=new List<CheckBox>();
                var checks=new System.Windows.Controls.Primitives.UniformGrid{Columns=2}.AddTo(body);
                foreach(string message in new[]{"从平台正常启动","更新或完整性验证正常","原配置可用或无自定义配置","存档与个人资料正常或不涉及"})
                {
                    var check=new CheckBox{Content=Ui.Explanation(message,"Body","Ink",13),IsChecked=false,MinHeight=28};
                    AutomationProperties.SetName(check,message);
                    check.Gap(0,0,0,5).AddTo(checks);boxes.Add(check);
                    check.OnToggle(value=>save.IsEnabled=boxes.All(x=>x.IsChecked==true));
                }
                save.Click+=(s,e)=>{if(boxes.All(x=>x.IsChecked==true))RecheckPlatform(plan,true);};
                save.HorizontalAlignment=HorizontalAlignment.Right;
                save.Gap(4).AddTo(body);
            }
            if(pending)
            {
                Ui.Btn("停止跟踪",()=>ConfirmLibrary("停止跟踪","这只会停止本程序跟踪结果。已经在官方工具中发起的操作，需要在平台里处理。",
                    "停止跟踪",()=>{ticket.Abandoned=true;plan.State="已停止跟踪";plan.Note="由用户停止跟踪，平台结果未确认。";
                    Db.SaveJob(plan);if(Current==PageId.Jobs)Reload();}),"Quiet").Gap(0,0,0,7).AddTo(foot);
                Ui.Btn("打开官方工具",()=>Try(()=>OfficialTool(PlatformTransfer.UriFor(ticket))),"Flat").Gap(0,0,0,7).AddTo(foot);
                Ui.Btn("核对平台结果",()=>RecheckPlatform(plan,false),verified?"Flat":"Primary").AddTo(foot);
            }
            else
            {
                if(ticket.ConfirmedAt!=0)Ui.Explanation("用户确认启动、更新、配置和存档  ·  "+LocalTime(ticket.ConfirmedAt)).Gap(15).AddTo(body);
                Ui.Btn("完成",HideDrawer,"Primary").AddTo(foot);
            }
            ShowPanel("官方迁移记录",body,foot,615,"sheet:platform-record");
        }
        private async void RecheckPlatform(WorkPlan prior,bool accept)
        {
            if(!Idle())return;
            var plan=Db.Job(prior.Id);
            if(plan?.Platform==null || plan.Platform.Abandoned || plan.Platform.ConfirmedAt!=0)return;
            var t=plan.Platform;
            HideDrawer();
            var answer=await Run("读取官方登记与本机位置",(ct,p)=>{
                try
                {
                    var observation=ObservePlatform(t.Provider,t.Identifier,ct);
                    ct.ThrowIfCancellationRequested();
                    if(accept)PlatformTransfer.Accept(plan,observation,true,true,true,true);
                    else PlatformTransfer.Check(plan,observation);
                }
                catch(Exception error) when(error is not OperationCanceledException)
                {
                    plan.State=PlatformTransfer.Waiting;
                    t.VerifiedLocation=false;t.ConfirmedAt=0;
                    plan.Note="核对未完成。"+Info.ShortError(error);
                }
                ct.ThrowIfCancellationRequested();
                Db.SaveJob(plan);
                return plan;
            },delayMs:250);
            if(answer==null || shuttingDown || closeAfter)return;
            if(answer.Platform.ConfirmedAt!=0)
            {
                Try(()=>Db.RebindOfficialRoot(answer.Platform));
                if(!IsTest)
                {
                    await Scan(false,true);
                    foreach(string path in new[]{t.PreviousPath,t.Observed})
                    {
                        var v=Data.Volumes.FirstOrDefault(x=>x.Online && Ntfs.Same(x.Root,Ntfs.Root(path)));
                        if(v?.Generation>0)await RefreshDisk(v,new[]{path},RefreshOrigin.Operation);
                    }
                }
            }
            if(Current==PageId.Jobs)Reload();
            if(!shuttingDown)PlatformDetail(answer);
        }
    }
}

