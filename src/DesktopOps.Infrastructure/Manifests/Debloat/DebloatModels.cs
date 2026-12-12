using System.Text.Json;

namespace DesktopOps.Infrastructure.Manifests.Debloat;

/// <summary>Debloat 清单加载失败。</summary>
public sealed class DebloatManifestException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="manifestFile">出错的清单文件。</param>
    /// <param name="message">失败说明。</param>
    public DebloatManifestException(string manifestFile, string message)
        : base(string.IsNullOrEmpty(manifestFile) ? message : $"{manifestFile}: {message}")
        => ManifestFile = manifestFile;

    /// <summary>出错的清单文件。</summary>
    public string ManifestFile { get; }
}

/// <summary>Debloat 清单集合（AppX 选择 + 系统优化）。</summary>
public sealed class DebloatManifestSet
{
    /// <summary>清单根目录。</summary>
    public required string RootDirectory { get; init; }

    /// <summary>AppX 选择清单（appx-selection.yaml）。</summary>
    public required AppxSelectionManifest AppxSelection { get; init; }

    /// <summary>系统优化清单（optimizations.yaml）。</summary>
    public required OptimizationsManifest Optimizations { get; init; }
}

/// <summary>Debloat 清单元数据。</summary>
public sealed class DebloatMetadata
{
    /// <summary>清单标识。</summary>
    public string? Id { get; set; }

    /// <summary>显示名称。</summary>
    public string? DisplayName { get; set; }

    /// <summary>说明。</summary>
    public string? Description { get; set; }

    /// <summary>执行前是否需要人工批准。</summary>
    public bool? RequiresApproval { get; set; }

    /// <summary>执行后是否可能需要重启。</summary>
    public bool? RebootMayBeRequired { get; set; }

    /// <summary>来源清点文件。</summary>
    public string? SourceInventory { get; set; }

    /// <summary>清点时间（UTC）。</summary>
    public string? CapturedAtUtc { get; set; }

    /// <summary>清点机器名。</summary>
    public string? ComputerName { get; set; }

    /// <summary>确认日期。</summary>
    public string? ConfirmedOn { get; set; }

    /// <summary>备注。</summary>
    public string? Note { get; set; }

    /// <summary>补充备注。</summary>
    public string? Note2 { get; set; }
}

/// <summary>AppX 选择清单（appx-selection.yaml）。</summary>
public sealed class AppxSelectionManifest
{
    /// <summary>架构版本；必须为 1。</summary>
    public int SchemaVersion { get; set; }

    /// <summary>清单类型；必须为 debloat.appx。</summary>
    public string? Kind { get; set; }

    /// <summary>元数据。</summary>
    public DebloatMetadata? Metadata { get; set; }

    /// <summary>保护名单（绝不卸载）。</summary>
    public List<string> Protected { get; set; } = [];

    /// <summary>包选择项。</summary>
    public List<AppxPackageSelection> Packages { get; set; } = [];
}

/// <summary>单个 AppX 包的选择。</summary>
public sealed class AppxPackageSelection
{
    /// <summary>包名称（PackageName）。</summary>
    public string? Name { get; set; }

    /// <summary>中文显示名（remove:true 时必填，界面逐应用展示）。</summary>
    public string? DisplayName { get; set; }

    /// <summary>是否卸载。</summary>
    public bool? Remove { get; set; }

    /// <summary>分组（界面归类；remove:true 时必填）。</summary>
    public string? Group { get; set; }

    /// <summary>备注。</summary>
    public string? Note { get; set; }
}

/// <summary>系统优化清单（optimizations.yaml）。</summary>
public sealed class OptimizationsManifest
{
    /// <summary>架构版本；必须为 1。</summary>
    public int SchemaVersion { get; set; }

    /// <summary>清单类型；必须为 debloat.optimizations。</summary>
    public string? Kind { get; set; }

    /// <summary>元数据。</summary>
    public DebloatMetadata? Metadata { get; set; }

    /// <summary>Defender 策略停用段。</summary>
    public DefenderPolicySection? DefenderPolicy { get; set; }

    /// <summary>注册表值项。</summary>
    public List<DebloatRegistryItem> RegistryValues { get; set; } = [];

    /// <summary>计划任务项。</summary>
    public List<DebloatScheduledTaskItem> ScheduledTasks { get; set; } = [];
}

/// <summary>Defender 策略停用段。</summary>
public sealed class DefenderPolicySection
{
    /// <summary>是否启用该段。</summary>
    public bool? Enabled { get; set; }

