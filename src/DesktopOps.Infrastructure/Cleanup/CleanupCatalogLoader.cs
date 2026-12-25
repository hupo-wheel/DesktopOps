using System.Globalization;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DesktopOps.Infrastructure.Cleanup;

/// <summary>加载并严格校验 manifests/cleanup/*.yaml；任何非法项都使加载失败（fail-closed）。</summary>
public static partial class CleanupCatalogLoader
{
    /// <summary>清单类型标识。</summary>
    public const string ExpectedKind = "cleanup.catalog";

    /// <summary>允许的命令可执行文件（固定解析到 System32）。</summary>
    public static readonly IReadOnlySet<string> CommandAllowlist = new HashSet<string>(StringComparer.Ordinal)
    {
        "dism", "wevtutil", "vssadmin"
    };

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithDuplicateKeyChecking()
        .Build();

    private static readonly HashSet<string> RiskLevels = new(StringComparer.Ordinal) { "low", "medium", "high" };

    private static readonly HashSet<string> OperationKinds = new(StringComparer.Ordinal)
    {
        "folderContents", "file", "recycleBin", "command", "shellNewOrphans", "restorePointsKeepLatest",
        "thisPcNamespaceLinks", "pythonScript"
    };

    private static readonly HashSet<string> Hives = new(StringComparer.Ordinal) { "HKLM", "HKCU" };

    private static readonly HashSet<string> OsOps = new(StringComparer.Ordinal) { "", "=", "<", "<=", ">", ">=", "<>" };

    private const int MaxConditionDepth = 8;

    private const int MaxPathLength = 512;

    private const int MaxCommandArgs = 16;

