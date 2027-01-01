using DesktopOps.Core.Drivers;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DesktopOps.Infrastructure.Drivers;

/// <summary>驱动相关清单模型（manifests/drivers/*.yaml）。</summary>
public static class DriverManifestLoader
{
    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithDuplicateKeyChecking()
        .IgnoreUnmatchedProperties()
        .Build();

    /// <summary>加载驱动备份排除清单。</summary>
    /// <param name="manifestDirectory">manifests/drivers 目录。</param>
    /// <returns>排除策略；文件缺失时返回空策略。</returns>
    public static DriverExclusionPolicy LoadExclusionPolicy(string manifestDirectory)
    {
        var path = Path.Combine(manifestDirectory, "backup-exclusions.yaml");
        if (!File.Exists(path))
        {
            return DriverExclusionPolicy.Empty;
        }

        var document = Deserialize<ExclusionDocument>(path, "drivers.backup-exclusions");
        var rules = new List<DriverExclusionRule>();
        foreach (var item in document.Rules ?? [])
        {
            if (string.IsNullOrWhiteSpace(item.Id))
            {
                continue;
            }

            rules.Add(new DriverExclusionRule(
                item.Id.Trim(),
                Clean(item.ProviderContains),
                Clean(item.NameContains),
                string.IsNullOrWhiteSpace(item.ClassName) ? null : item.ClassName.Trim(),
                Clean(item.HardwareIdContains)));
        }

        return new DriverExclusionPolicy(rules);
    }

    /// <summary>加载存储控制器识别规则。</summary>
    /// <param name="manifestDirectory">manifests/drivers 目录。</param>
    /// <returns>规则列表。</returns>
    public static IReadOnlyList<StorageControllerRule> LoadStorageControllerRules(string manifestDirectory)
    {
        var path = Path.Combine(manifestDirectory, "storage-controllers.yaml");
        if (!File.Exists(path))
        {
            return [];
        }

        var document = Deserialize<StorageDocument>(path, "drivers.storage-controllers");
        var rules = new List<StorageControllerRule>();
        foreach (var item in document.Rules ?? [])
        {
            if (string.IsNullOrWhiteSpace(item.Id)
                || !Enum.TryParse<StorageControllerKind>(item.Kind, ignoreCase: true, out var kind))
            {
                continue;
            }

            rules.Add(new StorageControllerRule(
                item.Id.Trim(),
                kind,
                string.IsNullOrWhiteSpace(item.VendorToken) ? null : item.VendorToken.Trim(),
                Clean(item.NameContains),
                Clean(item.ServiceContains),
                Clean(item.PackageContains)));
        }

        return rules;
    }

