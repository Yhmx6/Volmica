using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
namespace SpaceManager
{
    public partial class MainWindow
    {
        private CancellationTokenSource asking;
        internal IClassificationProvider QuestionProviderForTest;
        private void CancelQuestion(){var source=asking;asking=null;source?.Cancel();}
        internal async void AskAbout(string path,bool directory,long? size,string category,string role,string key)
        {
            if(string.IsNullOrEmpty(path)||shuttingDown)return;
            var wait=Ui.Explanation("正在核对文件属性和本机归属…");
            ShowPanel("文件问答",wait,null,560,"ask");
            var data=Data;
            try
            {
                var brief=await Task.Run(()=>
                {
                    long changed=0;
                    string owner="",ownerId="",volume=Ntfs.VolumeAt(path).Id;
                    if(!string.IsNullOrEmpty(key) && Ntfs.SafeParents(path,out _))
                    {
                        var fact=Ntfs.Fact(path);
                        if(fact.TagKey!=key||fact.Folder!=directory)throw new IOException("原位置的对象已变化，请刷新。");
                        changed=fact.Changed;
                        var disk=data.Drive(volume);
                        if(disk?.Generation>0 && disk.Supported)
                        {
                            try
                            {
                                var detail=Index.Detail(disk,key,path);
                                owner=detail.Title;ownerId=detail.Owner;
                                if(!string.IsNullOrEmpty(detail.Role))role=detail.Role;
                                if(!string.IsNullOrEmpty(detail.Category))category=detail.Category;
                                size??=detail.Bytes;
                            }
                            catch(Exception ex) when(Discovery.Recoverable(ex)||ex is Microsoft.Data.Sqlite.SqliteException){}
                        }
                    }
                    return new FileBrief(path,directory,size,category,role,key,owner,changed,ownerId,volume);
                });
                if(shuttingDown||PaneContent.Content!=wait)return;
                QuestionView(brief,"它通常有什么用？移动它可能影响什么？");
            }
            catch(Exception ex)
            {
                if(!shuttingDown && PaneContent.Content==wait)
                    wait.Text="无法核对这个对象。没有读取正文或发送信息。"+Info.ShortError(ex);
            }
        }
        private void QuestionView(FileBrief file,string draft,string previous="",string error="",bool attachName=false,bool attachPrevious=false)
        {
            if(!file.Visible(this.Privacy,file.Volume)){HideDrawer();Toast("该位置已隐藏或隐私清单暂不可读。",true);return;}
            var config=AiSettings.Load(Db);
            var body=new StackPanel();
            var title=Ui.Explanation(file.Name,"SectionTitle","Ink",18).Gap(0,0,0,10);
            Ui.Pair(title,Ui.Badge("本机判断")).AddTo(body);
            string local=string.Join("  ·  ",new[]{file.Folder?"文件夹":"文件",Kind.Display(file.Category),file.Owner,file.Role}
                .Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct());
            Ui.Explanation(local,"Hint","Sub",12.5).Gap(2,7).AddTo(body);
            Ui.Explanation(file.Explanation,"Body","Ink",13.5).Gap(1,4).AddTo(body);
            if(previous!="")
            {
                var answer=Ui.PathText(previous);
                answer.MaxHeight=195;answer.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
                AutomationProperties.SetName(answer,"上一轮回答");
                Ui.Card(answer,12).Gap(8,6).AddTo(body);
                Ui.Explanation("模型可能误判，请核对来源和工程依赖。回答不会触发文件操作。","Hint").AddTo(body);
            }
            var asks=new WrapPanel();
            var caption=Ui.Text(previous==""?"提问":"追问","SectionTitle","Ink",15);
            caption.VerticalAlignment=VerticalAlignment.Center;
            Ui.Pair(caption,asks).Gap(9,5).AddTo(body);
            var input=Ui.Edit(draft,"你的问题");input.MinHeight=60;input.MaxHeight=144;input.VerticalContentAlignment=VerticalAlignment.Top;
            input.TextWrapping=TextWrapping.Wrap;input.AcceptsReturn=true;input.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;input.MaxLength=600;
            foreach(var pair in new[]{("用途","它通常有什么用？哪些信息还不足以确认？"),("能移动吗","移动到其他磁盘可能有什么影响？要先核实哪些依赖？"),("如何核实","怎么确认它属于哪个应用或工程？请给出只读的检查方法。")})
            {
                var choice=Ui.Btn(pair.Item1,()=>{input.Text=pair.Item2;input.CaretIndex=input.Text.Length;input.Focus();},"Quiet");
                choice.Padding=new Thickness(9,1,9,1);choice.MinHeight=29;choice.FontSize=13;
                choice.Help(pair.Item2).Gap(0,0,4).AddTo(asks);
            }
            input.AddTo(body);
            var options=new WrapPanel().Gap(6,1).AddTo(body);
            var name=new CheckBox{Content="附带名称（不含路径）",IsChecked=attachName&&file.AllowName,IsEnabled=file.AllowName}
                .Gap(1,1,0,16).AddTo(options);
            var last=new CheckBox{Content="附带上一轮问答",IsChecked=attachPrevious,Visibility=Ui.Show(previous!="")}
                .Gap(1,1).AddTo(options);
            if(!file.AllowName)Ui.Explanation("该位置可能含敏感信息，仅允许匿名摘要。","Hint").Gap(3).AddTo(body);
            string Privacy()=>name.IsChecked==true || last.IsChecked==true?
                "发送摘要、问题和勾选内容。勿填隐私、密钥或路径。":
                "仅发送匿名摘要与问题。勿填隐私、密钥或路径。";
            var privacy=Ui.Explanation(Privacy(),"Hint","Sub",12);
            privacy.VerticalAlignment=VerticalAlignment.Center;
            if(previous=="")privacy.Gap(1).AddTo(options);
            else privacy.Gap(3).AddTo(body);
            void UpdatePrivacy(bool value)=>privacy.Text=Privacy();
            name.OnToggle(UpdatePrivacy);last.OnToggle(UpdatePrivacy);
            input.Help("不读取文件正文，不将对话保存到本机历史。按 Ctrl+Enter 预览提问。");
            bool ready=config.Enabled && (config.Local || config.HasKey(Db));
            var status=Ui.Explanation(error,"Body","Red",13).Gap(7).AddTo(body);
            bool available=file.Changed!=0;
            status.Visibility=Ui.Show(error!="" || !available);
            if(!available)status.Text="链接、占位文件或身份无法核对的对象仅提供本机说明。";
            var actions=Ui.Row();
            void Settings()=>ConfigureAiFor(()=>QuestionView(file,input.Text,previous));
            if(!ready)
            {
                if(available)Ui.Explanation("模型尚未就绪。外部服务可能收费。","Hint").Gap(5).AddTo(body);
                Ui.Btn("配置模型",Settings,"Primary").AddTo(actions).IsEnabled=available;
            }
            else
            {
                Ui.Btn("模型设置",Settings,"Quiet").AddTo(actions);
                void Preview()
                {
                    try
                    {
                        if(!file.Visible(this.Privacy,file.Volume))throw new InvalidOperationException("该位置已隐藏或隐私清单暂不可读。");
                        config.Validate(config.HasKey(Db));
                        var q=new FileQuestion(config,file,input.Text,name.IsChecked==true,last.IsChecked==true?previous:"");
                        PreviewQuestion(config,q,()=>QuestionView(file,input.Text,previous,"",name.IsChecked==true,last.IsChecked==true));
                    }
                    catch(Exception ex){status.Text=Info.ShortError(ex);status.Visibility=Visibility.Visible;PaneScroll.ScrollToBottom();}
                }
                Ui.Btn("预览提问",Preview,"Primary").Help("查看发送内容和费用   Ctrl+Enter").Gap(0,0,8).AddTo(actions).IsEnabled=available;
                input.PreviewKeyDown+=(s,e)=>{if(available&&Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.Enter){e.Handled=true;Preview();}};
            }
            if(!available || !ready)input.Help("不读取文件正文，不将对话保存到本机历史。");
            var label=Ui.Text(ready?config.ServiceName+"  ·  "+config.Model:"仅本机说明","Hint");
            label.TextWrapping=TextWrapping.NoWrap;label.TextTrimming=TextTrimming.CharacterEllipsis;
            label.VerticalAlignment=VerticalAlignment.Center;label.Help(label.Text);
            var footer=Ui.Pair(label.Gap(0,0,0,8),actions);
            ShowPanel("文件问答",body,footer,565,"ask");
        }
        private void PreviewQuestion(AiSettings profile,FileQuestion question,Action goBack)
        {
            var panel=new StackPanel();
            var title=Ui.Explanation(question.Service,"SectionTitle","Ink",16).Gap(0,0,0,10);
            Ui.Pair(title,Ui.Badge(profile.Local?"本机回环":"外部服务",profile.Local?"Green":"Accent",profile.Local?"Mint":"Pale")).AddTo(panel);
            Ui.Explanation(profile.Address,"Hint").Gap(2,8).AddTo(panel);
            var text=Ui.PathText(question.Preview);AutomationProperties.SetName(text,"发送内容");
            Ui.Card(text,12).AddTo(panel);
            var raw=Ui.PathText(question.Packet.Body);AutomationProperties.SetName(raw,"完整请求正文");
            Ui.Disclosure("查看完整请求正文",raw.Gap(4,8)).Gap(3,0,-6,-6).AddTo(panel);
            decimal cost=(question.Packet.InputUpper*profile.InputPerMillion+question.Packet.OutputUpper*profile.OutputPerMillion)/1000000m;
            Ui.Explanation("1 次请求，最多输出 "+question.Packet.OutputUpper+" 个令牌。"+
                (profile.Priced?"预计预扣 "+Units(cost)+(profile.IsDeepSeek?" 元":" 计费单位")+"，以实际账单为准。":"单价未设置，费用未知。")+
                "\n服务端可能留存请求。本机不保存问答历史。","Hint").Gap(5).AddTo(panel);
            var status=Ui.Explanation("","Body","Red",13).AddTo(panel);
            var send=Ui.Btn("确认发送",null,"Primary");var back=Ui.Btn("返回编辑",goBack);
            send.Click+=async(s,e)=>
            {
                if(asking!=null || !send.IsEnabled || !ReferenceEquals(PaneContent.Content,panel))return;
                if(IsTest && QuestionProviderForTest==null){status.Text="测试窗口没有配置隔离服务。";return;}
                using var cancel=asking=new CancellationTokenSource();
                var token=cancel.Token;
                send.IsEnabled=back.IsEnabled=false;send.Content="正在回答…";
                var stop=Ui.Btn("取消请求",()=>{CancelQuestion();goBack();},"Link").Gap(12).AddTo(panel);
                PaneScroll.ScrollToBottom();
                var trace=SupportSummary.Begin(LogArea.Model);
                try
                {
                    var provider=IsTest?QuestionProviderForTest:new ChatCompletions();
                    string result=await Task.Run(()=>question.Send(Db,provider,true,token),token);
                    if(shuttingDown || asking!=cancel || token.IsCancellationRequested){trace.End(LogResult.Cancelled);return;}
                    asking=null;
                    QuestionView(question.File,"","问："+question.Question+"\n答："+result);
                    trace.End();
                }
                catch(Exception ex)
                {
                    if(shuttingDown || token.IsCancellationRequested || ex is OperationCanceledException)trace.End(LogResult.Cancelled);
                    else trace.End(LogResult.Failed,ex);
                    if(shuttingDown || asking!=cancel || token.IsCancellationRequested)return;
                    status.Text=Info.ShortError(ex)+" 返回编辑后可重新预览。";
                    send.Content="未完成";back.IsEnabled=true;stop.Visibility=Visibility.Collapsed;PaneScroll.ScrollToBottom();
                }
                finally{if(asking==cancel)asking=null;}
            };
            back.HorizontalAlignment=HorizontalAlignment.Left;
            ShowPanel("发送前确认",panel,Ui.Pair(back,send),565,"ask-preview");
        }
    }
}
