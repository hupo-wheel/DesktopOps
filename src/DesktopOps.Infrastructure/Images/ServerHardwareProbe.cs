using System.ComponentModel;
using System.Text;
using System.Text.RegularExpressions;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Images;

/// <summary>本机硬件平台探测结果（用于服务器镜像安装前的平台复核）。</summary>
/// <param name="CpuName">处理器名称。</param>
/// <param name="SystemManufacturer">计算机系统制造商。</param>
/// <param name="SystemProduct">计算机系统型号。</param>
/// <param name="BoardManufacturer">主板制造商。</param>
/// <param name="BoardProduct">主板型号。</param>
/// <param name="BiosVendor">BIOS 厂商。</param>
public sealed record HardwarePlatformInfo(
    string CpuName,
    string SystemManufacturer,
    string SystemProduct,
    string BoardManufacturer,
    string BoardProduct,
    string BiosVendor)
{
    /// <summary>是否为虚拟机平台（检测到则不再提示服务器硬件警告）。</summary>
    public bool IsVirtualMachine
        => HardwarePlatformParser.IsVirtualPlatform(CpuName)
            || HardwarePlatformParser.IsVirtualPlatform(SystemManufacturer)
            || HardwarePlatformParser.IsVirtualPlatform(SystemProduct)
            || HardwarePlatformParser.IsVirtualPlatform(BoardManufacturer)
            || HardwarePlatformParser.IsVirtualPlatform(BoardProduct)
            || HardwarePlatformParser.IsVirtualPlatform(BiosVendor);

    /// <summary>是否为服务器处理器。</summary>
    public bool IsServerProcessor => HardwarePlatformParser.IsServerProcessor(CpuName);

    /// <summary>是否为服务器主板。</summary>
    public bool IsServerMotherboard
        => HardwarePlatformParser.IsServerMotherboard(
            BoardManufacturer,
            BoardProduct,
            SystemManufacturer,
            SystemProduct);

    /// <summary>是否同时为服务器处理器与服务器主板。</summary>
    public bool IsServerPlatform => IsServerProcessor && IsServerMotherboard;
}

/// <summary>硬件平台字符串解析（纯函数，便于单元测试）。</summary>
public static partial class HardwarePlatformParser
{
    /// <summary>PowerShell 输出行前缀。</summary>
    public const string Prefix = "DESKTOPOPS_HW_";

    private static readonly string[] VirtualPlatformKeywords =
    [
        "vmware", "virtualbox", "innotek", "virtual machine", "virtual platform",
        "hyper-v", "qemu", "kvm", "xen", "bochs", "parallels", "vbox",
        "virtual cpu", "openstack", "bhyve", "hvm domu"
    ];

    private static readonly string[] ServerCpuKeywords = ["xeon", "epyc", "opteron", "itanium", "xeon phi"];

    private static readonly string[] ServerBoardKeywords =
    [
        "server", "supermicro", "tyan", "proliant", "poweredge", "thinksystem",
        "primergy", "superserver", "asrock rack"
    ];

    /// <summary>Intel 服务器主板型号（S2600 / S5000 / S1200 等）。</summary>
    private static readonly Regex IntelServerBoardRegex = new(
        @"\bS(?:1200|1400|1600|2400|2600|5000)[A-Z0-9-]*\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>解析 PowerShell 输出为硬件平台信息；无任何有效字段时返回 null。</summary>
    /// <param name="output">标准输出。</param>
    /// <returns>硬件平台信息；解析失败返回 null。</returns>
    public static HardwarePlatformInfo? ParsePowerShellOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawLine in output.Split('\n'))
        {
            var line = rawLine.Trim();
            var prefixIndex = line.IndexOf(Prefix, StringComparison.Ordinal);
            if (prefixIndex < 0)
            {
                continue;
            }

            var payload = line[(prefixIndex + Prefix.Length)..];
            var separator = payload.IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }

