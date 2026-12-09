using DesktopOps.Core.Deployment;
using DesktopOps.Infrastructure.Manifests.P4C;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Imaging;

/// <summary>离线启用 feature 的规划请求。</summary>
/// <param name="FeatureName">功能名。</param>
/// <param name="Format">映像格式。</param>
/// <param name="SourceAvailable">离线源（sources\sxs）存在。</param>
/// <param name="MountedImagePath">已挂载映像目录；规划态可为 null。</param>
/// <param name="SourcePath">离线源路径。</param>
/// <param name="ElevationVerified">已确认提权/PE 环境；未确认时一律 NotEvaluated，不提前承诺 WillApply。</param>
public sealed record OfflineFeatureRequest(
    string FeatureName,
    ImageFileFormat Format,
    bool SourceAvailable,
    string? MountedImagePath,
    string SourcePath,
    bool ElevationVerified = false);

/// <summary>离线启用 feature 的计划（未执行）。</summary>
/// <param name="FeatureName">功能名。</param>
/// <param name="Outcome">处置结果。</param>
/// <param name="Message">说明。</param>
/// <param name="CommandLine">预演命令（未执行）。</param>
public sealed record OfflineFeaturePlan(
    string FeatureName,
    DeployFeatureOutcome Outcome,
    string Message,
    string? CommandLine);

/// <summary>DISM 离线 feature 规划器：仅 wim 可 /Mount-Image 后离线启用；esd 记第四态跳过。</summary>
public sealed class WimServicer
{
    private const string MountPlaceholder = "<MOUNT_DIR>";
    private const string SourcePlaceholder = "<SXS_PATH>";

    /// <summary>规划离线 feature（dry-run；不执行任何变更）。</summary>
    /// <param name="request">请求。</param>
    /// <returns>计划。</returns>
    public static OfflineFeaturePlan Plan(OfflineFeatureRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.FeatureName);

        if (!request.ElevationVerified)
        {
            return new OfflineFeaturePlan(
                request.FeatureName,
                DeployFeatureOutcome.NotEvaluated,
                "待提权复核：未确认提权/PE 环境前不判定将执行；提权复核后按 wim/esd 与缺源规则再定（严禁联网下载）。",
                null);
        }

        if (request.Format == ImageFileFormat.Esd)
        {
            return new OfflineFeaturePlan(
                request.FeatureName,
                DeployFeatureOutcome.SkippedUnsupportedFormat,
                "跳过-映像格式不支持离线挂载：MCT 加密 esd 不能 /Mount-Image（不转换、不联网）；进入人工待办，不阻断部署。",
                null);
        }

        if (!request.SourceAvailable)
        {
            return new OfflineFeaturePlan(
                request.FeatureName,
                DeployFeatureOutcome.SkippedMissingSource,
                "跳过-缺源：ISO 中未找到 sources\\sxs；进入人工待办，不阻断部署（严禁联网下载）。",
                null);
        }

        var command = BuildEnableFeatureCommand(
            request.FeatureName,
            request.MountedImagePath ?? MountPlaceholder,
            string.IsNullOrWhiteSpace(request.SourcePath) ? SourcePlaceholder : request.SourcePath);
        return new OfflineFeaturePlan(
            request.FeatureName,
            DeployFeatureOutcome.WillApply,
            "将离线启用（dry-run 计划，未执行）：安装后需启动完成方可生效（EnablePending）。",
            command);
    }

    /// <summary>构造离线启用命令的审计文本：/LimitAccess 阻止联网，/Source 指向 ISO sxs。</summary>
    /// <param name="featureName">功能名。</param>
    /// <param name="mountedImagePath">已挂载映像目录。</param>
    /// <param name="sourcePath">sxs 源路径。</param>
    /// <returns>命令行文本。</returns>
    public static string BuildEnableFeatureCommand(
        string featureName,
        string mountedImagePath,
        string sourcePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(featureName);
        ArgumentException.ThrowIfNullOrWhiteSpace(mountedImagePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);

        return new ProcessRequest
        {
            FileName = "dism.exe",
            Arguments =
            [
                "/English",
                "/Image:" + mountedImagePath,
                "/Enable-Feature",
                "/FeatureName:" + featureName,
                "/All",
                "/Source:" + sourcePath,
                "/LimitAccess"
            ]
        }.ToCommandLine();
    }
}

/// <summary>按 p4c features 清单逐项生成计划（保留遍历框架）。</summary>
public static class FeatureCatalog
{
    /// <summary>规划全部 feature。</summary>
    /// <param name="features">清单条目。</param>
    /// <param name="format">映像格式。</param>
    /// <param name="sxsAvailable">sources\sxs 是否存在。</param>
    /// <param name="mountedImagePath">已挂载映像目录（规划态可空）。</param>
    /// <param name="sxsPath">sxs 源路径。</param>
    /// <param name="elevationVerified">已确认提权/PE 环境；默认 false → 全部记 NotEvaluated。</param>
    /// <returns>计划项。</returns>
    public static IReadOnlyList<DeployFeaturePlanItem> Plan(
        IEnumerable<P4CFeatureItem> features,
        ImageFileFormat format,
        bool sxsAvailable,
        string? mountedImagePath,
        string sxsPath,
        bool elevationVerified = false)
    {
        ArgumentNullException.ThrowIfNull(features);
        var items = new List<DeployFeaturePlanItem>();
        foreach (var feature in features)
        {
            var name = feature.Name
                ?? throw new ArgumentException("feature.name 不能为空。", nameof(features));
            var plan = WimServicer.Plan(new OfflineFeatureRequest(
                name,
                format,
                sxsAvailable,
                mountedImagePath,
                sxsPath,
                elevationVerified));
            items.Add(new DeployFeaturePlanItem(
                plan.FeatureName,
                plan.Outcome,
                plan.Message,
                plan.CommandLine));
        }

        return items;
    }
}
