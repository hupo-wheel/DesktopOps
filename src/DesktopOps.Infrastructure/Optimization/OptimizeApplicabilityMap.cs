using System.Globalization;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DesktopOps.Infrastructure.Optimization;

/// <summary>目标系统适用性覆盖：在原有条件上追加 OS 版本范围（dismpp 导入产物不可手改）。</summary>
public sealed class OptimizeApplicabilityEntry
{
    /// <summary>条目 id。</summary>
    public string? Id { get; set; }

    /// <summary>最低版本（含），如 10.0 或 10.0.22000。</summary>
    public string? MinVersion { get; set; }

    /// <summary>最高版本（不含），如 10.0.22000。</summary>
    public string? MaxExclusive { get; set; }

    /// <summary>依据说明。</summary>
    public string? Reason { get; set; }
}

/// <summary>整份清单的适用性规则（例如某个来源工具在指定系统版本起不可用）。</summary>
public sealed class OptimizeApplicabilityCatalogEntry
{
    /// <summary>清单 metadata.id。</summary>
    public string? Catalog { get; set; }

    /// <summary>最低版本（含）。</summary>
    public string? MinVersion { get; set; }

    /// <summary>最高版本（不含）。</summary>
    public string? MaxExclusive { get; set; }

    /// <summary>依据说明。</summary>
    public string? Reason { get; set; }
}

/// <summary>适用性覆盖表（manifests/optimize/overrides/applicability.yaml）；严格校验，任何非法项都使加载失败。</summary>
public sealed partial class OptimizeApplicabilityMap
{
    /// <summary>清单类型标识。</summary>
    public const string ExpectedKind = "optimize.applicability";

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithDuplicateKeyChecking()
        .Build();

    private readonly Dictionary<string, OptimizeApplicabilityEntry> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, OptimizeApplicabilityCatalogEntry> _catalogEntries = new(StringComparer.Ordinal);

    /// <summary>架构版本；必须为 1。</summary>
    public int SchemaVersion { get; set; }

    /// <summary>清单类型；必须为 optimize.applicability。</summary>
    public string? Kind { get; set; }

    /// <summary>条目级覆盖列表。</summary>
    public List<OptimizeApplicabilityEntry> Entries { get; set; } = [];

    /// <summary>整份清单级覆盖列表。</summary>
    public List<OptimizeApplicabilityCatalogEntry> CatalogEntries { get; set; } = [];

    /// <summary>按清单 id 查找覆盖。</summary>
    /// <param name="catalogId">清单 metadata.id。</param>
    /// <returns>覆盖；不存在时返回 null。</returns>
    public OptimizeApplicabilityCatalogEntry? FindCatalog(string? catalogId)
        => catalogId is not null && _catalogEntries.TryGetValue(catalogId, out var entry) ? entry : null;

    /// <summary>按 id 查找覆盖。</summary>
    /// <param name="id">条目 id。</param>
    /// <returns>覆盖；不存在时返回 null。</returns>
    public OptimizeApplicabilityEntry? Find(string? id)
        => id is not null && _entries.TryGetValue(id, out var entry) ? entry : null;

    /// <summary>把条目覆盖、清单覆盖与条目的原有条件合并为生效条件。</summary>
    /// <param name="catalogId">清单 metadata.id。</param>
    /// <param name="item">目录条目。</param>
    /// <returns>生效条件；无任何条件时返回 null。</returns>
    public OptimizeCondition? EffectiveCondition(string? catalogId, OptimizeItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var ranges = new List<OptimizeCondition>();
        if (FindCatalog(catalogId) is { } catalogEntry && BuildRange(catalogEntry.MinVersion, catalogEntry.MaxExclusive) is { } catalogRange)
        {
            ranges.Add(catalogRange);
        }

        if (Find(item.Id) is { } entry && BuildRange(entry.MinVersion, entry.MaxExclusive) is { } itemRange)
        {
            ranges.Add(itemRange);
        }

        if (ranges.Count == 0)
        {
            return item.Condition;
        }

        var combined = new List<OptimizeCondition>();
        if (item.Condition is not null)
        {
            combined.Add(item.Condition);
        }

        combined.AddRange(ranges);
        return combined.Count == 1
            ? combined[0]
            : new OptimizeCondition { Kind = "and", Children = combined };
    }

