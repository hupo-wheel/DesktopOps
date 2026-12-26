using DesktopOps.Core.Images;
using DesktopOps.Core.Unattend;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Images;

namespace DesktopOps.App.Services;

/// <summary>把运行期向导会话与持久化 DeploymentDraft 互转（新手三步与高级设置共用同一份草稿）。</summary>
public static class WizardDraftBinder
{
    /// <summary>从向导会话捕获草稿（保留 baseline 中的载体/暂存等既有字段）。</summary>
    /// <param name="session">向导会话。</param>
    /// <param name="baseline">基础草稿（可选；缺省新建默认草稿）。</param>
    /// <returns>更新后的草稿。</returns>
    public static DeploymentDraft Capture(WizardSession session, DeploymentDraft? baseline = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        var draft = baseline ?? DeploymentDraft.CreateDefault();
        var image = session.AcquiredImage;
        if (image is not null)
        {
            draft.ImageFilePath = image.FilePath;
            draft.ImageFileName = image.FileName;
            draft.ImageSha256 = image.Sha256;
            draft.ImageSizeBytes = image.SizeBytes;
            draft.ImageSourceKind = image.SourceKind;
            draft.ImageSourceDisplay = image.SourceDisplay;
        }
        else
        {
            draft.ImageFilePath = null;
            draft.ImageFileName = null;
            draft.ImageSha256 = null;
            draft.ImageSizeBytes = 0;
            draft.ImageSourceDisplay = null;
        }

        draft.SelectedIndex = session.SelectedIndex?.Index;
        draft.SelectedIndexName = session.SelectedIndex?.Name;

        var state = session.DeployTarget;
        draft.TargetDiskNumber = state.DiskNumber;
        draft.TargetPartitionNumber = state.WindowsPartitionNumber;
        draft.TargetEspPartitionNumber = state.EspPartitionNumber;
        draft.TargetIsReady = state.IsReady;
        draft.TargetSummary = state.Summary;
        draft.TargetSnapshot = state.Snapshot;

        // 高级设置（账户/设备名/加域/网络/优化）：只捕获非机密字段（密码按安全规则不落盘）。
        var configuration = session.Configuration;
        draft.Account.UserName = configuration.Account.UserName;
        draft.Account.AddToAdministrators = configuration.Account.AddToAdministrators;
        draft.DeviceName.ComputerName = configuration.DeviceName.ComputerName;
        draft.DeviceName.UseRandomName = configuration.DeviceName.UseRandomName;
        draft.DomainJoin.IsJoinEnabled = configuration.DomainJoin.IsJoinEnabled;
        draft.DomainJoin.Mode = configuration.DomainJoin.Mode.ToString();
        draft.DomainJoin.Domain = configuration.DomainJoin.Domain;
        draft.DomainJoin.OuPath = configuration.DomainJoin.OuPath;
        draft.DomainJoin.UserName = configuration.DomainJoin.UserName;
        draft.Network.IsStaticIpEnabled = configuration.Network.IsStaticIpEnabled;
        draft.Network.MacAddress = configuration.Network.MacAddress;
        draft.Network.AdapterDescription = configuration.Network.AdapterDescription;
        draft.Network.IpAddress = configuration.Network.IpAddress;
        draft.Network.SubnetMask = configuration.Network.SubnetMask;
        draft.Network.Gateway = configuration.Network.Gateway;
        draft.Network.DnsSource = configuration.Network.DnsSource.ToString();
        draft.Network.DnsPresetId = configuration.Network.DnsPresetId;
        draft.Network.CustomDnsServers = configuration.Network.CustomDnsServers;
        draft.Optimization.Debloat = session.Optimization.Selection;
        draft.Optimization.Catalog = session.Optimization.CatalogSelection;
        draft.Optimization.DebloatConfigured = session.Optimization.DebloatConfigured;
        draft.Optimization.CatalogConfigured = session.Optimization.CatalogConfigured;
        draft.Optimization.AppxPolicyVersion = session.Optimization.AppxPolicyVersion;
        draft.Optimization.OemEnabled = session.Optimization.OemEnabled;
        draft.Optimization.ImmunityEnabled = session.Optimization.ImmunityEnabled;
        draft.SoftwareSelection = session.SoftwareSelection?.ToList();
        return draft;
    }

    /// <summary>把草稿回填到向导会话（仅在会话对应字段为空时生效，避免覆盖当前更新的选择）。</summary>
    /// <param name="draft">草稿。</param>
    /// <param name="session">向导会话。</param>
    /// <returns>是否回填了任意字段。</returns>
    public static bool Apply(DeploymentDraft draft, WizardSession session)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(session);
        var applied = false;

        if (session.AcquiredImage is null
            && !string.IsNullOrWhiteSpace(draft.ImageFilePath)
            && !string.IsNullOrWhiteSpace(draft.ImageFileName)
            && File.Exists(draft.ImageFilePath))
        {
            session.AcquiredImage = new CachedImage(
                draft.ImageFilePath,
                draft.ImageFileName,
                draft.ImageSizeBytes,
                draft.ImageSha256 ?? string.Empty,
                draft.ImageSourceKind,
                draft.ImageSourceDisplay ?? string.Empty,
                Deduplicated: true);
            applied = true;
        }

