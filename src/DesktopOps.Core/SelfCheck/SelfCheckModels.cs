namespace DesktopOps.Core.SelfCheck;

/// <summary>自检项严重级别。</summary>
public enum SelfCheckSeverity
{
    /// <summary>检查通过。</summary>
    Pass,

    /// <summary>可以继续，但需要关注。</summary>
    Warning,

    /// <summary>不满足运行条件。</summary>
    Fail
}

/// <summary>自检涉及的本地目录。</summary>
/// <param name="CacheDirectory">镜像缓存根目录。</param>
/// <param name="LogDirectory">日志目录。</param>
public sealed record SelfCheckOptions(string CacheDirectory, string LogDirectory);

/// <summary>启动自检使用到的只读系统事实。</summary>
/// <param name="OsBuild">Windows 构建号。</param>
/// <param name="OsDescription">操作系统描述。</param>
/// <param name="Is64BitOperatingSystem">是否为 64 位操作系统。</param>
/// <param name="IsElevated">当前进程是否具有管理员权限。</param>
/// <param name="IsDismPresent">系统目录中是否存在 dism.exe。</param>
/// <param name="DotNetMajorVersion">当前 .NET 主版本。</param>
/// <param name="CacheDriveFreeBytes">缓存目录所在磁盘可用空间（字节）。</param>
/// <param name="CacheDirectoryWritable">缓存目录是否可写。</param>
/// <param name="LogDirectoryWritable">日志目录是否可写。</param>
/// <param name="OperationalNetworkAdapters">处于启用状态的物理/虚拟网络适配器数量。</param>
/// <param name="CacheDirectory">缓存目录。</param>
/// <param name="LogDirectory">日志目录。</param>
public sealed record SystemCheckFacts(
    int OsBuild,
    string OsDescription,
    bool Is64BitOperatingSystem,
    bool IsElevated,
    bool IsDismPresent,
    int DotNetMajorVersion,
    long CacheDriveFreeBytes,
    bool CacheDirectoryWritable,
    bool LogDirectoryWritable,
    int OperationalNetworkAdapters,
    string CacheDirectory,
    string LogDirectory);

/// <summary>单项自检结果。</summary>
/// <param name="Id">稳定的检查标识，便于日志与后续自动化。</param>
/// <param name="Title">显示名称。</param>
/// <param name="Severity">结果级别。</param>
/// <param name="Detail">结果说明。</param>
public sealed record SelfCheckItem(
    string Id,
    string Title,
    SelfCheckSeverity Severity,
    string Detail);

/// <summary>一次启动自检的完整结果。</summary>
/// <param name="CompletedAt">完成时间。</param>
/// <param name="Items">检查项。</param>
public sealed record SelfCheckReport(
    DateTimeOffset CompletedAt,
    IReadOnlyList<SelfCheckItem> Items)
{
    /// <summary>通过项数量。</summary>
    public int PassCount => Items.Count(item => item.Severity == SelfCheckSeverity.Pass);

    /// <summary>警告项数量。</summary>
    public int WarningCount => Items.Count(item => item.Severity == SelfCheckSeverity.Warning);

    /// <summary>失败项数量。</summary>
    public int FailCount => Items.Count(item => item.Severity == SelfCheckSeverity.Fail);

    /// <summary>整体级别：存在失败时为失败，否则存在警告时为警告。</summary>
    public SelfCheckSeverity OverallSeverity
        => FailCount > 0
            ? SelfCheckSeverity.Fail
            : WarningCount > 0
                ? SelfCheckSeverity.Warning
                : SelfCheckSeverity.Pass;
}

/// <summary>采集本机自检事实。实现应避免对系统做持久性修改。</summary>
public interface ISelfCheckProbe
{
    /// <summary>采集自检事实。</summary>
    /// <param name="options">涉及的目录。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>系统事实。</returns>
    Task<SystemCheckFacts> CollectAsync(
        SelfCheckOptions options,
        CancellationToken cancellationToken = default);
}

/// <summary>启动自检服务。</summary>
public interface ISelfCheckService
{
    /// <summary>执行自检并返回结果。</summary>
    /// <param name="options">涉及的目录。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>自检报告。</returns>
    Task<SelfCheckReport> RunAsync(
        SelfCheckOptions options,
        CancellationToken cancellationToken = default);
}
