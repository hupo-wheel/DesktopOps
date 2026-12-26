using System.Text;
using System.Text.Json;
using DesktopOps.Core.Images;
using DesktopOps.Infrastructure.Manifests.Debloat;
using DesktopOps.Infrastructure.Optimization;
using DesktopOps.Infrastructure.Pe;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>草稿中的本地账户配置（密码按安全规则不落盘，恢复后需重新输入）。</summary>
public sealed class DeploymentDraftAccount
{
    /// <summary>用户名；留空表示使用内置 Administrator。</summary>
    public string UserName { get; set; } = string.Empty;

    /// <summary>是否加入本机管理员组。</summary>
    public bool AddToAdministrators { get; set; } = true;
}

/// <summary>草稿中的计算机名配置。</summary>
public sealed class DeploymentDraftDeviceName
{
    /// <summary>自定义计算机名；留空表示由系统决定。</summary>
    public string ComputerName { get; set; } = string.Empty;

    /// <summary>是否使用随机计算机名。</summary>
    public bool UseRandomName { get; set; }
}

/// <summary>草稿中的加域配置（域密码按安全规则不落盘，恢复后需重新输入）。</summary>
public sealed class DeploymentDraftDomainJoin
{
    /// <summary>是否启用加域。</summary>
    public bool IsJoinEnabled { get; set; }

    /// <summary>加域方式（DomainJoinMode 枚举名）。</summary>
    public string Mode { get; set; } = "OfflineDjoin";

    /// <summary>域名。</summary>
    public string Domain { get; set; } = string.Empty;

    /// <summary>组织单位 DN；留空表示默认容器。</summary>
    public string OuPath { get; set; } = string.Empty;

    /// <summary>域账号。</summary>
    public string UserName { get; set; } = string.Empty;
}

/// <summary>草稿中的网络配置。</summary>
public sealed class DeploymentDraftNetwork
{
    /// <summary>是否启用静态 IP。</summary>
    public bool IsStaticIpEnabled { get; set; }

    /// <summary>网卡 MAC。</summary>
    public string MacAddress { get; set; } = string.Empty;

    /// <summary>网卡描述。</summary>
    public string AdapterDescription { get; set; } = string.Empty;

    /// <summary>IPv4 地址。</summary>
    public string IpAddress { get; set; } = string.Empty;

    /// <summary>子网掩码。</summary>
    public string SubnetMask { get; set; } = string.Empty;

    /// <summary>默认网关。</summary>
    public string Gateway { get; set; } = string.Empty;

    /// <summary>DNS 来源（DnsSourceMode 枚举名）。</summary>
    public string DnsSource { get; set; } = "Automatic";

    /// <summary>选中的 DNS 预设标识。</summary>
    public string DnsPresetId { get; set; } = "dhcp";

    /// <summary>自定义 DNS 地址；多个用逗号分隔。</summary>
    public string CustomDnsServers { get; set; } = string.Empty;
}

/// <summary>草稿中的系统优化选择（去膨胀清单 + Dism++ 式优化清单 + OEM/免疫开关）。</summary>
public sealed class DeploymentDraftOptimization
{
    /// <summary>去膨胀选择；null 且未配置时按清单默认值解析。</summary>
    public DebloatSelection? Debloat { get; set; }

    /// <summary>系统优化清单选择；null 且未配置时按默认勾选解析，已配置时 null 表示明确全不选。</summary>
    public OptimizeCatalogSelection? Catalog { get; set; }

    /// <summary>是否已在优化页配置过去膨胀选择（兼容旧草稿：false 视为未配置）。</summary>
    public bool DebloatConfigured { get; set; }

    /// <summary>是否已在优化页配置过目录优化选择（兼容旧草稿：false 视为未配置）。</summary>
    public bool CatalogConfigured { get; set; }

    /// <summary>AppX 选择对应的保留策略版本；旧草稿缺省时按新保留名单重新默认全选删除。</summary>
    public string? AppxPolicyVersion { get; set; }

    /// <summary>是否注入 OEM 品牌信息与徽标。</summary>
    public bool OemEnabled { get; set; } = true;

    /// <summary>是否注入流氓软件免疫占位项。</summary>
    public bool ImmunityEnabled { get; set; } = true;
}

/// <summary>部署草稿（持久化到 jobs\{jobId}\draft.json）：新手三步与高级设置共用的唯一事实源。</summary>
public sealed class DeploymentDraft
{
    /// <summary>尚未生成作业时的草稿标识。</summary>
    public const string DefaultJobId = "draft";

