using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DesktopOps.Infrastructure.Optimization;

/// <summary>
/// 条目显示覆盖：dismpp 清单由导入器生成、禁止手工编辑，
/// 需要动作式显示名与分节名时改在 manifests/optimize/overrides/item-overrides.yaml 声明。
/// 不改变条目 id；除显示文案外，可选 operations / note 由 LoadDirectory 统一覆盖并复验执行操作。
/// </summary>
public sealed class OptimizeItemOverrideMap
{
    /// <summary>清单类型标识。</summary>
    public const string ExpectedKind = "optimize.item-overrides";

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithDuplicateKeyChecking()
        .Build();

    /// <summary>架构版本；必须为 1。</summary>
    public int SchemaVersion { get; set; }

    /// <summary>清单类型；必须为 optimize.item-overrides。</summary>
    public string? Kind { get; set; }

    /// <summary>覆盖条目。</summary>
    public List<OptimizeItemOverrideEntry> Entries { get; set; } = [];

    /// <summary>加载覆盖文件。</summary>
    /// <param name="path">item-overrides.yaml 的完整路径。</param>
    /// <returns>已校验覆盖。</returns>
    public static OptimizeItemOverrideMap Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new OptimizeCatalogException(path, "条目显示覆盖文件不存在。");
        }

        return Parse(File.ReadAllText(path), Path.GetFileName(path));
    }

    /// <summary>加载应用目录下的默认覆盖；文件不存在时返回空覆盖。</summary>
    /// <param name="baseDirectory">应用基础目录（AppContext.BaseDirectory）。</param>
    /// <returns>已校验覆盖或空覆盖。</returns>
    public static OptimizeItemOverrideMap LoadDefault(string baseDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        var path = Path.Combine(baseDirectory, "manifests", "optimize", "overrides", "item-overrides.yaml");
        return File.Exists(path)
            ? Load(path)
            : new OptimizeItemOverrideMap { SchemaVersion = 1, Kind = ExpectedKind };
    }

    /// <summary>解析并严格校验覆盖文本；任何非法项都使加载失败。</summary>
    /// <param name="text">YAML 文本。</param>
    /// <param name="fileLabel">用于报错的文件名。</param>
    /// <returns>已校验覆盖。</returns>
    public static OptimizeItemOverrideMap Parse(string text, string fileLabel)
    {
        ArgumentNullException.ThrowIfNull(text);
        OptimizeItemOverrideMap? map;
        try
        {
            map = Deserializer.Deserialize<OptimizeItemOverrideMap>(text);
        }
        catch (YamlException exception)
        {
            throw new OptimizeCatalogException(fileLabel, "YAML 解析失败：" + exception.Message);
        }

        if (map is null)
        {
            throw new OptimizeCatalogException(fileLabel, "覆盖内容为空。");
        }

        if (map.SchemaVersion != 1)
        {
            throw new OptimizeCatalogException(fileLabel, "schemaVersion 必须为 1。");
        }

        if (!string.Equals(map.Kind, ExpectedKind, StringComparison.Ordinal))
        {
            throw new OptimizeCatalogException(fileLabel, "kind 必须为 " + ExpectedKind + "。");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in map.Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Id))
            {
                throw new OptimizeCatalogException(fileLabel, "覆盖条目缺少 id。");
            }

            if (!ids.Add(entry.Id!))
            {
                throw new OptimizeCatalogException(fileLabel, "覆盖条目 id 重复：" + entry.Id);
            }

            var hasName = !string.IsNullOrWhiteSpace(entry.DisplayName);
            var hasSection = !string.IsNullOrWhiteSpace(entry.Section);
            var hasImpact = !string.IsNullOrWhiteSpace(entry.Impact);
            var hasOperations = entry.Operations is not null;
            var hasNote = entry.Note is not null;
            if (hasOperations && entry.Operations!.Count == 0)
            {
                throw new OptimizeCatalogException(fileLabel, entry.Id + "：operations 不能为空列表。");
            }

            if (!hasName && !hasSection && !hasImpact && !hasOperations && !hasNote)
            {
                throw new OptimizeCatalogException(
                    fileLabel, entry.Id + "：displayName、section、impact、operations 与 note 至少提供一个。");
            }

            RequireNoControlChars(entry.DisplayName, fileLabel, entry.Id + " displayName");
            RequireNoControlChars(entry.Section, fileLabel, entry.Id + " section");
            RequireNoControlChars(entry.Impact, fileLabel, entry.Id + " impact");
            RequireNoControlChars(entry.Note, fileLabel, entry.Id + " note");
        }

        return map;
    }

    private static void RequireNoControlChars(string? value, string file, string what)
    {
        if (value is null)
        {
            return;
        }

        foreach (var ch in value)
        {
            if (char.IsControl(ch))
            {
                throw new OptimizeCatalogException(file, what + " 含控制字符。");
            }
        }
    }
}

/// <summary>单条显示覆盖：条目 id 必须存在于 manifests/optimize 的清单中。</summary>
public sealed class OptimizeItemOverrideEntry
{
    /// <summary>条目标识（如 g21-i01）。</summary>
    public string? Id { get; set; }

    /// <summary>动作式显示名（可选；为空表示沿用清单原名）。</summary>
    public string? DisplayName { get; set; }

    /// <summary>阶段 2 分节名（可选，不含来源前缀；为空表示沿用“来源 · 分组名”）。</summary>
    public string? Section { get; set; }

    /// <summary>新手模式一句话解析：做什么、影响什么功能（可选；为空表示新手模式不显示解析）。</summary>
    public string? Impact { get; set; }

    /// <summary>整体替换的执行操作（可选；非 null 时不能为空列表）。</summary>
    public List<OptimizeOperation>? Operations { get; set; }

    /// <summary>覆盖条目的备注（可选）。</summary>
    public string? Note { get; set; }
}
