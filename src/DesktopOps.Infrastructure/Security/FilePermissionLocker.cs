using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Security;

/// <summary>通过 icacls 收紧敏感文件权限（仅 Administrators 与 SYSTEM）。</summary>
public static class FilePermissionLocker
{
    /// <summary>尝试移除继承并仅保留管理员与 SYSTEM 的完全控制。</summary>
    /// <param name="runner">进程执行器。</param>
    /// <param name="filePath">目标文件。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否成功；失败不影响调用方继续流程。</returns>
    public static async Task<bool> TryRestrictToAdministratorsAsync(
        IProcessRunner runner,
        string filePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var request = new ProcessRequest
        {
            FileName = "icacls.exe",
            Arguments =
            [
                Path.GetFullPath(filePath),
                "/inheritance:r",
                "/grant:r",
                "*S-1-5-32-544:F",
                "*S-1-5-18:F"
            ],
            Timeout = TimeSpan.FromMinutes(1)
        };
        var result = await runner.RunAsync(request, cancellationToken).ConfigureAwait(false);
        return result.Succeeded;
    }
}