    /// <summary>草稿默认引导条目描述。</summary>
    public const string DefaultDescription = PeBootOrchestrator.DefaultDescription;

    /// <summary>草稿默认暂存目录。</summary>
    public const string DefaultStagingDirectory = PeBootOrchestrator.DefaultStagingDirectory;

    /// <summary>作业/草稿标识。</summary>
    public string JobId { get; set; } = DefaultJobId;

    /// <summary>创建时间（UTC）。</summary>
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>最近更新时间（UTC）。</summary>
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>已获取镜像的缓存路径。</summary>
    public string? ImageFilePath { get; set; }

    /// <summary>镜像文件名。</summary>
    public string? ImageFileName { get; set; }

    /// <summary>镜像 SHA256。</summary>
    public string? ImageSha256 { get; set; }

    /// <summary>镜像字节数。</summary>
    public long ImageSizeBytes { get; set; }

    /// <summary>镜像来源类型。</summary>
    public ImageSourceKind ImageSourceKind { get; set; } = ImageSourceKind.LocalFile;

    /// <summary>已脱敏的来源显示文本。</summary>
    public string? ImageSourceDisplay { get; set; }

    /// <summary>已选映像索引号。</summary>
    public int? SelectedIndex { get; set; }

    /// <summary>已选映像名称。</summary>
    public string? SelectedIndexName { get; set; }

    /// <summary>目标磁盘序号。</summary>
    public int? TargetDiskNumber { get; set; }

    /// <summary>目标 Windows 分区号。</summary>
    public int? TargetPartitionNumber { get; set; }

    /// <summary>ESP 分区号。</summary>
    public int? TargetEspPartitionNumber { get; set; }

    /// <summary>目标选择是否通过预检。</summary>
    public bool TargetIsReady { get; set; }

    /// <summary>目标选择摘要。</summary>
    public string? TargetSummary { get; set; }

    /// <summary>最近一次本机探测快照（用于恢复目标选择，不落任何凭据）。</summary>
    public EspProbeSnapshot? TargetSnapshot { get; set; }

    /// <summary>FirPE 载体来源类型（0 本地目录 / 1 ISO / 2 已注入 ISO）。</summary>
    public int CarrierKindIndex { get; set; }

    /// <summary>FirPE 载体来源路径。</summary>
    public string CarrierPath { get; set; } = string.Empty;

    /// <summary>DesktopOps 载荷目录（可空）。</summary>
    public string PayloadDirectory { get; set; } = string.Empty;

    /// <summary>已注入的 PE 载体 WIM 路径（供断点继续注册引导）。</summary>
    public string? InjectedWimPath { get; set; }

    /// <summary>已注入的 BOOT.SDI 路径。</summary>
    public string? InjectedSdiPath { get; set; }

    /// <summary>暂存目录。</summary>
    public string StagingDirectory { get; set; } = DefaultStagingDirectory;

    /// <summary>引导条目描述。</summary>
    public string Description { get; set; } = DefaultDescription;

    /// <summary>PE 内运行模式索引（0 手动 / 1 探针 / 2 自动）。</summary>
    public int ModeIndex { get; set; } = 2;

    /// <summary>部署成功后是否自动重启。</summary>
    public bool RebootOnSuccess { get; set; } = true;

    /// <summary>是否写入首次登录证据标记。</summary>
    public bool EmitFirstBootEvidence { get; set; } = true;

    /// <summary>是否覆盖引导冲突。</summary>
    public bool Force { get; set; }

    /// <summary>专家手动覆盖的四要素确认串（空 = 自动生成）。</summary>
    public string ConfirmToken { get; set; } = string.Empty;

    /// <summary>专家手动覆盖的 BCD 覆盖确认串（空 = 自动填入）。</summary>
    public string BcdToken { get; set; } = string.Empty;

    /// <summary>本地账户配置（不含密码）。</summary>
    public DeploymentDraftAccount Account { get; set; } = new();

    /// <summary>计算机名配置。</summary>
    public DeploymentDraftDeviceName DeviceName { get; set; } = new();

    /// <summary>加域配置（不含域密码）。</summary>
    public DeploymentDraftDomainJoin DomainJoin { get; set; } = new();

    /// <summary>网络配置。</summary>
    public DeploymentDraftNetwork Network { get; set; } = new();

