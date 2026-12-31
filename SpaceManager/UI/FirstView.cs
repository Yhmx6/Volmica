using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Threading;
using System.Windows.Threading;
using System.Windows.Media;

namespace SpaceManager
{
    // 仅在多核设备上利用数据库和 XAML 初始化时间预编译总览热路径，不创建控件，不等待工作线程。
    internal static class FirstView
    {
        internal static Task<Store> OpenStoreAsync(Func<Store> open)=>Task.Run(open);

        // WPF 的第一次渲染层级查询会启动进程共享的合成系统。只在多核机器的
        // 第一个主窗口初始化期间预热。独立 STA 不接收控件、数据库对象或用户数据。
        private static int warming;
        internal static IDisposable PrepareGraphics()
        {
            if(Environment.ProcessorCount<4 || Interlocked.Exchange(ref warming,1)!=0)return null;
            try{return new Composition();}
            catch(Exception e)when(Discovery.Recoverable(e) || e is ThreadStateException){return null;}
        }
        private sealed class Composition : IDisposable
        {
            private readonly object gate=new();
            private bool released;
            internal Composition()
            {
                var worker=new Thread(Prepare){IsBackground=true,Name="Volmica.Composition"};
                worker.SetApartmentState(ApartmentState.STA);
                worker.Start();
            }
            private void Prepare()
            {
                try
                {
                    try
                    {
                        _=RenderCapability.Tier;
                        // 直到 UI 已接管合成系统。即使窗口初始化意外中断也有时间上限。
                        lock(gate)if(!released)Monitor.Wait(gate,2000);
                    }
                    finally{Dispatcher.CurrentDispatcher.InvokeShutdown();}
                }
                catch(Exception e)when(Discovery.Recoverable(e) || e is TypeInitializationException)
                {
                    // 预热失败时仍由主线程按默认 WPF 路径初始化并报告实际错误。
                }
            }
            public void Dispose()
            {
                lock(gate){released=true;Monitor.Pulse(gate);}
            }
        }

        private static int started;
        internal static void Prepare()
        {
            // 预编译便携包已经包含首屏机器码，无需在启动时反射、复制 IL 和逐一预热。
            if(AppContext.TryGetSwitch("Volmica.Precompiled",out var compiled) && compiled)return;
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
