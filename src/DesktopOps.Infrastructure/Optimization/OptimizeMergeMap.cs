using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DesktopOps.Infrastructure.Optimization;

/// <summary>合并组：保留项与被合并项（被合并项隐藏、不执行）。</summary>
public sealed class OptimizeMergeEntry
{
    /// <summary>保留的条目 id。</summary>
    public string? Keep { get; set; }

    /// <summary>被合并（隐藏）的条目 id 列表。</summary>
    public List<string> Merged { get; set; } = [];
}

/// <summary>雷同条目合并表（manifests/optimize/overrides/merges.yaml）；严格校验，任何非法项都使加载失败。</summary>
public sealed class OptimizeMergeMap
{
    /// <summary>清单类型标识。</summary>
    public const string ExpectedKind = "optimize.merges";

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithDuplicateKeyChecking()
        .Build();

    private readonly Dictionary<string, string> _mergedToKeep = new(StringComparer.Ordinal);

    /// <summary>架构版本；必须为 1。</summary>
    public int SchemaVersion { get; set; }

    /// <summary>清单类型；必须为 optimize.merges。</summary>
    public string? Kind { get; set; }

    /// <summary>合并组列表。</summary>
    public List<OptimizeMergeEntry> Entries { get; set; } = [];

    /// <summary>被合并项 id → 保留项 id（只读视图）。</summary>
    [YamlIgnore]
    public IReadOnlyDictionary<string, string> MergedToKeep => _mergedToKeep;

    /// <summary>判断条目是否已被合并隐藏。</summary>
    /// <param name="id">条目 id。</param>
    /// <returns>被合并时返回 true。</returns>
    public bool IsMerged(string? id) => id is not null && _mergedToKeep.ContainsKey(id);

    /// <summary>查找被合并项对应的保留项。</summary>
    /// <param name="id">条目 id。</param>
    /// <returns>保留项 id；未被合并时返回 null。</returns>
    public string? FindKeep(string? id)
        => id is not null && _mergedToKeep.TryGetValue(id, out var keep) ? keep : null;

    /// <summary>把选择中的被合并项映射保留项（去重并保持顺序）；不修改传入对象。</summary>
    /// <param name="selection">用户选择。</param>
    /// <returns>归一后的新选择；没有任何改动时返回原对象。</returns>
    public OptimizeCatalogSelection Normalize(OptimizeCatalogSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (_mergedToKeep.Count == 0)
        {
            return selection;
        }

        var changed = false;
        var enabled = new List<string>(selection.EnabledItems.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in selection.EnabledItems)
        {
            var mapped = FindKeep(id) ?? id;
            if (!string.Equals(mapped, id, StringComparison.Ordinal))
            {
                changed = true;
            }

            if (seen.Add(mapped))
            {
                enabled.Add(mapped);
            }
            else
            {
                changed = true;
            }
        }

        foreach (var id in selection.ComboOptions.Keys)
        {
            if (_mergedToKeep.ContainsKey(id))
            {
                throw new InvalidOperationException("组合条目不允许参与合并：" + id);
            }
        }

        if (!changed)
        {
            return selection;
        }

        var normalized = new OptimizeCatalogSelection
        {
            EnabledItems = enabled
        };
        foreach (var (key, value) in selection.ComboOptions)
        {
            normalized.ComboOptions[key] = value;
        }

        return normalized;
    }

    /// <summary>校验 keep/merged 条目均存在于目录清单且为 checkbox 条目。</summary>
    /// <param name="catalogs">已加载的目录清单。</param>
    /// <param name="fileLabel">用于报错的文件名。</param>
    public void ValidateAgainst(IReadOnlyList<OptimizeCatalog> catalogs, string fileLabel = "merges.yaml")
    {
        ArgumentNullException.ThrowIfNull(catalogs);
        var kinds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var catalog in catalogs)
        {
            foreach (var item in catalog.AllItems())
            {
                kinds[item.Id!] = item.Kind ?? string.Empty;
            }
        }