    /// <summary>系统优化选择。</summary>
    public DeploymentDraftOptimization Optimization { get; set; } = new();

    /// <summary>
    /// 重装后软件安装清单（软件 ID）。null 表示尚未配置（使用软件目录的 DefaultSelected）；
    /// 空列表表示用户明确不选任何软件。
    /// </summary>
    public List<string>? SoftwareSelection { get; set; }

    /// <summary>创建默认草稿（新手不可见的默认值全部在此预填）。</summary>
    /// <param name="jobId">可选作业标识；缺省为 draft。</param>
    /// <returns>默认草稿。</returns>
    public static DeploymentDraft CreateDefault(string? jobId = null)
    {
        var now = DateTimeOffset.UtcNow;
        return new DeploymentDraft
        {
            JobId = string.IsNullOrWhiteSpace(jobId) ? DefaultJobId : jobId.Trim(),
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
    }
}

/// <summary>部署草稿持久化：jobs\{jobId}\draft.json（原子替换写入；损坏文件 fail-closed 返回错误）。</summary>
public sealed class DeploymentDraftStore
{
    /// <summary>草稿文件名。</summary>
    public const string DraftFileName = "draft.json";

    private readonly string _rootDirectory;

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>创建草稿存储。</summary>
    /// <param name="jobsRootDirectory">jobs 根目录（测试可注入临时目录）。</param>
    public DeploymentDraftStore(string jobsRootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobsRootDirectory);
        _rootDirectory = Path.GetFullPath(jobsRootDirectory);
    }

    /// <summary>草稿文件完整路径。</summary>
    /// <param name="jobId">作业标识。</param>
    /// <returns>draft.json 路径。</returns>
    public string GetDraftPath(string jobId) => Path.Combine(_rootDirectory, jobId, DraftFileName);

    /// <summary>保存草稿（先写 .tmp 再原子替换）。</summary>
    /// <param name="draft">草稿。</param>
    /// <returns>draft.json 路径。</returns>
    public string Save(DeploymentDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentException.ThrowIfNullOrWhiteSpace(draft.JobId);
        draft.UpdatedAtUtc = DateTimeOffset.UtcNow;
        var directory = Path.Combine(_rootDirectory, draft.JobId);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, DraftFileName);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(draft, DeploymentPlanStore.JsonOptions), Utf8NoBom);
        File.Move(temp, path, overwrite: true);
        return path;
    }

    /// <summary>按作业标识读取草稿。</summary>
    /// <param name="jobId">作业标识。</param>
    /// <param name="error">失败说明。</param>
    /// <returns>草稿；不存在或损坏时为 null。</returns>
    public DeploymentDraft? TryLoad(string jobId, out string? error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        return TryLoadPath(GetDraftPath(jobId), out error);
    }

    /// <summary>读取最近更新的草稿（扫描 jobs 下所有 draft.json）。</summary>
    /// <param name="error">失败说明（无草稿时为 null）。</param>
    /// <returns>最近草稿；不存在时为 null。</returns>
    public DeploymentDraft? TryLoadLatest(out string? error)
    {
        error = null;
        if (!Directory.Exists(_rootDirectory))
        {
            return null;
        }

        DeploymentDraft? latest = null;
        foreach (var directory in Directory.EnumerateDirectories(_rootDirectory))
        {
            var draft = TryLoadPath(Path.Combine(directory, DraftFileName), out _);
            if (draft is not null && (latest is null || draft.UpdatedAtUtc > latest.UpdatedAtUtc))
            {
                latest = draft;
            }
        }

        return latest;
    }

    private static DeploymentDraft? TryLoadPath(string path, out string? error)
    {
        if (!File.Exists(path))
        {
            error = "草稿不存在：" + path;
            return null;
        }

        try
        {
            var draft = JsonSerializer.Deserialize<DeploymentDraft>(File.ReadAllText(path), DeploymentPlanStore.JsonOptions);
            if (draft is null)
            {
                error = "草稿文件内容为空：" + path;
                return null;
            }

            error = null;
            return draft;
        }
        catch (JsonException exception)
        {
            error = "草稿 JSON 解析失败：" + exception.Message;
            return null;
        }
        catch (IOException exception)
        {
            error = "草稿读取失败：" + exception.Message;
            return null;
        }
        catch (UnauthorizedAccessException exception)
        {
            error = "草稿读取被拒绝：" + exception.Message;
            return null;
        }
    }
}
