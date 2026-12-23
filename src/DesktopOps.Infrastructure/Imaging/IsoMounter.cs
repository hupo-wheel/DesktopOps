using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DesktopOps.Core.Images;
using DesktopOps.Infrastructure.Images;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Imaging;

/// <summary>ISO 只读挂载入口；挂载会话必须在 finally 中卸载。</summary>
public interface IIsoMounter
{
    /// <summary>挂载 ISO（只读）。</summary>
    /// <param name="isoPath">ISO 文件绝对路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>挂载会话；调用方必须保证 finally 卸载。</returns>
    Task<IsoMountSession> MountAsync(string isoPath, CancellationToken cancellationToken = default);
}

/// <summary>ISO 挂载会话；Dismount 幂等，DisposeAsync 兜底卸载。</summary>
public sealed class IsoMountSession : IAsyncDisposable
{
    private readonly Func<CancellationToken, Task>? _dismount;

    /// <summary>创建挂载会话。</summary>
    /// <param name="isoPath">ISO 文件绝对路径。</param>
    /// <param name="driveLetter">卷盘符（如 "D:"）。</param>
    /// <param name="dismount">卸载回调（可选，测试注入）。</param>
    public IsoMountSession(string isoPath, string driveLetter, Func<CancellationToken, Task>? dismount = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(isoPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(driveLetter);
        IsoPath = isoPath;
        DriveLetter = driveLetter;
        _dismount = dismount;
    }

    /// <summary>ISO 文件绝对路径。</summary>
    public string IsoPath { get; }

    /// <summary>卷盘符（如 "D:"）。</summary>
    public string DriveLetter { get; }

    /// <summary>是否仍处于挂载状态。</summary>
    public bool IsMounted { get; private set; } = true;

    /// <summary>卸载；重复调用为幂等空操作。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task DismountAsync(CancellationToken cancellationToken = default)
    {
        if (!IsMounted)
        {
            return;
        }

        if (_dismount is not null)
        {
            await _dismount(cancellationToken).ConfigureAwait(false);
        }

        IsMounted = false;
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => new(DismountAsync(CancellationToken.None));
}

/// <summary>ISO 挂载选项。</summary>
public sealed class IsoMounterOptions
{
    /// <summary>本地 PowerShell 可执行文件（默认 Windows PowerShell 5.1）。</summary>
    public string PowerShellPath { get; init; } = "powershell.exe";

    /// <summary>单次挂载/卸载超时。</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(2);
}

/// <summary>基于 PowerShell Storage 模块（Mount-DiskImage）的 ISO 只读挂载器。</summary>
public sealed partial class PowerShellIsoMounter : IIsoMounter
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private readonly IProcessRunner _runner;
    private readonly IsoMounterOptions _options;

    /// <summary>创建挂载器。</summary>
    /// <param name="runner">进程执行器。</param>
    /// <param name="options">选项（可选）。</param>
    public PowerShellIsoMounter(IProcessRunner runner, IsoMounterOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(runner);
        _runner = runner;
        _options = options ?? new IsoMounterOptions();
    }

    /// <inheritdoc />
    public async Task<IsoMountSession> MountAsync(string isoPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(isoPath);
        var fullPath = Path.GetFullPath(isoPath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("ISO 文件不存在。", fullPath);
        }

        if (!string.Equals(Path.GetExtension(fullPath), ".iso", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("仅支持 .iso 文件。", nameof(isoPath));
        }

        var result = await RunAsync(BuildMountScript(fullPath), cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            var detail = IsoMountFailureText.ExtractErrorMarker(result.StandardOutput)
                ?? IsoMountFailureText.ExtractErrorMessage(result.StandardError);
            if (IsoMountFailureText.IsUnusableImage(detail))
            {
                throw new ImageAcquisitionException(IsoMountFailureText.UnusableImageMessage);
            }

            throw new ImageAcquisitionException("ISO 只读挂载失败：" + Excerpt(detail));
        }

        var letter = ParseDriveLetter(result.StandardOutput)
            ?? throw new ImageAcquisitionException("ISO 已挂载但未取得盘符。");
        return new IsoMountSession(
            fullPath,
            letter,
            token => DismountCoreAsync(fullPath, token));
    }

    /// <summary>构造挂载脚本（ASCII，避免编码问题）。</summary>
    /// <param name="isoPath">ISO 绝对路径。</param>
    /// <returns>PowerShell 脚本。</returns>
    internal static string BuildMountScript(string isoPath) => $$"""
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$iso = '{{EscapeSingleQuoted(isoPath)}}'
try {
    $null = Mount-DiskImage -ImagePath $iso -StorageType ISO -PassThru
    Start-Sleep -Milliseconds 500
    $letter = ''
    for ($i = 0; $i -lt 20; $i++) {
        $letter = [string]((Get-DiskImage -ImagePath $iso | Get-Volume).DriveLetter)
        if ($letter.Length -gt 0) { break }
        Start-Sleep -Milliseconds 250
    }
    if ($letter.Length -eq 0) { throw 'ISO mounted but no drive letter assigned' }
    Write-Output ('ISO_DRIVE=' + $letter)
} catch {
    Write-Output ('{{IsoMountFailureText.ErrorMarkerPrefix}}' + $_.Exception.Message)
    exit 1
}
""";

    /// <summary>构造卸载脚本（幂等：未挂载时直接返回当前状态）。</summary>
    /// <param name="isoPath">ISO 绝对路径。</param>
    /// <returns>PowerShell 脚本。</returns>
    internal static string BuildDismountScript(string isoPath) => $$"""
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$iso = '{{EscapeSingleQuoted(isoPath)}}'
try {
    $image = Get-DiskImage -ImagePath $iso -ErrorAction SilentlyContinue
    if ($null -ne $image -and $image.Attached) {
        Dismount-DiskImage -ImagePath $iso | Out-Null
    }
    $attached = $false
    $image = Get-DiskImage -ImagePath $iso -ErrorAction SilentlyContinue
    if ($null -ne $image) { $attached = [bool]$image.Attached }
    Write-Output ('ISO_ATTACHED=' + $attached)
} catch {
    Write-Output ('{{IsoMountFailureText.ErrorMarkerPrefix}}' + $_.Exception.Message)
    exit 1
}
""";

    /// <summary>解析挂载脚本输出的盘符。</summary>
    /// <param name="output">标准输出。</param>
    /// <returns>盘符（含冒号）；未匹配时为 null。</returns>
    internal static string? ParseDriveLetter(string? output)
    {
        if (string.IsNullOrEmpty(output))
        {
            return null;
        }

        var match = DriveLetterRegex().Match(output);
        return match.Success
            ? match.Groups[1].Value.ToUpperInvariant() + ":"
            : null;
    }

    /// <summary>解析卸载脚本输出的挂载状态。</summary>
    /// <param name="output">标准输出。</param>
    /// <returns>true=仍挂载；false=已卸载；null=无法解析。</returns>
    internal static bool? ParseAttached(string? output)
    {
        if (string.IsNullOrEmpty(output))
        {
            return null;
        }

        var match = AttachedRegex().Match(output);
        if (!match.Success)
        {
            return null;
        }

        return !string.Equals(match.Groups[1].Value, "False", StringComparison.OrdinalIgnoreCase);
    }

    private async Task DismountCoreAsync(string isoPath, CancellationToken cancellationToken)
    {
        var result = await RunAsync(BuildDismountScript(isoPath), cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            var detail = IsoMountFailureText.ExtractErrorMarker(result.StandardOutput)
                ?? IsoMountFailureText.ExtractErrorMessage(result.StandardError);
            throw new ImageAcquisitionException("ISO 卸载失败：" + Excerpt(detail));
        }

        var attached = ParseAttached(result.StandardOutput);
        if (attached != false)
        {
            throw new ImageAcquisitionException("ISO 卸载后复查仍处于挂载状态（禁止残留）。");
        }
    }

    private Task<ProcessResult> RunAsync(string script, CancellationToken cancellationToken)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        return _runner.RunAsync(
            new ProcessRequest
            {
                FileName = _options.PowerShellPath,
                Arguments =
                [
                    "-NoProfile",
                    "-NonInteractive",
                    "-ExecutionPolicy",
                    "Bypass",
                    "-EncodedCommand",
                    encoded
                ],
                Timeout = _options.Timeout
            },
            cancellationToken);
    }

    private static string EscapeSingleQuoted(string value)
        => value.Replace("'", "''", StringComparison.Ordinal);

    private static string Excerpt(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "（无错误输出）";
        }

        var trimmed = text.Trim();
        return trimmed.Length <= 800 ? trimmed : trimmed[..800];
    }

    [GeneratedRegex(@"ISO_DRIVE=([A-Za-z])")]
    private static partial Regex DriveLetterRegex();

    [GeneratedRegex(@"ISO_ATTACHED=(True|False)")]
    private static partial Regex AttachedRegex();
}
