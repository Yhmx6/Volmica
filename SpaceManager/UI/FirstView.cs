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
                            // 分部类还包含搜索、目录分析、应用列表和文件操作。先按名字过滤，
                            // 不为非首屏方法读取 IL 或挤占地图排版、材质绘制的预编译时间。
                            if(type==typeof(HomeView) && method.Name is not
                                ("ApplySizes" or "Reload" or "SetupLiveView" or "RefreshDriveNumbers"))continue;
                            if(type==typeof(VolumeScreen) && method.Name is not
                                ("Attach" or "BuildControls" or "ThemeChanged" or "ReloadMap" or "BuildTabs" or
                                 "UpdateAllDisks" or "DescribeScan" or "ResizeTabs" or "DrawDisk" or "DrawFiles" or
                                 "Render" or "ScopeData" or "UpdateTrail" or "UpdateCaption" or "UpdateUsage" or
                                 "UpdateGlass" or "OnFrostLayout" or "ArrangeOverride" or "RefreshNumbers"))continue;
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
