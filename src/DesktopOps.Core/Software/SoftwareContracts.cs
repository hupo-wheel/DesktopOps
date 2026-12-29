namespace DesktopOps.Core.Software;

/// <summary>软件安装阶段；数值越小安装越早。</summary>
public static class SoftwarePhases
{
    public const int Runtime = 0;
    public const int EnspPrerequisite = 1;
    public const int OpenSource = 2;
    public const int Vendor = 3;
    public const int Optional = 4;
    public const int Ensp = 5;
    public const int Development = 6;
    public const int DependencyTail = 7;

    /// <summary>获取阶段默认显示名（清单可覆盖）。</summary>
    public static string GetDefaultName(int phase) => phase switch
    {
        Runtime => "P0 运行库",
        EnspPrerequisite => "P1 eNSP 前置依赖",
        OpenSource => "P2 开源软件与音视频替代",
        Vendor => "P3 商业/厂商客户端",
        Optional => "P3.5 可选项",
        Ensp => "P4 eNSP 本体",
        Development => "P5 开发大类",
        DependencyTail => "P6 依赖收尾",
        _ => "P" + phase.ToString(System.Globalization.CultureInfo.InvariantCulture)
    };
}

/// <summary>软件目录中的一项可安装软件。</summary>
public sealed record SoftwareCatalogItem(
    string Id,
    string Name,
    string Publisher,
    string Version,
    string Category,
    string Description,
    string Source)
{
    /// <summary>界面子分组（如“远程连接”“听歌软件”）。</summary>
    public string Group { get; init; } = string.Empty;

    /// <summary>安装阶段序号。</summary>
    public int Phase { get; init; }

    /// <summary>阶段显示名。</summary>
    public string PhaseName { get; init; } = string.Empty;

    /// <summary>是否默认勾选；开发工具一律为 false。</summary>
    public bool DefaultSelected { get; init; }

    /// <summary>互斥单选组；同组最多选一个。</summary>
    public string? SelectionGroup { get; init; }

    /// <summary>直接依赖的软件标识。</summary>
    public IReadOnlyList<string> DependsOn { get; init; } = Array.Empty<string>();

    /// <summary>勾选这些软件时默认随带（可取消）。</summary>
    public IReadOnlyList<string> AutoSelectWith { get; init; } = Array.Empty<string>();

    /// <summary>是否要求管理员权限。</summary>
    public bool RequiresAdmin { get; init; }

    /// <summary>是否属于开发工具（默认不勾选，排在最后）。</summary>
    public bool IsDeveloperTool { get; init; }

    /// <summary>下载来源类型（githubRelease/direct/winget/command/manual）。</summary>
    public string DownloadKind { get; init; } = string.Empty;

    /// <summary>安装方式（exe/msi/msix/winget/command/uvTool/manual）。</summary>
    public string InstallKind { get; init; } = string.Empty;

    /// <summary>是否需要用户手动从官方页面下载。</summary>
    public bool ManualDownload { get; init; }

    /// <summary>官方入口地址（手动下载/打开页面时使用）。</summary>
    public string ManualUrl { get; init; } = string.Empty;

    /// <summary>winget 包标识（用于查询最新版本）。</summary>
    public string WingetPackageId { get; init; } = string.Empty;

    /// <summary>GitHub 仓库（owner/repo）。</summary>
    public string GitHubRepo { get; init; } = string.Empty;

    /// <summary>GitHub Release 资产匹配正则。</summary>
    public string GitHubAssetRegex { get; init; } = string.Empty;

    /// <summary>direct 下载地址（用于从地址提取版本号）。</summary>
    public string DownloadUrl { get; init; } = string.Empty;

    /// <summary>已安装检测的显示名正则（清单 detect.displayNamePatterns）。</summary>
    public IReadOnlyList<string> DetectionDisplayNamePatterns { get; init; } = Array.Empty<string>();

    /// <summary>已安装检测的发行者正则（清单 detect.publisherPatterns）。</summary>
    public IReadOnlyList<string> DetectionPublisherPatterns { get; init; } = Array.Empty<string>();

    /// <summary>MSIX/Appx 包名（清单 detect.appxName）。</summary>
    public string DetectionAppxName { get; init; } = string.Empty;

    /// <summary>CLI 工具安装产物路径（清单 detect.filePaths，支持环境变量）。</summary>
    public IReadOnlyList<string> DetectionFilePaths { get; init; } = Array.Empty<string>();

    /// <summary>显式包管理器卸载类型（pip / uvTool；为空表示走 Windows 卸载通道或不提供卡片自动卸载）。</summary>
    public string UninstallKind { get; init; } = string.Empty;

    /// <summary>包管理器卸载的包名。</summary>
    public string UninstallPackageName { get; init; } = string.Empty;

    /// <summary>是否由卡片提供自动卸载：包管理器卸载或常规注册表/Appx 条目支持；仅靠 filePaths 检测且未声明包卸载的条目（如 Scoop 本体）不自动卸。</summary>
    public bool SupportsCardUninstall => !string.IsNullOrWhiteSpace(UninstallKind) || DetectionFilePaths.Count == 0;

    /// <summary>包管理器卸载命令的展示文本（用于确认弹窗）。</summary>
    public string UninstallCommandText => UninstallKind.ToLowerInvariant() switch
    {
        "pip" => $"python -m pip uninstall -y {UninstallPackageName}",
        "uvtool" => $"uv tool uninstall {UninstallPackageName}",
        _ => string.Empty
    };

    /// <summary>装后处理摘要（改源、补全、快捷方式重命名），用于 dry-run 与确认弹窗展示。</summary>
    public string PostInstallSummary { get; init; } = string.Empty;
}

