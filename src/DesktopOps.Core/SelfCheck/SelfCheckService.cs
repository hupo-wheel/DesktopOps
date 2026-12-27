using System.Globalization;
using DesktopOps.Core.Logging;

namespace DesktopOps.Core.SelfCheck;

/// <summary>根据系统事实评估启动条件；不直接访问系统。</summary>
public sealed class SelfCheckService : ISelfCheckService
{
    /// <summary>支持的最低 Windows 构建号（Windows 10 1809；受 WinUI 3 / Windows App SDK 下限约束）。</summary>
    public const int MinimumWindowsBuild = 17763;

    /// <summary>支持的最低 .NET 主版本。</summary>
    public const int MinimumDotNetMajorVersion = 10;

    /// <summary>缓存盘建议的最低可用空间。</summary>
    public const long RecommendedCacheFreeBytes = 10L * 1024 * 1024 * 1024;

    /// <summary>缓存盘允许继续运行的最低可用空间。</summary>
    public const long MinimumCacheFreeBytes = 2L * 1024 * 1024 * 1024;

    private readonly ISelfCheckProbe _probe;
    private readonly IStructuredLogger? _logger;

    /// <summary>创建启动自检服务。</summary>
    /// <param name="probe">系统事实采集器。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    public SelfCheckService(ISelfCheckProbe probe, IStructuredLogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(probe);
        _probe = probe;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<SelfCheckReport> RunAsync(
        SelfCheckOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        await LogAsync(
            LogLevel.Information,
            "selfcheck.started",
            new Dictionary<string, object?>
            {
                ["cacheDirectory"] = options.CacheDirectory,
                ["logDirectory"] = options.LogDirectory
            }).ConfigureAwait(false);

        var facts = await _probe.CollectAsync(options, cancellationToken).ConfigureAwait(false);
        var report = new SelfCheckReport(DateTimeOffset.UtcNow, Evaluate(facts));

        await LogAsync(
            report.FailCount > 0 ? LogLevel.Error : report.WarningCount > 0 ? LogLevel.Warning : LogLevel.Information,
            "selfcheck.completed",
            new Dictionary<string, object?>
            {
                ["pass"] = report.PassCount,
                ["warning"] = report.WarningCount,
                ["fail"] = report.FailCount,
                ["overall"] = report.OverallSeverity.ToString()
            }).ConfigureAwait(false);

        return report;
    }

    private static List<SelfCheckItem> Evaluate(SystemCheckFacts facts)
    {
        var items = new List<SelfCheckItem>
        {
            new(
                "os",
                "操作系统",
                facts.OsBuild >= MinimumWindowsBuild ? SelfCheckSeverity.Pass : SelfCheckSeverity.Fail,
                string.Format(
                    CultureInfo.CurrentCulture,
                    "{0}；Build {1}，最低要求 {2}。",
                    facts.OsDescription,
                    facts.OsBuild,
                    MinimumWindowsBuild)),
            new(
                "architecture",
                "64 位系统",
                facts.Is64BitOperatingSystem ? SelfCheckSeverity.Pass : SelfCheckSeverity.Fail,
                facts.Is64BitOperatingSystem ? "当前系统为 64 位。" : "当前系统不是 64 位，无法运行目标程序。"),
            new(
                "elevation",
                "管理员权限",
                facts.IsElevated ? SelfCheckSeverity.Pass : SelfCheckSeverity.Fail,
                facts.IsElevated
                    ? "当前进程具有管理员权限。"
                    : "当前进程不是管理员；请通过应用清单或 UAC 以管理员身份启动。"),
            new(
                "dism",
                "DISM 工具",
                facts.IsDismPresent ? SelfCheckSeverity.Pass : SelfCheckSeverity.Fail,
                facts.IsDismPresent ? "系统目录中存在 dism.exe。" : "系统目录中未找到 dism.exe，无法读取镜像索引。"),
            new(
                "dotnet",
                ".NET 运行时",
                facts.DotNetMajorVersion >= MinimumDotNetMajorVersion
                    ? SelfCheckSeverity.Pass
                    : SelfCheckSeverity.Fail,
                string.Format(
                    CultureInfo.CurrentCulture,
                    "当前 .NET 主版本 {0}，最低要求 {1}。",
                    facts.DotNetMajorVersion,
                    MinimumDotNetMajorVersion)),
            CreateDiskItem(facts),
            new(
                "cache-writable",
                "缓存目录可写",
                facts.CacheDirectoryWritable ? SelfCheckSeverity.Pass : SelfCheckSeverity.Fail,
                facts.CacheDirectoryWritable
                    ? $"可写：{facts.CacheDirectory}"
                    : $"不可写：{facts.CacheDirectory}"),
            new(
                "log-writable",
                "日志目录可写",
                facts.LogDirectoryWritable ? SelfCheckSeverity.Pass : SelfCheckSeverity.Fail,
                facts.LogDirectoryWritable
                    ? $"可写：{facts.LogDirectory}"
                    : $"不可写：{facts.LogDirectory}"),
            new(
                "network",
                "网络适配器",
                facts.OperationalNetworkAdapters > 0 ? SelfCheckSeverity.Pass : SelfCheckSeverity.Warning,
                facts.OperationalNetworkAdapters > 0
                    ? $"检测到 {facts.OperationalNetworkAdapters} 个处于启用状态的网络适配器。"
                    : "未检测到已启用的网络适配器；本地/SMB 离线源仍可使用，HTTP 源不可用。")
        };

        return items;
    }

