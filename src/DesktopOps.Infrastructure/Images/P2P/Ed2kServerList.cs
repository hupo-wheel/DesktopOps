using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DesktopOps.Infrastructure.Images.P2P;

/// <summary>ED2K 服务器端点。</summary>
public sealed class Ed2kServerEndpoint
{
    /// <summary>主机名或 IP。</summary>
    public string Host { get; set; } = string.Empty;

    /// <summary>端口（默认 4661）。</summary>
    public int Port { get; set; } = 4661;

    /// <summary>服务器名称（可选）。</summary>
    public string? Name { get; set; }
}

/// <summary>ED2K 服务器清单反序列化模型。</summary>
public sealed class Ed2kServerManifestDocument
{
    /// <summary>服务器条目。</summary>
    public List<Ed2kServerEndpoint>? Servers { get; set; }
}

/// <summary>ED2K 服务器清单加载器（manifests/ed2k/servers.yaml）。</summary>
public static class Ed2kServerList
{
    /// <summary>从清单文件加载服务器列表。</summary>
    /// <param name="manifestPath">servers.yaml 路径。</param>
    /// <returns>有效服务器列表。</returns>
    public static IReadOnlyList<Ed2kServerEndpoint> Load(string manifestPath)
    {
        if (string.IsNullOrWhiteSpace(manifestPath) || !File.Exists(manifestPath))
        {
            return [];
        }

        return Parse(File.ReadAllText(manifestPath));
    }

    /// <summary>解析清单内容。</summary>
    /// <param name="yaml">YAML 文本。</param>
    /// <returns>服务器列表。</returns>
    public static IReadOnlyList<Ed2kServerEndpoint> Parse(string yaml)
    {
        if (string.IsNullOrWhiteSpace(yaml))
        {
            return [];
        }

        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();
        var manifest = deserializer.Deserialize<Ed2kServerManifestDocument>(yaml);
        if (manifest?.Servers is null)
        {
            return [];
        }

        var result = new List<Ed2kServerEndpoint>();
        foreach (var server in manifest.Servers)
        {
            if (string.IsNullOrWhiteSpace(server.Host) || server.Port is < 1 or > 65535)
            {
                continue;
            }

            result.Add(new Ed2kServerEndpoint
            {
                Host = server.Host.Trim(),
                Port = server.Port,
                Name = server.Name
            });
        }

        return result;
    }
}
