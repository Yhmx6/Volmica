using System;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using Microsoft.Data.Sqlite;

namespace SpaceManager
{
    internal sealed class NewerProfileException : InvalidOperationException
    {
        internal NewerProfileException():base("数据由较新版本创建。请使用新版程序打开，原数据已保留。"){}
    }

    // 仅把有限的错误分类留在进程内。不得保留异常对象、原始消息、路径或系统用户名。
    internal static class SupportSummary
    {
        private static string last=Describe(null);
        internal static string Latest=>last;
        internal static void Record(Exception error)=>last=Describe(error);
        internal static string Describe(Exception error)
        {
            string version=typeof(Info).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? Info.Version;
            string reason=error switch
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
            return "Volmica "+version+" · x64 · 未签名\n"+reason;
        }
    }
}
