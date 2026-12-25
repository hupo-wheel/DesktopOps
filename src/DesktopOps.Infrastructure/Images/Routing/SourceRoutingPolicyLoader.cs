using DesktopOps.Core.Images;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DesktopOps.Infrastructure.Images.Routing;

/// <summary>从 manifests/sources/routing.yaml 加载选路策略。</summary>
public static class SourceRoutingPolicyLoader
{
    /// <summary>加载策略；清单缺失或损坏时返回默认策略。</summary>
    /// <param name="manifestPath">routing.yaml 路径。</param>
    /// <returns>选路策略。</returns>
    public static SourceRoutingPolicy Load(string manifestPath)
    {
        if (string.IsNullOrWhiteSpace(manifestPath) || !File.Exists(manifestPath))
        {
            return SourceRoutingPolicy.Default;
        }

        try
        {
            return Parse(File.ReadAllText(manifestPath));
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or YamlDotNet.Core.YamlException)
        {
            return SourceRoutingPolicy.Default;
        }
    }

    /// <summary>解析 YAML 策略文本。</summary>
    /// <param name="yaml">YAML 文本。</param>
    /// <returns>选路策略。</returns>
    public static SourceRoutingPolicy Parse(string yaml)
    {
        if (string.IsNullOrWhiteSpace(yaml))
        {
            return SourceRoutingPolicy.Default;
        }

        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();
        var document = deserializer.Deserialize<SourceRoutingDocument>(yaml);
        if (document is null)
        {
            return SourceRoutingPolicy.Default;
        }

        var priorities = new Dictionary<ImageSourceKind, int>(SourceRoutingPolicy.Default.ProtocolPriority);
        if (document.ProtocolPriority is not null)
        {
            foreach (var pair in document.ProtocolPriority)
            {
                if (Enum.TryParse<ImageSourceKind>(pair.Key, ignoreCase: true, out var kind))
                {
                    priorities[kind] = pair.Value;
                }
            }
        }

        return new SourceRoutingPolicy(
            priorities,
            TimeSpan.FromSeconds(document.ProbeTimeoutSeconds > 0 ? document.ProbeTimeoutSeconds : 8),
            TimeSpan.FromSeconds(document.NoProgressSwitchSeconds > 0 ? document.NoProgressSwitchSeconds : 45),
            TimeSpan.FromMinutes(document.CooldownMinutes > 0 ? document.CooldownMinutes : 10));
    }

    private sealed class SourceRoutingDocument
    {
        public Dictionary<string, int>? ProtocolPriority { get; set; }

        public int ProbeTimeoutSeconds { get; set; }

        public int NoProgressSwitchSeconds { get; set; }

        public int CooldownMinutes { get; set; }
    }
}