/// <summary>软件目录查询结果。</summary>
public sealed record SoftwareCatalogResult(
    bool Available,
    string Message,
    IReadOnlyList<SoftwareCatalogItem> Items);

/// <summary>一次单包安装请求（保留给简单调用方）。</summary>
public sealed record SoftwareInstallRequest(string PackageId, string Source, bool Silent = true);

/// <summary>一次选择安装请求。</summary>
/// <param name="SelectedIds">用户勾选的软件标识。</param>
/// <param name="ExcludedIds">显式取消的软件标识（用于取消自动随带项）。</param>
/// <param name="DryRun">true 时只生成计划，不下载、不执行。</param>
public sealed record SoftwareSelectionRequest(
    IReadOnlyList<string> SelectedIds,
    IReadOnlyList<string>? ExcludedIds = null,
    bool DryRun = true)
{
    /// <summary>用户为本地来源软件指定的安装包路径（软件标识 → 本地文件路径）。</summary>
    public IReadOnlyDictionary<string, string> UserProvidedFiles { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>安装计划中的单个步骤。</summary>
public sealed record SoftwarePlanStep(
    string PackageId,
    string Name,
    int Phase,
    string PhaseName,
    string Group,
    string Action,
    string DownloadKind,
    string InstallKind,
    string SourceSummary,
    bool IsDeveloperTool,
    string Note);

/// <summary>软件安装计划（dry-run 输出）。</summary>
public sealed record SoftwareInstallPlan(
    bool Valid,
    string Message,
    IReadOnlyList<string> SelectedIds,
    IReadOnlyList<SoftwarePlanStep> Steps,
    IReadOnlyList<string> Warnings);

/// <summary>软件安装进度。</summary>
public sealed record SoftwareInstallProgress(
    string PackageId,
    string PackageName,
    string Stage,
    double? Percent,
    string Message);

/// <summary>单个软件的执行结果。</summary>
public sealed record SoftwareStepResult(
    string PackageId,
    string Name,
    bool Succeeded,
    bool Skipped,
    bool RebootRequired,
    string Message);

/// <summary>单包下载结果（仅下载，不安装）。</summary>
public sealed record SoftwareDownloadResult(bool Succeeded, string Message)
{
    /// <summary>软件标识。</summary>
    public string PackageId { get; init; } = string.Empty;

    /// <summary>软件名称。</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>下载得到的本地安装包路径（无需预下载的条目为空）。</summary>
    public string? FilePath { get; init; }

    /// <summary>是否需人工打开官方页面处理。</summary>
    public bool Manual { get; init; }

    /// <summary>官方入口地址。</summary>
    public string? ManualUrl { get; init; }

    /// <summary>是否跳过下载（winget/官方命令/人工入口）。</summary>
    public bool Skipped { get; init; }
}

/// <summary>一次软件安装结果。</summary>
public sealed record SoftwareInstallResult(bool Succeeded, string Message)
{
    /// <summary>逐项结果。</summary>
    public IReadOnlyList<SoftwareStepResult> Steps { get; init; } = Array.Empty<SoftwareStepResult>();

    /// <summary>是否为 dry-run。</summary>
    public bool DryRun { get; init; }

    /// <summary>是否建议重启。</summary>
    public bool RebootRequired { get; init; }
}

/// <summary>软件目录提供程序接口。</summary>
public interface ISoftwareCatalogProvider
{
    /// <summary>获取可安装软件目录。</summary>
    Task<SoftwareCatalogResult> GetCatalogAsync(CancellationToken cancellationToken = default);
}

/// <summary>软件安装计划生成接口。</summary>
public interface ISoftwarePlanner
{
    /// <summary>根据勾选生成有序安装计划。</summary>
    Task<SoftwareInstallPlan> PlanAsync(
        SoftwareSelectionRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>软件安装执行接口。</summary>
public interface ISoftwareInstallService
{
    /// <summary>按单个软件标识安装（dry-run 由调用方在确认后决定）。</summary>
    Task<SoftwareInstallResult> InstallAsync(
        SoftwareInstallRequest request,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>按勾选生成计划并执行；DryRun=true 时只返回计划，不下载不安装。</summary>
    Task<SoftwareInstallResult> InstallSelectionAsync(
        SoftwareSelectionRequest request,
        IProgress<SoftwareInstallProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>只自动下载单个软件包（不安装）；winget/命令/人工条目返回跳过状态。</summary>
    Task<SoftwareDownloadResult> DownloadPackageAsync(
        string packageId,
        string? userProvidedFile = null,
        IProgress<SoftwareInstallProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>安装单个软件（可传入已下载的安装包路径，由用户点击按钮触发）。</summary>
    Task<SoftwareStepResult> InstallPackageAsync(
        string packageId,
        string? downloadedPath = null,
        IProgress<SoftwareInstallProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>单个软件的安装状态与版本信息。</summary>
/// <param name="PackageId">清单中的软件标识。</param>
/// <param name="IsInstalled">本机是否已安装。</param>
/// <param name="InstalledVersion">本机已安装版本（未知时为空）。</param>
/// <param name="LatestVersion">当前可获得的最新版本（未知时为空）。</param>
/// <param name="InstalledDisplayName">检测到的系统和程序名称。</param>
public sealed record SoftwarePackageStatus(
    string PackageId,
    bool IsInstalled,
    string? InstalledVersion,
    string? LatestVersion,
    string? InstalledDisplayName = null);

/// <summary>软件状态检测结果。</summary>
public sealed record SoftwareInspectionResult(
    bool Succeeded,
    string Message,
    IReadOnlyList<SoftwarePackageStatus> Packages);

/// <summary>卸载执行结果。</summary>
/// <param name="Succeeded">卸载流程是否成功启动/完成。</param>
/// <param name="Uninstalled">是否已确认卸载并刷新状态（MSIX 自动卸载为 true；交互式卸载向导弹出后为 false）。</param>
/// <param name="Message">结果说明。</param>
public sealed record SoftwareUninstallResult(
    bool Succeeded,
    bool Uninstalled,
    string Message);

/// <summary>本机已安装软件检测与卸载接口。</summary>
public interface ISoftwareStatusService
{
    /// <summary>检测全部软件的本机安装状态与最新版本。</summary>
    Task<SoftwareInspectionResult> InspectAsync(CancellationToken cancellationToken = default);

    /// <summary>卸载指定软件：优先按清单声明的包管理器规则或 Windows 注册表/Appx 卸载通道执行。</summary>
    Task<SoftwareUninstallResult> UninstallAsync(string packageId, CancellationToken cancellationToken = default);
}