    /// <summary>加载会关闭 Windows Update 驱动更新的系统优化条目 ID。</summary>
    /// <param name="manifestDirectory">manifests/drivers 目录。</param>
    /// <returns>条目 ID 列表。</returns>
    public static IReadOnlyList<string> LoadWindowsUpdateDisabledOptimizationItems(string manifestDirectory)
    {
        var path = Path.Combine(manifestDirectory, "optimization-conflicts.yaml");
        if (!File.Exists(path))
        {
            return [];
        }

        var document = Deserialize<OptimizationConflictDocument>(path, "drivers.optimization-conflicts");
        return (document.Items ?? [])
            .Select(item => item.Id)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id!.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>加载 Windows Update 驱动更新屏蔽规则。</summary>
    /// <param name="manifestDirectory">manifests/drivers 目录。</param>
    /// <returns>屏蔽规则列表。</returns>
    public static IReadOnlyList<WindowsUpdateDriverBlockRule> LoadWindowsUpdateBlockRules(string manifestDirectory)
    {
        var path = Path.Combine(manifestDirectory, "wu-driver-filters.yaml");
        if (!File.Exists(path))
        {
            return [];
        }

        var document = Deserialize<WuFilterDocument>(path, "drivers.wu-filters");
        var rules = new List<WindowsUpdateDriverBlockRule>();
        foreach (var item in document.Rules ?? [])
        {
            if (string.IsNullOrWhiteSpace(item.Id))
            {
                continue;
            }

            rules.Add(new WindowsUpdateDriverBlockRule(
                item.Id.Trim(),
                string.IsNullOrWhiteSpace(item.Reason) ? "命中屏蔽规则" : item.Reason.Trim(),
                Clean(item.DriverClasses),
                Clean(item.VendorContains),
                Clean(item.HardwareIdContains))
            {
                Vendor = string.IsNullOrWhiteSpace(item.Vendor) ? null : item.Vendor.Trim().ToLowerInvariant(),
                RespectOptimizationSwitch = item.RespectOptimizationSwitch ?? true,
                AllowGlobalFallback = item.AllowGlobalFallback ?? false
            });
        }

        return rules;
    }

    /// <summary>加载虚拟机识别特征规则。</summary>
    /// <param name="manifestDirectory">manifests/drivers 目录。</param>
    /// <returns>规则列表。</returns>
    public static IReadOnlyList<VirtualMachinePattern> LoadVirtualMachinePatterns(string manifestDirectory)
    {
        var path = Path.Combine(manifestDirectory, "virtualization.yaml");
        if (!File.Exists(path))
        {
            return [];
        }

        var document = Deserialize<VirtualizationDocument>(path, "drivers.virtualization");
        var patterns = new List<VirtualMachinePattern>();
        foreach (var item in document.Patterns ?? [])
        {
            if (string.IsNullOrWhiteSpace(item.Platform))
            {
                continue;
            }

            patterns.Add(new VirtualMachinePattern(item.Platform.Trim(), Clean(item.Keywords)));
        }

        return patterns;
    }

    private static T Deserialize<T>(string path, string expectedKind)
        where T : DriverManifestDocument
    {
        T? document;
        try
        {
            using var reader = File.OpenText(path);
            document = Deserializer.Deserialize<T>(reader);
        }
        catch (YamlException exception)
        {
            throw new InvalidDataException(
                $"驱动清单解析失败（{Path.GetFileName(path)}）：{exception.Message}",
                exception);
        }

        if (document is null)
        {
            throw new InvalidDataException("驱动清单内容为空：" + Path.GetFileName(path));
        }

        if (!string.Equals(document.Kind, expectedKind, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"驱动清单 kind 必须为 {expectedKind}：{Path.GetFileName(path)}");
        }

        if (document.SchemaVersion != 1)
        {
            throw new InvalidDataException("驱动清单 schemaVersion 必须为 1：" + Path.GetFileName(path));
        }

        return document;
    }

    private static List<string> Clean(IReadOnlyList<string>? items)
        => items is null
            ? []
            : items.Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList();

    private abstract class DriverManifestDocument
    {
        public int SchemaVersion { get; set; }

        public string? Kind { get; set; }
    }

    private sealed class ExclusionDocument : DriverManifestDocument
    {
        public List<ExclusionRuleModel>? Rules { get; set; }
    }

    private sealed class ExclusionRuleModel
    {
        public string? Id { get; set; }

        public List<string>? ProviderContains { get; set; }

        public List<string>? NameContains { get; set; }

        public string? ClassName { get; set; }

        public List<string>? HardwareIdContains { get; set; }
    }

    private sealed class StorageDocument : DriverManifestDocument
    {
        public List<StorageRuleModel>? Rules { get; set; }
    }

    private sealed class StorageRuleModel
    {
        public string? Id { get; set; }

        public string? Kind { get; set; }

        public string? VendorToken { get; set; }

        public List<string>? NameContains { get; set; }

        public List<string>? ServiceContains { get; set; }

        public List<string>? PackageContains { get; set; }
    }

    private sealed class VirtualizationDocument : DriverManifestDocument
    {
        public List<VirtualizationPatternModel>? Patterns { get; set; }
    }

    private sealed class VirtualizationPatternModel
    {
        public string? Platform { get; set; }

        public List<string>? Keywords { get; set; }
    }

    private sealed class OptimizationConflictDocument : DriverManifestDocument
    {
        public List<OptimizationConflictItemModel>? Items { get; set; }
    }

    private sealed class OptimizationConflictItemModel
    {
        public string? Id { get; set; }

        public string? Reason { get; set; }
    }

    private sealed class WuFilterDocument : DriverManifestDocument
    {
        public List<WuFilterItemModel>? Rules { get; set; }
    }

    private sealed class WuFilterItemModel
    {
        public string? Id { get; set; }

        public string? Reason { get; set; }

        public List<string>? DriverClasses { get; set; }

        public List<string>? VendorContains { get; set; }

        public List<string>? HardwareIdContains { get; set; }

        public string? Vendor { get; set; }

        public bool? RespectOptimizationSwitch { get; set; }

        public bool? AllowGlobalFallback { get; set; }
    }

    /// <summary>加载音频/音效伴侣分类清单；文件缺失时返回保守空规则（音频类默认全部延后）。</summary>
    public static AudioCompanionManifest LoadAudioCompanionManifest(string manifestDirectory)
    {
        var path = Path.Combine(manifestDirectory, "audio-companion.yaml");
        if (!File.Exists(path))
        {
            return new AudioCompanionManifest([], [], [], "未加载到 audio-companion.yaml：音频包一律保守延后首登");
        }

        var document = Deserialize<AudioCompanionDocument>(path, "drivers.audio-companion");
        var rules = (document.Rules ?? [])
            .Where(item => !string.IsNullOrWhiteSpace(item.Id))
            .Select(item => new AudioCompanionRule(
                item.Id!.Trim(),
                string.IsNullOrWhiteSpace(item.Category) ? "companion" : item.Category.Trim(),
                Clean(item.InfNameContains),
                Clean(item.ProviderContains),
                Clean(item.ServiceContains),
                Clean(item.FileNames),
                item.SplitVerified ?? false,
                item.SplitEvidence))
            .ToList();
        return new AudioCompanionManifest(
            Clean(document.DeviceClasses),
            Clean(document.DevicePathContains),
            rules,
            string.IsNullOrWhiteSpace(document.MixedOrUnknownDefault) ? "音频归属不明，保守延后首登" : document.MixedOrUnknownDefault.Trim());
    }

    private sealed class AudioCompanionDocument : DriverManifestDocument
    {
        public List<string>? DeviceClasses { get; set; }

        public List<string>? DevicePathContains { get; set; }

        public List<AudioCompanionRuleModel>? Rules { get; set; }

        public string? MixedOrUnknownDefault { get; set; }
    }

    private sealed class AudioCompanionRuleModel
    {
        public string? Id { get; set; }

        public string? Category { get; set; }

        public List<string>? InfNameContains { get; set; }

        public List<string>? ProviderContains { get; set; }

        public List<string>? ServiceContains { get; set; }

        public List<string>? FileNames { get; set; }

        public bool? SplitVerified { get; set; }

        public string? SplitEvidence { get; set; }
    }
}
