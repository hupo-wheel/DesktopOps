using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DesktopOps.Infrastructure.Optimization;

/// <summary>加载并严格校验 manifests/optimize/*.yaml；任何非法项都使加载失败（fail-closed）。</summary>
public static partial class OptimizeCatalogLoader
{
    /// <summary>清单类型标识。</summary>
    public const string ExpectedKind = "optimize.catalog";

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithDuplicateKeyChecking()
        .Build();

    private static readonly HashSet<string> Hives = new(StringComparer.Ordinal)
    {
        "HKLM", "HKCU", "HKU", "HKCR"
    };

    private static readonly HashSet<string> ValueTypes = new(StringComparer.Ordinal)
    {
        "REG_SZ", "REG_EXPAND_SZ", "REG_DWORD", "REG_QWORD", "REG_BINARY"
    };

    private static readonly HashSet<string> OsOps = new(StringComparer.Ordinal)
    {
        "", "=", "<", "<=", ">", ">=", "<>"
    };

    /// <summary>command 操作允许调用的可执行文件（仅工具名，由脚本构建器固定到 System32 路径）。</summary>
    private static readonly HashSet<string> CommandAllowlist = new(StringComparer.Ordinal)
    {
        "powercfg", "bcdedit", "schtasks", "net", "dism", "netsh", "sc", "reg", "attrib", "icacls", "takeown"
    };

    private const int MaxCommandLength = 512;

    private const int MaxConditionDepth = 16;

