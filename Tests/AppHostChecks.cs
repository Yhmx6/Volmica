using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static string TestExecutable=>LocalProgram.AppHost(typeof(Program).Assembly);

        // 子进程运行测试宿主，不能将托管 DLL 当成 PE 入口，也不能误启动产品。
        private static ProcessStartInfo FixtureProcess(params string[] args)
        {
            var settings=new ProcessStartInfo(TestExecutable)
            {
                CreateNoWindow=true,UseShellExecute=false,WindowStyle=ProcessWindowStyle.Hidden,
                WorkingDirectory=Environment.CurrentDirectory
            };
            foreach(string argument in args)settings.ArgumentList.Add(argument);
            return settings;
        }

        private static void AppHostChecks()
        {
            Case("BR03 • x64 原生入口与托管程序集分离，产品与测试宿主互不冒认",()=>
            {
                var product=LocalProgram.Executable;
                var assembly=typeof(MainWindow).Assembly;
                Eq(Path.GetFileName(product),"Volmica.exe");
                Eq(Path.GetFileName(assembly.Location),"Volmica.dll");
                Require(!Ntfs.Same(product,TestExecutable));
                foreach(var file in new[]{product,TestExecutable})
                {
                    Require(Path.IsPathFullyQualified(file) && File.Exists(file),"缺少程序入口 "+Path.GetFileName(file));
                    using var stream=File.OpenRead(file);
                    using var image=new PEReader(stream);
                    Require(!image.HasMetadata && image.PEHeaders.CoffHeader.Machine==Machine.Amd64);
                }
                var native=FileVersionInfo.GetVersionInfo(product);
                Eq(native.ProductName,Info.Title);
                Eq(native.ProductVersion,FileVersionInfo.GetVersionInfo(assembly.Location).ProductVersion);
                var resolver=new AppResolver(new[]{new Installed{Id="qa",Name="测试宿主",Exe=TestExecutable}});
                Eq(resolver.Resolve(new ProcessFact(1,1,product,"")),"sys:space");
                Eq(resolver.Resolve(new ProcessFact(1,1,TestExecutable,"")),"qa");
                var args=new[]{"fixture-abort","含 空格的样本","planned"};
                var child=FixtureProcess(args);
                Require(child.FileName==TestExecutable && child.ArgumentList.SequenceEqual(args) &&
                    !child.UseShellExecute && child.CreateNoWindow && child.WorkingDirectory==Environment.CurrentDirectory);
            });
        }
    }
}
