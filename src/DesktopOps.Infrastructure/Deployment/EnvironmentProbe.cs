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

    /// <summary>读取固件引导模式（PEFirmwareType → SecureBoot 状态键 → bcdedit 启动项，逐级回退）。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>引导模式；无法判定时返回 null。</returns>
    Task<DeployBootMode?> GetFirmwareBootModeAsync(CancellationToken cancellationToken = default);
}

/// <summary>基于只读系统命令的环境探针：reg query MiniNT / PEFirmwareType / whoami /groups。</summary>
public sealed partial class ProcessEnvironmentProbe(IProcessRunner runner) : IEnvironmentProbe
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

    /// <inheritdoc />
    public async Task<DeployBootMode?> GetFirmwareBootModeAsync(CancellationToken cancellationToken = default)
    {
        // 1) PEFirmwareType：WinPE 内的官方信号；全量 Windows 上常常不存在。
        var primary = await TryRegQueryAsync(
            ["query", @"HKLM\SYSTEM\CurrentControlSet\Control", "/v", "PEFirmwareType"],
            cancellationToken).ConfigureAwait(false);
        if (primary is { Succeeded: true })
        {
            var match = FirmwareTypeRegex().Match(primary.StandardOutput);
            if (match.Success)
            {
                var value = Convert.ToInt32(match.Groups[1].Value, 16);
                if (value is 1 or 2)
                {
                    return value == 1 ? DeployBootMode.Legacy : DeployBootMode.Uefi;
                }
            }
        }

        // 2) SecureBoot\State 键为 UEFI 系统专属（Secure Boot 关闭时依然存在）；存在即 UEFI，缺失不作 BIOS 结论。
        var secureBoot = await TryRegQueryAsync(
            ["query", @"HKLM\SYSTEM\CurrentControlSet\Control\SecureBoot\State"],
            cancellationToken).ConfigureAwait(false);
        if (secureBoot is { Succeeded: true })
        {
            return DeployBootMode.Uefi;
        }

        // 3) bcdedit 当前启动项加载器：winload.efi=UEFI，winload.exe=BIOS（WinRE/受限 PE 内通常不可用）。
        var bcd = await TryRunAsync(new ProcessRequest
        {
            FileName = "bcdedit.exe",
            Arguments = ["/enum", "{current}"],
            Timeout = ProbeTimeout
        }, cancellationToken).ConfigureAwait(false);
        if (bcd is { Succeeded: true })
        {
            if (bcd.StandardOutput.Contains("winload.efi", StringComparison.OrdinalIgnoreCase))
            {
                return DeployBootMode.Uefi;
            }

            if (bcd.StandardOutput.Contains("winload.exe", StringComparison.OrdinalIgnoreCase))
            {
                return DeployBootMode.Legacy;
            }
        }

        return null;
    }

    private Task<ProcessResult?> TryRegQueryAsync(
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
        => TryRunAsync(new ProcessRequest
        {
            FileName = "reg.exe",
            Arguments = arguments,
            Timeout = ProbeTimeout
        }, cancellationToken);

    private async Task<ProcessResult?> TryRunAsync(ProcessRequest request, CancellationToken cancellationToken)
    {
        try
        {
            return await runner.RunAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // 精简 PE 可能缺失 reg/bcdedit：视为该信号不可用。
            return null;
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex(
        @"PEFirmwareType\s+REG_DWORD\s+0x([0-9A-Fa-f]+)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex FirmwareTypeRegex();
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
