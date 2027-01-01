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
        // 后台线程/未观察任务的兜底：unobserved 任务异常标记为已观察，避免终结器升级为进程崩溃；
        // 非 UI 线程逃逸异常在进程终止前尽力落盘，便于事后定位闪退原因。
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            TryWriteCrash($"[unobserved-task] {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff}{Environment.NewLine}{e.Exception}{Environment.NewLine}{Environment.NewLine}");
            e.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            TryWriteCrash($"[appdomain-thread] {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} isTerminating={e.IsTerminating}{Environment.NewLine}{e.ExceptionObject}{Environment.NewLine}{Environment.NewLine}");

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

    private static void TryWriteCrash(string text)
    {
        try
        {
            // 崩溃落盘属日志写入，必须走统一脱敏（治理测试 LogWriteSourceGovernanceTests 约束）。
            File.AppendAllText(
                Path.Combine(Path.GetTempPath(), "DesktopOps-crash.log"),
                DesktopOps.Core.Logging.LogRedactor.RedactText(text));
        }
        catch (Exception)
        {
            // 崩溃兜底写盘失败时忽略。
        }
    }
}
