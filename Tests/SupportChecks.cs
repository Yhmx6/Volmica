using System;
using System.IO;
using System.ComponentModel;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void SupportChecks()
        {
            Case("D09 诊断仅使用已知类别，不插入错误原文及附加数据",()=>{
                const string sensitive=@"X:\模拟目录\报表-A.docx  credential-canary question-canary archive.db";
                foreach(var pair in new (Exception error,string code)[]{
                    (null,"V00"),(new UnauthorizedAccessException(sensitive),"V01"),
                    (new DirectoryNotFoundException(sensitive),"V02"),(new Win32Exception(32,sensitive),"V03"),
                    (new InvalidDataException(sensitive),"V04"),(new IOException(sensitive),"V05"),
                    (new OperationCanceledException(sensitive),"V06"),(new TimeoutException(sensitive),"V07"),(new NewerProfileException(),"V08"),
                    (new Exception(sensitive,new Exception(sensitive)),"V99")})
                {
                    if(pair.error!=null)pair.error.Data["path"]=sensitive;
                    SupportSummary.Record(pair.error);
                    var text=SupportSummary.Latest;
                    Require(text.Contains(Info.Version) && text.Contains("未签名") && text.Contains(pair.code) && text.Split('\n').Length>=3);
                    foreach(string token in new[]{@"X:\","模拟目录","报表","canary","archive.db"})Require(!text.Contains(token));
                }
            });
        }
    }
}
