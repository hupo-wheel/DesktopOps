using DesktopOps.App.ViewModels;
using DesktopOps.Core.Images;
using DesktopOps.Core.Unattend;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Images;
using DesktopOps.Infrastructure.Imaging;
using DesktopOps.Infrastructure.Manifests.Debloat;
using DesktopOps.Infrastructure.Optimization;

namespace DesktopOps.App.Services;

/// <summary>部署向导跨步骤共享状态；只保存在内存中，不写入磁盘。</summary>
public sealed class WizardSession
{
    /// <summary>已获取并校验的缓存镜像。</summary>
    public CachedImage? AcquiredImage { get; set; }

    /// <summary>已获取镜像记录的 Windows 版本（解析失败时为 null）。</summary>
    public ImageOsInfo? ImageOs { get; set; }

    /// <summary>用户选择的镜像索引。</summary>
    public ImageIndexInfo? SelectedIndex { get; set; }

    /// <summary>当前所选镜像是否为 Windows Server（由镜像版本信息或所选索引名称判定）。</summary>
    public bool IsServerImage
        => ImageOs?.IsServer == true
            || (SelectedIndex is not null && ServerImageDetector.IsServerIndex(SelectedIndex));

    /// <summary>已检查/提示过服务器硬件警告的镜像 SHA256（同一镜像只处理一次）。</summary>
    public string? ServerHardwareWarningSha256 { get; set; }

    /// <summary>账户至网络步骤收集的配置草稿。</summary>
    public WizardConfiguration Configuration { get; private set; } = new();

    /// <summary>上一次生成（未遮蔽）的 unattend XML，用于节点级差异。</summary>
    public string? LastGeneratedXml { get; set; }

    /// <summary>上一次生成时外置的首登脚本文件（随部署写入目标系统）。</summary>
    public IReadOnlyList<FirstLogonScriptFile> LastGeneratedScripts { get; set; } = [];

    /// <summary>第 3 步（目标与分区）会话状态。</summary>
    public DeployTargetState DeployTarget { get; } = new();

    /// <summary>第 8 步（系统优化）会话状态。</summary>
    public OptimizationState Optimization { get; } = new();

    /// <summary>第 8 步显示模型缓存；镜像变化时由页面重建。</summary>
    public Step8SystemOptimizeViewModel? OptimizationStepViewModel { get; set; }

    /// <summary>镜像解析阶段已完成的预装 AppX 扫描结果；优化页直接读取，无需再次等待挂载。</summary>
    public AppxProbeSnapshot? LastAppxProbe { get; set; }

    /// <summary>
    /// 重装后软件安装清单（软件 ID）。null 表示尚未配置（使用软件目录的 DefaultSelected）；
    /// 空集合表示用户明确不选任何软件。
    /// </summary>
    public IReadOnlyList<string>? SoftwareSelection { get; set; }

    /// <summary>清空向导状态。</summary>
    public void Reset()
    {
        AcquiredImage = null;
        ImageOs = null;
        SelectedIndex = null;
        ServerHardwareWarningSha256 = null;
        Configuration = new WizardConfiguration();
        LastGeneratedXml = null;
        LastGeneratedScripts = [];
        DeployTarget.Reset();
        Optimization.Reset();
        OptimizationStepViewModel = null;
        LastAppxProbe = null;
        SoftwareSelection = null;
    }
}

/// <summary>与镜像 SHA256 + 索引绑定的预装 AppX 扫描快照。</summary>
/// <param name="ImageSha256">镜像 SHA256。</param>
/// <param name="ImageIndex">镜像索引。</param>
/// <param name="Result">扫描结果（含失败）。</param>
public sealed record AppxProbeSnapshot(string ImageSha256, int ImageIndex, AppxProbeResult Result)
{
    /// <summary>是否对应当前镜像与索引。</summary>
    /// <param name="image">已获取镜像。</param>
    /// <param name="index">当前选择的索引。</param>
    /// <returns>匹配时返回 true。</returns>
    public bool Matches(CachedImage image, int index)
        => index == ImageIndex
            && string.Equals(ImageSha256, image.Sha256, StringComparison.OrdinalIgnoreCase);
}

/// <summary>系统优化步骤的会话状态（内存态，可跨页面导航恢复）。</summary>
public sealed class OptimizationState
{
    /// <summary>预装 AppX 保留策略版本：保留商店及其购买组件、包管理器（winget）、Edge、照片、计算器、记事本、截图工具、画图、Windows 终端，其余默认删除。</summary>
    public const string CurrentAppxPolicyVersion = "keep-12-v2";

    /// <summary>用户选择；null 且未配置时按清单默认值解析。</summary>
    public DebloatSelection? Selection { get; set; }

    /// <summary>Dism++ 式系统优化清单选择；null 且未配置时按默认勾选解析，已配置时 null 表示明确全不选。</summary>
    public OptimizeCatalogSelection? CatalogSelection { get; set; }

    /// <summary>是否已在优化页配置过去膨胀选择。</summary>
    public bool DebloatConfigured { get; set; }

    /// <summary>是否已在优化页配置过目录优化选择。</summary>
    public bool CatalogConfigured { get; set; }

    /// <summary>AppX 选择对应的保留策略版本；旧草稿缺省或不同版本时将 AppX 部分重置为“除保留名单外全选删除”。</summary>
    public string? AppxPolicyVersion { get; set; }

    /// <summary>是否在首登时注入 OEM 品牌信息与徽标。</summary>
    public bool OemEnabled { get; set; } = true;

    /// <summary>是否在首登时注入流氓软件免疫占位项。</summary>
    public bool ImmunityEnabled { get; set; } = true;

    /// <summary>清空状态。</summary>
    public void Reset()
    {
        Selection = null;
        CatalogSelection = null;
        DebloatConfigured = false;
        CatalogConfigured = false;
        AppxPolicyVersion = null;
        OemEnabled = true;
        ImmunityEnabled = true;
    }
}

/// <summary>目标与分区步骤的会话状态（内存态，可跨页面导航恢复）。</summary>
public sealed class DeployTargetState
{
    /// <summary>是否手工输入模式。</summary>
    public bool ManualMode { get; set; }

    /// <summary>最近一次本机探测快照。</summary>
    public EspProbeSnapshot? Snapshot { get; set; }

    /// <summary>目标磁盘序号。</summary>
    public int? DiskNumber { get; set; }

    /// <summary>Windows 安装分区号。</summary>
    public int? WindowsPartitionNumber { get; set; }

    /// <summary>ESP 磁盘序号。</summary>
    public int? EspDiskNumber { get; set; }

    /// <summary>ESP 分区号。</summary>
    public int? EspPartitionNumber { get; set; }

    /// <summary>手工模式的人工确认。</summary>
    public bool ManualAcknowledged { get; set; }

    /// <summary>当前选择是否通过预检。</summary>
    public bool IsReady { get; set; }

    /// <summary>供审阅页展示的选择摘要。</summary>
    public string? Summary { get; set; }

    /// <summary>清空状态。</summary>
    public void Reset()
    {
        ManualMode = false;
        Snapshot = null;
        DiskNumber = null;
        WindowsPartitionNumber = null;
        EspDiskNumber = null;
        EspPartitionNumber = null;
        ManualAcknowledged = false;
        IsReady = false;
        Summary = null;
    }
}
