using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;

namespace SpaceManager
{
    internal static class DiagnosticExport
    {
        internal static string Choose(Window owner)
        {
            var dialog=new Microsoft.Win32.SaveFileDialog
            {
                Title="将诊断日志另存为新文件",
                FileName="Volmica-诊断日志-"+DateTime.Now.ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture),
                Filter="UTF-8 文本 (*.txt)|*.txt|日志文件 (*.log)|*.log",
                DefaultExt=".txt",AddExtension=true,CheckPathExists=true,OverwritePrompt=false,DereferenceLinks=false
            };
            return (owner==null?dialog.ShowDialog():dialog.ShowDialog(owner))==true?dialog.FileName:null;
        }

        private sealed class Occupied : IOException {}
        private static void CheckNew(string file)
        {
            if(Ntfs.TryFlags(file,out _))throw new Occupied();
            if(Marshal.GetLastWin32Error()!=2)throw new IOException();
        }

        internal static string Explain(Exception error)=>error switch
        {
            Occupied=>"已有同名文件或文件夹，未覆盖。请换个名称再保存。",
            ArgumentException=>"请使用新的 .txt 或 .log 文件名。",
            UnauthorizedAccessException=>"没有写入权限，请选择当前账户可写的目录。",
            OperationCanceledException=>"已取消保存。",
            _=>"日志未能确认保存。请核对文件名、本机 NTFS 目录、可用空间和权限后重试。"
        };

        // 只接受来自诊断摘要的不可变快照，不读取磁盘日志、配置、数据库或事务文件。
        internal static void Write(SupportSummary.Report report,string path,FilePolicy policy,
            CancellationToken token=default,Action<long,long> progress=null)
        {
            token.ThrowIfCancellationRequested();
            var file=FilePolicy.CleanInput(path);
            string name=Path.GetFileName(file);
            if(!Info.CI.Equals(path,file) || !FilePolicy.OrdinaryName(name) ||
                !(file.EndsWith(".txt",StringComparison.OrdinalIgnoreCase) || file.EndsWith(".log",StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException();
            string directory=Path.GetDirectoryName(file);
            policy.Guard(directory,true);
            using var parent=Ntfs.HoldBackupDirectory(directory);
            using var input=new MemoryStream(Encoding.UTF8.GetBytes("\uFEFF"+report.Text),false);
            Ntfs.PublishNewFile(file,parent,input,token,progress??((written,total)=>{}),CheckNew);
        }
    }
}
