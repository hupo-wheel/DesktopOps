using System.Text.RegularExpressions;

namespace DesktopOps.Infrastructure.Images;

/// <summary>华为欧拉（openEuler / EulerOS）安装介质元数据。</summary>
/// <param name="Family">发行版族，如 openEuler。</param>
/// <param name="Version">版本，如 24.03-LTS-SP4；未知时为 null。</param>
/// <param name="Variant">变体，如 Server；未知时为 null。</param>
/// <param name="Architecture">体系结构，如 x86_64；未知时为 null。</param>
public sealed record EulerIsoInfo(
    string Family,
    string? Version = null,
    string? Variant = null,
    string? Architecture = null)
{
    /// <summary>用于提示的显示文本，如 openEuler 24.03-LTS-SP4（Server，x86_64）。</summary>
    public string DisplayText
    {
        get
        {
            var title = string.IsNullOrWhiteSpace(Version) ? Family : Family + " " + Version;
            var details = new List<string>(2);
            if (!string.IsNullOrWhiteSpace(Variant))
            {
                details.Add(Variant);
            }

            if (!string.IsNullOrWhiteSpace(Architecture))
            {
                details.Add(Architecture);
            }

            return details.Count == 0
                ? title
                : title + "（" + string.Join("，", details) + "）";
        }
    }
}

/// <summary>华为欧拉系统介质探测：优先解析 .treeinfo 元数据，回退卷标与 openEuler GPG 公钥标记。</summary>
public static partial class EulerIsoDetector
{
    private const string TreeInfoFileName = ".treeinfo";
    private const string GpgKeyFileName = "RPM-GPG-KEY-openEuler";

    /// <summary>探测挂载根是否为华为欧拉安装介质。</summary>
    /// <param name="root">挂载卷根（如 E:\）。</param>
    /// <returns>欧拉介质元数据；非欧拉介质返回 null。</returns>
    public static EulerIsoInfo? TryDetect(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        try
        {
            var metadata = ReadTreeInfo(Path.Combine(root, TreeInfoFileName));
            if (metadata?.Family is { } family
                && family.Contains("euler", StringComparison.OrdinalIgnoreCase))
            {
                return new EulerIsoInfo(family, metadata.Version, metadata.Variant, metadata.Architecture);
            }

            if (File.Exists(Path.Combine(root, GpgKeyFileName)))
            {
                return new EulerIsoInfo("openEuler");
            }

            var label = VolumeLabelReader.TryRead(root);
            if (label is not null && label.Contains("euler", StringComparison.OrdinalIgnoreCase))
            {
                var version = LabelVersionPattern().Match(label);
                var detectedFamily = label.StartsWith("openeuler", StringComparison.OrdinalIgnoreCase)
                    ? "openEuler"
                    : label;
                return new EulerIsoInfo(
                    detectedFamily,
                    version.Success ? version.Groups[1].Value : null);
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

    /// <summary>探测并返回显示文本；非欧拉介质返回 null。</summary>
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
        string? variant = null;
        string? architecture = null;
        var section = "general";
        var sawSection = false;
        foreach (var rawLine in File.ReadLines(path))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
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
            else if (key.Equals("variant", StringComparison.OrdinalIgnoreCase))
            {
                variant = value;
            }
            else if (key.Equals("arch", StringComparison.OrdinalIgnoreCase))
            {
                architecture = value;
            }
        }

        return family is null
            ? null
            : new TreeInfoMetadata(family, version, variant, architecture);
    }

    [GeneratedRegex(@"(\d+\.\d+(?:-LTS(?:-SP\d+)?)?)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LabelVersionPattern();

    private sealed record TreeInfoMetadata(
        string Family,
        string? Version,
        string? Variant,
        string? Architecture);
}
