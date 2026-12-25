using System.Globalization;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DesktopOps.Infrastructure.Tools;

/// <summary>加载并严格校验 manifests/tools/*.yaml；非法清单使整份加载失败（fail-closed）。</summary>
public static partial class ToolCatalogLoader
{
    /// <summary>清单类型标识。</summary>
    public const string ExpectedKind = "tool.catalog";

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithDuplicateKeyChecking()
        .Build();

    private static readonly HashSet<string> RiskLevels = new(StringComparer.Ordinal) { "low", "medium", "high" };

    /// <summary>加载清单文件。</summary>
    /// <param name="path">清单 YAML 的完整路径。</param>
    /// <returns>已校验清单。</returns>
    public static ToolCatalog Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new ToolCatalogException(path, "清单文件不存在。");
        }

        return Parse(File.ReadAllText(path), Path.GetFileName(path));
    }

    /// <summary>加载目录下全部 *.yaml 清单（按文件名排序），并校验工具标识跨清单唯一。</summary>
    /// <param name="directory">manifests/tools 目录。</param>
    /// <returns>已校验清单列表（至少一个文件；工具列表允许为空）。</returns>
    public static IReadOnlyList<ToolCatalog> LoadDirectory(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!Directory.Exists(directory))
        {
            throw new ToolCatalogException(directory, "小工具清单目录不存在。");
        }

        var files = Directory.GetFiles(directory, "*.yaml", SearchOption.TopDirectoryOnly);
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        if (files.Length == 0)
        {
            throw new ToolCatalogException(directory, "小工具清单目录中没有 *.yaml 文件。");
        }

        var catalogs = new List<ToolCatalog>(files.Length);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var catalog = Load(file);
            var label = Path.GetFileName(file);
            foreach (var item in catalog.Tools)
            {
                if (!ids.Add(item.Id!))
                {
                    throw new ToolCatalogException(label, "小工具 id 与其他清单重复：" + item.Id);
                }
            }

            catalogs.Add(catalog);
        }

        return catalogs;
    }

    /// <summary>解析并校验清单文本。</summary>
    /// <param name="text">YAML 文本。</param>
    /// <param name="fileLabel">用于报错的文件名。</param>
    /// <returns>已校验清单。</returns>
    public static ToolCatalog Parse(string text, string fileLabel)
    {
        ArgumentNullException.ThrowIfNull(text);
        ToolCatalog? catalog;
        try
        {
            catalog = Deserializer.Deserialize<ToolCatalog>(text);
        }
        catch (YamlException exception)
        {
            throw new ToolCatalogException(
                fileLabel,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"YAML 解析失败（行 {exception.Start.Line}）：{exception.Message}"));
        }

        if (catalog is null)
        {
            throw new ToolCatalogException(fileLabel, "清单内容为空。");
        }

        Require(catalog.SchemaVersion == 1, fileLabel, "schemaVersion 必须为 1。");
        Require(string.Equals(catalog.Kind, ExpectedKind, StringComparison.Ordinal), fileLabel, "kind 必须为 " + ExpectedKind);
        ValidateMetadata(catalog.Metadata, fileLabel);
        ValidateRoutePolicy(catalog.RoutePolicy, fileLabel);
        ValidateTools(catalog, fileLabel);
        return catalog;
    }

    private static void ValidateRoutePolicy(Software.RoutePolicySection? policy, string file)
    {
        if (policy is null)
        {
            return;
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mirror in policy.GithubMirrors ?? [])
        {
            Require(IsId(mirror.Id), file, "routePolicy.githubMirrors.id 非法：" + mirror.Id);
            Require(ids.Add(mirror.Id!), file, "routePolicy.githubMirrors.id 重复：" + mirror.Id);
            Require(mirror.Prefix is not null, file, "routePolicy.githubMirrors.prefix 不能为空：" + mirror.Id);
            Require(
                string.IsNullOrEmpty(mirror.Prefix) || (Uri.TryCreate(mirror.Prefix, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps),
                file,
                "routePolicy.githubMirrors.prefix 必须为空或 HTTPS 绝对地址：" + mirror.Id);
        }
    }

    private static void ValidateMetadata(ToolCatalogMetadata? metadata, string file)
    {
        Require(metadata is not null, file, "metadata 不能为空。");
        Require(IsId(metadata!.Id), file, "metadata.id 非法。");
        Require(!string.IsNullOrWhiteSpace(metadata.DisplayName), file, "metadata.displayName 不能为空。");
        Require(!string.IsNullOrWhiteSpace(metadata.Description), file, "metadata.description 不能为空。");
    }

    private static void ValidateTools(ToolCatalog catalog, string file)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in catalog.Tools)
        {
            Require(IsId(item.Id), file, "存在非法小工具 id。");
            var label = $"小工具 {item.Id}";
            Require(ids.Add(item.Id!), file, "小工具 id 重复：" + item.Id);
            Require(!string.IsNullOrWhiteSpace(item.Name), file, label + " 缺少 name。");
            Require(!string.IsNullOrWhiteSpace(item.Description), file, label + " 缺少 description。");
            Require(item.Kind is not null && IsId(item.Kind), file, label + " 的 kind 非法（需为小写字母/数字/连字符）。");
            Require(!string.IsNullOrWhiteSpace(item.Recovery), file, label + " 缺少 recovery（恢复说明）。");
            Require(item.RiskLevel is not null && RiskLevels.Contains(item.RiskLevel), file, label + " 的 riskLevel 必须为 low / medium / high。");
            Require(item.SupportsDryRun, file, label + " 必须支持 dry-run（supportsDryRun 必须为 true）。");
            Require(item.TimeoutMinutes is > 0 and <= 240, file, label + " 的 timeoutMinutes 必须在 1..240 之间。");
            var args = item.Args ?? [];
            Require(args.Count <= 16, file, label + " 的参数过多。");
            foreach (var argument in args)
            {
                Require(
                    !string.IsNullOrEmpty(argument) && argument.Length <= 512
                    && argument.IndexOfAny(['\r', '\n', '\0']) < 0,
                    file,
                    label + " 的命令参数非法。");
            }

            if (string.Equals(item.Kind, "python", StringComparison.Ordinal))
            {
                Require(IsSafeScriptPath(item.Script), file, label + " 为 python 类型，script 必须是 scripts 目录下的相对 .py 路径。");
            }

            if (item.Homepage is not null)
            {
                Require(IsHttpsUrl(item.Homepage), file, label + " 的 homepage 必须是 HTTPS 绝对地址。");
            }

            if (string.Equals(item.Kind, "link", StringComparison.Ordinal))
            {
                Require(IsHttpsUrl(item.Url), file, label + " 为 link 类型，url 必须是 HTTPS 绝对地址。");
            }

            if (string.Equals(item.Kind, "download-install", StringComparison.Ordinal))
            {
                Require(IsHttpsUrl(item.DownloadUrl), file, label + " 的 downloadUrl 必须是 HTTPS 绝对地址。");
                Require(IsSha256(item.Sha256), file, label + " 的 sha256 必须是 64 位十六进制。");
                Require(IsSafeFileName(item.FileName), file, label + " 的 fileName 必须是安全的文件名（.exe/.msi）。");
                Require(!string.IsNullOrWhiteSpace(item.Detect) && IsId(item.Detect), file, label + " 缺少合法的 detect 探测标识。");
            }

            if (item.Detect is not null)
            {
                Require(IsId(item.Detect), file, label + " 的 detect 非法（需为小写字母/数字/连字符）。");
            }

            if (item.ActionLabel is not null)
            {
                Require(
                    !string.IsNullOrWhiteSpace(item.ActionLabel) && item.ActionLabel.Length <= 16,
                    file,
                    label + " 的 actionLabel 不能为空且不超过 16 个字符。");
            }

            foreach (var conflict in item.ConflictsWith ?? [])
            {
                Require(IsId(conflict), file, label + " 的 conflictsWith 含非法 id：" + conflict);
            }

            if (string.Equals(item.RiskLevel, "high", StringComparison.Ordinal))
            {
                Require(item.RequiresConfirmation, file, label + " 为高风险，requiresConfirmation 必须为 true。");
            }
        }
    }

    private static bool IsHttpsUrl(string? value)
        => !string.IsNullOrWhiteSpace(value)
            && value.Length <= 512
            && Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps;

    private static bool IsSha256(string? value)
        => value is { Length: 64 } && Sha256Regex().IsMatch(value);

    private static bool IsSafeFileName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128)
        {
            return false;
        }

        if (Path.IsPathRooted(value)
            || value != Path.GetFileName(value)
            || value.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|', '\0']) >= 0
            || value is "." or "..")
        {
            return false;
        }

        return value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            || value.EndsWith(".msi", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSafeScriptPath(string? script)
    {
        if (string.IsNullOrWhiteSpace(script) || script.Length > 256)
        {
            return false;
        }

        if (Path.IsPathRooted(script)
            || script.IndexOfAny([':', '*', '?', '"', '<', '>', '|', '\0']) >= 0
            || !script.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var segments = script.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        return segments.Length > 0 && segments.All(segment => segment is not "." and not "..");
    }

    private static bool IsId(string? id) => id is not null && IdRegex().IsMatch(id);

    private static void Require(bool condition, string file, string message)
    {
        if (!condition)
        {
            throw new ToolCatalogException(file, message);
        }
    }

    [GeneratedRegex(@"^[a-z0-9]+(?:-[a-z0-9]+)*$")]
    private static partial Regex IdRegex();

    [GeneratedRegex(@"^[0-9a-fA-F]{64}$")]
    private static partial Regex Sha256Regex();
}
