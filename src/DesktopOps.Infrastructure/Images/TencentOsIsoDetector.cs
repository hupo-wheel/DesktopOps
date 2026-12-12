using System.Text.RegularExpressions;

namespace DesktopOps.Infrastructure.Images;

/// <summary>腾讯 TencentOS Server 安装介质元数据。</summary>
/// <param name="Family">发行版名，如 TencentOS Server。</param>
/// <param name="Version">版本，如 3.3；未知时为 null。</param>
/// <param name="Architecture">体系结构，如 x86_64；未知时为 null。</param>
public sealed record TencentOsIsoInfo(
    string Family,
    string? Version = null,
    string? Architecture = null)
{
    /// <summary>用于提示的显示文本，如 TencentOS Server 3.3（x86_64）。</summary>
    public string DisplayText
    {
        get
        {
            var title = string.IsNullOrWhiteSpace(Version) ? Family : Family + " " + Version;
            return string.IsNullOrWhiteSpace(Architecture)
                ? title
                : title + "（" + Architecture + "）";
        }
    }
}

/// <summary>腾讯 TencentOS 介质探测：优先解析 .treeinfo 元数据，回退卷标。</summary>
public static partial class TencentOsIsoDetector
{
    private const string TreeInfoFileName = ".treeinfo";

    /// <summary>探测挂载根是否为腾讯 TencentOS 安装介质。</summary>
    /// <param name="root">挂载卷根（如 E:\）。</param>
    /// <returns>腾讯 OS 介质元数据；非腾讯介质返回 null。</returns>
    public static TencentOsIsoInfo? TryDetect(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        try
        {
            if (ReadTreeInfo(Path.Combine(root, TreeInfoFileName)) is { } metadata
                && metadata.Family.Contains("tencentos", StringComparison.OrdinalIgnoreCase))
            {
                return new TencentOsIsoInfo(metadata.Family, metadata.Version, metadata.Architecture);
            }

            var label = VolumeLabelReader.TryRead(root);
            if (label is not null && label.Contains("tencentos", StringComparison.OrdinalIgnoreCase))
            {
                var version = LabelVersionPattern().Match(label);
                return new TencentOsIsoInfo(
                    "TencentOS Server",
                    version.Success
                        ? version.Groups[1].Value + "." + version.Groups[2].Value
                        : null);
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

    /// <summary>探测并返回显示文本；非腾讯介质返回 null。</summary>
    /// <param name="root">挂载卷根（如 E:\）。</param>
    public static string? TryDescribe(string root) => TryDetect(root)?.DisplayText;

    private static TreeInfoMetadata? ReadTreeInfo(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        string? family = null;
        string? version = null;
        string? architecture = null;
        var section = "general";
        var sawSection = false;
        foreach (var rawLine in File.ReadLines(path))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                sawSection = true;
                section = line[1..^1].Trim();
                continue;
            }

            if (sawSection && !string.Equals(section, "general", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var separator = line.IndexOf('=', StringComparison.Ordinal);
            if (separator <= 0)
            {
                continue;
            }

            var key = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            if (value.Length == 0)
            {
                continue;
            }

            if (key.Equals("family", StringComparison.OrdinalIgnoreCase))
            {
                family = value;
            }
            else if (key.Equals("version", StringComparison.OrdinalIgnoreCase))
            {
                version = value;
            }
            else if (key.Equals("arch", StringComparison.OrdinalIgnoreCase))
            {
                architecture = value;
            }
        }

        return family is null
            ? null
            : new TreeInfoMetadata(family, version, architecture);
    }

    [GeneratedRegex(@"Server[-_ ](\d+)[-. _](\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LabelVersionPattern();

    private sealed record TreeInfoMetadata(
        string Family,
        string? Version,
        string? Architecture);
}
