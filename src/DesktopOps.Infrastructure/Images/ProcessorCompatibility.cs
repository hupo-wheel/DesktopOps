using System.Text.RegularExpressions;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Images;

/// <summary>处理器品牌解析结果：AMD 锐龙 / 英特尔酷睿代数（新平台对 Windows 7/8/8.1 无官方驱动）。</summary>
/// <param name="Brand">完整品牌字符串（如 "AMD Ryzen 5 3600 6-Core Processor"）。</param>
/// <param name="IsAmdRyzen">是否为 AMD 锐龙系列。</param>
/// <param name="IsIntelCoreUltra">是否为英特尔酷睿 Ultra 系列。</param>
/// <param name="IntelCoreGeneration">英特尔酷睿代数（如 i7-8700K → 8；未知时为 null）。</param>
public sealed record ProcessorCompatibility(
    string Brand,
    bool IsAmdRyzen,
    bool IsIntelCoreUltra,
    int? IntelCoreGeneration)
{
    /// <summary>该处理器对 Windows 7 / 8 / 8.1 没有官方驱动支持（锐龙 / 酷睿 8 代及以上 / 酷睿 Ultra）。</summary>
    public bool LacksLegacyWindowsDrivers => IsAmdRyzen || IsIntelCoreUltra || IntelCoreGeneration >= 8;

    /// <summary>处理器系列可读文本（如 "AMD 锐龙系列"、"英特尔酷睿 10 代"）。</summary>
    public string FamilyText => IsAmdRyzen
        ? "AMD 锐龙系列"
        : IsIntelCoreUltra
            ? "英特尔酷睿 Ultra 系列"
            : IntelCoreGeneration is int generation
                ? "英特尔酷睿 " + generation.ToString(System.Globalization.CultureInfo.InvariantCulture) + " 代"
                : "未知系列";

    /// <summary>旧版 Windows（7/8/8.1）镜像 + 新平台处理器的弹窗文案。</summary>
    /// <param name="image">已识别的镜像版本。</param>
    /// <returns>面向用户的提示文本。</returns>
    public string LegacyWindowsInstallWarning(ImageOsInfo image)
    {
        ArgumentNullException.ThrowIfNull(image);
        var guidance = image.IsWin7
            ? "如果必须安装 Windows 7：需按教程离线注入 USB 3.0 / NVMe / AHCI 驱动并开启 CSM 传统引导（本工具部署支持 --driver-dirs / --driver-packages）。"
            : "该系统没有适用于新平台的官方驱动程序，请改用 Windows 10/11 安装镜像。";
        return "检测到本机处理器：" + Brand + "（" + FamilyText + "）。"
            + "安装 " + image.FriendlyName + "（" + image.VersionText + "）没有可用的官方驱动程序，"
            + "首次启动可能蓝屏（如 0x0000007B）或键鼠失灵，请谨慎选择。"
            + guidance;
    }
}

/// <summary>处理器品牌字符串解析（纯函数；来源为注册表 ProcessorNameString）。</summary>
public static partial class ProcessorBrandParser
{
    /// <summary>解析品牌字符串。</summary>
    /// <param name="brandString">品牌字符串（如 "Intel(R) Core(TM) i7-8700K CPU @ 3.70GHz"）。</param>
    /// <returns>解析结果。</returns>
    public static ProcessorCompatibility Parse(string brandString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(brandString);
        var brand = brandString.Trim();
        var isRyzen = brand.Contains("Ryzen", StringComparison.OrdinalIgnoreCase);
        var isUltra = !isRyzen
            && brand.Contains("Core", StringComparison.OrdinalIgnoreCase)
            && brand.Contains("Ultra", StringComparison.OrdinalIgnoreCase);
        int? generation = null;
        if (!isRyzen && !isUltra)
        {
            var match = CoreModelRegex().Match(brand);
            if (match.Success)
            {
                generation = ComputeGeneration(match.Groups[1].Value);
            }
        }

        return new ProcessorCompatibility(brand, isRyzen, isUltra, generation);
    }

    /// <summary>从 reg query 输出中提取 ProcessorNameString 值。</summary>
    /// <param name="regOutput">reg.exe 标准输出（含 "REG_SZ" 行）。</param>
    /// <returns>品牌字符串；未找到时返回 null。</returns>
    public static string? ParseProcessorNameString(string regOutput)
    {
        if (string.IsNullOrWhiteSpace(regOutput))
        {
            return null;
        }

        foreach (var rawLine in regOutput.Split('\n'))
        {
            var line = rawLine.Trim();
            var index = line.IndexOf("REG_SZ", StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                continue;
            }

            var value = line[(index + "REG_SZ".Length)..].Trim();
            if (value.Length > 0)
            {
                return value;
            }
        }

        return null;
    }

    /// <summary>由型号码推导代数：4 位取首位（8265→8），前两位 10–19 取前两位（1035→10、1260→12）；5 位取前两位（12700→12）。</summary>
    private static int ComputeGeneration(string model)
    {
        var digits = model.AsSpan();
        if (digits.Length >= 5)
        {
            return int.Parse(digits[..2], System.Globalization.CultureInfo.InvariantCulture);
        }

        if (digits.Length == 4)
        {
            var leading = int.Parse(digits[..2], System.Globalization.CultureInfo.InvariantCulture);
            return leading is >= 10 and <= 19 ? leading : digits[0] - '0';
        }

        return digits[0] - '0';
    }

    [GeneratedRegex(@"Core(?:\(TM\))?\s+i[3579]-(\d{3,5})", RegexOptions.IgnoreCase)]
    private static partial Regex CoreModelRegex();
}

/// <summary>本机处理器探测：只读 reg query ProcessorNameString，经 IProcessRunner 执行。</summary>
public sealed class ProcessorProbe(IProcessRunner runner)
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);

    /// <summary>读取本机处理器品牌与兼容性判定。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>解析结果；无法读取时返回 null（探测失败不拦截任何流程）。</returns>
    public async Task<ProcessorCompatibility?> TryGetAsync(CancellationToken cancellationToken = default)
    {
        ProcessResult result;
        try
        {
            result = await runner.RunAsync(new ProcessRequest
            {
                FileName = "reg.exe",
                Arguments =
                [
                    "query",
                    @"HKLM\HARDWARE\DESCRIPTION\System\CentralProcessor\0",
                    "/v",
                    "ProcessorNameString"
                ],
                Timeout = ProbeTimeout
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }

        if (!result.Succeeded)
        {
            return null;
        }

        var brand = ProcessorBrandParser.ParseProcessorNameString(result.StandardOutput);
        return brand is null ? null : ProcessorBrandParser.Parse(brand);
    }
}
