using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Threading;
using System.Threading.Tasks;

namespace SpaceManager
{
    internal sealed partial class SpaceTools
    {
        private async void LoadChanges(Volume[] disks)
        {
            int ticket=serial;
            using var cancel=loading=new CancellationTokenSource();
            var ct=cancel.Token;
            var scopeDisks=disks.Where(d=>scope==VolumeScreen.EveryDisk||scope==d.Id).ToArray();
            Ui.Explanation("正在读取本机空间记录…").Gap().AddTo(results);
            try
            {
                var points=await Task.Run(()=>scopeDisks.ToDictionary(v=>v.Id,v=>w.Index.SpacePoints(v,ct),Info.CI),ct);
                if(ticket!=serial || ct.IsCancellationRequested)return;
                RenderChanges(scopeDisks,points);
            }
            catch(Exception ex)
            {
                if(serial==ticket){results.Children.Clear();Ui.Explanation("读取记录失败。"+Info.ShortError(ex)).AddTo(results);}
            }
            finally{if(loading==cancel)loading=null;}
        }
        private void RenderChanges(Volume[] disks,Dictionary<string,List<SpaceSample>> points)
        {
            results.Children.Clear();
            if(w.Db.Flag("pauseSpaceHistory"))
                Ui.Explanation("已暂停记录，仅显示现有历史。","Body","Sub",13).Gap(0,9).AddTo(results);
            if(disks.Length==1){ChangeDetail(disks[0],points[disks[0].Id]);return;}
            Ui.Text("各盘最近两次记录","SectionTitle","Ink",16)
                .Help("各盘独立记录，测量时间可能不同。").Gap(6,7).AddTo(results);
            var list=new StackPanel();
            Ui.Card(list,6).AddTo(results);
            foreach(var disk in disks)
            {
                if(list.Children.Count>0)Ui.Line().Gap(1,1,43,7).AddTo(list);
                var times=points[disk.Id];
                string value=times.Count==0?"暂无记录":times.Count==1?"首次记录":"范围不同";
                if(times.Count>=2 && SpaceHistory.Comparable(times[1],times[0]))
                    value=times[0].Used.HasValue && times[1].Used.HasValue
                        ?"已用变化  "+Info.Signed((times[0].Used-times[1].Used).Value)
                        :"已统计变化  "+Info.Signed(times[0].Counted-times[1].Counted);
                var line=new DockPanel();
                Ui.Glyph(ToolSymbol.Drive,20,"Sub").Gap(0,0,0,12).AddTo(line);
                var text=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
                var name=disk.Name+"  "+Desk.Label(disk);
                LibraryUi.Trimmed(name,14,"Ink",true).AddTo(text);
                string interval=times.Count<2?times.FirstOrDefault()?.ToString():
                    times[1].Local.ToString("MM-dd HH:mm",Info.Display)+" → "+times[0].Local.ToString("MM-dd HH:mm",Info.Display);
                if(interval!=null)LibraryUi.Trimmed(interval,12,"Dim").Gap(3).AddTo(text);
                var end=Ui.Row(LibraryUi.Trimmed(value,13,times.Count>=2?"Ink":"Sub"),Ui.Glyph(ToolSymbol.Next,14,"Dim").Gap(0,0,12));
                Ui.Pair(text,end.Gap(0,0,12)).AddTo(line);
                var open=Ui.Btn("查看 "+disk.Name+" 变化",()=>{scope=disk.Id;Open();},"Quiet");
                open.MinHeight=52;open.Padding=new Thickness(10,7,10,7);
                open.Content=line;open.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                open.Help(name+"  ·  "+times.Count+" 份记录"+(times.Count==0?"":"\n"+string.Join(" ← ",times.Take(2))));
                open.AddTo(list);
            }
        }
        private void ChangeDetail(Volume disk,List<SpaceSample> times)
        {
            if(times.Count<2)
            {
                Button action=null;
                if(disk.Supported && !w.Db.Flag("pauseSpaceHistory"))
                    action=Ui.Btn("扫描 "+disk.Name,()=>{w.HideDrawer();_=w.RefreshDisk(disk);},"Primary");
                if(times.Count==0)
                {
                    EmptyArt.Message(EmptySubject.History,"暂无空间记录","启用记录后，扫描完成会留下一份基准。",action).Gap(32).AddTo(results);
                }
                else
                {
                    var note=new StackPanel();
                    Ui.Text("首次记录  ·  "+times[0],"Body","Sub",13).AddTo(note);
                    Ui.Text(Info.Bytes(times[0].Counted),"PageTitle","Ink",27).Gap(6).AddTo(note);
                    Ui.Text("已统计文件","Hint","Sub",13).Help("有两份可比较的记录后，可以查看变化。").Gap(1).AddTo(note);
                    Ui.Card(note,16).Gap(4,6).AddTo(results);
                    if(action!=null)action.Gap(9).AddTo(results);
                }
                return;
            }
            var when=new[]{"上次扫描","24 小时","7 天","30 天","自选时间"};
            string mask=times[0].Local.Year==times.Last().Local.Year?"MM-dd HH:mm":"yyyy-MM-dd HH:mm";
            string[] Captions()=>times.Select(x=>x.Local.ToString(mask,Info.Display)).ToArray();
            var names=Captions();
            if(names.Distinct().Count()!=names.Length){mask+=":ss";names=Captions();}
            if(names.Distinct().Count()!=names.Length){mask+=".fff";names=Captions();}
            var period=Choice("比较周期",when,0,double.NaN);
            var from=Choice("起始扫描记录",names,1,double.NaN);
            var to=Choice("结束扫描记录",names,0,double.NaN);
            var dates=new Grid().Gap(0,11).AddTo(results);
            void Add(FrameworkElement field,GridLength space)
            {
                Grid.SetColumn(field,dates.ColumnDefinitions.Count);
                dates.ColumnDefinitions.Add(new ColumnDefinition{Width=space});
                field.AddTo(dates);
            }
            Add(period.Gap(0,0,0,8),new GridLength(.78,GridUnitType.Star));
            Add(from,new GridLength(1,GridUnitType.Star));
            Add(Ui.Glyph(ToolSymbol.Next,14,"Dim").Gap(0,0,4,4),GridLength.Auto);
            Add(to,new GridLength(1,GridUnitType.Star));
            var body=new StackPanel().AddTo(results);
            int dimension=0;
            bool selecting=false;
            void Paint()
            {
                body.Children.Clear();
                from.Help(from.SelectedIndex<0?"缺少起始记录":times[from.SelectedIndex].Local.ToString("yyyy-MM-dd HH:mm:ss.fff",Info.Display));
                to.Help(to.SelectedIndex<0?"缺少结束记录":times[to.SelectedIndex].Local.ToString("yyyy-MM-dd HH:mm:ss.fff",Info.Display));
                if(from.SelectedIndex<0 || to.SelectedIndex<0)
                {
                    Ui.Explanation("没有覆盖这个时段的历史记录。最早记录为 "+times.Last()+"。","Body","Sub",14).Gap(10).AddTo(body);
                    return;
                }
                var a=times[from.SelectedIndex];var b=times[to.SelectedIndex];
                if(!SpaceHistory.Comparable(a,b))
                {
                    Ui.Explanation("请选用同一容量、同一扫描范围的两份记录，开始时间需早于结束时间。","Body","Sub",14).Gap(8).AddTo(body);
                    return;
                }
                var delta=b.Used-a.Used;
                var head=new Grid();
                head.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(.98,GridUnitType.Star)});
                head.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1.09,GridUnitType.Star)});
                var lead=new StackPanel{VerticalAlignment=VerticalAlignment.Center}.AddTo(head);
                Ui.Text("磁盘已用变化","Body","Sub",13).AddTo(lead);
                if(delta.HasValue)
                    Ui.Text(Info.Signed(delta.Value),"PageTitle","Ink",27).Gap(2,5).AddTo(lead);
                else Ui.Explanation("无法确认整盘读数","SectionTitle","Ink",16).Gap(3,5).AddTo(lead);
                var counted=Ui.Text("已统计文件   "+Info.Signed(b.Counted-a.Counted),"Body","Sub",12.5);
                counted.Help("扫描覆盖、系统保留、移动和重新分类都可能影响读数。").AddTo(lead);
                var ts=times.Where(t=>t.Time>=a.Time && t.Time<=b.Time && Ntfs.Same(t.Root,b.Root) && t.Total==b.Total).Reverse().ToArray();
                bool chart=ts.Length>=3 && ts.All(t=>t.Used.HasValue);
                var values=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
                Grid.SetColumn(values,1);values.AddTo(head);
                if(chart)new SpaceTrend(ts).AddTo(values);
                if(!chart)
                {
                    Ui.Fact("已用",Info.Bytes(a.Used)+" → "+Info.Bytes(b.Used)).AddTo(values);
                    Ui.Fact("可用",Info.Bytes(a.Available)+" → "+Info.Bytes(b.Available)).Gap(9).AddTo(values);
                }
                Ui.Card(head,14).Gap(0,8).AddTo(body);
                if(chart)
                {
                    var metrics=Ui.Explanation("已用 "+Info.Bytes(a.Used)+" → "+Info.Bytes(b.Used)+"   ·   可用 "+Info.Bytes(a.Available)+" → "+Info.Bytes(b.Available),"Body","Sub",12.5);
                    metrics.Gap(0,6,2).AddTo(body);
                }
                if(a.Skipped!=b.Skipped || a.Stamp!=b.Stamp)
                    Ui.Explanation("分类依据或跳过项数量不同，差异包含归属或覆盖变化。","Body","Sub",12.5).Gap(3,6).AddTo(body);
                period.Help(period.SelectedIndex is >=1 and <=3?
                    "区间起点采用该时段开始时或之前最近的一次记录，按实际扫描时间比较。":"按实际扫描时间比较。");
                var choices=Choice("比较对象",new[]{"按分类","按一级文件夹","按应用、项目等"},dimension,164);
                Ui.Pair(Ui.Text("变化明细","SectionTitle"),choices).Gap(8,5).AddTo(body);
                var changes=new StackPanel().AddTo(body);
                void Show()
                {
                    changes.Children.Clear();
                    dimension=choices.SelectedIndex;
                    string group=new[]{"category","dir","owner"}[dimension];
                    var rows=SpaceHistory.Compare(a,b,group);
                    if(w.Privacy.Active && group=="owner")
                    {
                        var ids=new HashSet<string>(w.Privacy.Items.Where(i=>i.Owner!="" && (i.Volume=="" || i.Volume==disk.Id))
                            .Select(i=>Info.Id(i.Category+"|"+i.Owner)),Info.CI);
                        rows.RemoveAll(r=>ids.Contains(r.Item.Id));
                    }
                    if(w.Privacy.Active && group=="dir")
                        rows.RemoveAll(r=>w.Privacy.Path(disk.Id,Ntfs.Combine(b.Root,r.Item.Name),r.Item.Id));
                    if(group=="category")
                    {
                        rows=rows.Where(r=>Kind.OnHome(r.Item.Id)).ToList();
                        if(a.VerifiedReserve.HasValue && b.VerifiedReserve.HasValue)
                        {
                            string note="Windows 系统已含预留变化 "+Info.Signed(b.VerifiedReserve.Value-a.VerifiedReserve.Value);
                            choices.Help(note);
                            if(a.VerifiedReserve!=b.VerifiedReserve)
                                Ui.Text(note,"Hint","Sub",12).Gap(3,4).AddTo(changes);
                        }
                        else Ui.Explanation("预留量不完整，系统分类仅比较文件。","Hint","Sub",12).Gap(4).AddTo(changes);
                    }
                    else choices.Help("按身份关联目录改名。新增或移出计量不一定对应创建或删除。");
                    if(group=="dir"&&(a.MoreRoots||b.MoreRoots)||group=="owner"&&(a.MoreParts||b.MoreParts))
                        Ui.Explanation("有较小对象未进入历史摘要。无法确定的变化已省略。").Gap(4).AddTo(changes);
                    if(rows.Count==0)Ui.Explanation("这个范围内暂未发现可比较的变化。").Gap(10).AddTo(changes);
                    foreach(var row in rows)
                    {
                        string label=(row.New?"新增计量 · ":row.Gone?"移出计量 · ":"")+(group=="category"?Kind.Display(row.Item.Id):row.Item.Name);
                        var name=FileNameView.Heading(label,13.5);
                        var value=LibraryUi.Trimmed(Info.Signed(row.Delta),13,row.Delta>0?"Ink":"SpaceDecrease",true);
                        value.Width=110;value.TextAlignment=TextAlignment.Right;
                        var bar=Ui.Meter(Math.Abs(row.Delta)/(double)Math.Max(1,Math.Abs(rows[0].Delta)),
                            Ui.Color(row.Delta>0?"Accent":"SpaceDecrease"),5);
                        bar.VerticalAlignment=VerticalAlignment.Center;
                        var line=new Grid{MinHeight=34};
                        line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1.28,GridUnitType.Star)});
                        line.ColumnDefinitions.Add(new ColumnDefinition());
                        line.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
                        name.Gap(0,0,0,13).AddTo(line);Grid.SetColumn(bar,1);bar.AddTo(line);
                        Grid.SetColumn(value,2);value.AddTo(line);
                        line.Help(label+"  "+Info.Signed(row.Delta)).AddTo(changes);
                    }
                }
                choices.SelectionChanged+=(s,e)=>{if(choices.SelectedIndex>=0)Show();};Show();
            }
            void Pick()
            {
                if(selecting)return;
                selecting=true;
                if(period.SelectedIndex!=4)
                {
                    to.SelectedIndex=0;
                    int days=period.SelectedIndex==1?1:period.SelectedIndex==2?7:30;
                    from.SelectedIndex=period.SelectedIndex==0?1:times.FindIndex(x=>x.Time<=times[0].Time-days*TimeSpan.TicksPerDay);
                }
                selecting=false;Paint();
            }
            void Change()
            {
                if(selecting)return;
                selecting=true;period.SelectedIndex=4;selecting=false;Paint();
            }
            period.SelectionChanged+=(s,e)=>Pick();from.SelectionChanged+=(s,e)=>Change();to.SelectionChanged+=(s,e)=>Change();Paint();
        }
    }
}
