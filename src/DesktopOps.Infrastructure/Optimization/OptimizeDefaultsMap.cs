using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DesktopOps.Infrastructure.Optimization;

/// <summary>
/// 系统优化默认勾选（manifests/optimize/overrides/defaults.yaml）；
/// 首次进入优化步骤与“恢复默认”时使用，严格校验非法 id。
/// </summary>
public sealed class OptimizeDefaultsMap
{
    /// <summary>清单类型标识。</summary>
    public const string ExpectedKind = "optimize.defaults";

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithDuplicateKeyChecking()
        .Build();

    /// <summary>架构版本；必须为 1。</summary>
    public int SchemaVersion { get; set; }

    /// <summary>清单类型；必须为 optimize.defaults。</summary>
    public string? Kind { get; set; }

    /// <summary>默认勾选的复选条目 id。</summary>
    public List<string> EnabledItems { get; set; } = [];

    /// <summary>默认选中的组合选项（条目 id → 选项 id）。</summary>
    public Dictionary<string, string> ComboOptions { get; set; } = [];

    /// <summary>默认不勾选的内置优化分组名。</summary>
    public List<string> DisabledDebloatGroups { get; set; } = [];

    /// <summary>加载默认勾选文件。</summary>
    /// <param name="path">defaults.yaml 的完整路径。</param>
    /// <returns>已校验的默认勾选。</returns>
    public static OptimizeDefaultsMap Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new OptimizeCatalogException(path, "默认勾选文件不存在。");
        }

        return Parse(File.ReadAllText(path), Path.GetFileName(path));
    }

    /// <summary>加载应用目录下的默认勾选；文件不存在时返回空配置。</summary>
    /// <param name="baseDirectory">应用基础目录（AppContext.BaseDirectory）。</param>
    /// <returns>已校验的默认勾选或空配置。</returns>
    public static OptimizeDefaultsMap LoadDefault(string baseDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        var path = Path.Combine(baseDirectory, "manifests", "optimize", "overrides", "defaults.yaml");
        return File.Exists(path)
            ? Load(path)
            : new OptimizeDefaultsMap { SchemaVersion = 1, Kind = ExpectedKind };
    }

    /// <summary>解析并校验默认勾选文本。</summary>
    /// <param name="text">YAML 文本。</param>
    /// <param name="fileLabel">用于报错的文件名。</param>
    /// <returns>已校验的默认勾选。</returns>
    public static OptimizeDefaultsMap Parse(string text, string fileLabel)
    {
        ArgumentNullException.ThrowIfNull(text);
        OptimizeDefaultsMap? map;
        try
        {
            map = Deserializer.Deserialize<OptimizeDefaultsMap>(text);
        }
        catch (YamlException exception)
        {
            throw new OptimizeCatalogException(fileLabel, "YAML 解析失败：" + exception.Message);
        }

        if (map is null)
        {
            throw new OptimizeCatalogException(fileLabel, "默认勾选内容为空。");
        }

        if (map.SchemaVersion != 1)
        {
            throw new OptimizeCatalogException(fileLabel, "schemaVersion 必须为 1。");
        }

        if (!string.Equals(map.Kind, ExpectedKind, StringComparison.Ordinal))
        {
            throw new OptimizeCatalogException(fileLabel, "kind 必须为 " + ExpectedKind + "。");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in map.EnabledItems)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new OptimizeCatalogException(fileLabel, "enabledItems 含空条目。");
            }

            if (!seen.Add(id))
            {
                throw new OptimizeCatalogException(fileLabel, "enabledItems 条目重复：" + id);
            }
        }

        foreach (var (itemId, optionId) in map.ComboOptions)
        {
            if (string.IsNullOrWhiteSpace(itemId) || string.IsNullOrWhiteSpace(optionId))
            {
                throw new OptimizeCatalogException(fileLabel, "comboOptions 的条目与选项 id 均不能为空。");
            }
        }

        foreach (var group in map.DisabledDebloatGroups)
        {
            if (string.IsNullOrWhiteSpace(group))
            {
                throw new OptimizeCatalogException(fileLabel, "disabledDebloatGroups 含空分组名。");
            }
        }

        return map;
    }

    /// <summary>校验默认勾选中的 id 均存在于清单中。</summary>
    /// <param name="catalogs">已加载的优化清单。</param>
    /// <param name="fileLabel">用于报错的文件名。</param>
    public void ValidateAgainst(IReadOnlyList<OptimizeCatalog> catalogs, string fileLabel = "defaults.yaml")
    {
        ArgumentNullException.ThrowIfNull(catalogs);
        var items = catalogs.SelectMany(catalog => catalog.AllItems())
            .Where(item => item.Id is not null)
            .ToDictionary(item => item.Id!, StringComparer.Ordinal);
        foreach (var id in EnabledItems)
        {
            if (!items.ContainsKey(id))
            {
                throw new OptimizeCatalogException(fileLabel, "enabledItems 条目不存在：" + id);
            }
        }

        foreach (var (itemId, optionId) in ComboOptions)
        {
            if (!items.TryGetValue(itemId, out var item) || item.Kind != "combo")
            {
                throw new OptimizeCatalogException(fileLabel, "comboOptions 条目不存在或不是组合项：" + itemId);
            }

            if (item.Options.All(option => !string.Equals(option.Id, optionId, StringComparison.Ordinal)))
            {
                throw new OptimizeCatalogException(fileLabel, itemId + " 的选项不存在：" + optionId);
            }
        }
    }
}
