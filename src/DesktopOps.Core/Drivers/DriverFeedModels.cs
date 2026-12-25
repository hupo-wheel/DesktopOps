namespace DesktopOps.Core.Drivers;

/// <summary>驱动来源类型；声明顺序即优先级（厂商官方 &gt; 微软更新目录 &gt; Windows Update）。</summary>
public enum DriverFeedSource
{
    /// <summary>厂商官方来源。</summary>
    Vendor = 0,

    /// <summary>微软更新目录。</summary>
    UpdateCatalog = 1,

    /// <summary>Windows Update 只读搜索结果。</summary>
    WindowsUpdate = 2
}

/// <summary>官方驱动源查询输入。</summary>
public sealed record DriverFeedQuery(
    string HardwareId,
    string? InfName,
    string? Provider,
    string? DeviceClass,
    string? Architecture,
    string BackupVersion,
    string? BackupDriverDate);

/// <summary>来源返回的官方候选版本。</summary>
public sealed record DriverFeedEntry(
    DriverFeedSource Source,
    string ProviderId,
    string Title,
    string Version,
    string? ReleaseDate,
    IReadOnlyList<string> HardwareIds,
    bool IsSigned,
    string? DownloadUrl,
    string? ExpectedSha256,
    long? ExpectedSizeBytes,
    string? ManifestEntryId,
    string? UpdateId = null,
    string? DriverClass = null);

/// <summary>单个来源查询结果。</summary>
public sealed record DriverFeedResult(
    DriverFeedSource Source,
    string ProviderId,
    bool Succeeded,
    IReadOnlyList<DriverFeedEntry> Entries,
    string? ErrorCode,
    string? Message)
{
    /// <summary>构造成功结果。</summary>
    public static DriverFeedResult Ok(DriverFeedSource source, string providerId, IReadOnlyList<DriverFeedEntry> entries)
        => new(source, providerId, true, entries, null, null);

    /// <summary>构造失败结果（调用方回退备份）。</summary>
    public static DriverFeedResult Fail(DriverFeedSource source, string providerId, string errorCode, string message)
        => new(source, providerId, false, [], errorCode, message);
}

/// <summary>驱动来源与下载开关（默认全部关闭/保守，行为与升级前一致）。</summary>
public sealed record DriverFeedOptions
{
    /// <summary>是否允许下载厂商/目录驱动；默认 false。</summary>
    public bool AllowVendorDriverDownload { get; init; }

    /// <summary>完全离线：跳过所有网络比对，只用备份驱动；默认 false。</summary>
    public bool OfflineMode { get; init; }

    /// <summary>是否允许 Windows Update 查询与首登更新（系统优化关闭驱动更新时为 false）。</summary>
    public bool AllowWindowsUpdateDrivers { get; init; } = true;

    /// <summary>单次下载超时。</summary>
    public TimeSpan DownloadTimeout { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>失败重试次数上限（不含首次）。</summary>
    public int MaxRetries { get; init; } = 2;

    /// <summary>重试基础退避时间（按 2^n 指数退避）。</summary>
    public TimeSpan RetryBackoff { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>响应体大小上限（字节）。</summary>
    public long MaxDownloadBytes { get; init; } = 512L * 1024 * 1024;

    /// <summary>允许下载/访问的 HTTPS 域名白名单（精确匹配或后缀 .domain）。</summary>
    public IReadOnlyList<string> AllowedHosts { get; init; } = [];
}
