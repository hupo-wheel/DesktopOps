using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DesktopOps.Infrastructure.Immunity;

/// <summary>流氓软件免疫清单加载或校验失败。</summary>
public sealed class ImmunityCatalogException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="manifestFile">出错的清单文件。</param>
    /// <param name="message">失败说明。</param>
    public ImmunityCatalogException(string manifestFile, string message)
        : base(string.IsNullOrEmpty(manifestFile) ? message : $"{manifestFile}: {message}")
        => ManifestFile = manifestFile;

    /// <summary>出错的清单文件。</summary>
    public string ManifestFile { get; }
}

/// <summary>流氓软件免疫清单（manifests/immunity/*.yaml）。</summary>
public sealed class ImmunityCatalog
{
    /// <summary>架构版本；必须为 1。</summary>
    public int SchemaVersion { get; set; }

    /// <summary>清单类型；必须为 immunity.catalog。</summary>
    public string? Kind { get; set; }

    /// <summary>元数据。</summary>
    public ImmunityCatalogMetadata? Metadata { get; set; }

    /// <summary>免疫条目。</summary>
    public List<ImmunityEntry> Entries { get; set; } = [];

    /// <summary>占位路径总数。</summary>
    public int PathCount => Entries.Sum(entry => entry.Paths.Count);
}

/// <summary>免疫清单元数据。</summary>
public sealed class ImmunityCatalogMetadata
{
    /// <summary>清单标识。</summary>
    public string? Id { get; set; }

    /// <summary>显示名称。</summary>
    public string? DisplayName { get; set; }

    /// <summary>说明。</summary>
    public string? Description { get; set; }

    /// <summary>参考来源与授权说明。</summary>
    public string? Attribution { get; set; }
}

/// <summary>单个免疫条目（一款软件的一组占位路径）。</summary>
public sealed class ImmunityEntry
{
    /// <summary>条目标识。</summary>
    public string? Id { get; set; }

    /// <summary>软件显示名称。</summary>
    public string? Name { get; set; }

    /// <summary>待占位路径（可含 %变量%，首登时展开）。</summary>
    public List<string> Paths { get; set; } = [];
}

/// <summary>加载并严格校验 manifests/immunity 下的免疫清单；任何非法项都使加载失败（fail-closed）。</summary>
public static partial class ImmunityCatalogLoader
{
    /// <summary>清单类型标识。</summary>
    public const string ExpectedKind = "immunity.catalog";

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithDuplicateKeyChecking()
        .Build();

    /// <summary>加载清单文件。</summary>
    /// <param name="path">清单 YAML 完整路径。</param>
    /// <returns>已校验清单。</returns>
    public static ImmunityCatalog Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new ImmunityCatalogException(path, "清单文件不存在。");
        }

        return Parse(File.ReadAllText(path), Path.GetFileName(path));
    }

    /// <summary>解析并校验清单文本。</summary>
    /// <param name="text">YAML 文本。</param>
    /// <param name="fileLabel">用于报错的文件名。</param>
    /// <returns>已校验清单。</returns>
    public static ImmunityCatalog Parse(string text, string fileLabel)
    {
        ArgumentNullException.ThrowIfNull(text);
        ImmunityCatalog? catalog;
        try
        {
            catalog = Deserializer.Deserialize<ImmunityCatalog>(text);
        }
        catch (YamlException exception)
        {
            throw new ImmunityCatalogException(
                fileLabel,
                $"YAML 解析失败（行 {exception.Start.Line}）：{exception.Message}");
        }

        if (catalog is null)
        {
            throw new ImmunityCatalogException(fileLabel, "清单内容为空。");
        }

        Require(catalog.SchemaVersion == 1, fileLabel, "schemaVersion 必须为 1。");
        Require(
            string.Equals(catalog.Kind, ExpectedKind, StringComparison.Ordinal),
            fileLabel,
            "kind 必须为 " + ExpectedKind);
        Require(catalog.Metadata is not null, fileLabel, "metadata 不能为空。");
        Require(IsId(catalog.Metadata!.Id), fileLabel, "metadata.id 非法。");
        Require(!string.IsNullOrWhiteSpace(catalog.Metadata.DisplayName), fileLabel, "metadata.displayName 不能为空。");
        Require(!string.IsNullOrWhiteSpace(catalog.Metadata.Description), fileLabel, "metadata.description 不能为空。");
        Require(!string.IsNullOrWhiteSpace(catalog.Metadata.Attribution), fileLabel, "metadata.attribution 不能为空。");
        Require(catalog.Entries.Count > 0, fileLabel, "entries 不能为空。");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in catalog.Entries)
        {
            Require(IsId(entry.Id), fileLabel, "条目 id 非法：" + entry.Id);
            Require(ids.Add(entry.Id!), fileLabel, "条目 id 重复：" + entry.Id);
            Require(!string.IsNullOrWhiteSpace(entry.Name), fileLabel, "条目 name 不能为空：" + entry.Id);
            Require(entry.Paths.Count > 0, fileLabel, "条目 paths 不能为空：" + entry.Id);
            foreach (var path in entry.Paths)
            {
                Require(!string.IsNullOrWhiteSpace(path), fileLabel, "条目 path 不能为空白：" + entry.Id);
                Require(path.Length <= 240, fileLabel, "条目 path 过长：" + entry.Id);
                RequireNoControlChars(path, fileLabel, entry.Id!);
                Require(
                    path.StartsWith('%')
                    || (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && (path[2] == '\\' || path[2] == '/')),
                    fileLabel,
                    "条目 path 必须以 %变量% 或盘符开头：" + entry.Id);
                Require(!path.Contains("..", StringComparison.Ordinal), fileLabel, "条目 path 不允许包含 ..：" + entry.Id);
                foreach (var bad in "*?|\"<>")
                {
                    Require(!path.Contains(bad, StringComparison.Ordinal), fileLabel, "条目 path 含非法字符：" + entry.Id);
                }

                Require(paths.Add(path), fileLabel, "条目 path 重复：" + path);
            }
        }

        return catalog;
    }

    private static void RequireNoControlChars(string value, string file, string entryId)
    {
        foreach (var ch in value)
        {
            Require(!char.IsControl(ch), file, "条目 path 含控制字符：" + entryId);
        }
    }

    private static void Require(bool condition, string file, string message)
    {
        if (!condition)
        {
            throw new ImmunityCatalogException(file, message);
        }
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,63}$")]
    private static partial Regex IdRegex();

    private static bool IsId(string? value) => value is not null && IdRegex().IsMatch(value);
}
