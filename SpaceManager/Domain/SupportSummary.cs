using System;
using System.ComponentModel;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Reflection;
using Microsoft.Data.Sqlite;

namespace SpaceManager
{
    internal sealed class NewerProfileException : InvalidOperationException
    {
        internal NewerProfileException():base("数据由较新版本创建。请使用新版程序打开，原数据已保留。"){}
    }

    internal enum LogArea
    {
        App, Interface, Scan, Refresh, BackgroundIndex, Index, Catalog, Search, Measure, Backup,
        PrepareFiles, Transfer, Rename, Folder, VerifyFiles, Undo, Classification, Model, Usage, Browse, Export, Task
    }
    internal enum LogResult { Ended, Cancelled, Failed, Offline, Check }

    // 环形缓冲只接受限定的事件和数值。标题、异常消息、堆栈文本及用户输入不能进入缓冲区。
    internal static class SupportSummary
    {
        internal const int Capacity=200;
        private static readonly object Gate=new object();
        private static readonly Queue<string> Events=new Queue<string>(Capacity);
        private static readonly string Version=typeof(Info).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? Info.Version;
        private static string last=Describe(null);
        private static long sequence,operations,discarded,generation;
        internal static string Latest {get{lock(Gate)return last;}}
        internal static string Describe(Exception error)=>"Volmica "+Version+" · x64 · 未签名\n"+Reason(error);
        private static string Reason(Exception error)=>error switch
            {
                null=>"V00 · 本次运行尚无已记录的异常。\n需要帮助时，请记录操作步骤和看到的现象。",
                UnauthorizedAccessException or System.Security.SecurityException or Win32Exception{NativeErrorCode:5}
                    =>"V01 · 访问被拒绝。\n核对文件权限和目标目录，选择当前账户可写的位置后重试。",
                FileNotFoundException or DirectoryNotFoundException or DriveNotFoundException
                    =>"V02 · 位置不可用。\n确认磁盘已连接、文件仍在原处，再刷新列表。",
                SqliteException{SqliteErrorCode:5 or 6} or Win32Exception{NativeErrorCode:32 or 33}
                    =>"V03 · 文件正在使用。\n退出其他实例并关闭占用程序后重试。",
                NewerProfileException=>"V08 · 资料来自较新版本。\n请使用创建它的版本或更高兼容版本。回退时请另用升级前的资料副本。",
                SqliteException or InvalidDataException
                    =>"V04 · 资料校验或读写失败。\n退出并保留整个资料目录，使用相符版本的独立副本恢复。详见离线说明。",
                IOException=>"V05 · 读写未完成。\n检查磁盘空间与文件占用，保留现有副本，再核对操作记录。",
                OperationCanceledException=>"V06 · 已取消。\n先核对已完成的步骤，再决定是否重试。",
                TimeoutException=>"V07 · 等待超时。\n确认任务已停止，再重试一次。",
                _=>"V99 · 操作未完成。\n保留现有资料，核对操作记录。重开后仍失败时，请附上操作步骤。"
            };

        // 前台任务的显示标题有时含有本机数据，只有明确列出的文案参与分类。
        internal static LogArea Classify(string title)=>title switch
        {
            "扫描全部磁盘"=>LogArea.Scan,
            "刷新磁盘"=>LogArea.Refresh,
            "检查文件索引"=>LogArea.Index,
            "用已有索引重新分类" or "保存归属并核对占用" or "撤销更正"=>LogArea.Classification,
            "更新应用登记" or "读取官方登记与本机位置"=>LogArea.Catalog,
            "加速搜索"=>LogArea.Search,
            "核算当前目录"=>LogArea.Measure,
            "备份本机数据"=>LogArea.Backup,
            "核对方块内容" or "核对本次选择" or "准备跨盘移动预览" or "准备操作清单"=>LogArea.PrepareFiles,
            "复制" or "同盘移动" or "跨盘移动" or "移动" or "移入回收站" or "缓存回收"=>LogArea.Transfer,
            "核对并更名" or "重命名"=>LogArea.Rename,
            "新建文件夹"=>LogArea.Folder,
            "核对原位置与目标" or "核对现有副本" or "复核索引和文件清单" or "复核上次任务"=>LogArea.VerifyFiles,
            "恢复缓存组" or "核对移动后的副本" or "复制回原位置"=>LogArea.Undo,
            "复核目录摘要"=>LogArea.Model,
            _=>LogArea.Task
        };

        internal static LogResult Outcome(RefreshRequest refresh,object value)
        {
            if(refresh!=null)return refresh.Outcome switch
            {
                RefreshOutcome.Completed=>LogResult.Ended,
                RefreshOutcome.Cancelled=>LogResult.Cancelled,
                RefreshOutcome.Offline=>LogResult.Offline,
                _=>LogResult.Failed
            };
            if(value is WorkPlan plan)return plan.State switch
            {
                "已取消"=>LogResult.Cancelled,
                "已停止" or "恢复已停止"=>LogResult.Failed,
                "部分完成" or "源仍保留" or "部分跳过" or "部分恢复" or "需核对"=>LogResult.Check,
                _=>LogResult.Ended
            };
            return LogResult.Ended;
        }

        private static string Label(LogArea area)=>area switch
        {
            LogArea.App=>"启动",LogArea.Interface=>"界面",LogArea.Scan=>"完整扫描",
            LogArea.Refresh=>"磁盘刷新",LogArea.BackgroundIndex=>"后台索引",LogArea.Index=>"索引检查",
            LogArea.Catalog=>"应用登记",LogArea.Search=>"搜索",LogArea.Measure=>"目录核算",
            LogArea.Backup=>"备份",LogArea.PrepareFiles=>"文件预检",LogArea.Transfer=>"文件操作",
            LogArea.Rename=>"更名",LogArea.Folder=>"新建文件夹",LogArea.VerifyFiles=>"文件复核",
            LogArea.Undo=>"恢复操作",LogArea.Classification=>"分类",LogArea.Model=>"模型服务",
            LogArea.Usage=>"使用统计",LogArea.Browse=>"目录读取",LogArea.Export=>"日志导出",_=>"其他任务"
        };

