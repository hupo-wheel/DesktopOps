using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Dism;
using DesktopOps.Infrastructure.Imaging;

namespace DesktopOps.Infrastructure.Pe;

/// <summary>PE 构建请求。</summary>
/// <param name="SourceIsoPath">源 PE ISO 绝对路径。</param>
/// <param name="OutputDirectory">定制 WIM 输出目录。</param>
/// <param name="PlanArtifactDirectory">构建计划/报告工件目录。</param>
/// <param name="ManifestDirectory">PE 清单目录（manifests/pe）。</param>
/// <param name="PayloadDirectory">DesktopOps 载荷目录（可选；为空时仅注入钩子，探针模式）。</param>
/// <param name="DryRun">是否仅生成计划。</param>
public sealed record PeBuildRequest(
    string SourceIsoPath,
    string OutputDirectory,
    string PlanArtifactDirectory,
    string ManifestDirectory,
    string? PayloadDirectory,
    bool DryRun);

/// <summary>PE 构建结果。</summary>
/// <param name="Plan">构建计划（校验失败时为 null）。</param>
/// <param name="PlanFile">计划工件路径（校验失败时为 null）。</param>
/// <param name="Report">构建报告（dry-run 或失败时为 null）。</param>
/// <param name="ReportFile">报告工件路径（dry-run 或失败时为 null）。</param>
/// <param name="Errors">错误列表；为空表示成功。</param>
public sealed record PeBuildOutcome(
    PeBuildPlan? Plan,
    string? PlanFile,
    PeBuildReport? Report,
    string? ReportFile,
    IReadOnlyList<string> Errors)
{
    /// <summary>是否成功。</summary>
    public bool Succeeded => Errors.Count == 0;
}

/// <summary>已挂载介质的源根与卷标。</summary>
/// <param name="RootPath">介质根目录（盘符根）。</param>
/// <param name="VolumeLabel">卷标。</param>
public sealed record PeMountedSource(string RootPath, string VolumeLabel);

/// <summary>PE 构建编排：加载清单 → 挂载 ISO → 结构校验 → 计划落盘 → （真构建）提取/注入/提交 → 报告。</summary>
public sealed class PeBuildOrchestrator
{
    private const long Mib = 1024L * 1024;
    private const long Gib = 1024L * 1024 * 1024;

    private readonly IIsoMounter _mounter;
    private readonly IPeSourceProvider _provider;
    private readonly PeWimBuilder _builder;
    private readonly IStructuredLogger? _logger;
    private readonly Func<IsoMountSession, PeMountedSource> _mountContextFactory;

    /// <summary>创建编排器。</summary>
    /// <param name="mounter">ISO 只读挂载器。</param>
    /// <param name="provider">PE 源 provider。</param>
    /// <param name="builder">WIM 构建器。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    /// <param name="mountContextFactory">挂载会话→源根/卷标解析（可选；默认读盘符卷标，测试可注入）。</param>
    public PeBuildOrchestrator(
        IIsoMounter mounter,
        IPeSourceProvider provider,
        PeWimBuilder builder,
        IStructuredLogger? logger = null,
        Func<IsoMountSession, PeMountedSource>? mountContextFactory = null)
    {
        ArgumentNullException.ThrowIfNull(mounter);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(builder);
        _mounter = mounter;
        _provider = provider;
        _builder = builder;
        _logger = logger;
        _mountContextFactory = mountContextFactory ?? CreateMountContext;
    }

