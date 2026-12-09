using System.Security.Principal;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>执行环境只读探针：PE 判定与提权判定。</summary>
public interface IEnvironmentProbe
{
    /// <summary>是否为 WinPE/WinRE（HKLM\SYSTEM\CurrentControlSet\Control\MiniNT 存在）。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否 PE。</returns>
    Task<bool> IsWinPeAsync(CancellationToken cancellationToken = default);

    /// <summary>当前进程是否已提权（高完整性）。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否提权。</returns>
    Task<bool> IsElevatedAsync(CancellationToken cancellationToken = default);
}

/// <summary>基于只读系统命令的环境探针：reg query MiniNT / whoami /groups。</summary>
public sealed class ProcessEnvironmentProbe(IProcessRunner runner) : IEnvironmentProbe
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);

    /// <inheritdoc />
    public async Task<bool> IsWinPeAsync(CancellationToken cancellationToken = default)
    {
        var result = await runner.RunAsync(new ProcessRequest
        {
            FileName = "reg.exe",
            Arguments = ["query", @"HKLM\SYSTEM\CurrentControlSet\Control\MiniNT"],
            Timeout = ProbeTimeout
        }, cancellationToken).ConfigureAwait(false);
        return result.Succeeded;
    }

    /// <inheritdoc />
    public async Task<bool> IsElevatedAsync(CancellationToken cancellationToken = default)
    {
        ProcessResult result;
        try
        {
            result = await runner.RunAsync(new ProcessRequest
            {
                FileName = "whoami.exe",
                Arguments = ["/groups"],
                Timeout = ProbeTimeout
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // WinRE/Setup boot.wim 不自带 whoami.exe：回退 fltmc（仅提权可运行，非提权返回错误）。
            var fltmc = await runner.RunAsync(new ProcessRequest
            {
                FileName = "fltmc.exe",
                Arguments = [],
                Timeout = ProbeTimeout
            }, cancellationToken).ConfigureAwait(false);
            return fltmc.Succeeded;
        }

        return result.Succeeded
            && result.StandardOutput.Contains("S-1-16-12288", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>宿主进程提权判定（CLI 规划态与 C09 规则使用）。</summary>
public static class HostElevation
{
    /// <summary>当前进程是否以管理员运行。</summary>
    /// <returns>是否管理员。</returns>
    public static bool IsProcessElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