    private static OptimizeCondition? BuildRange(string? minVersion, string? maxExclusive)
    {
        var children = new List<OptimizeCondition>();
        if (!string.IsNullOrWhiteSpace(minVersion))
        {
            children.Add(new OptimizeCondition { Kind = "os", Op = ">=", Version = minVersion.Trim() });
        }

        if (!string.IsNullOrWhiteSpace(maxExclusive))
        {
            children.Add(new OptimizeCondition { Kind = "os", Op = "<", Version = maxExclusive.Trim() });
        }

        return children.Count switch
        {
            0 => null,
            1 => children[0],
            _ => new OptimizeCondition { Kind = "and", Children = children }
        };
    }

    /// <summary>加载覆盖文件。</summary>
    /// <param name="path">applicability.yaml 完整路径。</param>
    /// <returns>已校验覆盖表。</returns>
    public static OptimizeApplicabilityMap Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new OptimizeCatalogException(path, "适用性覆盖文件不存在。");
        }

        return Parse(File.ReadAllText(path), Path.GetFileName(path));
    }

    /// <summary>加载应用目录下的默认覆盖；不存在时返回空表。</summary>
    /// <param name="baseDirectory">应用基础目录（AppContext.BaseDirectory）。</param>
    /// <returns>覆盖表。</returns>
    public static OptimizeApplicabilityMap LoadDefault(string baseDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        var path = Path.Combine(baseDirectory, "manifests", "optimize", "overrides", "applicability.yaml");
        return File.Exists(path)
            ? Load(path)
            : new OptimizeApplicabilityMap { SchemaVersion = 1, Kind = ExpectedKind };
    }

    /// <summary>解析并校验覆盖文本。</summary>
    /// <param name="text">YAML 文本。</param>
    /// <param name="fileLabel">用于报错的文件名。</param>
    /// <returns>已校验覆盖表。</returns>
    public static OptimizeApplicabilityMap Parse(string text, string fileLabel)
    {
        ArgumentNullException.ThrowIfNull(text);
        OptimizeApplicabilityMap? map;
        try
        {
            map = Deserializer.Deserialize<OptimizeApplicabilityMap>(text);
        }
        catch (YamlException exception)
        {
            throw new OptimizeCatalogException(fileLabel, "YAML 解析失败：" + exception.Message);
        }

        if (map is null)
        {
            throw new OptimizeCatalogException(fileLabel, "适用性覆盖内容为空。");
        }

        Require(map.SchemaVersion == 1, fileLabel, "schemaVersion 必须为 1。");
        Require(
            string.Equals(map.Kind, ExpectedKind, StringComparison.Ordinal),
            fileLabel,
            "kind 必须为 " + ExpectedKind);
        foreach (var entry in map.Entries)
        {
            Require(!string.IsNullOrWhiteSpace(entry.Id), fileLabel, "覆盖条目缺少 id。");
            Require(!string.IsNullOrWhiteSpace(entry.Reason), fileLabel, entry.Id + "：reason 不能为空。");
            RequireNoControlChars(entry.Reason, fileLabel, entry.Id + " reason");
            var hasMin = !string.IsNullOrWhiteSpace(entry.MinVersion);
            var hasMax = !string.IsNullOrWhiteSpace(entry.MaxExclusive);
            Require(hasMin || hasMax, fileLabel, entry.Id + "：minVersion 与 maxExclusive 至少提供一个。");
            if (hasMin)
            {
                Require(IsVersion(entry.MinVersion!), fileLabel, entry.Id + "：minVersion 格式非法：" + entry.MinVersion);
            }

            if (hasMax)
            {
                Require(IsVersion(entry.MaxExclusive!), fileLabel, entry.Id + "：maxExclusive 格式非法：" + entry.MaxExclusive);
            }

            if (hasMin && hasMax && CompareVersions(entry.MinVersion!, entry.MaxExclusive!) >= 0)
            {
                throw new OptimizeCatalogException(
                    fileLabel,
                    entry.Id + "：minVersion 必须小于 maxExclusive。");
            }

            Require(map._entries.TryAdd(entry.Id!, entry), fileLabel, "适用性覆盖条目重复：" + entry.Id);
        }

        foreach (var entry in map.CatalogEntries)
        {
            Require(!string.IsNullOrWhiteSpace(entry.Catalog), fileLabel, "清单级覆盖缺少 catalog。");
            Require(!string.IsNullOrWhiteSpace(entry.Reason), fileLabel, entry.Catalog + "：reason 不能为空。");
            RequireNoControlChars(entry.Reason, fileLabel, entry.Catalog + " reason");
            var hasMin = !string.IsNullOrWhiteSpace(entry.MinVersion);
            var hasMax = !string.IsNullOrWhiteSpace(entry.MaxExclusive);
            Require(hasMin || hasMax, fileLabel, entry.Catalog + "：minVersion 与 maxExclusive 至少提供一个。");
            if (hasMin)
            {
                Require(IsVersion(entry.MinVersion!), fileLabel, entry.Catalog + "：minVersion 格式非法：" + entry.MinVersion);
            }

            if (hasMax)
            {
                Require(IsVersion(entry.MaxExclusive!), fileLabel, entry.Catalog + "：maxExclusive 格式非法：" + entry.MaxExclusive);
            }

            if (hasMin && hasMax && CompareVersions(entry.MinVersion!, entry.MaxExclusive!) >= 0)
            {
                throw new OptimizeCatalogException(
                    fileLabel,
                    entry.Catalog + "：minVersion 必须小于 maxExclusive。");
            }

            Require(
                map._catalogEntries.TryAdd(entry.Catalog!, entry),
                fileLabel,
                "清单级覆盖重复：" + entry.Catalog);
        }

        return map;
    }

    /// <summary>校验覆盖引用的条目与清单均存在。</summary>
    /// <param name="catalogs">已加载清单。</param>
    /// <param name="fileLabel">用于报错的文件名。</param>
    public void ValidateAgainst(IReadOnlyList<OptimizeCatalog> catalogs, string fileLabel = "applicability.yaml")
    {
        ArgumentNullException.ThrowIfNull(catalogs);
        var known = catalogs.SelectMany(catalog => catalog.AllItems())
            .Select(item => item.Id)
            .Where(id => id is not null)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var entry in Entries)
        {
            if (!known.Contains(entry.Id!))
            {
                throw new OptimizeCatalogException(fileLabel, "覆盖条目不存在：" + entry.Id);
            }
        }

        var knownCatalogs = catalogs.Select(catalog => catalog.Metadata?.Id)
            .Where(id => id is not null)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var entry in CatalogEntries)
        {
            if (!knownCatalogs.Contains(entry.Catalog!))
            {
                throw new OptimizeCatalogException(fileLabel, "清单级覆盖引用了不存在的清单：" + entry.Catalog);
            }
        }
    }

    private static bool IsVersion(string text)
        => VersionRegex().IsMatch(text.Trim()) && text.Split('.').Length is 2 or 3;

    private static int CompareVersions(string left, string right)
    {
        var leftParts = left.Split('.').Select(part => int.Parse(part, CultureInfo.InvariantCulture)).ToArray();
        var rightParts = right.Split('.').Select(part => int.Parse(part, CultureInfo.InvariantCulture)).ToArray();
        for (var index = 0; index < Math.Max(leftParts.Length, rightParts.Length); index++)
        {
            var l = index < leftParts.Length ? leftParts[index] : 0;
            var r = index < rightParts.Length ? rightParts[index] : 0;
            if (l != r)
            {
                return l.CompareTo(r);
            }
        }

        return 0;
    }

    private static void Require(bool condition, string fileLabel, string message)
    {
        if (!condition)
        {
            throw new OptimizeCatalogException(fileLabel, message);
        }
    }

    private static void RequireNoControlChars(string? value, string fileLabel, string what)
    {
        if (value is null)
        {
            return;
        }

        foreach (var ch in value)
        {
            if (char.IsControl(ch))
            {
                throw new OptimizeCatalogException(fileLabel, what + " 含控制字符。");
            }
        }
    }

    [GeneratedRegex(@"^\d+\.\d+(\.\d+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionRegex();
}
