using DesktopOps.App.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace DesktopOps.App;

/// <summary>
/// 自定义进程入口：在 WinUI/DWrite 字体集合初始化之前完成随包字体注册，
/// 避免干净机器首次启动时按族名引用的界面字体回落系统字体。
/// </summary>
public static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        UiFontBootstrap.ProvisionOnStartup();
        App.StartupArguments = args ?? [];
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
    }
}