    /// <summary>模式；必须为 policy-disable。</summary>
    public string? Mode { get; set; }

    /// <summary>说明。</summary>
    public string? Note { get; set; }

    /// <summary>子阶段顺序；必须为 tamperProtection → policies → services。</summary>
    public List<string> Order { get; set; } = [];

    /// <summary>安全中心 UI 处置；存在时必须为 keep。</summary>
    public string? SecHealthUi { get; set; }

    /// <summary>安全中心 UI 说明。</summary>
    public string? SecHealthUiNote { get; set; }

    /// <summary>篡改保护项。</summary>
    public TamperProtectionSection? TamperProtection { get; set; }

    /// <summary>策略注册表项。</summary>
    public List<DebloatRegistryItem> Policies { get; set; } = [];

    /// <summary>服务项。</summary>
    public List<DebloatServiceItem> Services { get; set; } = [];

    /// <summary>明确不触碰的驱动。</summary>
    public List<string> DriversNotTouched { get; set; } = [];

    /// <summary>驱动说明。</summary>
    public string? DriversNote { get; set; }

    /// <summary>是否需要重启。</summary>
    public bool? RebootRequired { get; set; }

    /// <summary>回滚说明。</summary>
    public List<string> Rollback { get; set; } = [];
}

/// <summary>篡改保护注册表项。</summary>
public sealed class TamperProtectionSection
{
    /// <summary>是否允许尝试写入。</summary>
    public bool? AllowAttempt { get; set; }

    /// <summary>注册表根；必须为 HKLM。</summary>
    public string? Hive { get; set; }

    /// <summary>注册表键路径。</summary>
    public string? Key { get; set; }

    /// <summary>值名称。</summary>
    public string? Name { get; set; }

    /// <summary>值类型；必须为 REG_DWORD。</summary>
    public string? Type { get; set; }

    /// <summary>目标值（十进制文本）。</summary>
    public string? Value { get; set; }

    /// <summary>说明。</summary>
    public string? Note { get; set; }
}

/// <summary>注册表值项。</summary>
public sealed class DebloatRegistryItem
{
    /// <summary>标识（小写字母、数字、点、下划线、连字符）。</summary>
    public string? Id { get; set; }

    /// <summary>注册表根；必须为 HKLM。</summary>
    public string? Hive { get; set; }

    /// <summary>注册表键路径。</summary>
    public string? Key { get; set; }

    /// <summary>值名称。</summary>
    public string? Name { get; set; }

    /// <summary>值类型（REG_SZ / REG_EXPAND_SZ / REG_DWORD / REG_QWORD）。</summary>
    public string? Type { get; set; }

    /// <summary>值（DWORD/QWORD 为十进制或 0x 十六进制文本）。</summary>
    public string? Value { get; set; }

    /// <summary>分组（系统优化段多选单位；optimizations.registryValues 必填）。</summary>
    public string? Group { get; set; }

    /// <summary>说明。</summary>
    public string? Description { get; set; }
}

/// <summary>服务启动类型项。</summary>
public sealed class DebloatServiceItem
{
    /// <summary>标识。</summary>
    public string? Id { get; set; }

    /// <summary>服务名称。</summary>
    public string? Name { get; set; }

    /// <summary>目标启动类型（automatic / manual / disabled）。</summary>
    public string? Startup { get; set; }

    /// <summary>是否强制写入（即使受保护）。</summary>
    public bool? Force { get; set; }

    /// <summary>该服务可能不存在（如 Win11 专属）。</summary>
    public bool? Optional { get; set; }

    /// <summary>说明。</summary>
    public string? Note { get; set; }
}

/// <summary>计划任务项。</summary>
public sealed class DebloatScheduledTaskItem
{
    /// <summary>标识。</summary>
    public string? Id { get; set; }

    /// <summary>任务路径（必须以反斜杠开头）。</summary>
    public string? Path { get; set; }

    /// <summary>动作；必须为 disable。</summary>
    public string? Action { get; set; }

    /// <summary>分组（界面多选单位；必填）。</summary>
    public string? Group { get; set; }
}

/// <summary>Debloat 负载编码（camelCase Base64）。</summary>
public static class DebloatJson
{
    /// <summary>负载序列化选项。</summary>
    public static readonly JsonSerializerOptions PayloadOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>把匿名负载编码为 Base64（UTF-8 JSON）。</summary>
    /// <param name="payload">匿名负载对象。</param>
    /// <returns>Base64 文本。</returns>
    public static string Encode(object payload)
        => Convert.ToBase64String(
            System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, PayloadOptions)));
}
