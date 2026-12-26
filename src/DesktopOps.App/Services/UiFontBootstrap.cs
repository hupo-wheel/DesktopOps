using DesktopOps.Infrastructure.Fonts;

namespace DesktopOps.App.Services;

/// <summary>启动期字体供给：把随包界面字体按当前用户注册；失败时回落系统字体并保留诊断信息。</summary>
internal static class UiFontBootstrap
{
    private static readonly object SyncRoot = new();
    private static bool _attempted;
    private static BundledFontProvisionResult? _result;
    private static string? _lastError;

    /// <summary>最近一次供给失败原因；成功时为 null。</summary>
    public static string? LastError
    {
        get
        {
            lock (SyncRoot)
            {
                return _lastError;
            }
        }
    }

    /// <summary>注册随包字体并返回供给结果；同一进程只执行一次，失败时返回 null。</summary>
    public static BundledFontProvisionResult? ProvisionOnStartup()
    {
        lock (SyncRoot)
        {
            if (_attempted)
            {
                return _result;
            }

            _attempted = true;
            try
            {
                var fontsDirectory = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts");
                _result = new BundledFontProvisioner(new UserFontRegistrar()).Provision(fontsDirectory);
                return _result;
            }
            catch (Exception exception)
            {
                // 界面字体属于观感增强，任何失败都回落系统字体，不能影响应用启动；原因留给启动日志。
                _lastError = exception.Message;
                return null;
            }
        }
    }
}
