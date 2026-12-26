namespace DesktopOps.App.Services;

/// <summary>应用启动参数解析结果。</summary>
/// <param name="Route">初始页面标识（如 <c>software</c>）；未指定时为 null。</param>
/// <param name="PostDeploy">是否为部署后首登自动启动模式（<c>--post-deploy</c>）。</param>
public sealed record AppStartupOptions(string? Route, bool PostDeploy)
{
    /// <summary>解析命令行参数：识别 <c>--route &lt;tag&gt;</c> 与 <c>--post-deploy</c>，忽略未知或未配对的参数。</summary>
    /// <param name="args">启动参数（不含进程路径）。</param>
    /// <returns>解析后的启动选项；null/空返回 (null, false)。</returns>
    public static AppStartupOptions Parse(IReadOnlyList<string>? args)
    {
        if (args is null || args.Count == 0)
        {
            return new AppStartupOptions(null, false);
        }

        string? route = null;
        var postDeploy = false;
        for (var index = 0; index < args.Count; index++)
        {
            var arg = args[index];
            if (string.IsNullOrWhiteSpace(arg))
            {
                continue;
            }

            if (string.Equals(arg, "--post-deploy", StringComparison.OrdinalIgnoreCase))
            {
                postDeploy = true;
                continue;
            }

            if (!string.Equals(arg, "--route", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (index + 1 >= args.Count)
            {
                continue;
            }

            var value = args[index + 1];
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith('-'))
            {
                continue;
            }

            route = value.Trim().ToLowerInvariant();
            index++;
        }

        return new AppStartupOptions(route, postDeploy);
    }
}
