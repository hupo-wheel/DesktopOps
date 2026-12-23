using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DesktopOps.Infrastructure.Optimization;

/// <summary>条目冲突/重叠登记：同目标但方向相反或数据不同的条目在界面上允许并存，但必须显式说明。</summary>
public sealed class OptimizeConflictEntry
{
    /// <summary>相关的两个条目 id。</summary>
    public List<string> Items { get; set; } = [];

    /// <summary>冲突类型：opposite（方向相反）/ value-conflict（同目标不同值）/ overlap（部分重叠）。</summary>
    public string? Kind { get; set; }

    /// <summary>说明。</summary>
    public string? Reason { get; set; }
}

/// <summary>冲突登记表（manifests/optimize/overrides/conflicts.yaml）；严格校验，任何非法项都使加载失败。</summary>
public sealed class OptimizeConflictMap
{
    /// <summary>清单类型标识。</summary>
    public const string ExpectedKind = "optimize.conflicts";

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithDuplicateKeyChecking()
        .Build();

    private readonly HashSet<(string Left, string Right)> _pairs = [];

    /// <summary>架构版本；必须为 1。</summary>
    public int SchemaVersion { get; set; }

    /// <summary>清单类型；必须为 optimize.conflicts。</summary>
    public string? Kind { get; set; }

    /// <summary>冲突组列表。</summary>
    public List<OptimizeConflictEntry> Entries { get; set; } = [];

    /// <summary>判断两个条目是否已登记冲突。</summary>
    /// <param name="left">条目 A。</param>
    /// <param name="right">条目 B。</param>
    /// <returns>已登记时返回 true。</returns>
    public bool Contains(string left, string right)
        => _pairs.Contains(string.CompareOrdinal(left, right) <= 0 ? (left, right) : (right, left));

    /// <summary>加载冲突表。</summary>
    /// <param name="path">conflicts.yaml 完整路径。</param>
    /// <returns>已校验冲突表。</returns>
    public static OptimizeConflictMap Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new OptimizeCatalogException(path, "冲突登记文件不存在。");
        }

        return Parse(File.ReadAllText(path), Path.GetFileName(path));
    }

    /// <summary>加载默认冲突表；不存在时返回空表。</summary>
    /// <param name="baseDirectory">应用基础目录。</param>
    /// <returns>冲突表。</returns>
    public static OptimizeConflictMap LoadDefault(string baseDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        var path = Path.Combine(baseDirectory, "manifests", "optimize", "overrides", "conflicts.yaml");
        return File.Exists(path)
            ? Load(path)
            : new OptimizeConflictMap { SchemaVersion = 1, Kind = ExpectedKind };
    }

    /// <summary>解析并校验冲突表文本。</summary>
    /// <param name="text">YAML 文本。</param>
    /// <param name="fileLabel">用于报错的文件名。</param>
    /// <returns>已校验冲突表。</returns>
    public static OptimizeConflictMap Parse(string text, string fileLabel)
    {
        ArgumentNullException.ThrowIfNull(text);
        OptimizeConflictMap? map;
        try
        {
            map = Deserializer.Deserialize<OptimizeConflictMap>(text);
        }
        catch (YamlException exception)
        {
            throw new OptimizeCatalogException(fileLabel, "YAML 解析失败：" + exception.Message);
        }

        if (map is null)
        {
            throw new OptimizeCatalogException(fileLabel, "冲突登记内容为空。");
        }

        Require(map.SchemaVersion == 1, fileLabel, "schemaVersion 必须为 1。");
        Require(
            string.Equals(map.Kind, ExpectedKind, StringComparison.Ordinal),
            fileLabel,
            "kind 必须为 " + ExpectedKind);
        foreach (var entry in map.Entries)
        {
            Require(entry.Items.Count == 2, fileLabel, "冲突条目必须恰好包含两个 id。");
            var left = entry.Items[0];
            var right = entry.Items[1];
            Require(!string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right), fileLabel, "冲突条目 id 不能为空。");
            Require(!string.Equals(left, right, StringComparison.Ordinal), fileLabel, "冲突条目不能引用自身：" + left);
            Require(
                entry.Kind is "opposite" or "value-conflict" or "overlap",
                fileLabel,
                left + "/" + right + "：kind 必须为 opposite、value-conflict 或 overlap。");
            Require(!string.IsNullOrWhiteSpace(entry.Reason), fileLabel, left + "/" + right + "：reason 不能为空。");
            var pair = string.CompareOrdinal(left, right) < 0 ? (left, right) : (right, left);
            Require(map._pairs.Add(pair), fileLabel, "冲突条目重复：" + left + "/" + right);
        }

        return map;
    }

    /// <summary>校验冲突引用的条目均存在。</summary>
    /// <param name="catalogs">已加载清单。</param>
    /// <param name="fileLabel">用于报错的文件名。</param>
    public void ValidateAgainst(IReadOnlyList<OptimizeCatalog> catalogs, string fileLabel = "conflicts.yaml")
    {
        ArgumentNullException.ThrowIfNull(catalogs);
        var known = catalogs.SelectMany(catalog => catalog.AllItems())
            .Select(item => item.Id)
            .Where(id => id is not null)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var entry in Entries)
        {
            foreach (var id in entry.Items)
            {
                if (!known.Contains(id))
                {
                    throw new OptimizeCatalogException(fileLabel, "冲突条目不存在：" + id);
                }
            }
        }
    }

    private static void Require(bool condition, string fileLabel, string message)
    {
        if (!condition)
        {
            throw new OptimizeCatalogException(fileLabel, message);
        }
    }
}
