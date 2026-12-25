namespace DesktopOps.Infrastructure.Tools;

/// <summary>小工具清单加载或校验失败。</summary>
public sealed class ToolCatalogException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="manifestFile">出错的清单文件。</param>
    /// <param name="message">失败说明。</param>
    public ToolCatalogException(string manifestFile, string message)
        : base(string.IsNullOrEmpty(manifestFile) ? message : $"{manifestFile}: {message}")
        => ManifestFile = manifestFile;

    /// <summary>出错的清单文件。</summary>
    public string ManifestFile { get; }
}

/// <summary>小工具清单（manifests/tools/*.yaml）。</summary>
public sealed class ToolCatalog
{
    /// <summary>架构版本；必须为 1。</summary>
    public int SchemaVersion { get; set; }

    /// <summary>清单类型；必须为 tool.catalog。</summary>
    public string? Kind { get; set; }

    /// <summary>元数据。</summary>
    public ToolCatalogMetadata? Metadata { get; set; }

    /// <summary>声明的小工具列表；允许为空（接口预留阶段）。</summary>
    public List<ToolManifestItem> Tools { get; set; } = [];

    /// <summary>GitHub 下载镜像策略（复用软件下载的 routePolicy 结构）。</summary>
    public Software.RoutePolicySection? RoutePolicy { get; set; }
}

/// <summary>小工具清单元数据。</summary>
public sealed class ToolCatalogMetadata
{
    /// <summary>清单标识。</summary>
    public string? Id { get; set; }

    /// <summary>显示名称。</summary>
    public string? DisplayName { get; set; }

    /// <summary>说明。</summary>
    public string? Description { get; set; }
}

/// <summary>清单中的单个小工具条目。</summary>
public sealed class ToolManifestItem
{
    /// <summary>跨清单唯一的工具标识。</summary>
    public string? Id { get; set; }

    /// <summary>显示名称。</summary>
    public string? Name { get; set; }

    /// <summary>功能说明。</summary>
    public string? Description { get; set; }

    /// <summary>处理器类型（与 IToolHandler.Kind 对应）。</summary>
    public string? Kind { get; set; }

    /// <summary>界面分组。</summary>
    public string? Group { get; set; }

    /// <summary>风险等级：low / medium / high。</summary>
    public string? RiskLevel { get; set; }

    /// <summary>是否需要显式二次确认。</summary>
    public bool RequiresConfirmation { get; set; }

    /// <summary>是否支持 dry-run；必须为 true（缺省即 true）。</summary>
    public bool SupportsDryRun { get; set; } = true;

    /// <summary>回滚/恢复说明。</summary>
    public string? Recovery { get; set; }

    /// <summary>kind=python 时的脚本相对路径（相对 manifests/tools/scripts）。</summary>
    public string? Script { get; set; }

    /// <summary>传给工具或脚本的参数。</summary>
    public List<string>? Args { get; set; }

    /// <summary>执行超时（分钟，1..240）；缺省 10。</summary>
    public int TimeoutMinutes { get; set; } = 10;

    /// <summary>来源/项目说明。</summary>
    public string? Source { get; set; }

    /// <summary>许可证说明。</summary>
    public string? License { get; set; }

    /// <summary>版本说明。</summary>
    public string? Version { get; set; }

    /// <summary>官方页面地址（HTTPS）。</summary>
    public string? Homepage { get; set; }

    /// <summary>kind=link 时打开的地址（HTTPS）。</summary>
    public string? Url { get; set; }

    /// <summary>kind=download-install 时的安装包下载地址（HTTPS）。</summary>
    public string? DownloadUrl { get; set; }

    /// <summary>kind=download-install 时安装包的 SHA256（64 位十六进制）。</summary>
    public string? Sha256 { get; set; }

    /// <summary>kind=download-install 时的安装包文件名。</summary>
    public string? FileName { get; set; }

    /// <summary>kind=download-install 时传给安装程序的参数；为空表示交互安装。</summary>
    public List<string>? InstallArgs { get; set; }

    /// <summary>状态探测标识。</summary>
    public string? Detect { get; set; }

    /// <summary>与之互斥的小工具 id 列表。</summary>
    public List<string>? ConflictsWith { get; set; }

    /// <summary>主操作按钮文案。</summary>
    public string? ActionLabel { get; set; }
}