    /// <summary>加载清单文件。</summary>
    /// <param name="path">dismpp-catalog.yaml 的完整路径。</param>
    /// <returns>已校验清单。</returns>
    public static OptimizeCatalog Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new OptimizeCatalogException(path, "清单文件不存在。");
        }

        return Parse(File.ReadAllText(path), Path.GetFileName(path));
    }

    /// <summary>加载目录下全部 *.yaml 清单（按文件名排序），并校验分组/条目标识跨清单唯一。</summary>
    /// <param name="directory">manifests/optimize 目录。</param>
    /// <returns>已校验清单列表（至少一个）。</returns>
    public static IReadOnlyList<OptimizeCatalog> LoadDirectory(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!Directory.Exists(directory))
        {
            throw new OptimizeCatalogException(directory, "清单目录不存在。");
        }

        var files = Directory.GetFiles(directory, "*.yaml", SearchOption.TopDirectoryOnly);
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        if (files.Length == 0)
        {
            throw new OptimizeCatalogException(directory, "清单目录中没有 *.yaml 文件。");
        }

        var catalogs = new List<OptimizeCatalog>(files.Length);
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
                    throw new OptimizeCatalogException(label, "分组 id 与其他清单重复：" + group.Id);
                }

                foreach (var item in group.Items)
                {
                    if (!itemIds.Add(item.Id!))
                    {
                        throw new OptimizeCatalogException(label, "条目 id 与其他清单重复：" + item.Id);
                    }
                }
            }

            catalogs.Add(catalog);
        }

        ApplyItemOperationOverrides(directory, catalogs);
        return catalogs;
    }

    private static void ApplyItemOperationOverrides(string directory, List<OptimizeCatalog> catalogs)
    {
        var overridePath = Path.Combine(directory, "overrides", "item-overrides.yaml");
        if (!File.Exists(overridePath))
        {
            return;
        }

        var map = OptimizeItemOverrideMap.Load(overridePath);
        var itemsById = catalogs
            .SelectMany(catalog => catalog.AllItems())
            .Where(item => item.Id is not null)
            .ToDictionary(item => item.Id!, StringComparer.Ordinal);
        var changed = new List<OptimizeItem>();
        foreach (var entry in map.Entries)
        {
            if (entry.Id is null || !itemsById.TryGetValue(entry.Id, out var item))
            {
                continue;
            }

            var touched = false;
            if (entry.Operations is not null)
            {
                item.Operations = entry.Operations;
                touched = true;
            }

            if (entry.Note is not null)
            {
                item.Note = entry.Note;
                touched = true;
            }

            if (touched)
            {
                changed.Add(item);
            }
        }

        foreach (var item in changed)
        {
            ValidateItem(item, "item-overrides.yaml", new HashSet<string>(StringComparer.Ordinal));
        }
    }

    /// <summary>解析并校验清单文本。</summary>
    /// <param name="text">YAML 文本。</param>
    /// <param name="fileLabel">用于报错的文件名。</param>
    /// <returns>已校验清单。</returns>
    public static OptimizeCatalog Parse(string text, string fileLabel)
    {
        ArgumentNullException.ThrowIfNull(text);
        OptimizeCatalog? catalog;
        try
        {
            catalog = Deserializer.Deserialize<OptimizeCatalog>(text);
        }
        catch (YamlException exception)
        {
            throw new OptimizeCatalogException(
                fileLabel,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"YAML 解析失败（行 {exception.Start.Line}）：{exception.Message}"));
        }

        if (catalog is null)
        {
            throw new OptimizeCatalogException(fileLabel, "清单内容为空。");
        }

        Require(catalog.SchemaVersion == 1, fileLabel, "schemaVersion 必须为 1。");
        Require(
            string.Equals(catalog.Kind, ExpectedKind, StringComparison.Ordinal),
            fileLabel,
            "kind 必须为 " + ExpectedKind);
        ValidateMetadata(catalog.Metadata, fileLabel);
        ValidateGroups(catalog, fileLabel);
        return catalog;
    }

    private static void ValidateMetadata(OptimizeCatalogMetadata? metadata, string file)
    {
        Require(metadata is not null, file, "metadata 不能为空。");
        Require(IsId(metadata!.Id), file, "metadata.id 非法。");
        Require(!string.IsNullOrWhiteSpace(metadata.DisplayName), file, "metadata.displayName 不能为空。");
        Require(!string.IsNullOrWhiteSpace(metadata.Description), file, "metadata.description 不能为空。");
    }

    private static void ValidateGroups(OptimizeCatalog catalog, string file)
    {
        Require(catalog.Groups.Count > 0, file, "groups 不能为空。");
        var groupIds = new HashSet<string>(StringComparer.Ordinal);
        var itemIds = new HashSet<string>(StringComparer.Ordinal);
        var itemCount = 0;
        foreach (var group in catalog.Groups)
        {
            Require(IsId(group.Id), file, "分组 id 非法：" + group.Id);
            Require(groupIds.Add(group.Id!), file, "分组 id 重复：" + group.Id);
            Require(!string.IsNullOrWhiteSpace(group.Name), file, "分组 name 不能为空：" + group.Id);
            Require(group.Items.Count > 0, file, "分组不能为空：" + group.Id);
            foreach (var item in group.Items)
            {
                itemCount++;
                ValidateItem(item, file, itemIds);
            }
        }

        Require(itemCount > 0, file, "至少要有一个优化条目。");
    }

    private static void ValidateItem(OptimizeItem item, string file, HashSet<string> itemIds)
    {
        Require(IsId(item.Id), file, "条目 id 非法：" + item.Id);
        Require(itemIds.Add(item.Id!), file, "条目 id 重复：" + item.Id);
        Require(!string.IsNullOrWhiteSpace(item.Name), file, "条目 name 不能为空：" + item.Id);
        RequireNoControlChars(item.Name, file, "条目 name：" + item.Id);
        if (item.Warning is not null)
        {
            RequireNoControlChars(item.Warning, file, "条目 warning：" + item.Id);
        }

        if (item.Note is not null)
        {
            RequireNoControlChars(item.Note, file, "条目 note：" + item.Id);
        }

        if (item.Condition is not null)
        {
            ValidateCondition(item.Condition, file, item.Id + " condition", 1);
        }

        var isCombo = string.Equals(item.Kind, "combo", StringComparison.Ordinal);
        Require(
            isCombo || string.Equals(item.Kind, "checkbox", StringComparison.Ordinal),
            file,
            "条目 kind 必须为 checkbox 或 combo：" + item.Id);
        if (isCombo)
        {
            Require(item.Operations.Count == 0, file, "combo 条目的 operations 必须为空：" + item.Id);
            Require(item.Options.Count > 0, file, "combo 条目必须至少有一个选项：" + item.Id);
            var optionIds = new HashSet<string>(StringComparer.Ordinal);
            var optionNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var option in item.Options)
            {
                Require(IsId(option.Id), file, "选项 id 非法：" + item.Id);
                Require(optionIds.Add(option.Id!), file, "选项 id 重复：" + item.Id + "/" + option.Id);
                Require(!string.IsNullOrWhiteSpace(option.Name), file, "选项 name 不能为空：" + option.Id);
                RequireNoControlChars(option.Name, file, "选项 name：" + option.Id);
                Require(optionNames.Add(option.Name!), file, "选项 name 重复：" + item.Id + "/" + option.Name);
                Require(option.Operations.Count > 0, file, "选项 operations 不能为空：" + option.Id);
                foreach (var operation in option.Operations)
                {
                    ValidateOperation(operation, file, option.Id!);
                }

                ValidateShellIconReferences(option.Operations, file, option.Id!);
            }
        }
        else
        {
            Require(item.Options.Count == 0, file, "checkbox 条目的 options 必须为空：" + item.Id);
            Require(item.Operations.Count > 0, file, "checkbox 条目的 operations 不能为空：" + item.Id);
            foreach (var operation in item.Operations)
            {
                ValidateOperation(operation, file, item.Id!);
            }

            ValidateShellIconReferences(item.Operations, file, item.Id!);
        }
    }

    private static void ValidateOperation(OptimizeOperation operation, string file, string owner)
    {
        if (operation.OkExitCodes is not null)
        {
            Require(
                string.Equals(operation.Kind, "command", StringComparison.Ordinal),
                file,
                "okExitCodes 仅可用于 command：" + owner);
            Require(operation.OkExitCodes.Count > 0, file, "okExitCodes 不能为空列表：" + owner);
            Require(
                operation.OkExitCodes.All(code => code is >= 0 and <= 65535),
                file,
                "okExitCodes 必须在 0-65535 之间：" + owner);
        }

        switch (operation.Kind)
        {
            case "regWrite":
                ValidateRegistryTarget(operation.Hive, operation.Key, file, owner);
                Require(operation.Name is not null, file, "regWrite.name 不能为 null：" + owner);
                RequireNoControlChars(operation.Name, file, "regWrite.name：" + owner);
                Require(
                    operation.Type is not null && ValueTypes.Contains(operation.Type),
                    file,
                    "regWrite.type 非法：" + owner);
                Require(operation.Data is not null, file, "regWrite.data 不能为空：" + owner);
                if (operation.Operator is not null)
                {
                    Require(operation.Operator is "|" or "&", file, "regWrite.operator 必须为 | 或 &：" + owner);
                    Require(
                        string.Equals(operation.Type, "REG_DWORD", StringComparison.Ordinal),
                        file,
                        "位运算写回仅支持 REG_DWORD：" + owner);
                    Require(
                        operation.Data!.Length is > 0 and <= 8 && HexRegex().IsMatch(operation.Data),
                        file,
                        "位运算掩码必须为 1-8 位十六进制：" + owner);
                }
                else
                {
                    ValidateDataAgainstType(operation.Type!, operation.Data!, file, owner);
                }

                break;
            case "regDelete":
                ValidateRegistryTarget(operation.Hive, operation.Key, file, owner);
                if (operation.Name is not null)
                {
                    RequireNoControlChars(operation.Name, file, "regDelete.name：" + owner);
                }

                break;
            case "regMove":
                ValidateRegistryTarget(operation.Hive, operation.Key, file, owner);
                ValidateRegistryTarget(operation.NewHive, operation.NewKey, file, owner + " (new)");
                if (operation.Name is null)
                {
                    Require(
                        operation.NewName is null,
                        file,
                        "regMove 键移动时 newName 必须为空：" + owner);
                }
                else
                {
                    RequireNoControlChars(operation.Name, file, "regMove.name：" + owner);
                    Require(!string.IsNullOrEmpty(operation.NewName), file, "regMove 值移动时必须提供 newName：" + owner);
                    RequireNoControlChars(operation.NewName, file, "regMove.newName：" + owner);
                }

                break;
            case "serviceStart":
                Require(IsServiceName(operation.Service), file, "serviceStart.service 非法：" + owner);
                Require(
                    operation.StartType is 2 or 3 or 4,
                    file,
                    "serviceStart.startType 必须为 2、3 或 4：" + owner);
                break;
            case "hibernate":
            case "wfpNetworkEvents":
                Require(operation.Enabled.HasValue, file, operation.Kind + ".enabled 必须显式声明：" + owner);
                break;
            case "assetWrite":
                Require(
                    string.Equals(operation.Asset, BlankIconAsset.AssetName, StringComparison.Ordinal),
                    file,
                    "assetWrite.asset 仅允许 blank.ico：" + owner);
                Require(
                    BlankIconAsset.IsTargetPath(operation.Path) || BlankIconAsset.IsLegacyTargetPath(operation.Path),
                    file,
                    "assetWrite.path 仅允许 " + BlankIconAsset.TargetPath + "（兼容旧 " + BlankIconAsset.LegacyTargetPath + "）：" + owner);
                Require(
                    operation.Hive is null && operation.Key is null && operation.Name is null
                        && operation.Data is null && operation.Command is null,
                    file,
                    "assetWrite 不能混用注册表或命令字段：" + owner);
                break;
            case "command":
            {
                Require(!string.IsNullOrWhiteSpace(operation.Command), file, "command.command 不能为空：" + owner);
                RequireNoControlChars(operation.Command, file, "command.command：" + owner);
                Require(
                    operation.Command!.Length <= MaxCommandLength,
                    file,
                    "command.command 超长（上限 " + MaxCommandLength + " 字符）：" + owner);
                Require(
                    operation.Command.Count(static c => c == '"') % 2 == 0,
                    file,
                    "command.command 中的双引号必须成对：" + owner);
                var tokens = SplitCommand(operation.Command);
                Require(tokens.Count > 0, file, "command.command 不能为空：" + owner);
                Require(
                    CommandAllowlist.Contains(tokens[0].ToLowerInvariant()),
                    file,
                    "command 可执行文件不在允许清单：" + owner + "（" + tokens[0] + "）");
                break;
            }

            case "regBitSet":
                ValidateRegistryTarget(operation.Hive, operation.Key, file, owner);
                Require(!string.IsNullOrEmpty(operation.Name), file, "regBitSet.name 不能为空：" + owner);
                RequireNoControlChars(operation.Name!, file, "regBitSet.name：" + owner);
                Require(
                    operation.ByteIndex is >= 0 and <= 4096,
                    file,
                    "regBitSet.byteIndex 必须在 0-4096 之间：" + owner);
                Require(operation.Bit is >= 0 and <= 7, file, "regBitSet.bit 必须在 0-7 之间：" + owner);
                Require(operation.Enabled.HasValue, file, "regBitSet.enabled 必须显式声明：" + owner);
                break;

            default:
                throw new OptimizeCatalogException(file, $"未知操作类型：{operation.Kind}（{owner}）");
        }
    }

    private static void ValidateRegistryTarget(string? hive, string? key, string file, string owner)
    {
        Require(hive is not null && Hives.Contains(hive), file, "注册表根非法：" + owner);
        Require(
            !string.IsNullOrWhiteSpace(key)
            && !key.StartsWith('\\')
            && !key.Contains("..", StringComparison.Ordinal),
            file,
            "注册表键非法：" + owner);
        RequireNoControlChars(key, file, "注册表键：" + owner);
    }

    private static void ValidateDataAgainstType(string type, string data, string file, string owner)
    {
        switch (type)
        {
            case "REG_DWORD":
                Require(TryParseUnsigned(data, uint.MaxValue), file, "REG_DWORD 数据必须为 32 位数值：" + owner);
                break;
            case "REG_QWORD":
                Require(TryParseUnsigned(data, ulong.MaxValue), file, "REG_QWORD 数据必须为 64 位数值：" + owner);
                break;
            case "REG_BINARY":
                Require(HexRegex().IsMatch(data) && (data.Length & 1) == 0, file, "REG_BINARY 数据必须为偶数长度十六进制串：" + owner);
                break;
            default:
                RequireNoControlChars(data, file, "注册表字符串数据：" + owner);
                break;
        }
    }

    private static void ValidateCondition(OptimizeCondition condition, string file, string owner, int depth)
    {
        Require(depth <= MaxConditionDepth, file, "条件树过深：" + owner);
        switch (condition.Kind)
        {
            case "and":
            case "or":
                Require(condition.Children.Count > 0, file, condition.Kind + " 至少需要一个子条件：" + owner);
                foreach (var child in condition.Children)
                {
                    ValidateCondition(child, file, owner, depth + 1);
                }

                break;
            case "not":
                Require(condition.Children.Count == 1, file, "not 必须恰好有一个子条件：" + owner);
                ValidateCondition(condition.Children[0], file, owner, depth + 1);
                break;
            case "os":
                Require(
                    condition.Op is not null && OsOps.Contains(condition.Op),
                    file,
                    "os.op 非法：" + owner);
                Require(
                    condition.Version is not null && VersionRegex().IsMatch(condition.Version),
                    file,
                    "os.version 非法：" + owner);
                break;
            case "arch":
                Require(
                    condition.Arch is "x64" or "x86",
                    file,
                    "arch.arch 必须为 x64 或 x86：" + owner);
                break;
            case "reg":
                ValidateRegistryTarget(condition.Hive, condition.Key, file, owner);
                if (condition.Name is not null)
                {
                    RequireNoControlChars(condition.Name, file, "reg.name：" + owner);
                }

                Require(
                    condition.Compare is null or "" or "&" or "N==",
                    file,
                    "reg.compare 必须为空、& 或 N==：" + owner);
                if (condition.Type is not null)
                {
                    Require(ValueTypes.Contains(condition.Type), file, "reg.type 非法：" + owner);
                }

                if (condition.Data is not null)
                {
                    Require(condition.Type is not null, file, "reg.data 出现时必须提供 reg.type：" + owner);
                    ValidateDataAgainstType(condition.Type!, condition.Data, file, owner);
                }

                if (condition.Compare == "&")
                {
                    Require(
                        string.Equals(condition.Type, "REG_DWORD", StringComparison.Ordinal),
                        file,
                        "位掩码比较仅支持 REG_DWORD：" + owner);
                    Require(
                        condition.Data is not null
                        && condition.Data.Length is > 0 and <= 8
                        && HexRegex().IsMatch(condition.Data),
                        file,
                        "位掩码比较必须提供 1-8 位十六进制 data：" + owner);
                }
                else if (condition.Compare == "N==")
                {
                    Require(condition.Data is not null, file, "N== 比较必须提供 data：" + owner);
                }

                break;
            case "file":
                Require(!string.IsNullOrWhiteSpace(condition.Path), file, "file.path 不能为空：" + owner);
                RequireNoControlChars(condition.Path, file, "file.path：" + owner);
                break;
            case "service":
                Require(IsServiceName(condition.Service), file, "service.service 非法：" + owner);
                Require(
                    condition.StartType is null or 1 or 2 or 3 or 4,
                    file,
                    "service.startType 非法：" + owner);
                break;
            case "never":
                // 常量假条件（Dism++ 扫描期环境位等），无需额外字段。
                break;
            default:
                throw new OptimizeCatalogException(file, $"未知条件类型：{condition.Kind}（{owner}）");
        }
    }

    private static void ValidateShellIconReferences(
        IReadOnlyList<OptimizeOperation> operations,
        string file,
        string owner)
    {
        var assetWritten = false;
        foreach (var operation in operations)
        {
            if (string.Equals(operation.Kind, "assetWrite", StringComparison.Ordinal)
                && string.Equals(operation.Asset, BlankIconAsset.AssetName, StringComparison.Ordinal)
                && (BlankIconAsset.IsTargetPath(operation.Path) || BlankIconAsset.IsLegacyTargetPath(operation.Path)))
            {
                assetWritten = true;
                continue;
            }

            if (string.Equals(operation.Kind, "regWrite", StringComparison.Ordinal)
                && string.Equals(operation.Hive, "HKLM", StringComparison.Ordinal)
                && string.Equals(
                    operation.Key?.Trim(),
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Shell Icons",
                    StringComparison.OrdinalIgnoreCase)
                && operation.Name is "29" or "77" or "179"
                && (string.Equals(operation.Data?.Trim(), BlankIconAsset.TargetPath, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(operation.Data?.Trim(), BlankIconAsset.LegacyTargetPath, StringComparison.OrdinalIgnoreCase)))
            {
                Require(
                    assetWritten,
                    file,
                    "Shell Icons " + operation.Name + " 引用 " + BlankIconAsset.TargetPath + " 前必须先有 assetWrite blank.ico：" + owner);
            }
        }
    }

    private static bool TryParseUnsigned(string value, ulong max)
    {
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return ulong.TryParse(value[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex)
                && hex <= max;
        }

        if (value.Length > 0 && value.All(char.IsAsciiDigit))
        {
            return ulong.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
                && number <= max;
        }

        // Dism++ 对含字母的数值按十六进制解释（如 REG_DWORD "A" 表示 10）。
        return value.Length > 0
            && ulong.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var implicitHex)
            && implicitHex <= max;
    }

    private static bool IsId(string? value)
        => value is not null && IdRegex().IsMatch(value);

    /// <summary>按空白拆分命令行；双引号内的空白不拆分，引号本身不进入 token。</summary>
    /// <param name="command">完整命令行。</param>
    /// <returns>拆分后的 token 列表。</returns>
    internal static IReadOnlyList<string> SplitCommand(string command)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        foreach (var ch in command)
        {
            if (ch == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }

                continue;
            }

            current.Append(ch);
        }

        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }

    private static bool IsServiceName(string? value)
        => value is not null && ServiceNameRegex().IsMatch(value);

    private static void RequireNoControlChars(string? value, string file, string what)
    {
        if (value is null)
        {
            return;
        }

        foreach (var ch in value)
        {
            Require(!char.IsControl(ch), file, what + " 含控制字符。");
        }
    }

    private static void Require(bool condition, string file, string message)
    {
        if (!condition)
        {
            throw new OptimizeCatalogException(file, message);
        }
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9.-]{0,63}$")]
    private static partial Regex IdRegex();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$")]
    private static partial Regex ServiceNameRegex();

    [GeneratedRegex("^[0-9]{1,3}(\\.[0-9]{1,5}){1,3}$")]
    private static partial Regex VersionRegex();

    [GeneratedRegex("^[0-9A-Fa-f]*$")]
    private static partial Regex HexRegex();
}