    /// <summary>加载清单文件。</summary>
    /// <param name="path">清单 YAML 的完整路径。</param>
    /// <returns>已校验清单。</returns>
    public static CleanupCatalog Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new CleanupCatalogException(path, "清单文件不存在。");
        }

        return Parse(File.ReadAllText(path), Path.GetFileName(path));
    }

    /// <summary>加载目录下全部 *.yaml 清单（按文件名排序），并校验分组/清理项标识跨清单唯一。</summary>
    /// <param name="directory">manifests/cleanup 目录。</param>
    /// <returns>已校验清单列表（至少一个）。</returns>
    public static IReadOnlyList<CleanupCatalog> LoadDirectory(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!Directory.Exists(directory))
        {
            throw new CleanupCatalogException(directory, "清理清单目录不存在。");
        }

        var files = Directory.GetFiles(directory, "*.yaml", SearchOption.TopDirectoryOnly);
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        if (files.Length == 0)
        {
            throw new CleanupCatalogException(directory, "清理清单目录中没有 *.yaml 文件。");
        }

        var catalogs = new List<CleanupCatalog>(files.Length);
        var groupIds = new HashSet<string>(StringComparer.Ordinal);
        var itemIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var catalog = Load(file);
            var label = Path.GetFileName(file);
            foreach (var group in catalog.Groups)
            {
                if (!groupIds.Add(group.Id!))
                {
                    throw new CleanupCatalogException(label, "分组 id 与其他清单重复：" + group.Id);
                }

                foreach (var item in group.Items)
                {
                    if (!itemIds.Add(item.Id!))
                    {
                        throw new CleanupCatalogException(label, "清理项 id 与其他清单重复：" + item.Id);
                    }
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
    public static CleanupCatalog Parse(string text, string fileLabel)
    {
        ArgumentNullException.ThrowIfNull(text);
        CleanupCatalog? catalog;
        try
        {
            catalog = Deserializer.Deserialize<CleanupCatalog>(text);
        }
        catch (YamlException exception)
        {
            throw new CleanupCatalogException(
                fileLabel,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"YAML 解析失败（行 {exception.Start.Line}）：{exception.Message}"));
        }

        if (catalog is null)
        {
            throw new CleanupCatalogException(fileLabel, "清单内容为空。");
        }

        Require(catalog.SchemaVersion == 1, fileLabel, "schemaVersion 必须为 1。");
        Require(string.Equals(catalog.Kind, ExpectedKind, StringComparison.Ordinal), fileLabel, "kind 必须为 " + ExpectedKind);
        ValidateMetadata(catalog.Metadata, fileLabel);
        ValidateGroups(catalog, fileLabel);
        return catalog;
    }

    private static void ValidateMetadata(CleanupCatalogMetadata? metadata, string file)
    {
        Require(metadata is not null, file, "metadata 不能为空。");
        Require(IsId(metadata!.Id), file, "metadata.id 非法。");
        Require(!string.IsNullOrWhiteSpace(metadata.DisplayName), file, "metadata.displayName 不能为空。");
        Require(!string.IsNullOrWhiteSpace(metadata.Description), file, "metadata.description 不能为空。");
        Require(!string.IsNullOrWhiteSpace(metadata.Attribution), file, "metadata.attribution 不能为空。");
    }

    private static void ValidateGroups(CleanupCatalog catalog, string file)
    {
        Require(catalog.Groups.Count > 0, file, "groups 不能为空。");
        var groupIds = new HashSet<string>(StringComparer.Ordinal);
        var itemIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in catalog.Groups)
        {
            Require(IsId(group.Id), file, "分组 id 非法。");
            Require(groupIds.Add(group.Id!), file, "分组 id 重复：" + group.Id);
            Require(!string.IsNullOrWhiteSpace(group.Name), file, $"分组 {group.Id} 缺少 name。");
            Require(group.Items.Count > 0, file, $"分组 {group.Id} 没有清理项。");
            foreach (var item in group.Items)
            {
                ValidateItem(item, group.Id!, file);
                Require(itemIds.Add(item.Id!), file, "清理项 id 重复：" + item.Id);
            }
        }
    }

    private static void ValidateItem(CleanupItem item, string groupId, string file)
    {
        Require(IsId(item.Id), file, $"分组 {groupId} 中存在非法清理项 id。");
        var label = $"清理项 {item.Id}";
        Require(!string.IsNullOrWhiteSpace(item.Name), file, label + " 缺少 name。");
        Require(!string.IsNullOrWhiteSpace(item.Description), file, label + " 缺少 description。");
        Require(!string.IsNullOrWhiteSpace(item.Recovery), file, label + " 缺少 recovery（恢复说明）。");
        Require(item.RiskLevel is not null && RiskLevels.Contains(item.RiskLevel), file, label + " 的 riskLevel 必须为 low / medium / high。");
        if (string.Equals(item.RiskLevel, "high", StringComparison.Ordinal))
        {
            Require(item.RequiresConfirmation, file, label + " 为高风险，requiresConfirmation 必须为 true。");
            Require(!item.DefaultSelected, file, label + " 为高风险，defaultSelected 必须为 false。");
        }

        if (item.Condition is not null)
        {
            ValidateCondition(item.Condition, label, file, 0);
        }

        Require(item.Operations.Count > 0, file, label + " 至少需要一条 operation。");
        foreach (var operation in item.Operations)
        {
            ValidateOperation(operation, label, file);
        }
    }

    private static void ValidateCondition(CleanupCondition condition, string label, string file, int depth)
    {
        Require(depth <= MaxConditionDepth, file, label + " 的 condition 嵌套过深。");
        switch (condition.Kind)
        {
            case "os":
                Require(condition.Op is null || OsOps.Contains(condition.Op), file, label + " 的 condition.op 非法。");
                Require(IsVersion(condition.Version), file, label + " 的 condition.version 非法。");
                break;
            case "file":
                Require(!string.IsNullOrWhiteSpace(condition.Path), file, label + " 的 file 条件缺少 path。");
                break;
            case "and":
            case "or":
            case "not":
                Require(condition.Children.Count > 0, file, label + " 的组合条件缺少 children。");
                foreach (var child in condition.Children)
                {
                    ValidateCondition(child, label, file, depth + 1);
                }

                break;
            default:
                throw new CleanupCatalogException(file, label + " 的 condition.kind 非法：" + condition.Kind);
        }
    }

    private static void ValidateOperation(CleanupOperation operation, string label, string file)
    {
        Require(operation.Kind is not null && OperationKinds.Contains(operation.Kind), file, label + " 存在未知 operation.kind：" + operation.Kind);
        switch (operation.Kind)
        {
            case "folderContents":
                ValidateManifestPath(operation.Path, label, file, allowWildcard: false);
                ValidatePatterns(operation.Include, label + " include", file);
                ValidatePatterns(operation.Exclude, label + " exclude", file);
                Require(operation.MinAgeHours >= 0, file, label + " 的 minAgeHours 不能为负。");
                break;
            case "file":
                ValidateManifestPath(operation.Path, label, file, allowWildcard: true);
                ValidatePatterns(operation.Include, label + " include", file);
                ValidatePatterns(operation.Exclude, label + " exclude", file);
                break;
            case "recycleBin":
            case "restorePointsKeepLatest":
                break;
            case "command":
                Require(!string.IsNullOrWhiteSpace(operation.FileName), file, label + " 的 command 缺少 fileName。");
                Require(CommandAllowlist.Contains(operation.FileName!), file, label + " 的 command 不在允许清单内：" + operation.FileName);
                ValidateCommandArgs(operation.Args, label, file);
                Require(operation.TimeoutMinutes is > 0 and <= 240, file, label + " 的 timeoutMinutes 必须在 1..240 之间。");
                if (operation.OkExitCodes is { Count: > 0 })
                {
                    Require(operation.OkExitCodes.Count <= 8, file, label + " 的 okExitCodes 过多。");
                }

                break;
            case "shellNewOrphans":
                Require(operation.Hive is not null && Hives.Contains(operation.Hive), file, label + " 的 hive 必须为 HKLM 或 HKCU。");
                var rootKey = operation.RootKey ?? "Software\\Classes";
                Require(
                    !string.IsNullOrWhiteSpace(rootKey)
                    && rootKey.Length <= 256
                    && !rootKey.StartsWith('\\')
                    && !rootKey.Contains("..", StringComparison.Ordinal),
                    file,
                    label + " 的 rootKey 非法。");
                break;
            case "thisPcNamespaceLinks":
                break;
            case "pythonScript":
                Require(!string.IsNullOrWhiteSpace(operation.Script), file, label + " 的 pythonScript 缺少 script。");
                var script = operation.Script!.Trim();
                Require(
                    script.Length <= 256
                    && script.EndsWith(".py", StringComparison.OrdinalIgnoreCase)
                    && !script.Contains("..", StringComparison.Ordinal)
                    && !script.StartsWith('\\')
                    && !script.StartsWith('/')
                    && !script.Contains(':'),
                    file,
                    label + " 的 pythonScript 脚本路径非法：" + script);
                ValidateCommandArgs(operation.Args, label, file);
                Require(operation.TimeoutMinutes is > 0 and <= 240, file, label + " 的 timeoutMinutes 必须在 1..240 之间。");
                break;
        }
    }

    private static void ValidateCommandArgs(List<string>? args, string label, string file)
    {
        var values = args ?? [];
        Require(values.Count <= MaxCommandArgs, file, label + " 的命令参数过多。");
        foreach (var argument in values)
        {
            Require(
                !string.IsNullOrEmpty(argument) && argument.Length <= 256
                && argument.IndexOfAny(['\r', '\n', '\0']) < 0,
                file,
                label + " 的命令参数非法。");
        }
    }

    private static void ValidateManifestPath(string? path, string label, string file, bool allowWildcard)
    {
        Require(!string.IsNullOrWhiteSpace(path), file, label + " 缺少 path。");
        var value = path!.Trim();
        Require(value.Length <= MaxPathLength, file, label + " 的 path 过长。");
        Require(!value.Contains("..", StringComparison.Ordinal), file, $"{label} 的 path 不能包含 ..：{value}");
        if (!allowWildcard)
        {
            Require(value.IndexOfAny(['*', '?']) < 0, file, $"{label} 的 path 不允许通配符：{value}");
        }

        try
        {
            if (allowWildcard)
            {
                CleanupPathGuard.ResolveFilePatternTarget(value);
            }
            else
            {
                CleanupPathGuard.ResolveFolderContentsTarget(value);
            }
        }
        catch (CleanupPathException exception)
        {
            throw new CleanupCatalogException(file, $"{label} 的 path 不安全：{exception.Message}");
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new CleanupCatalogException(file, $"{label} 的 path 无法解析：{exception.Message}");
        }
    }

    private static void ValidatePatterns(List<string>? patterns, string label, string file)
    {
        if (patterns is null)
        {
            return;
        }

        Require(patterns.Count <= 32, file, label + " 模式过多。");
        foreach (var pattern in patterns)
        {
            Require(
                !string.IsNullOrWhiteSpace(pattern)
                && pattern.IndexOfAny(['\\', '/', ':']) < 0
                && !pattern.Contains("..", StringComparison.Ordinal),
                file,
                $"{label} 只允许文件名通配模式：{pattern}");
        }
    }

    private static bool IsVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return false;
        }

        var parts = version.Split('.');
        return parts.Length is >= 1 and <= 4
            && parts.All(part => int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out _));
    }

    private static bool IsId(string? id) => id is not null && IdRegex().IsMatch(id);

    private static void Require(bool condition, string file, string message)
    {
        if (!condition)
        {
            throw new CleanupCatalogException(file, message);
        }
    }

    [GeneratedRegex(@"^[a-z0-9]+(?:-[a-z0-9]+)*$")]
    private static partial Regex IdRegex();
}
