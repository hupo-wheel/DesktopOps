using DesktopOps.Infrastructure.Fonts;

namespace DesktopOps.App.Services;

/// <summary>启动期字体供给：把随包界面字体按当前用户注册；失败静默回落系统字体，不阻塞启动。</summary>
internal static class UiFontBootstrap
{
    /// <summary>注册随包字体并返回供给结果；字体目录缺失或注册失败时返回 null。</summary>
    public static BundledFontProvisionResult? ProvisionOnStartup()
    {
        try
        {
            var fontsDirectory = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts");
            return new BundledFontProvisioner(new UserFontRegistrar()).Provision(fontsDirectory);
        }
        catch (Exception)
        {
            // 界面字体属于观感增强，任何失败都回落系统字体，不能影响应用启动。
            return null;
        }
    }
}
