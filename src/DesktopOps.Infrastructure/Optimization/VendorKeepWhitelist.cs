using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DesktopOps.Infrastructure.Optimization;

/// <summary>单个厂商组件白名单规则。</summary>
public sealed record VendorKeepRule(
    string Id,
    string Label,
    IReadOnlyList<string> ServiceTokens,
    IReadOnlyList<string> RegistryTokens,
    IReadOnlyList<string> PathTokens,
    IReadOnlyList<string> TaskTokens);

/// <summary>厂商组件永久白名单（AMD Adrenalin / NVIDIA App）：禁止优化精简禁用其服务、清理其注册表/目录。</summary>
public sealed class VendorKeepWhitelist
{
    private readonly IReadOnlyList<VendorKeepRule> _rules;

    public VendorKeepWhitelist(IReadOnlyList<VendorKeepRule> rules)
    {
        _rules = rules ?? [];
    }

    public static VendorKeepWhitelist Empty { get; } = new([]);

    public IReadOnlyList<string> VendorIds => _rules.Select(r => r.Id).ToList();

    /// <summary>从 manifest 目录（manifests/optimize）加载白名单；缺失/损坏返回空白名单，不阻断流程。</summary>
    public static VendorKeepWhitelist Load(string manifestDirectory)
    {
        var path = Path.Combine(manifestDirectory, "vendor-keep-whitelist.yaml");
        if (!File.Exists(path))
        {
            return Empty;
        }

        try
        {
            var deserializer = new DeserializerBuilder()
                .WithNamingConvention(CamelCaseNamingConvention.Instance)
                .IgnoreUnmatchedProperties()
                .Build();
            Doc? doc;
            using (var reader = File.OpenText(path))
            {
                doc = deserializer.Deserialize<Doc>(reader);
            }

            if (doc is null || doc.SchemaVersion != 1
                || !string.Equals(doc.Kind, "optimize.vendor-keep-whitelist", StringComparison.Ordinal))
            {
                return Empty;
            }

            var rules = (doc.Vendors ?? [])
                .Where(v => !string.IsNullOrWhiteSpace(v.Id))
                .Select(v => new VendorKeepRule(
                    v.Id!.Trim(),
                    v.Label ?? v.Id!,
                    Clean(v.ServiceTokens),
                    Clean(v.RegistryTokens),
                    Clean(v.PathTokens),
                    Clean(v.TaskTokens)))
                .ToList();
            return new VendorKeepWhitelist(rules);
        }
        catch (YamlDotNet.Core.YamlException)
        {
            return Empty;
        }
    }

    /// <summary>默认从程序目录 manifests/optimize 加载（测试可通过 Override 注入）。</summary>
    public static VendorKeepWhitelist LoadDefault()
        => Load(Path.Combine(AppContext.BaseDirectory, "manifests", "drivers"));

    public static VendorKeepWhitelist? Override { get; set; }

    /// <summary>过滤会精简/禁用/删除厂商组件的优化操作。</summary>
    public List<OptimizeOperation> FilterOperations(IReadOnlyList<OptimizeOperation> operations)
    {
        ArgumentNullException.ThrowIfNull(operations);
        return operations.Where(op => !IsBlocked(op)).ToList();
    }

    public bool IsBlocked(OptimizeOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var kind = operation.Kind ?? string.Empty;
        if (kind == "serviceStart" && operation.Service is { } service)
        {
            return _rules.Any(r => MatchesAny(service, r.ServiceTokens));
        }

        if (kind is "regDelete" or "regMove" && operation.Key is { } key)
        {
            return _rules.Any(r => MatchesAny(key, r.RegistryTokens));
        }

        if (kind == "command" && operation.Command is { } command)
        {
            return _rules.Any(r => MatchesAny(command, r.PathTokens) || MatchesAny(command, r.TaskTokens));
        }

        return false;
    }

    private static bool MatchesAny(string haystack, IReadOnlyList<string> needles)
        => needles.Any(n => !string.IsNullOrWhiteSpace(n) && haystack.Contains(n, StringComparison.OrdinalIgnoreCase));

    private static List<string> Clean(IReadOnlyList<string>? items)
        => items is null ? [] : items.Where(i => !string.IsNullOrWhiteSpace(i)).Select(i => i.Trim()).ToList();

    private sealed class Doc
    {
        public int SchemaVersion { get; set; }

        public string? Kind { get; set; }

        public List<VendorModel>? Vendors { get; set; }
    }

    private sealed class VendorModel
    {
        public string? Id { get; set; }

        public string? Label { get; set; }

        public List<string>? ServiceTokens { get; set; }

        public List<string>? RegistryTokens { get; set; }

        public List<string>? PathTokens { get; set; }

        public List<string>? TaskTokens { get; set; }
    }
}