            values[payload[..separator].Trim()] = payload[(separator + 1)..].Trim();
        }

        if (values.Count == 0)
        {
            return null;
        }

        return new HardwarePlatformInfo(
            values.GetValueOrDefault("CPU") ?? string.Empty,
            values.GetValueOrDefault("CS_MFR") ?? string.Empty,
            values.GetValueOrDefault("CS_MODEL") ?? string.Empty,
            values.GetValueOrDefault("BB_MFR") ?? string.Empty,
            values.GetValueOrDefault("BB_PRODUCT") ?? string.Empty,
            values.GetValueOrDefault("BIOS_MFR") ?? string.Empty);
    }

    /// <summary>判断文本是否为虚拟机平台线索。</summary>
    /// <param name="text">制造商/型号/处理器名等文本。</param>
    /// <returns>是否为虚拟机平台。</returns>
    public static bool IsVirtualPlatform(string? text)
        => !string.IsNullOrWhiteSpace(text)
            && VirtualPlatformKeywords.Any(keyword => text.Contains(keyword, StringComparison.OrdinalIgnoreCase));

    /// <summary>判断处理器名称是否为服务器处理器。</summary>
    /// <param name="cpuName">处理器名称。</param>
    /// <returns>是否为服务器处理器。</returns>
    public static bool IsServerProcessor(string? cpuName)
        => !string.IsNullOrWhiteSpace(cpuName)
            && ServerCpuKeywords.Any(keyword => cpuName.Contains(keyword, StringComparison.OrdinalIgnoreCase));

    /// <summary>判断主板是否为服务器主板（结合主板与整机型号）。</summary>
    /// <param name="boardManufacturer">主板制造商。</param>
    /// <param name="boardProduct">主板型号。</param>
    /// <param name="systemManufacturer">整机制造商（可选）。</param>
    /// <param name="systemProduct">整机型号（可选）。</param>
    /// <returns>是否为服务器主板。</returns>
    public static bool IsServerMotherboard(
        string? boardManufacturer,
        string? boardProduct,
        string? systemManufacturer = null,
        string? systemProduct = null)
    {
        var candidates = new[] { boardManufacturer, boardProduct, systemManufacturer, systemProduct };
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            if (ServerBoardKeywords.Any(keyword => candidate.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                || IntelServerBoardRegex.IsMatch(candidate))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>本机硬件平台探测：经 IProcessRunner 执行 PowerShell CIM 查询（只读）。</summary>
public sealed class ServerHardwareProbe(IProcessRunner runner)
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);

    /// <summary>PowerShell 只读探测脚本：处理器 + 计算机系统 + 主板 + BIOS。</summary>
    public static string Script { get; } = string.Join(
        Environment.NewLine,
        [
            "$ErrorActionPreference = 'SilentlyContinue'",
            "$cpu = (Get-CimInstance Win32_Processor | Select-Object -First 1).Name",
            "$cs = Get-CimInstance Win32_ComputerSystem",
            "$bb = Get-CimInstance Win32_BaseBoard",
            "$bios = Get-CimInstance Win32_BIOS",
            "Write-Output ('" + HardwarePlatformParser.Prefix + "CPU=' + [string]$cpu)",
            "Write-Output ('" + HardwarePlatformParser.Prefix + "CS_MFR=' + [string]$cs.Manufacturer)",
            "Write-Output ('" + HardwarePlatformParser.Prefix + "CS_MODEL=' + [string]$cs.Model)",
            "Write-Output ('" + HardwarePlatformParser.Prefix + "BB_MFR=' + [string]$bb.Manufacturer)",
            "Write-Output ('" + HardwarePlatformParser.Prefix + "BB_PRODUCT=' + [string]$bb.Product)",
            "Write-Output ('" + HardwarePlatformParser.Prefix + "BIOS_MFR=' + [string]$bios.Manufacturer)"
        ]);

    /// <summary>读取本机硬件平台；探测失败返回 null（由调用方决定是否提示）。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>硬件平台信息；无法读取时返回 null。</returns>
    public async Task<HardwarePlatformInfo?> TryGetAsync(CancellationToken cancellationToken = default)
    {
        ProcessResult result;
        try
        {
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(Script));
            result = await runner.RunAsync(new ProcessRequest
            {
                FileName = "powershell.exe",
                Arguments =
                [
                    "-NoProfile",
                    "-NonInteractive",
                    "-ExecutionPolicy",
                    "Bypass",
                    "-EncodedCommand",
                    encoded
                ],
                Timeout = ProbeTimeout
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Win32Exception)
        {
            return null;
        }

        if (!result.Succeeded)
        {
            return null;
        }

        return HardwarePlatformParser.ParsePowerShellOutput(result.StandardOutput);
    }
}