        // 草稿不直接保存 ImageOs；恢复镜像后立即从缓存文件重读，避免优化页把 OS 条件全部当成未知。
        if (session.ImageOs is null && session.AcquiredImage is not null)
        {
            session.ImageOs = WimOsVersionReader.TryRead(session.AcquiredImage.FilePath);
        }

        if (session.SelectedIndex is null
            && draft.SelectedIndex is int index
            && session.AcquiredImage is not null)
        {
            session.SelectedIndex = new ImageIndexInfo(
                index,
                string.IsNullOrWhiteSpace(draft.SelectedIndexName) ? "索引 " + index : draft.SelectedIndexName);
            applied = true;
        }

        var state = session.DeployTarget;
        if (state.Snapshot is null
            && draft.TargetSnapshot is not null
            && draft.TargetDiskNumber is int disk
            && draft.TargetPartitionNumber is int partition)
        {
            state.Snapshot = draft.TargetSnapshot;
            state.DiskNumber = disk;
            state.WindowsPartitionNumber = partition;
            state.EspPartitionNumber = draft.TargetEspPartitionNumber;
            state.IsReady = draft.TargetIsReady;
            state.Summary = draft.TargetSummary;
            applied = true;
        }

        // 高级设置：只在会话对应字段仍为默认值时回填，避免覆盖当前进程内的新修改。
        var configuration = session.Configuration;
        if (string.IsNullOrEmpty(configuration.Account.UserName) && !string.IsNullOrEmpty(draft.Account.UserName))
        {
            configuration.Account.UserName = draft.Account.UserName;
            configuration.Account.AddToAdministrators = draft.Account.AddToAdministrators;
            applied = true;
        }

        if (string.IsNullOrEmpty(configuration.DeviceName.ComputerName)
            && !configuration.DeviceName.UseRandomName
            && (!string.IsNullOrEmpty(draft.DeviceName.ComputerName) || draft.DeviceName.UseRandomName))
        {
            configuration.DeviceName.ComputerName = draft.DeviceName.ComputerName;
            configuration.DeviceName.UseRandomName = draft.DeviceName.UseRandomName;
            applied = true;
        }

        if (!configuration.DomainJoin.IsJoinEnabled && draft.DomainJoin.IsJoinEnabled)
        {
            configuration.DomainJoin.IsJoinEnabled = true;
            configuration.DomainJoin.Mode = Enum.TryParse<DomainJoinMode>(draft.DomainJoin.Mode, out var joinMode)
                ? joinMode
                : DomainJoinMode.OfflineDjoin;
            configuration.DomainJoin.Domain = draft.DomainJoin.Domain;
            configuration.DomainJoin.OuPath = draft.DomainJoin.OuPath;
            configuration.DomainJoin.UserName = draft.DomainJoin.UserName;
            applied = true;
        }

        if (!configuration.Network.IsStaticIpEnabled && draft.Network.IsStaticIpEnabled)
        {
            configuration.Network.IsStaticIpEnabled = true;
            configuration.Network.MacAddress = draft.Network.MacAddress;
            configuration.Network.AdapterDescription = draft.Network.AdapterDescription;
            configuration.Network.IpAddress = draft.Network.IpAddress;
            configuration.Network.SubnetMask = draft.Network.SubnetMask;
            configuration.Network.Gateway = draft.Network.Gateway;
            configuration.Network.DnsSource = Enum.TryParse<DnsSourceMode>(draft.Network.DnsSource, out var dnsSource)
                ? dnsSource
                : DnsSourceMode.Automatic;
            configuration.Network.DnsPresetId = draft.Network.DnsPresetId;
            configuration.Network.CustomDnsServers = draft.Network.CustomDnsServers;
            applied = true;
        }

        var optimization = session.Optimization;
        if (!optimization.DebloatConfigured
            && !optimization.CatalogConfigured
            && optimization.Selection is null
            && optimization.CatalogSelection is null
            && (draft.Optimization.Debloat is not null
                || draft.Optimization.Catalog is not null
                || draft.Optimization.DebloatConfigured
                || draft.Optimization.CatalogConfigured
                || !draft.Optimization.OemEnabled
                || !draft.Optimization.ImmunityEnabled))
        {
            optimization.Selection = draft.Optimization.Debloat;
            optimization.CatalogSelection = draft.Optimization.Catalog;
            optimization.DebloatConfigured = draft.Optimization.DebloatConfigured || draft.Optimization.Debloat is not null;
            optimization.CatalogConfigured = draft.Optimization.CatalogConfigured || draft.Optimization.Catalog is not null;
            optimization.AppxPolicyVersion = draft.Optimization.AppxPolicyVersion;
            optimization.OemEnabled = draft.Optimization.OemEnabled;
            optimization.ImmunityEnabled = draft.Optimization.ImmunityEnabled;
            applied = true;
        }

        // 重装后软件清单：空列表也是有效选择（明确不选），因此只以会话侧 null 判定未配置。
        if (session.SoftwareSelection is null && draft.SoftwareSelection is not null)
        {
            session.SoftwareSelection = draft.SoftwareSelection
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToList();
            applied = true;
        }

        return applied;
    }
}