    /// <summary>执行构建流程。</summary>
    /// <param name="request">构建请求。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>构建结果。</returns>
    public async Task<PeBuildOutcome> RunAsync(
        PeBuildRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var isoPath = Path.GetFullPath(request.SourceIsoPath);
        if (!File.Exists(isoPath))
        {
            return Fail("ISO 文件不存在：" + isoPath);
        }

        var manifestPath = Path.Combine(
            Path.GetFullPath(request.ManifestDirectory),
            _provider.Id + ".yaml");
        var manifest = PeManifestLoader.Load(manifestPath);
        if (!string.Equals(manifest.Metadata!.Id, _provider.Id, StringComparison.Ordinal))
        {
            return Fail($"清单 metadata.id（{manifest.Metadata.Id}）与 provider（{_provider.Id}）不一致。");
        }

        var hookAsset = Path.Combine(
            Path.GetFullPath(request.ManifestDirectory),
            manifest.Injection!.HookAsset!.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(hookAsset))
        {
            return Fail("钩子脚本资产缺失：" + hookAsset);
        }

        string? payloadDirectory = null;
        if (!string.IsNullOrWhiteSpace(request.PayloadDirectory))
        {
            payloadDirectory = Path.GetFullPath(request.PayloadDirectory);
            if (!Directory.Exists(payloadDirectory))
            {
                return Fail("载荷目录不存在：" + payloadDirectory);
            }
        }

        await using var mount = await _mounter.MountAsync(isoPath, cancellationToken).ConfigureAwait(false);
        var mounted = _mountContextFactory(mount);
        await LogAsync("pe.build.iso-mounted", isoPath, mounted.VolumeLabel).ConfigureAwait(false);

        var validation = _provider.Validate(new PeSourceProbe(mounted.RootPath, mounted.VolumeLabel), manifest);
        if (!validation.Succeeded)
        {
            await LogAsync("pe.build.validation-failed", isoPath, string.Join(" | ", validation.Errors))
                .ConfigureAwait(false);
            return Fail([.. validation.Errors]);
        }

        var planId = string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{_provider.Id}-build-{DateTime.Now:yyyyMMdd-HHmmss}");
        var context = new PeBuildPlanContext(
            isoPath,
            Path.GetFullPath(request.OutputDirectory),
            planId,
            hookAsset,
            payloadDirectory,
            request.DryRun);
        var plan = _provider.CreateBuildPlan(context, manifest, validation);
        var planFile = PeBuildArtifactStore.SavePlan(request.PlanArtifactDirectory, plan);
        await LogAsync("pe.build.plan-saved", planId, planFile).ConfigureAwait(false);

        if (request.DryRun)
        {
            return new PeBuildOutcome(plan, planFile, null, null, []);
        }

        var spaceErrors = CheckDiskSpace(plan);
        if (spaceErrors.Count > 0)
        {
            return new PeBuildOutcome(plan, planFile, null, null, spaceErrors);
        }

        if (validation.WimPath is null || validation.BootSdiPath is null)
        {
            return new PeBuildOutcome(plan, planFile, null, null, ["校验结果缺少主 WIM 或 BOOT.SDI 源路径，无法提取。"]);
        }

        Directory.CreateDirectory(plan.OutputDirectory);
        CopyClearingReadOnly(validation.WimPath, plan.OutputWimPath);
        CopyClearingReadOnly(validation.BootSdiPath, plan.OutputSdiPath);
        await LogAsync("pe.build.extracted", planId, plan.OutputWimPath).ConfigureAwait(false);

        var report = await _builder.BuildAsync(
            plan,
            new DismExecutionOptions(DryRun: false, AllowMutatingOperations: true),
            cancellationToken).ConfigureAwait(false);
        var reportFile = PeBuildArtifactStore.SaveReport(request.PlanArtifactDirectory, report);
        await LogAsync("pe.build.report-saved", planId, reportFile).ConfigureAwait(false);

        return new PeBuildOutcome(plan, planFile, report, reportFile, []);
    }

    /// <summary>复制文件并清除只读属性；ISO 内文件带只读属性会导致 DISM 挂载拒绝访问。</summary>
    /// <param name="source">源文件。</param>
    /// <param name="destination">目标文件。</param>
    private static void CopyClearingReadOnly(string source, string destination)
    {
        if (File.Exists(destination))
        {
            File.SetAttributes(destination, FileAttributes.Normal);
        }

        File.Copy(source, destination, overwrite: true);
        File.SetAttributes(destination, FileAttributes.Normal);
    }

    private static PeMountedSource CreateMountContext(IsoMountSession session)
    {
        var root = session.DriveLetter.TrimEnd(':') + ":\\";
        string label;
        try
        {
            label = new DriveInfo(root).VolumeLabel;
        }
        catch (ArgumentException)
        {
            label = string.Empty;
        }
        catch (IOException)
        {
            label = string.Empty;
        }

        return new PeMountedSource(root, label);
    }

    private static List<string> CheckDiskSpace(PeBuildPlan plan)
    {
        var errors = new List<string>();
        var outputRoot = Path.GetPathRoot(Path.GetFullPath(plan.OutputDirectory));
        if (!string.IsNullOrEmpty(outputRoot))
        {
            var outputDrive = new DriveInfo(outputRoot);
            var required = plan.SourceWimBytes + 512 * Mib;
            if (outputDrive.AvailableFreeSpace < required)
            {
                errors.Add(
                    $"输出目录磁盘空间不足：需要 {required / Mib} MiB，可用 {outputDrive.AvailableFreeSpace / Mib} MiB。");
            }
        }

        var scratchRoot = Path.GetPathRoot(Path.GetFullPath(Path.GetTempPath()));
        if (!string.IsNullOrEmpty(scratchRoot))
        {
            var scratchDrive = new DriveInfo(scratchRoot);
            if (scratchDrive.AvailableFreeSpace < 4 * Gib)
            {
                errors.Add(
                    $"系统临时目录磁盘空间不足：DISM 挂载需要约 4 GiB，可用 {scratchDrive.AvailableFreeSpace / Mib} MiB。");
            }
        }

        return errors;
    }

    private static PeBuildOutcome Fail(string error) => new(null, null, null, null, [error]);

    private static PeBuildOutcome Fail(IReadOnlyList<string> errors) => new(null, null, null, null, errors);

    private Task LogAsync(string message, string target, string? detail)
        => _logger?.LogAsync(
            LogEntry.Create(
                LogLevel.Information,
                message,
                null,
                new Dictionary<string, object?>
                {
                    ["target"] = target,
                    ["detail"] = detail
                }),
            CancellationToken.None) ?? Task.CompletedTask;
}
