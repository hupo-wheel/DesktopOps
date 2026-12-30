using System.Globalization;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Security;

/// <summary>收紧路径 ACL 失败（fail-closed：调用方不得继续信任锚点/暂存等敏感路径）。</summary>
public sealed class FilePermissionLockException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="message">错误说明。</param>
    public FilePermissionLockException(string message)
        : base(message)
    {
    }
}

/// <summary>通过 icacls 收紧敏感文件/目录权限（仅 Administrators 与 SYSTEM）。</summary>
public static class FilePermissionLocker
{
    /// <summary>尝试移除继承并仅保留管理员与 SYSTEM 的完全控制（文件语义，失败返回 false）。</summary>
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
        var result = await RunRestrictAsync(runner, filePath, isDirectory: false, cancellationToken)
            .ConfigureAwait(false);
        return result.Succeeded;
    }

    /// <summary>按路径类型（目录/文件）尝试收紧 ACL；失败返回 false。</summary>
    /// <param name="runner">进程执行器。</param>
    /// <param name="path">目标目录或文件。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否成功。</returns>
    public static async Task<bool> TryRestrictPathToAdministratorsAsync(
        IProcessRunner runner,
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        var result = await RunRestrictAsync(runner, fullPath, Directory.Exists(fullPath), cancellationToken)
            .ConfigureAwait(false);
        return result.Succeeded;
    }

    /// <summary>收紧目录或文件 ACL 为 Administrators + SYSTEM 完全控制；失败抛出 <see cref="FilePermissionLockException"/>。</summary>
    /// <param name="runner">进程执行器。</param>
    /// <param name="path">目标目录或文件。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public static async Task RestrictPathToAdministratorsOrThrowAsync(
        IProcessRunner runner,
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        var result = await RunRestrictAsync(runner, fullPath, Directory.Exists(fullPath), cancellationToken)
            .ConfigureAwait(false);
        if (!result.Succeeded)
        {
            throw new FilePermissionLockException(string.Create(
                CultureInfo.InvariantCulture,
                $"收紧 ACL 失败（路径：{fullPath}；icacls 退出码 {result.ExitCode}）：{Shorten(result.StandardError)}"));
        }
    }

    private static Task<ProcessResult> RunRestrictAsync(
        IProcessRunner runner,
        string path,
        bool isDirectory,
        CancellationToken cancellationToken)
    {
        var grantSuffix = isDirectory ? ":(OI)(CI)F" : ":F";
        var request = new ProcessRequest
        {
            FileName = "icacls.exe",
            Arguments =
            [
                Path.GetFullPath(path),
                "/inheritance:r",
                "/grant:r",
                "*S-1-5-32-544" + grantSuffix,
                "*S-1-5-18" + grantSuffix
            ],
            Timeout = TimeSpan.FromMinutes(1)
        };
        return runner.RunAsync(request, cancellationToken);
    }

    private static string Shorten(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "（无 stderr）";
        }

        var singleLine = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return singleLine.Length <= 200 ? singleLine : singleLine[..200];
    }
}
