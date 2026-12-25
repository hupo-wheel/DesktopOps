using DesktopOps.Core.Drivers;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DesktopOps.Infrastructure.Drivers;

/// <summary>单个来源配置（vendor-sources.yaml）。</summary>
public sealed record DriverFeedSourceConfig(
    string Id,
    DriverFeedSource Source,
    string Vendor,
    bool Enabled,
    string? Endpoint,
    string? DownloadDialogEndpoint,
    string? BrowserUserAgent,
    string? Note,
    IReadOnlyDictionary<string, string> Sha256Overrides);

/// <summary>vendor-sources.yaml 配置快照。</summary>
public sealed record DriverFeedConfiguration(
    IReadOnlyList<string> AllowedHosts,
    IReadOnlyList<DriverFeedSourceConfig> Providers)
{
    public static DriverFeedConfiguration Empty { get; } = new([], []);
}

/// <summary>加载并校验 manifests/drivers/vendor-sources.yaml（未通过校验的来源一律按禁用处理，不阻断部署）。</summary>
public static class DriverFeedConfigurationLoader
{
    private const string ExpectedKind = "drivers.vendor-sources";

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();

    public static DriverFeedConfiguration Load(string manifestDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestDirectory);
        var path = Path.Combine(manifestDirectory, "vendor-sources.yaml");
        if (!File.Exists(path))
        {
            return DriverFeedConfiguration.Empty;
        }

        try
        {
            Document? doc;
            using (var reader = File.OpenText(path))
            {
                doc = Deserializer.Deserialize<Document>(reader);
            }

            if (doc is null || doc.SchemaVersion != 1 || !string.Equals(doc.Kind, ExpectedKind, StringComparison.Ordinal))
            {
                return DriverFeedConfiguration.Empty;
            }

            var hosts = Clean(doc.AllowedHosts);
            var providers = new List<DriverFeedSourceConfig>();
            foreach (var item in doc.Providers ?? [])
            {
                if (string.IsNullOrWhiteSpace(item.Id)
                    || !Enum.TryParse<DriverFeedSource>(item.Source, ignoreCase: true, out var source))
                {
                    continue;
                }

                var enabled = item.Enabled && IsEndpointAllowed(item.Endpoint, hosts);
                var endpoint = Normalize(item.Endpoint);
                var dialog = Normalize(item.DownloadDialogEndpoint);
                if (enabled && string.IsNullOrWhiteSpace(endpoint))
                {
                    enabled = false;
                }

                var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in item.Sha256Overrides ?? new Dictionary<string, string>())
                {
                    if (IsSha256Hex(kv.Value))
                    {
                        overrides[kv.Key.Trim()] = kv.Value.Trim().ToLowerInvariant();
                    }
                }

                providers.Add(new DriverFeedSourceConfig(
                    item.Id.Trim(),
                    source,
                    (item.Vendor ?? string.Empty).Trim(),
                    enabled,
                    endpoint,
                    dialog,
                    Normalize(item.BrowserUserAgent),
                    item.Note,
                    overrides));
            }

            return new DriverFeedConfiguration(hosts, providers);
        }
        catch (YamlException)
        {
            return DriverFeedConfiguration.Empty;
        }
        catch (InvalidDataException)
        {
            return DriverFeedConfiguration.Empty;
        }
    }

    private static bool IsEndpointAllowed(string? endpoint, IReadOnlyList<string> hosts)
    {
        if (string.IsNullOrWhiteSpace(endpoint)
            || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return hosts.Any(h => IsHostMatch(uri.Host, h));
    }

    internal static bool IsHostMatch(string host, string allowed)
    {
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(allowed))
        {
            return false;
        }

        var value = allowed.Trim().TrimStart('.');
        return host.Equals(value, StringComparison.OrdinalIgnoreCase)
            || host.EndsWith("." + value, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsSha256Hex(string? value)
        => value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' || c is >= 'a' and <= 'f' || c is >= 'A' and <= 'F');

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static List<string> Clean(IReadOnlyList<string>? values)
        => values is null ? [] : values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).ToList();

    private sealed class Document
    {
        public int SchemaVersion { get; set; }

        public string? Kind { get; set; }

        public List<string>? AllowedHosts { get; set; }

        public List<Item>? Providers { get; set; }
    }

    private sealed class Item
    {
        public string? Id { get; set; }

        public string? Source { get; set; }

        public string? Vendor { get; set; }

        public bool Enabled { get; set; }

        public string? Endpoint { get; set; }

        public string? DownloadDialogEndpoint { get; set; }

        public string? BrowserUserAgent { get; set; }

        public string? Note { get; set; }

        public Dictionary<string, string>? Sha256Overrides { get; set; }
    }
}
