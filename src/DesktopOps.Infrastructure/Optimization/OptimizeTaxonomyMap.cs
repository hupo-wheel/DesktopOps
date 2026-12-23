using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DesktopOps.Infrastructure.Optimization;

/// <summary>阶段分类定义：阶段 id、显示名、说明与分类顺序。</summary>
public sealed class OptimizeTaxonomyPhase
{
    /// <summary>阶段标识（如 ui）。</summary>
    public string? Id { get; set; }

    /// <summary>阶段显示名（如 界面与体验）。</summary>
    public string? Name { get; set; }

    /// <summary>阶段说明。</summary>
    public string? Description { get; set; }

    /// <summary>分类名（按展示顺序）。</summary>
    public List<string> Categories { get; set; } = [];
}

/// <summary>目录分组的阶段/分类映射。</summary>
public sealed class OptimizeTaxonomyGroupRule
{
    /// <summary>清单 metadata.id。</summary>
    public string? Catalog { get; set; }

    /// <summary>清单元数据分组 id。</summary>
    public string? Group { get; set; }

    /// <summary>目标阶段 id。</summary>
    public string? Phase { get; set; }

    /// <summary>目标分类名。</summary>
    public string? Category { get; set; }
}

/// <summary>目录条目的阶段/分类覆盖（优先于分组映射）。</summary>
public sealed class OptimizeTaxonomyItemRule
{
    /// <summary>条目 id。</summary>
    public string? Id { get; set; }

    /// <summary>目标阶段 id。</summary>
    public string? Phase { get; set; }

    /// <summary>目标分类名。</summary>
    public string? Category { get; set; }
}

/// <summary>内置优化项（debloat 分组、Defender、OEM、免疫）的阶段/分类映射。</summary>
public sealed class OptimizeTaxonomyBuiltinRule
{
    /// <summary>内置键（debloat-optimize:&lt;分组名&gt; / defender:&lt;子分组&gt; / oem / immunity）。</summary>
    public string? Key { get; set; }

    /// <summary>目标阶段 id。</summary>
    public string? Phase { get; set; }

    /// <summary>目标分类名。</summary>
    public string? Category { get; set; }
}

/// <summary>阶段与语义分类映射（manifests/optimize/overrides/taxonomy.yaml）；严格校验，任何非法项都使加载失败。</summary>
public sealed partial class OptimizeTaxonomyMap
{
    /// <summary>清单类型标识。</summary>
    public const string ExpectedKind = "optimize.taxonomy";

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithDuplicateKeyChecking()
        .Build();

