using System.Text;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DesktopOps.Infrastructure.Images.P2P;

/// <summary>BitTorrent 公共 Tracker 清单反序列化模型。</summary>
public sealed class TorrentTrackerManifestDocument
{
    /// <summary>Tracker 地址条目。</summary>
    public List<string>? Trackers { get; set; }
}

/// <summary>BitTorrent 公共 Tracker 清单加载器（manifests/bt/trackers.yaml）与磁力链接补全。</summary>
public static class TorrentTrackerList
{
    /// <summary>从清单文件加载 Tracker 列表。</summary>
    /// <param name="manifestPath">trackers.yaml 路径。</param>
    /// <returns>有效 Tracker 列表；文件不存在时返回空列表。</returns>
    public static IReadOnlyList<string> Load(string manifestPath)
    {
        if (string.IsNullOrWhiteSpace(manifestPath) || !File.Exists(manifestPath))
        {
            return [];
        }

        return Parse(File.ReadAllText(manifestPath));
    }

    /// <summary>解析清单内容。</summary>
    /// <param name="yaml">YAML 文本。</param>
    /// <returns>有效 Tracker 列表。</returns>
    public static IReadOnlyList<string> Parse(string yaml)
    {
        if (string.IsNullOrWhiteSpace(yaml))
        {
            return [];
        }

        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();
        var manifest = deserializer.Deserialize<TorrentTrackerManifestDocument>(yaml);
        if (manifest?.Trackers is null)
        {
            return [];
        }

        var result = new List<string>();
        foreach (var tracker in manifest.Trackers)
        {
            var trimmed = tracker?.Trim() ?? string.Empty;
            if (trimmed.Length == 0
                || !Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
                || uri.Scheme is not ("http" or "https" or "udp" or "ws" or "wss")
                || string.IsNullOrWhiteSpace(uri.Host))
            {
                continue;
            }

            if (!result.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(trimmed);
            }
        }

        return result;
    }

    /// <summary>把默认 Tracker 追加到磁力链接文本中（跳过已存在的 Tracker）。</summary>
    /// <param name="magnetLocation">原始磁力链接文本。</param>
    /// <param name="existingTrackers">磁力链接中已有的 Tracker。</param>
    /// <param name="defaultTrackers">待补全的默认 Tracker。</param>
    /// <returns>补全后的磁力链接文本。</returns>
    public static string AppendMissing(
        string magnetLocation,
        IEnumerable<string> existingTrackers,
        IReadOnlyList<string> defaultTrackers)
    {
        ArgumentNullException.ThrowIfNull(magnetLocation);
        ArgumentNullException.ThrowIfNull(existingTrackers);
        ArgumentNullException.ThrowIfNull(defaultTrackers);

        var builder = new StringBuilder(magnetLocation.Trim());
        var known = new HashSet<string>(existingTrackers, StringComparer.OrdinalIgnoreCase);
        foreach (var tracker in defaultTrackers)
        {
            if (string.IsNullOrWhiteSpace(tracker) || !known.Add(tracker))
            {
                continue;
            }

            if (builder.Length > 0 && builder[^1] == '&')
            {
                builder.Length--;
            }

            builder.Append("&tr=").Append(Uri.EscapeDataString(tracker));
        }

        return builder.ToString();
    }
}
