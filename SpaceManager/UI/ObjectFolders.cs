using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace SpaceManager
{
    public partial class MainWindow
    {
        internal Action<string> TestObjectFolder {get;set;}

        private void BindObjectFolders(Button button,RelatedPlace[] places,CancellationToken token)
        {
            var paths=places.Where(p=>Ntfs.IsDrivePath(p.Path) && Ntfs.Same(p.Path,Ntfs.Normalize(p.Path)))
                .GroupBy(p=>p.Path,Info.CI).Select(g=>g.First()).ToArray();
            bool Available(RelatedPlace p)=>Data.Drive(p.Volume) is { Online:true,IndexError:null,ConnectionPending:false } v
                && Ntfs.Inside(p.Path,v.Root) && !Privacy.Owner(p.Owner,p.Volume) && !Privacy.Path(p.Volume,p.Path);
            button.IsEnabled=paths.Any(Available);
            button.Help(!button.IsEnabled?"没有可打开的位置，请连接原磁盘并刷新。":
                paths.Length==1?"在资源管理器中打开 "+paths[0].Path:"选择要在资源管理器中打开的位置");
            void Open(RelatedPlace place)
            {
                if(token.IsCancellationRequested || shuttingDown || panelKey!="sheet:object")return;
                Try(()=>
                {
                    if(!Available(place))throw new IOException("位置不可用，请重新核对磁盘。");
                    var v=Data.Drive(place.Volume);
                    var path=Ntfs.Normalize(place.Path);
                    if(!Ntfs.SafeParents(path,out _) || !Info.CI.Equals(Ntfs.VolumeAt(path).Id,v.Id))
                        throw new IOException("所在磁盘或路径已变化，请刷新后再试。");
                    // 有索引时核对带创建时间的文件标识，避免打开同名替换项。
                    var entry=v.Generation>0?Index.AtPath(v,path):null;
                    if(v.Generation>0 && (entry==null || !entry.MatchesCurrent() || Privacy.Hidden(entry)))
                        throw new IOException("位置已变化或暂时无法核实，请先刷新本盘。");
                    var fact=Ntfs.Fact(path);
                    if(Ntfs.Indirect(fact.Flags) || entry!=null && entry.Key!=fact.TagKey || Privacy.Path(v.Id,path,fact.TagKey))
                        throw new IOException("此位置不可用。");
                    string target=fact.Folder?path:Path.GetDirectoryName(path);
                    if(!Ntfs.SafeParents(target,out _) || !Directory.Exists(target) ||
                        Privacy.Path(v.Id,target,Ntfs.TryTag(target)))throw new IOException("文件夹已移动或不可用。");
                    if(IsTest)TestObjectFolder?.Invoke(target);
                    else Shell.ShowLocation(target);
                });
            }
            button.Click+=(_,e)=>
            {
                e.Handled=true;
                if(token.IsCancellationRequested || paths.Length==0 || panelKey!="sheet:object")return;
                if(paths.Length==1){Open(paths[0]);return;}
                var menu=new ContextMenu{PlacementTarget=button,Placement=PlacementMode.Top,
                    MaxWidth=Math.Min(580,ActualWidth-36),MaxHeight=Math.Min(380,ActualHeight-96)};
                AutomationProperties.SetName(menu,"选择要打开的文件夹");
                foreach(var place in paths)
                {
                    if(Privacy.Owner(place.Owner,place.Volume) || Privacy.Path(place.Volume,place.Path))continue;
                    var header=new StackPanel();
                    Ui.Text(string.IsNullOrEmpty(place.Role)?"所在位置":place.Role,"SectionTitle","Ink",13).AddTo(header);
                    Ui.Explanation(place.Path,"Hint","Sub",12.5).Gap(3).AddTo(header);
                    var item=new MenuItem{Header=header,IsEnabled=Available(place),ToolTip=place.Path};
                    AutomationProperties.SetName(item,"打开 "+place.Path);
                    item.Click+=(_,_)=>Open(place);
                    menu.Items.Add(item);
                }
                if(menu.Items.Count==0){Toast("没有可打开的位置。");return;}
                button.ContextMenu=menu;
                menu.Closed+=(_,_)=>button.ContextMenu=null;
                menu.IsOpen=true;
                MenuFeedback(menu);
            };
        }
    }
}