    private readonly Dictionary<string, OptimizeTaxonomyPhase> _phases = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Catalog, string Group), OptimizeTaxonomyGroupRule> _groups = [];
    private readonly Dictionary<string, OptimizeTaxonomyItemRule> _items = new(StringComparer.Ordinal);
    private readonly Dictionary<string, OptimizeTaxonomyBuiltinRule> _builtin = new(StringComparer.Ordinal);

    /// <summary>架构版本；必须为 1。</summary>
    public int SchemaVersion { get; set; }

    /// <summary>清单类型；必须为 optimize.taxonomy。</summary>
    public string? Kind { get; set; }

    /// <summary>阶段列表（按展示顺序）。</summary>
    public List<OptimizeTaxonomyPhase> Phases { get; set; } = [];

    /// <summary>分组映射。</summary>
    public List<OptimizeTaxonomyGroupRule> Groups { get; set; } = [];

    /// <summary>条目覆盖映射。</summary>
    public List<OptimizeTaxonomyItemRule> Items { get; set; } = [];

    /// <summary>内置项映射。</summary>
    public List<OptimizeTaxonomyBuiltinRule> Builtin { get; set; } = [];

    /// <summary>按 id 查找阶段。</summary>
    /// <param name="phaseId">阶段 id。</param>
    /// <returns>阶段定义；不存在时返回 null。</returns>
    public OptimizeTaxonomyPhase? FindPhase(string? phaseId)
        => phaseId is not null && _phases.TryGetValue(phaseId, out var phase) ? phase : null;

    /// <summary>解析目录分组的阶段/分类。</summary>
    /// <param name="catalogId">清单 metadata.id。</param>
    /// <param name="groupId">分组 id。</param>
    /// <returns>映射；未声明时返回 null。</returns>
    public OptimizeTaxonomyGroupRule? ResolveGroup(string? catalogId, string? groupId)
        => catalogId is not null
            && groupId is not null
            && _groups.TryGetValue((catalogId, groupId), out var rule)
                ? rule
                : null;

    /// <summary>解析目录条目的阶段/分类覆盖。</summary>
    /// <param name="itemId">条目 id。</param>
    /// <returns>覆盖；未声明时返回 null（回退到分组映射）。</returns>
    public OptimizeTaxonomyItemRule? ResolveItem(string? itemId)
        => itemId is not null && _items.TryGetValue(itemId, out var rule) ? rule : null;

    /// <summary>解析内置项的阶段/分类。</summary>
    /// <param name="key">内置键。</param>
    /// <returns>映射；未声明时返回 null。</returns>
    public OptimizeTaxonomyBuiltinRule? ResolveBuiltin(string key)
        => _builtin.TryGetValue(key, out var rule) ? rule : null;

    /// <summary>校验目录清单的每个分组均有映射，且条目覆盖/内置映射引用的条目均存在。</summary>
    /// <param name="catalogs">已加载的目录清单。</param>
    /// <param name="fileLabel">用于报错的文件名。</param>
    public void ValidateAgainst(IReadOnlyList<OptimizeCatalog> catalogs, string fileLabel = "taxonomy.yaml")
    {
        ArgumentNullException.ThrowIfNull(catalogs);
        var catalogGroups = new HashSet<(string Catalog, string Group)>();
        var itemIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var catalog in catalogs)
        {
            var catalogId = catalog.Metadata?.Id ?? string.Empty;
            foreach (var group in catalog.Groups)
            {
                catalogGroups.Add((catalogId, group.Id ?? string.Empty));
                foreach (var item in group.Items)
                {
                    itemIds.Add(item.Id ?? string.Empty);
                }
            }
        }

        foreach (var (catalog, group) in _groups.Keys)
        {
            if (!catalogGroups.Contains((catalog, group)))
            {
                throw new OptimizeCatalogException(
                    fileLabel,
                    $"分组映射引用了不存在的清单分组：{catalog}/{group}");
            }
        }

        foreach (var (catalogId, groupId) in catalogGroups)
        {
            if (!_groups.ContainsKey((catalogId, groupId)))
            {
                throw new OptimizeCatalogException(
                    fileLabel,
                    $"目录分组缺少阶段分类映射：{catalogId}/{groupId}");
            }
        }

        foreach (var id in _items.Keys)
        {
            if (!itemIds.Contains(id))
            {
                throw new OptimizeCatalogException(fileLabel, "条目映射引用了不存在的条目：" + id);
            }
        }
    }

    /// <summary>加载分类映射文件。</summary>
    /// <param name="path">taxonomy.yaml 的完整路径。</param>
    /// <returns>已校验映射。</returns>
    public static OptimizeTaxonomyMap Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new OptimizeCatalogException(path, "阶段分类映射文件不存在。");
        }

        return Parse(File.ReadAllText(path), Path.GetFileName(path));
    }

    /// <summary>加载应用目录下的默认映射（文件缺失视为错误）。</summary>
    /// <param name="baseDirectory">应用基础目录（AppContext.BaseDirectory）。</param>
    /// <returns>已校验映射。</returns>
    public static OptimizeTaxonomyMap LoadDefault(string baseDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        return Load(Path.Combine(baseDirectory, "manifests", "optimize", "overrides", "taxonomy.yaml"));
    }

    /// <summary>解析并严格校验分类映射文本。</summary>
    /// <param name="text">YAML 文本。</param>
    /// <param name="fileLabel">用于报错的文件名。</param>
    /// <returns>已校验映射。</returns>
    public static OptimizeTaxonomyMap Parse(string text, string fileLabel)
    {
        ArgumentNullException.ThrowIfNull(text);
        OptimizeTaxonomyMap? map;
        try
        {
            map = Deserializer.Deserialize<OptimizeTaxonomyMap>(text);
        }
        catch (YamlException exception)
        {
            throw new OptimizeCatalogException(fileLabel, "YAML 解析失败：" + exception.Message);
        }

        if (map is null)
        {
            throw new OptimizeCatalogException(fileLabel, "分类映射内容为空。");
        }

        Require(map.SchemaVersion == 1, fileLabel, "schemaVersion 必须为 1。");
        Require(
            string.Equals(map.Kind, ExpectedKind, StringComparison.Ordinal),
            fileLabel,
            "kind 必须为 " + ExpectedKind);
        Require(map.Phases.Count > 0, fileLabel, "phases 不能为空。");

        foreach (var phase in map.Phases)
        {
            Require(
                phase.Id is not null && PhaseIdRegex().IsMatch(phase.Id),
                fileLabel,
                "阶段 id 非法：" + phase.Id);
            Require(map._phases.TryAdd(phase.Id!, phase), fileLabel, "阶段 id 重复：" + phase.Id);
            Require(!string.IsNullOrWhiteSpace(phase.Name), fileLabel, "阶段 name 不能为空：" + phase.Id);
            RequireNoControlChars(phase.Name, fileLabel, phase.Id + " name");
            Require(!string.IsNullOrWhiteSpace(phase.Description), fileLabel, "阶段 description 不能为空：" + phase.Id);
            RequireNoControlChars(phase.Description, fileLabel, phase.Id + " description");
            Require(phase.Categories.Count > 0, fileLabel, "阶段 categories 不能为空：" + phase.Id);
            var categories = new HashSet<string>(StringComparer.Ordinal);
            foreach (var category in phase.Categories)
            {
                Require(!string.IsNullOrWhiteSpace(category), fileLabel, "分类名不能为空：" + phase.Id);
                RequireNoControlChars(category, fileLabel, phase.Id + " 分类名");
                Require(categories.Add(category), fileLabel, "分类名重复：" + phase.Id + "/" + category);
            }
        }

        foreach (var rule in map.Groups)
        {
            Require(!string.IsNullOrWhiteSpace(rule.Catalog), fileLabel, "分组映射缺少 catalog。");
            Require(!string.IsNullOrWhiteSpace(rule.Group), fileLabel, "分组映射缺少 group。");
            ValidateTarget(map, rule.Phase, rule.Category, fileLabel, "分组映射 " + rule.Catalog + "/" + rule.Group);
            Require(
                map._groups.TryAdd((rule.Catalog!, rule.Group!), rule),
                fileLabel,
                $"分组映射重复：{rule.Catalog}/{rule.Group}");
        }

        foreach (var rule in map.Items)
        {
            Require(
                rule.Id is not null && ItemIdRegex().IsMatch(rule.Id),
                fileLabel,
                "条目映射 id 非法：" + rule.Id);
            ValidateTarget(map, rule.Phase, rule.Category, fileLabel, "条目映射 " + rule.Id);
            Require(map._items.TryAdd(rule.Id!, rule), fileLabel, "条目映射重复：" + rule.Id);
        }

        foreach (var rule in map.Builtin)
        {
            Require(!string.IsNullOrWhiteSpace(rule.Key), fileLabel, "内置映射缺少 key。");
            RequireNoControlChars(rule.Key, fileLabel, "内置映射 key");
            ValidateTarget(map, rule.Phase, rule.Category, fileLabel, "内置映射 " + rule.Key);
            Require(map._builtin.TryAdd(rule.Key!, rule), fileLabel, "内置映射重复：" + rule.Key);
        }

        return map;
    }

    private static void ValidateTarget(
        OptimizeTaxonomyMap map,
        string? phaseId,
        string? category,
        string fileLabel,
        string what)
    {
        Require(!string.IsNullOrWhiteSpace(phaseId), fileLabel, what + " 缺少 phase。");
        Require(!string.IsNullOrWhiteSpace(category), fileLabel, what + " 缺少 category。");
        Require(map._phases.TryGetValue(phaseId!, out var phase), fileLabel, what + " 引用了未知阶段：" + phaseId);
        Require(
            phase!.Categories.Contains(category!, StringComparer.Ordinal),
            fileLabel,
            what + " 的分类不在阶段 " + phaseId + " 中：" + category);
    }

    private static void RequireNoControlChars(string? value, string fileLabel, string what)
    {
        if (value is null)
        {
            return;
        }

        foreach (var ch in value)
        {
            Require(!char.IsControl(ch), fileLabel, what + " 含控制字符。");
        }
    }

    private static void Require(bool condition, string fileLabel, string message)
    {
        if (!condition)
        {
            throw new OptimizeCatalogException(fileLabel, message);
        }
    }

    [GeneratedRegex("^[a-z][a-z0-9-]{0,31}$")]
    private static partial Regex PhaseIdRegex();

    [GeneratedRegex("^[a-z0-9][a-z0-9.-]{0,63}$")]
    private static partial Regex ItemIdRegex();
}