        private static string Technical(Exception error)
        {
            // 只取当前构建内至多三处方法令牌和 IL 偏移。绝不序列化 Exception、Data、文件或行号。
            string code=error switch
            {
                SqliteException db=>"SQLite="+db.SqliteExtendedErrorCode.ToString(CultureInfo.InvariantCulture),
                Win32Exception win=>"Win32="+win.NativeErrorCode.ToString(CultureInfo.InvariantCulture),
                _=>"HRESULT=0x"+error.HResult.ToString("X8",CultureInfo.InvariantCulture)
            };
            try
            {
                var trace=new StackTrace(error,false);
                int count=0;
                for(int i=0;i<trace.FrameCount && count<3;i++)
                {
                    var frame=trace.GetFrame(i);
                    var method=frame?.GetMethod();
                    if(method==null || method.Module!=typeof(Info).Module)continue;
                    int offset=frame.GetILOffset();
                    code+="  M"+method.MetadataToken.ToString("X8",CultureInfo.InvariantCulture);
                    if(offset>=0)code+="+"+offset.ToString("X",CultureInfo.InvariantCulture);
                    count++;
                }
            }
            catch(Exception){ /* 无法定位时仍保留错误码。 */ }
            return code;
        }

        private static void Append(LogArea area,long operation,string detail)
        {
            // 调用方持锁。只存已经过白名单转换的短文本。
            if(Events.Count==Capacity){Events.Dequeue();discarded++;}
            string id=operation>0?"  #"+operation.ToString(CultureInfo.InvariantCulture):"";
            Events.Enqueue((++sequence).ToString("D3",CultureInfo.InvariantCulture)+"  "+
                DateTime.UtcNow.ToString("MM-dd HH:mm:ss.fff",CultureInfo.InvariantCulture)+id+"  "+Label(area)+"  "+detail);
        }

        internal static void Record(Exception error,LogArea area=LogArea.Interface)
        {
            if(error==null){lock(Gate)last=Describe(null);return;}
            string description=Describe(error);
            string reason=Reason(error).Split('\n')[0]+"  "+Technical(error);
            lock(Gate){last=description;Append(area,0,reason);}
        }

        internal readonly struct Activity
        {
            private readonly long id,epoch,start;
            private readonly LogArea area;
            internal Activity(LogArea kind,long number,long revision)
            {
                area=kind;id=number;epoch=revision;start=Stopwatch.GetTimestamp();
            }
            internal void End(LogResult result=LogResult.Ended,Exception error=null)
            {
                long duration=(long)((Stopwatch.GetTimestamp()-start)*1000d/Stopwatch.Frequency);
                string state=result switch
                {
                    LogResult.Cancelled=>"已取消 · V06",LogResult.Failed=>"未完成",LogResult.Offline=>"位置离线 · V02",
                    LogResult.Check=>"结果待核对",_=>"结束"
                };
                string detail=state+"  "+duration.ToString(CultureInfo.InvariantCulture)+" ms";
                if(error!=null)detail+="  "+Reason(error).Split('\n')[0]+"  "+Technical(error);
                lock(Gate)
                {
                    if(epoch!=generation || id==0)return;
                    if(error!=null)last=Describe(error);
                    Append(area,id,detail);
                }
            }
        }

        internal static Activity Begin(LogArea area)
        {
            lock(Gate)
            {
                long id=++operations;
                Append(area,id,"开始");
                return new Activity(area,id,generation);
            }
        }

        internal static void Clear()
        {
            lock(Gate)
            {
                generation++;
                sequence=operations=discarded=0;
                Events.Clear();
                last=Describe(null);
            }
        }

        // 刷新时才生成新的不可变快照。用户选择路径期间追加的事件不会混进预览过的文件。
        internal sealed class Report
        {
            internal readonly string Summary,Details,Text;
            internal readonly int Count;
            internal readonly long Dropped;
            internal Report()
            {
                string[] lines;
                DateTime captured;
                lock(Gate)
                {
                    lines=Events.ToArray();Summary=last;Dropped=discarded;captured=DateTime.UtcNow;
                }
                Count=lines.Length;
                var invariant=CultureInfo.InvariantCulture;
                var output=new StringBuilder();
                output.Append("构建 ").Append(typeof(Info).Module.ModuleVersionId.ToString("N").Substring(0,12))
                    .Append(Info.Portable?" · 便携模式":" · 标准模式").Append("\r\n");
                output.Append("Windows ").Append(Environment.OSVersion.Version.ToString(3))
                    .Append(" · CLR ").Append(Environment.Version.ToString()).Append("\r\n");
                output.Append("快照 ").Append(captured.ToString("yyyy-MM-dd HH:mm:ss",invariant)).Append(" UTC\r\n");
                output.Append("事件 ").Append(Count.ToString(invariant)).Append(" 条");
                if(Dropped>0)output.Append("，已略去较早的 ").Append(Dropped.ToString(invariant)).Append(" 条");
                output.Append("\r\n\r\n");
                if(Count==0)output.Append("尚无事件。重现问题后刷新日志。");
                else
                {
                    output.Append("序号  UTC 时间  #任务  模块  状态 / 耗时 / 错误码\r\n");
                    output.Append(string.Join("\r\n",lines));
                }
                Details=output.ToString();
                Text=Summary.Replace("\n","\r\n")+"\r\n\r\n"+Details+"\r\n";
            }
        }
    }
}
