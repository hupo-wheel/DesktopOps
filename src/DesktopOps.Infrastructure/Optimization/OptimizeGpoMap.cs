using System.Globalization;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DesktopOps.Infrastructure.Optimization;

/// <summary>组策略等价映射：把清单中的旧式注册表写法替换为等价的策略写入（manifests/optimize/gpo/gpo-equivalents.yaml）。</summary>
public sealed class OptimizeGpoMap
{
    /// <summary>清单类型标识。</summary>
    public const string ExpectedKind = "optimize.gpo-equivalents";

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

    /// <summary>架构版本；必须为 1。</summary>
    public int SchemaVersion { get; set; }

    /// <summary>清单类型；必须为 optimize.gpo-equivalents。</summary>
    public string? Kind { get; set; }

    /// <summary>映射条目。</summary>
    public List<OptimizeGpoEntry> Entries { get; set; } = [];

    /// <summary>加载映射文件。</summary>
    /// <param name="path">gpo-equivalents.yaml 的完整路径。</param>
    /// <returns>已校验映射。</returns>
    public static OptimizeGpoMap Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new OptimizeCatalogException(path, "组策略映射文件不存在。");
        }

        return Parse(File.ReadAllText(path), Path.GetFileName(path));
    }

    /// <summary>加载应用目录下的默认映射；文件不存在时返回空映射。</summary>
    /// <param name="baseDirectory">应用基础目录（AppContext.BaseDirectory）。</param>
    /// <returns>已校验映射或空映射。</returns>
    public static OptimizeGpoMap LoadDefault(string baseDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        var path = Path.Combine(baseDirectory, "manifests", "optimize", "gpo", "gpo-equivalents.yaml");
        return File.Exists(path)
            ? Load(path)
            : new OptimizeGpoMap { SchemaVersion = 1, Kind = ExpectedKind };
    }

    /// <summary>解析并严格校验映射文本；任何非法项都使加载失败。</summary>
    /// <param name="text">YAML 文本。</param>
    /// <param name="fileLabel">用于报错的文件名。</param>
    /// <returns>已校验映射。</returns>
    public static OptimizeGpoMap Parse(string text, string fileLabel)
    {
        ArgumentNullException.ThrowIfNull(text);
        OptimizeGpoMap? map;
        try
        {
            map = Deserializer.Deserialize<OptimizeGpoMap>(text);
        }
        catch (YamlException exception)
        {
            throw new OptimizeCatalogException(fileLabel, "YAML 解析失败：" + exception.Message);
        }

        if (map is null)
        {
            throw new OptimizeCatalogException(fileLabel, "映射内容为空。");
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
                throw new OptimizeCatalogException(fileLabel, "映射条目缺少 id。");
            }

            if (!ids.Add(entry.Id!))
            {
                throw new OptimizeCatalogException(fileLabel, "映射条目 id 重复：" + entry.Id);
            }

            if (!string.Equals(entry.Mode, "replace", StringComparison.Ordinal))
            {
                throw new OptimizeCatalogException(fileLabel, entry.Id + "：mode 目前仅支持 replace。");
            }

            if (entry.Match is null
                || !Hives.Contains(entry.Match.Hive ?? string.Empty)
                || string.IsNullOrWhiteSpace(entry.Match.Key)
                || string.IsNullOrWhiteSpace(entry.Match.Name))
            {
                throw new OptimizeCatalogException(fileLabel, entry.Id + "：match 必须包含 hive/key/name。");
            }

            if (entry.Policy is null
                || !Hives.Contains(entry.Policy.Hive ?? string.Empty)
                || string.IsNullOrWhiteSpace(entry.Policy.Key)
                || string.IsNullOrWhiteSpace(entry.Policy.Name)
                || !ValueTypes.Contains(entry.Policy.Type ?? string.Empty)
                || entry.Policy.Data is null)
            {
                throw new OptimizeCatalogException(
                    fileLabel, entry.Id + "：policy 必须包含 hive/key/name/type/data。");
            }
        }

        return map;
    }

    /// <summary>把操作列表解析为“策略替换后”的有效操作集合。</summary>
    /// <param name="operations">清单原始操作。</param>
    /// <returns>解析结果（有效操作、策略项与来源映射）。</returns>
    public OptimizeGpoResolution Resolve(IReadOnlyList<OptimizeOperation> operations)
    {
        ArgumentNullException.ThrowIfNull(operations);
        var effective = new List<OptimizeOperation>(operations.Count);
        var mappedPolicies = new Dictionary<OptimizeOperation, OptimizeGpoEntry>(
            ReferenceEqualityComparer.Instance);
        var applied = new List<OptimizeGpoEntry>();
        foreach (var operation in operations)
        {
            var entry = FindEntry(operation);
            if (entry is null)
            {
                effective.Add(operation);
                continue;
            }

            if (!applied.Contains(entry))
            {
                applied.Add(entry);
            }

            var policyOperation = entry.CreatePolicyOperation();
            mappedPolicies[policyOperation] = entry;
            if (!effective.Any(existing => SameTarget(existing, policyOperation)))
            {
                effective.Add(policyOperation);
            }
        }

        return new OptimizeGpoResolution(effective, mappedPolicies, applied);
    }

    /// <summary>查找与操作匹配的映射条目。</summary>
    /// <param name="operation">清单操作。</param>
    /// <returns>命中的条目；未命中返回 null。</returns>
    public OptimizeGpoEntry? FindEntry(OptimizeOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (!string.Equals(operation.Kind, "regWrite", StringComparison.Ordinal)
            || operation.Operator is not null)
        {
            return null;
        }

        foreach (var entry in Entries)
        {
            var match = entry.Match!;
            if (!string.Equals(operation.Hive, match.Hive, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(operation.Key, match.Key, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(operation.Name, match.Name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (match.Type is not null
                && !string.Equals(operation.Type, match.Type, StringComparison.Ordinal))
            {
                continue;
            }

            if (DataMatches(match, operation))
            {
                return entry;
            }
        }

        return null;
    }

    private static bool DataMatches(OptimizeGpoMatch match, OptimizeOperation operation)
    {
        if (match.Data is null)
        {
            return true;
        }

        var type = match.Type ?? operation.Type;
        if (string.Equals(type, "REG_DWORD", StringComparison.Ordinal)
            || string.Equals(type, "REG_QWORD", StringComparison.Ordinal))
        {
            return TryParseNumber(match.Data, out var expected)
                && TryParseNumber(operation.Data, out var actual)
                && expected == actual;
        }

        return string.Equals(match.Data, operation.Data, StringComparison.OrdinalIgnoreCase);
    }

    private static bool SameTarget(OptimizeOperation left, OptimizeOperation right)
        => string.Equals(left.Kind, right.Kind, StringComparison.Ordinal)
            && string.Equals(left.Hive, right.Hive, StringComparison.OrdinalIgnoreCase)
            && string.Equals(left.Key, right.Key, StringComparison.OrdinalIgnoreCase)
            && string.Equals(left.Name, right.Name, StringComparison.OrdinalIgnoreCase)
            && string.Equals(left.Type, right.Type, StringComparison.Ordinal)
            && left.X86View == right.X86View
            && string.Equals(left.Operator, right.Operator, StringComparison.Ordinal)
            && DataEquals(left, right);

    private static bool DataEquals(OptimizeOperation left, OptimizeOperation right)
    {
        if (string.Equals(left.Data, right.Data, StringComparison.Ordinal))
        {
            return true;
        }

        if (string.Equals(left.Type, "REG_DWORD", StringComparison.Ordinal)
            || string.Equals(left.Type, "REG_QWORD", StringComparison.Ordinal))
        {
            return TryParseNumber(left.Data, out var a)
                && TryParseNumber(right.Data, out var b)
                && a == b;
        }

        return false;
    }

    private static bool TryParseNumber(string? text, out ulong value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return ulong.TryParse(
                trimmed.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        }

        // 与加载器一致：纯数字按十进制，含字母按十六进制（Dism++ 约定）。
        return trimmed.All(char.IsAsciiDigit)
            ? ulong.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
            : ulong.TryParse(trimmed, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }
}

/// <summary>一条组策略等价映射。</summary>
public sealed class OptimizeGpoEntry
{
    /// <summary>映射标识。</summary>
    public string? Id { get; set; }

    /// <summary>界面展示说明。</summary>
    public string? Description { get; set; }

    /// <summary>gpedit 还原路径说明。</summary>
    public string? Gpedit { get; set; }

    /// <summary>策略生效范围说明（如机器级）。</summary>
    public string? PolicyNote { get; set; }

    /// <summary>替换模式；目前仅 replace。</summary>
    public string? Mode { get; set; }

    /// <summary>旧式注册表写法。</summary>
    public OptimizeGpoMatch? Match { get; set; }

    /// <summary>等价策略写入。</summary>
    public OptimizeGpoPolicy? Policy { get; set; }

    /// <summary>构造策略写操作。</summary>
    /// <returns>regWrite 操作。</returns>
    internal OptimizeOperation CreatePolicyOperation() => new()
    {
        Kind = "regWrite",
        Hive = Policy!.Hive,
        Key = Policy.Key,
        Name = Policy.Name,
        Type = Policy.Type,
        Data = Policy.Data
    };
}

/// <summary>映射的匹配条件（旧式注册表写法）。</summary>
public sealed class OptimizeGpoMatch
{
    /// <summary>注册表根。</summary>
    public string? Hive { get; set; }

    /// <summary>注册表键路径。</summary>
    public string? Key { get; set; }

    /// <summary>值名称。</summary>
    public string? Name { get; set; }

    /// <summary>值类型（可选；为空时不校验）。</summary>
    public string? Type { get; set; }

    /// <summary>值数据（可选；DWORD/QWORD 按数值比较，其余按文本忽略大小写）。</summary>
    public string? Data { get; set; }
}

/// <summary>映射的等价策略写入。</summary>
public sealed class OptimizeGpoPolicy
{
    /// <summary>注册表根。</summary>
    public string? Hive { get; set; }

    /// <summary>注册表键路径。</summary>
    public string? Key { get; set; }

    /// <summary>值名称。</summary>
    public string? Name { get; set; }

    /// <summary>值类型。</summary>
    public string? Type { get; set; }

    /// <summary>值数据。</summary>
    public string? Data { get; set; }
}

/// <summary>操作列表的策略替换结果。</summary>
public sealed class OptimizeGpoResolution
{
    /// <summary>创建解析结果。</summary>
    /// <param name="effectiveOperations">替换后的有效操作。</param>
    /// <param name="mappedPolicies">由映射生成的策略操作 → 来源条目。</param>
    /// <param name="appliedEntries">实际命中的映射条目（去重）。</param>
    internal OptimizeGpoResolution(
        IReadOnlyList<OptimizeOperation> effectiveOperations,
        IReadOnlyDictionary<OptimizeOperation, OptimizeGpoEntry> mappedPolicies,
        IReadOnlyList<OptimizeGpoEntry> appliedEntries)
    {
        EffectiveOperations = effectiveOperations;
        MappedPolicies = mappedPolicies;
        AppliedEntries = appliedEntries;
    }

    /// <summary>替换后的有效操作。</summary>
    public IReadOnlyList<OptimizeOperation> EffectiveOperations { get; }

    /// <summary>由映射生成的策略操作 → 来源条目。</summary>
    public IReadOnlyDictionary<OptimizeOperation, OptimizeGpoEntry> MappedPolicies { get; }

    /// <summary>实际命中的映射条目（去重）。</summary>
    public IReadOnlyList<OptimizeGpoEntry> AppliedEntries { get; }
}