    private static SelfCheckItem CreateDiskItem(SystemCheckFacts facts)
    {
        if (facts.CacheDriveFreeBytes <= 0)
        {
            return new SelfCheckItem(
                "disk-space",
                "缓存磁盘空间",
                SelfCheckSeverity.Fail,
                $"无法读取缓存目录所在磁盘的可用空间：{facts.CacheDirectory}");
        }

        if (facts.CacheDriveFreeBytes < MinimumCacheFreeBytes)
        {
            return new SelfCheckItem(
                "disk-space",
                "缓存磁盘空间",
                SelfCheckSeverity.Fail,
                string.Format(
                    CultureInfo.CurrentCulture,
                    "缓存盘仅剩 {0}，低于最低要求 {1}。",
                    FormatBytes(facts.CacheDriveFreeBytes),
                    FormatBytes(MinimumCacheFreeBytes)));
        }

        if (facts.CacheDriveFreeBytes < RecommendedCacheFreeBytes)
        {
            return new SelfCheckItem(
                "disk-space",
                "缓存磁盘空间",
                SelfCheckSeverity.Warning,
                string.Format(
                    CultureInfo.CurrentCulture,
                    "缓存盘可用 {0}，建议至少保留 {1}。",
                    FormatBytes(facts.CacheDriveFreeBytes),
                    FormatBytes(RecommendedCacheFreeBytes)));
        }

        return new SelfCheckItem(
            "disk-space",
            "缓存磁盘空间",
            SelfCheckSeverity.Pass,
            string.Format(
                CultureInfo.CurrentCulture,
                "缓存盘可用 {0}，满足建议值 {1}。",
                FormatBytes(facts.CacheDriveFreeBytes),
                FormatBytes(RecommendedCacheFreeBytes)));
    }

    private static string FormatBytes(long bytes)
    {
        const double Gib = 1024d * 1024d * 1024d;
        const double Mib = 1024d * 1024d;
        return bytes >= Gib
            ? string.Format(CultureInfo.CurrentCulture, "{0:F1} GB", bytes / Gib)
            : string.Format(CultureInfo.CurrentCulture, "{0:F0} MB", bytes / Mib);
    }

    private Task LogAsync(
        LogLevel level,
        string message,
        IReadOnlyDictionary<string, object?>? properties = null,
        string? exception = null)
        => _logger?.LogAsync(
            LogEntry.Create(level, message, null, properties, exception),
            CancellationToken.None) ?? Task.CompletedTask;
}
