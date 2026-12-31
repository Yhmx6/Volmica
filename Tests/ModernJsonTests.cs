using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void ModernJsonTests()
        {
            // 下面的旧文档由 .NET Framework 4.8 JavaScriptSerializer 从合成对象产生。
            Case("JSON • 旧快照、公开字段、未知字段和精确整数",()=>
            {
                const string snapshot="""{"Volumes":[{"Id":"d1","Root":"X:\\","Online":true,"Format":"NTFS","Total":9007199254740993,"Breakdown":[]}],"Apps":[],"Saved":638500000000000001,"Warnings":[],"Extra":"旧版"}""";
                const string privateItems="""[{"Name":"中文 \u0026 \u0027🙂","Category":"game","Owner":"fixture","Volume":"","Key":"","Location":"","Bytes":9007199254740993}]""";
                using var db=new Store(Dir("json-modern"));
                db.Set("snapshot",snapshot);
                db.Set(PrivateSpace.Setting,privateItems);
                var state=new StartupState(db,new FileIndex(db));
                Eq(state.Data.Volumes.Single().Total,9007199254740993L);
                Eq(state.Data.Saved,638500000000000001L);
                Require(state.Privacy.Active && !state.Privacy.Damaged);
                var item=Info.Read<PrivateItem[]>(Info.Json(state.Privacy.Items)).Single();
                Eq(item.Name,"中文 & '🙂");
                Eq(item.Bytes.Value,9007199254740993L);
                Eq(db.Get("snapshot"),snapshot);
                Eq(db.Get(PrivateSpace.Setting),privateItems);
                var pref=Info.Read<Preference>("""{"id":"fixture","tags":"标签","extra":1}""");
                Require(pref.Tags=="标签" && pref.Id=="fixture" && pref.Folders.Count==0);
                Require(!Info.Json(pref).Contains("TagList"));
            });
            Case("JSON • 旧任务、步骤与恢复标识绑定文本",()=>
            {
                const string raw="""{"Id":"job1","Type":2,"Started":638500000000000001,"Items":[{"Source":"X:\\A\u0026B","Step":8,"Files":[{"Relative":"中文","Size":7}]}],"Finished":true}""";
                var job=Info.Read<WorkPlan>(raw);
                Require(job.Type==WorkType.Cache && job.Items.Single().Step==ItemStep.Complete);
                Eq(job.Items[0].Source,@"X:\A&B");
                Eq(job.Items[0].Files.Single().Size,7L);
                job.Items[0].Review="session-only";
                var encoded=Info.Json(job);
                Require(!encoded.Contains("session-only") && !encoded.Contains("JobCount"));
                Eq(Info.Read<WorkPlan>(encoded).Started,638500000000000001L);
                const string binding="""{"version":"cache-return-v1","Id":"job1","Type":2,"Source":"X:\\中文 \u0026 \u0027🙂","files":[{"Key":"k","Folder":false,"Relative":"a\u003cb\u003ec","Size":9007199254740993,"Created":123,"Digest":null}]}""";
                Eq(JsonContract.RecoveryBinding(new{version="cache-return-v1",job.Id,job.Type,Source=@"X:\中文 & '🙂",
                    files=new[]{new{Key="k",Folder=false,Relative="a<b>c",Size=9007199254740993L,Created=123L,Digest=(string)null}}}),binding);
                const string date="\"\\/Date(1234)\\/\"";
                Eq(Info.Read<DateTime>(date),DateTime.UnixEpoch.AddMilliseconds(1234));
                Eq(Info.Json(Info.Read<DateTime>(date)),date);
                Eq(Info.Json(DateTimeOffset.FromUnixTimeMilliseconds(1234)),date);
                Eq(Info.Read<DateTimeOffset>("\"\\/Date(1234+0800)\\/\"").ToUnixTimeMilliseconds(),1234L);
                Require(Info.Read<object>(date) is DateTime && Info.Read<object>("\"/Date(1234)/\"") is string);
            });
            Case("JSON • 字典、数组、外部清单长度、深度与重复字段",()=>
            {
                var packet=AiContract.Json("""{"usage":{"input":3},"choices":[1,9007199254740993,0.125,1e2,true,null]}""");
                Eq((int)((Dictionary<string,object>)packet["usage"])["input"],3);
                var data=(object[])packet["choices"];
                Require(data[0] is int && data[1] is long && data[2] is decimal && data[3] is double &&
                    data[4] is true && data[5]==null);
                void Invalid(string text,int limit=128,int depth=8)
                {
                    try {JsonContract.Object(text,limit,depth);}
                    catch(ArgumentException){return;}
                    throw new Exception("不应接受该外部清单。");
                }
                Invalid("""{"n":1,"\u006e":2}""");
                Invalid("""{"n":1e900}""");
                Invalid("""{"items":[[[[]]]]}""",128,4);
                Invalid("""{"x":1}""",6);
                Invalid("""{"__type":"fixture"}""");
                try {AiContract.Json("""{"n":1,"n":2}""");}
                catch(InvalidDataException){return;}
                throw new Exception("模型回复含重复字段。");
            });
        }
    }
}
