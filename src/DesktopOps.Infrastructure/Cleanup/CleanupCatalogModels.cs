namespace DesktopOps.Infrastructure.Cleanup;

/// <summary>清理清单加载或校验失败。</summary>
public sealed class CleanupCatalogException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="manifestFile">出错的清单文件。</param>
    /// <param name="message">失败说明。</param>
    public CleanupCatalogException(string manifestFile, string message)
        : base(string.IsNullOrEmpty(manifestFile) ? message : $"{manifestFile}: {message}")
        => ManifestFile = manifestFile;

    /// <summary>出错的清单文件。</summary>
    public string ManifestFile { get; }
}

/// <summary>垃圾清理清单（manifests/cleanup/*.yaml）。</summary>
public sealed class CleanupCatalog
{
    /// <summary>架构版本；必须为 1。</summary>
    public int SchemaVersion { get; set; }

    /// <summary>清单类型；必须为 cleanup.catalog。</summary>
    public string? Kind { get; set; }

    /// <summary>元数据。</summary>
    public CleanupCatalogMetadata? Metadata { get; set; }

    /// <summary>清理分组。</summary>
    public List<CleanupGroup> Groups { get; set; } = [];

    /// <summary>枚举全部清理项。</summary>
    /// <returns>按清单顺序排列的清理项。</returns>
    public IEnumerable<CleanupItem> AllItems() => Groups.SelectMany(group => group.Items);
}

/// <summary>清理清单元数据。</summary>
public sealed class CleanupCatalogMetadata
{
    /// <summary>清单标识。</summary>
    public string? Id { get; set; }

    /// <summary>显示名称。</summary>
    public string? DisplayName { get; set; }

    /// <summary>说明。</summary>
    public string? Description { get; set; }

    /// <summary>数据来源署名。</summary>
    public string? Attribution { get; set; }
}

/// <summary>清理分组。</summary>
public sealed class CleanupGroup
{
    /// <summary>分组标识。</summary>
    public string? Id { get; set; }

    /// <summary>分组名称。</summary>
    public string? Name { get; set; }

    /// <summary>分组内清理项。</summary>
    public List<CleanupItem> Items { get; set; } = [];
}

/// <summary>单个清理项。</summary>
public sealed class CleanupItem
{
    /// <summary>清理项标识（跨清单唯一）。</summary>
    public string? Id { get; set; }

    /// <summary>清理项名称。</summary>
    public string? Name { get; set; }

    /// <summary>清理范围说明。</summary>
    public string? Description { get; set; }

    /// <summary>风险等级：low / medium / high。</summary>
    public string? RiskLevel { get; set; }

    /// <summary>是否需要显式二次确认。</summary>
    public bool RequiresConfirmation { get; set; }

    /// <summary>扫描后是否默认勾选。</summary>
    public bool DefaultSelected { get; set; }

    /// <summary>恢复说明。</summary>
    public string? Recovery { get; set; }

    /// <summary>适用条件（可选）。</summary>
    public CleanupCondition? Condition { get; set; }

    /// <summary>执行操作列表。</summary>
    public List<CleanupOperation> Operations { get; set; } = [];
}

/// <summary>清理项适用条件。</summary>
public sealed class CleanupCondition
{
    /// <summary>条件类型：os / file / and / or / not。</summary>
    public string? Kind { get; set; }

    /// <summary>os 条件比较符：=、&lt;、&lt;=、&gt;、&gt;=、&lt;&gt;；空字符串视为 =。</summary>
    public string? Op { get; set; }

    /// <summary>os 条件版本号（如 6.1、10.0.22000）。</summary>
    public string? Version { get; set; }

    /// <summary>file 条件路径（支持 %变量%）。</summary>
    public string? Path { get; set; }

    /// <summary>and / or / not 的子条件。</summary>
    public List<CleanupCondition> Children { get; set; } = [];
}

/// <summary>单条清理操作。</summary>
public sealed class CleanupOperation
{
    /// <summary>操作类型：folderContents / file / recycleBin / command / shellNewOrphans / restorePointsKeepLatest / thisPcNamespaceLinks / pythonScript。</summary>
    public string? Kind { get; set; }

    /// <summary>pythonScript 的脚本相对路径（相对 manifests/cleanup/scripts）。</summary>
    public string? Script { get; set; }

    /// <summary>folderContents / file 的目标路径（支持 %变量%；file 的末段可含通配符）。</summary>
    public string? Path { get; set; }

    /// <summary>folderContents / file 的文件名通配模式；为空时默认 *。</summary>
    public List<string>? Include { get; set; }

    /// <summary>folderContents / file 排除的文件名通配模式。</summary>
    public List<string>? Exclude { get; set; }

    /// <summary>folderContents 是否递归子目录。</summary>
    public bool Recurse { get; set; } = true;

    /// <summary>仅清理早于该小时数的文件（0 表示不限制）。</summary>
    public int MinAgeHours { get; set; }

    /// <summary>command 的可执行文件名（允许清单内）。</summary>
    public string? FileName { get; set; }

    /// <summary>command 参数列表。</summary>
    public List<string>? Args { get; set; }

    /// <summary>command 可接受的退出码；为空时仅 0。</summary>
    public List<int>? OkExitCodes { get; set; }

    /// <summary>command 超时分钟数。</summary>
    public int TimeoutMinutes { get; set; } = 30;

    /// <summary>shellNewOrphans 的注册表根（HKLM / HKCU）。</summary>
    public string? Hive { get; set; }

    /// <summary>shellNewOrphans 的起始子键；默认 Software\Classes。</summary>
    public string? RootKey { get; set; }
}
