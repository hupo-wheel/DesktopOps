using System.Globalization;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DesktopOps.Infrastructure.Manifests.Debloat;

/// <summary>加载并严格校验 manifests/debloat/*.yaml；任何非法项都使加载失败（fail-closed）。</summary>
public static partial class DebloatManifestLoader
{
    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithDuplicateKeyChecking()
        .Build();

    private static readonly HashSet<string> Hives = new(StringComparer.OrdinalIgnoreCase)
    {
        "HKLM", "HKCU", "HKU", "HKCR"
    };

    private static readonly HashSet<string> RegistryTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "REG_SZ", "REG_EXPAND_SZ", "REG_DWORD", "REG_QWORD"
    };

    private static readonly string[] DefenderOrder =
    [
        "tamperProtection", "policies", "services"
    ];

    /// <summary>加载清单目录。</summary>
    /// <param name="rootDirectory">manifests/debloat 目录。</param>
    /// <returns>已校验清单集合。</returns>
    public static DebloatManifestSet Load(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        var root = Path.GetFullPath(rootDirectory);
        if (!Directory.Exists(root))
        {
            throw new DebloatManifestException(root, "清单目录不存在。");
        }

        var appx = LoadFile<AppxSelectionManifest>(root, "appx-selection.yaml", "debloat.appx");
        ValidateAppx(appx, "appx-selection.yaml");

        var optimizations = LoadFile<OptimizationsManifest>(root, "optimizations.yaml", "debloat.optimizations");
        ValidateOptimizations(optimizations, "optimizations.yaml");

        return new DebloatManifestSet
        {
            RootDirectory = root,
            AppxSelection = appx,
            Optimizations = optimizations
        };
    }

    private static T LoadFile<T>(string root, string fileName, string expectedKind)
        where T : class
    {
        var path = Path.Combine(root, fileName);
        if (!File.Exists(path))
        {
            throw new DebloatManifestException(fileName, "必需清单文件缺失。");
        }

        T? value;
        try
        {
            using var reader = File.OpenText(path);
            value = Deserializer.Deserialize<T>(reader);
        }
        catch (YamlException exception)
        {
            throw new DebloatManifestException(
                fileName,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"YAML 解析失败（行 {exception.Start.Line}）：{exception.Message}"));
        }

        if (value is null)
        {
            throw new DebloatManifestException(fileName, "清单内容为空。");
        }

        var kind = (string?)value.GetType().GetProperty("Kind")?.GetValue(value);
        var schemaVersion = (int?)value.GetType().GetProperty("SchemaVersion")?.GetValue(value);
        Require(schemaVersion == 1, fileName, "schemaVersion 必须为 1。");
        Require(string.Equals(kind, expectedKind, StringComparison.Ordinal), fileName, "kind 必须为 " + expectedKind);
        return value;
    }

    private static void ValidateAppx(AppxSelectionManifest manifest, string file)
    {
        ValidateMetadata(manifest.Metadata, file);

        Require(manifest.Protected.Count > 0, file, "protected 不能为空。");
        var protectedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in manifest.Protected)
        {
            Require(IsPackageName(name), file, "protected 包名非法：" + name);
            Require(protectedNames.Add(name), file, "protected 包名重复：" + name);
        }

        Require(manifest.Packages.Count > 0, file, "packages 不能为空。");
        var packageNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var removeCount = 0;
        foreach (var package in manifest.Packages)
        {
            Require(IsPackageName(package.Name), file, "packages.name 非法：" + package.Name);
            Require(packageNames.Add(package.Name!), file, "packages.name 重复：" + package.Name);
            Require(package.Remove.HasValue, file, "packages.remove 必须显式声明：" + package.Name);
            if (package.Remove == true)
            {
                removeCount++;
                Require(!protectedNames.Contains(package.Name!), file, "包同时出现在 protected 与 remove:true 中：" + package.Name);
                Require(!string.IsNullOrWhiteSpace(package.Group), file, "remove:true 的包必须声明 group：" + package.Name);
                Require(!string.IsNullOrWhiteSpace(package.DisplayName), file, "remove:true 的包必须声明 displayName：" + package.Name);
            }
        }

        Require(removeCount > 0, file, "至少需要一个 remove:true 的包。");
    }

    private static void ValidateOptimizations(OptimizationsManifest manifest, string file)
    {
        ValidateMetadata(manifest.Metadata, file);

        var registryKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ValidateRegistryItems(manifest.RegistryValues, file, "registryValues", registryKeys, requireGroup: true);
        ValidateScheduledTasks(manifest.ScheduledTasks, file);

        if (manifest.DefenderPolicy is { } defender)
        {
            ValidateDefender(defender, file, registryKeys);
        }
    }

    private static void ValidateDefender(
        DefenderPolicySection defender,
        string file,
        HashSet<string> registryKeys)
    {
        Require(defender.Enabled.HasValue, file, "defenderPolicy.enabled 必须显式声明。");
        if (defender.Enabled != true)
        {
            return;
        }

        Require(
            string.Equals(defender.Mode, "policy-disable", StringComparison.Ordinal),
            file,
            "defenderPolicy.mode 必须为 policy-disable。");
        Require(
            defender.Order.Count == DefenderOrder.Length
            && defender.Order.Select((item, index) => string.Equals(item, DefenderOrder[index], StringComparison.Ordinal)).All(static ok => ok),
            file,
            "defenderPolicy.order 必须为 [tamperProtection, policies, services]。");
        Require(
            defender.SecHealthUi is null || string.Equals(defender.SecHealthUi, "keep", StringComparison.Ordinal),
            file,
            "defenderPolicy.secHealthUi 存在时必须为 keep（保留安全中心 UI）。");

        if (defender.TamperProtection is { } tamper)
        {
            Require(tamper.AllowAttempt.HasValue, file, "tamperProtection.allowAttempt 必须显式声明。");
            Require(
                string.Equals(tamper.Hive, "HKLM", StringComparison.OrdinalIgnoreCase),
                file,
                "tamperProtection.hive 必须为 HKLM。");
            Require(IsRegistryKey(tamper.Key), file, "tamperProtection.key 非法。");
            Require(!string.IsNullOrWhiteSpace(tamper.Name), file, "tamperProtection.name 不能为空。");
            Require(
                string.Equals(tamper.Type, "REG_DWORD", StringComparison.OrdinalIgnoreCase),
                file,
                "tamperProtection.type 必须为 REG_DWORD。");
            Require(tamper.Value is not null && TryParseDword(tamper.Value), file, "tamperProtection.value 必须为 DWORD 数值。");
        }

        Require(defender.Policies.Count > 0, file, "defenderPolicy.policies 不能为空。");
        foreach (var item in defender.Policies)
        {
            Require(
                item.Hive is not null && item.Hive.Equals("HKLM", StringComparison.OrdinalIgnoreCase),
                file,
                "defenderPolicy.policies hive 必须为 HKLM：" + item.Id);
        }

        ValidateRegistryItems(defender.Policies, file, "defenderPolicy.policies", registryKeys, requireGroup: false);

        Require(defender.Services.Count > 0, file, "defenderPolicy.services 不能为空。");
        var serviceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var serviceIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var service in defender.Services)
        {
            Require(IsId(service.Id), file, "defenderPolicy.services id 非法：" + service.Id);
            Require(serviceIds.Add(service.Id!), file, "defenderPolicy.services id 重复：" + service.Id);
            Require(IsServiceName(service.Name), file, "defenderPolicy.services name 非法：" + service.Id);
            Require(serviceNames.Add(service.Name!), file, "defenderPolicy.services name 重复：" + service.Name);
            Require(
                string.Equals(service.Startup, "disabled", StringComparison.OrdinalIgnoreCase),
                file,
                "defenderPolicy.services startup 必须为 disabled：" + service.Id);
        }

        Require(defender.RebootRequired.HasValue, file, "defenderPolicy.rebootRequired 必须显式声明。");
    }

    private static void ValidateRegistryItems(
        List<DebloatRegistryItem> items,
        string file,
        string section,
        HashSet<string> registryKeys,
        bool requireGroup)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            Require(IsId(item.Id), file, section + " id 非法：" + item.Id);
            Require(ids.Add(item.Id!), file, section + " id 重复：" + item.Id);
            if (requireGroup)
            {
                Require(!string.IsNullOrWhiteSpace(item.Group), file, section + " group 不能为空：" + item.Id);
            }
            Require(item.Hive is not null && Hives.Contains(item.Hive), file, section + " hive 非法：" + item.Id);
            Require(IsRegistryKey(item.Key), file, section + " key 非法：" + item.Id);
            Require(!string.IsNullOrWhiteSpace(item.Name), file, section + " name 不能为空：" + item.Id);
            Require(item.Type is not null && RegistryTypes.Contains(item.Type), file, section + " type 非法：" + item.Id);
            Require(item.Value is not null, file, section + " value 不能为空：" + item.Id);
            if (item.Type is not null
                && (item.Type.Equals("REG_DWORD", StringComparison.OrdinalIgnoreCase)
                    || item.Type.Equals("REG_QWORD", StringComparison.OrdinalIgnoreCase)))
            {
                var numericOk = item.Type.Equals("REG_DWORD", StringComparison.OrdinalIgnoreCase)
                    ? TryParseDword(item.Value!)
                    : TryParseNumeric(item.Value!);
                Require(numericOk, file, section + " value 必须为数值：" + item.Id);
            }

            var tuple = item.Hive + "\\" + item.Key + "\\" + item.Name;
            Require(registryKeys.Add(tuple), file, section + " 注册表目标重复：" + tuple);
        }
    }

    private static void ValidateScheduledTasks(List<DebloatScheduledTaskItem> tasks, string file)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var task in tasks)
        {
            Require(IsId(task.Id), file, "scheduledTasks id 非法：" + task.Id);
            Require(ids.Add(task.Id!), file, "scheduledTasks id 重复：" + task.Id);
            Require(
                !string.IsNullOrWhiteSpace(task.Path) && task.Path.StartsWith('\\') && !task.Path.Contains("..", StringComparison.Ordinal),
                file,
                "scheduledTasks.path 必须以反斜杠开头且不含 ..：" + task.Id);
            Require(
                string.Equals(task.Action, "disable", StringComparison.OrdinalIgnoreCase),
                file,
                "scheduledTasks.action 必须为 disable：" + task.Id);
            Require(!string.IsNullOrWhiteSpace(task.Group), file, "scheduledTasks.group 不能为空：" + task.Id);
            Require(paths.Add(task.Path!), file, "scheduledTasks.path 重复：" + task.Path);
        }
    }

    private static void ValidateMetadata(DebloatMetadata? metadata, string file)
    {
        Require(metadata is not null, file, "metadata 不能为空。");
        Require(IsId(metadata!.Id), file, "metadata.id 非法：" + metadata.Id);
        Require(!string.IsNullOrWhiteSpace(metadata.DisplayName), file, "metadata.displayName 不能为空。");
        Require(!string.IsNullOrWhiteSpace(metadata.Description), file, "metadata.description 不能为空。");
    }

    private static bool TryParseDword(string value)
        => TryParseNumeric(value) && TryParseUnsigned(value, uint.MaxValue);

    private static bool TryParseNumeric(string value)
        => TryParseUnsigned(value, ulong.MaxValue);

    private static bool TryParseUnsigned(string value, ulong max)
    {
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return ulong.TryParse(value[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex)
                && hex <= max;
        }

        return ulong.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
            && number <= max;
    }

    private static bool IsId(string? value)
        => value is not null && IdRegex().IsMatch(value);

    private static bool IsPackageName(string? value)
        => value is not null && PackageNameRegex().IsMatch(value);

    private static bool IsServiceName(string? value)
        => value is not null && ServiceNameRegex().IsMatch(value);

    private static bool IsRegistryKey(string? value)
        => !string.IsNullOrWhiteSpace(value)
            && !value.StartsWith('\\')
            && !value.Contains("..", StringComparison.Ordinal);

    private static void Require(bool condition, string file, string message)
    {
        if (!condition)
        {
            throw new DebloatManifestException(file, message);
        }
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,63}$")]
    private static partial Regex IdRegex();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$")]
    private static partial Regex PackageNameRegex();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$")]
    private static partial Regex ServiceNameRegex();
}
