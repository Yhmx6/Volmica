using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace SpaceManager
{
    // 仅在多核设备上利用数据库和 XAML 初始化时间预编译总览热路径，不创建控件，不等待工作线程。
    internal static class FirstView
    {
        private static int started;
        internal static void Prepare()
        {
            if(Environment.ProcessorCount<4 || System.Threading.Interlocked.Exchange(ref started,1)!=0)return;
            _=Task.Run(()=>
            {
                const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly|
                    BindingFlags.Instance|BindingFlags.Static;
                var watch=Stopwatch.StartNew();
                try
                {
                    foreach(Type type in new[]{typeof(HomeView),typeof(VolumeScreen),typeof(DriveData),
                        typeof(DiskCanvas),typeof(SpaceTile),typeof(GlassField),typeof(PileLayer),
                        typeof(MapBackdrop),typeof(FrostLayer),typeof(ToolbarFeedback),typeof(SelectionRail),
                        typeof(MapButton),typeof(MainWindow)})
                    {
                        // PrepareMethod 可能触发类型初始化。含静态初始化的类型和所有构造函数均留给 UI 线程。
                        if(type.TypeInitializer!=null)continue;
                        foreach(var method in type.GetMethods(flags))
                        {
                            if(watch.ElapsedMilliseconds>205)return;
                            // 主窗口还包含文件操作、设置等入口，首屏只准备总览与布局。
                            if(type==typeof(MainWindow) && method.Name is not
                                ("Adapt" or "WindowSized" or "Navigate" or "UseCanvas" or "ConfigureDesktopFrame" or
                                 "PresentPage" or "FitNavigation" or "StyleNavigation" or "OnSourceInitialized"))continue;
                            if(method.IsAbstract || method.ContainsGenericParameters || method.IsSpecialName ||
                                method.Name.StartsWith("<",StringComparison.Ordinal) || (method.GetMethodBody()?.GetILAsByteArray().Length??0)<170)continue;
                            RuntimeHelpers.PrepareMethod(method.MethodHandle);
                        }
                    }
                }
                catch(Exception ex) when(ex is ArgumentException or NotSupportedException or InvalidOperationException or System.Security.SecurityException){}
            });
        }
    }
}