        foreach (var entry in Entries)
        {
            RequireKnownCheckbox(kinds, entry.Keep!, fileLabel, "keep");
            foreach (var merged in entry.Merged)
            {
                RequireKnownCheckbox(kinds, merged, fileLabel, "merged(" + entry.Keep + ")");
            }
        }
    }

    private static void RequireKnownCheckbox(
        Dictionary<string, string> kinds,
        string id,
        string fileLabel,
        string role)
    {
        if (!kinds.TryGetValue(id, out var kind))
        {
            throw new OptimizeCatalogException(fileLabel, role + " 引用了不存在的条目：" + id);
        }

        if (!string.Equals(kind, "checkbox", StringComparison.Ordinal))
        {
            throw new OptimizeCatalogException(fileLabel, role + " 只允许 checkbox 条目：" + id);
        }
    }

    /// <summary>加载合并表文件。</summary>
    /// <param name="path">merges.yaml 的完整路径。</param>
    /// <returns>已校验合并表。</returns>
    public static OptimizeMergeMap Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new OptimizeCatalogException(path, "条目合并表文件不存在。");
        }

        return Parse(File.ReadAllText(path), Path.GetFileName(path));
    }

    /// <summary>加载应用目录下的默认合并表；文件不存在时返回空合并表。</summary>
    /// <param name="baseDirectory">应用基础目录（AppContext.BaseDirectory）。</param>
    /// <returns>已校验合并表或空合并表。</returns>
    public static OptimizeMergeMap LoadDefault(string baseDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        var path = Path.Combine(baseDirectory, "manifests", "optimize", "overrides", "merges.yaml");
        return File.Exists(path)
            ? Load(path)
            : new OptimizeMergeMap { SchemaVersion = 1, Kind = ExpectedKind };
    }

    /// <summary>解析并严格校验合并表文本。</summary>
    /// <param name="text">YAML 文本。</param>
    /// <param name="fileLabel">用于报错的文件名。</param>
    /// <returns>已校验合并表。</returns>
    public static OptimizeMergeMap Parse(string text, string fileLabel)
    {
        ArgumentNullException.ThrowIfNull(text);
        OptimizeMergeMap? map;
        try
        {
            map = Deserializer.Deserialize<OptimizeMergeMap>(text);
        }
        catch (YamlException exception)
        {
            throw new OptimizeCatalogException(fileLabel, "YAML 解析失败：" + exception.Message);
        }

        if (map is null)
        {
            throw new OptimizeCatalogException(fileLabel, "合并表内容为空。");
        }

        Require(map.SchemaVersion == 1, fileLabel, "schemaVersion 必须为 1。");
        Require(
            string.Equals(map.Kind, ExpectedKind, StringComparison.Ordinal),
            fileLabel,
            "kind 必须为 " + ExpectedKind);

        var allIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in map.Entries)
        {
            Require(!string.IsNullOrWhiteSpace(entry.Keep), fileLabel, "合并组缺少 keep。");
            Require(allIds.Add(entry.Keep!), fileLabel, "合并条目 id 重复：" + entry.Keep);
            Require(entry.Merged.Count > 0, fileLabel, entry.Keep + "：merged 不能为空。");
            foreach (var merged in entry.Merged)
            {
                Require(!string.IsNullOrWhiteSpace(merged), fileLabel, entry.Keep + "：merged 含空 id。");
                Require(
                    !string.Equals(merged, entry.Keep, StringComparison.Ordinal),
                    fileLabel,
                    entry.Keep + "：keep 不能同时出现在 merged 中。");
                Require(allIds.Add(merged), fileLabel, "合并条目 id 重复：" + merged);
                map._mergedToKeep.Add(merged, entry.Keep!);
            }
        }

        return map;
    }

    private static void Require(bool condition, string fileLabel, string message)
    {
        if (!condition)
        {
            throw new OptimizeCatalogException(fileLabel, message);
        }
    }
}
