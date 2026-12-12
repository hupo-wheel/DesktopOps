using System.Globalization;
using System.Text.RegularExpressions;

namespace DesktopOps.Infrastructure.Images;

/// <summary>深度操作系统（Deepin）安装介质元数据。</summary>
/// <param name="Family">发行版名，固定为 Deepin。</param>
/// <param name="CodeName">介质代号，如 Apricot；未知时为 null。</param>
/// <param name="Architecture">体系结构，如 amd64；未知时为 null。</param>
/// <param name="BuildDate">介质构建日期，如 2024-06-20；未知时为 null。</param>
public sealed record DeepinIsoInfo(
    string Family,
    string? CodeName = null,
    string? Architecture = null,
    string? BuildDate = null)
{
    /// <summary>用于提示的显示文本，如 Deepin "Apricot"（amd64，2024-06-20 快照）。</summary>
    public string DisplayText
    {
        get
        {
            var title = string.IsNullOrWhiteSpace(CodeName)
                ? Family
                : Family + " \"" + CodeName + "\"";
            var details = new List<string>(2);
            if (!string.IsNullOrWhiteSpace(Architecture))
            {
                details.Add(Architecture);
            }

            if (!string.IsNullOrWhiteSpace(BuildDate))
            {
                details.Add(BuildDate + " 快照");
            }

            return details.Count == 0
                ? title
                : title + "（" + string.Join("，", details) + "）";
        }
    }
}

/// <summary>深度操作系统介质探测：优先解析 .disk/info 元数据，回退 DEEPIN_B 启动器标记与卷标。</summary>
public static partial class DeepinIsoDetector
{
    private static readonly string[] DiskInfoDirectories = [".disk", "_disk"];

    private static readonly string[] BootMarkerFiles = ["DEEPIN_B.EXE", "DEEPIN_B.ZIP"];

    /// <summary>探测挂载根是否为深度操作系统安装介质。</summary>
    /// <param name="root">挂载卷根（如 E:\）。</param>
    /// <returns>深度介质元数据；非深度介质返回 null。</returns>
    public static DeepinIsoInfo? TryDetect(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        try
        {
            if (ReadDiskInfo(root) is { } info)
            {
                return info;
            }

            foreach (var marker in BootMarkerFiles)
            {
                if (File.Exists(Path.Combine(root, marker)))
                {
                    return new DeepinIsoInfo("Deepin");
                }
            }

            var label = VolumeLabelReader.TryRead(root);
            if (label is not null && label.Contains("deepin", StringComparison.OrdinalIgnoreCase))
            {
                return new DeepinIsoInfo("Deepin");
            }

            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>探测并返回显示文本；非深度介质返回 null。</summary>
    /// <param name="root">挂载卷根（如 E:\）。</param>
    public static string? TryDescribe(string root) => TryDetect(root)?.DisplayText;

    private static DeepinIsoInfo? ReadDiskInfo(string root)
    {
        foreach (var directory in DiskInfoDirectories)
        {
            var path = Path.Combine(root, directory, "info");
            if (!File.Exists(path))
            {
                continue;
            }

            var firstLine = File.ReadLines(path).FirstOrDefault()?.Trim();
            if (string.IsNullOrWhiteSpace(firstLine)
                || !firstLine.Contains("deepin", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var codeName = CodeNamePattern().Match(firstLine) is { Success: true } nameMatch
                ? nameMatch.Groups[1].Value.Trim()
                : null;
            var architecture = ArchitecturePattern().Match(firstLine) is { Success: true } archMatch
                ? archMatch.Groups[1].Value
                : null;
            string? buildDate = null;
            if (BuildDatePattern().Match(firstLine) is { Success: true } dateMatch
                && DateTime.TryParseExact(
                    dateMatch.Groups[1].Value,
                    "yyyyMMdd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var date))
            {
                buildDate = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }

            return new DeepinIsoInfo(
                "Deepin",
                string.IsNullOrEmpty(codeName) ? null : codeName,
                architecture,
                buildDate);
        }

        return null;
    }

    [GeneratedRegex(@"""([^""]{1,40})""", RegexOptions.CultureInvariant)]
    private static partial Regex CodeNamePattern();

    [GeneratedRegex(@"\b(amd64|x86_64|arm64|loongarch64|mips64el)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ArchitecturePattern();

    [GeneratedRegex(@"\((\d{8})\)", RegexOptions.CultureInvariant)]
    private static partial Regex BuildDatePattern();
}
