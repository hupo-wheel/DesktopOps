using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DesktopOps.Core.Images;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Dism;
using DesktopOps.Infrastructure.Imaging;

namespace DesktopOps.Infrastructure.Pe.Injection;

/// <summary>
/// FirPE 载体注入编排：探测 → 校验 → 指纹复用判定 → 注入 → 写清单 → 回滚。
/// 复用 <see cref="PeWimBuilder"/>（注入内核）、<see cref="IPeSourceProvider"/>（结构校验）、
/// <see cref="IIsoMounter"/>（ISO 挂载）；源永远只读，注入始终在副本上进行。
/// </summary>
public sealed class FirpeInjector : IFirpeInjector
{
    private const long Mib = 1024L * 1024;
    private const long Gib = 1024L * 1024 * 1024;

    private readonly IIsoMounter _mounter;
    private readonly IPeSourceProvider _provider;
    private readonly PeWimBuilder _builder;
    private readonly IStructuredLogger? _logger;

    /// <summary>创建注入编排器。</summary>
    /// <param name="mounter">ISO 只读挂载器。</param>
    /// <param name="provider">PE 源 provider。</param>
    /// <param name="builder">WIM 注入构建器。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    public FirpeInjector(
        IIsoMounter mounter,
        IPeSourceProvider provider,
        PeWimBuilder builder,
        IStructuredLogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(mounter);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(builder);
        _mounter = mounter;
        _provider = provider;
        _builder = builder;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<CarrierProbeResult> ProbeAsync(
        FirpeCarrierSource source,
        string manifestDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestDirectory);
        ValidateSourcePath(source);

        try
        {
            var manifest = LoadManifest(manifestDirectory);
            if (!string.Equals(manifest.Metadata!.Id, _provider.Id, StringComparison.Ordinal))
            {
                return new CarrierProbeResult(
                    false,
                    [$"清单 metadata.id（{manifest.Metadata.Id}）与 provider（{_provider.Id}）不一致。"],
                    null);
            }

            var context = await OpenSourceAsync(source, cancellationToken).ConfigureAwait(false);
            try
            {
                var validation = Validate(context.Probe, manifest);
                if (!validation.Succeeded)
                {
                    return new CarrierProbeResult(false, validation.Errors, null);
                }

                var fingerprint = ComputeSourceFingerprint(source.Kind, validation);
                return new CarrierProbeResult(true, [], fingerprint);
            }
            finally
            {
                await DisposeSourceAsync(context).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (
            exception is PeManifestException
                or ImageAcquisitionException
                or IOException
                or UnauthorizedAccessException
                or ArgumentException)
        {
            return new CarrierProbeResult(false, [exception.Message], null);
        }
    }

    /// <inheritdoc />
    public async Task<InjectOutcome> InjectAsync(
        InjectRequest request,
        IProgress<InjectProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateSourcePath(request.Source);

        try
        {
            var manifest = LoadManifest(request.ManifestDirectory);
            if (!string.Equals(manifest.Metadata!.Id, _provider.Id, StringComparison.Ordinal))
            {
                return Fail($"清单 metadata.id（{manifest.Metadata.Id}）与 provider（{_provider.Id}）不一致。");
            }

            var hookAsset = ResolveHookAsset(request.ManifestDirectory, manifest);
            if (!File.Exists(hookAsset))
            {
                return Fail("钩子脚本资产缺失：" + hookAsset);
            }

            var payloadDirectory = ResolvePayloadDirectory(request.PayloadDirectory);
            var hookStage = manifest.Injection!.HookStage
                ?? throw new PeManifestException("firpe.yaml", "injection.hookStage 缺失。");

            var context = await OpenSourceAsync(request.Source, cancellationToken).ConfigureAwait(false);
            try
            {
                progress?.Report(new InjectProgress("probe", "校验载体结构", null));
                var validation = Validate(context.Probe, manifest);
                if (!validation.Succeeded)
                {
                    await LogAsync("pe.inject.validation-failed", request.Source.Path, string.Join(" | ", validation.Errors))
                        .ConfigureAwait(false);
                    return new InjectOutcome(InjectStatus.Blocked, null, null, string.Empty, null, null, validation.Errors);
                }

                var sourceFingerprint = ComputeSourceFingerprint(request.Source.Kind, validation)
                    ?? throw new InvalidOperationException("源指纹计算失败（源 WIM 缺失）。");
                var injectFingerprint = PayloadHasher.ComputeInjectFingerprint(
                    payloadDirectory, hookAsset, hookStage);

                // 复用判定：源指纹与注入指纹都一致才复用。
                var outputDirectory = Path.GetFullPath(request.OutputDirectory);
                var existing = InjectArtifactStore.TryLoadManifest(outputDirectory, out _);
                if (request.ReuseIfValid
                    && existing is not null
                    && string.Equals(existing.SourceFingerprint, sourceFingerprint, StringComparison.Ordinal)
                    && string.Equals(existing.InjectFingerprint, injectFingerprint, StringComparison.Ordinal)
                    && File.Exists(existing.OutputWimPath)
                    && File.Exists(existing.OutputSdiPath))
                {
                    await LogAsync("pe.inject.reused", request.Source.Path, injectFingerprint).ConfigureAwait(false);
                    return new InjectOutcome(
                        InjectStatus.Reused,
                        existing.OutputWimPath,
                        existing.OutputSdiPath,
                        injectFingerprint,
                        Path.Combine(outputDirectory, InjectArtifactStore.ManifestFileName),
                        null,
                        []);
                }

                if (request.DryRun)
                {
                    return new InjectOutcome(InjectStatus.Injected, null, null, injectFingerprint, null, null, []);
                }

                var planId = string.Create(
                    CultureInfo.InvariantCulture,
                    $"{_provider.Id}-inject-{DateTime.Now:yyyyMMdd-HHmmssfff}-{Guid.NewGuid().ToString("N")[..8]}");
                var buildContext = new PeBuildPlanContext(
                    request.Source.Path,
                    outputDirectory,
                    planId,
                    hookAsset,
                    payloadDirectory,
                    DryRun: false);
                var buildPlan = _provider.CreateBuildPlan(buildContext, manifest, validation);

                var spaceErrors = CheckDiskSpace(buildPlan);
                if (spaceErrors.Count > 0)
                {
                    return new InjectOutcome(InjectStatus.Blocked, null, null, injectFingerprint, null, null, spaceErrors);
                }

                progress?.Report(new InjectProgress("extract", "复制 WIM 与 BOOT.SDI", null));
                Directory.CreateDirectory(outputDirectory);
                BackupExisting(buildPlan.OutputWimPath);
                BackupExisting(buildPlan.OutputSdiPath);
                try
                {
                    CopyClearingReadOnly(validation.WimPath!, buildPlan.OutputWimPath);
                    CopyClearingReadOnly(validation.BootSdiPath!, buildPlan.OutputSdiPath);

                    progress?.Report(new InjectProgress("inject", "挂载并注入钩子与载荷", null));
                    var report = await _builder.BuildAsync(
                        buildPlan,
                        new DismExecutionOptions(DryRun: false, AllowMutatingOperations: true),
                        cancellationToken).ConfigureAwait(false);

                    progress?.Report(new InjectProgress("commit", "写入注入清单", null));
                    DeleteBackup(buildPlan.OutputWimPath);
                    DeleteBackup(buildPlan.OutputSdiPath);

                    var injectManifest = new InjectManifest
                    {
                        PlanId = planId,
                        ProviderId = _provider.Id,
                        SourceKind = request.Source.Kind,
                        SourcePath = request.Source.Path,
                        SourceFingerprint = sourceFingerprint,
                        InjectFingerprint = injectFingerprint,
                        OutputWimPath = report.OutputWimPath,
                        OutputSdiPath = buildPlan.OutputSdiPath,
                        WimSha256 = report.OutputWimSha256,
                        WimBytes = report.OutputWimBytes,
                        HookStage = hookStage,
                        InjectedFiles = report.InjectedFiles
                            .Select(item => new InjectFileRecord(item.TargetPath, item.SizeBytes, item.Sha256))
                            .ToArray()
                    };
                    var manifestFile = InjectArtifactStore.SaveManifest(outputDirectory, injectManifest);
                    await LogAsync("pe.inject.completed", planId, injectFingerprint).ConfigureAwait(false);

                    return new InjectOutcome(
                        InjectStatus.Injected,
                        report.OutputWimPath,
                        buildPlan.OutputSdiPath,
                        injectFingerprint,
                        manifestFile,
                        null,
                        []);
                }
                catch
                {
                    // 注入失败：恢复备份（删除半成品、恢复旧产物），保持输出目录可重试。
                    RestoreBackup(buildPlan.OutputWimPath);
                    RestoreBackup(buildPlan.OutputSdiPath);
                    await LogAsync("pe.inject.failed-cleaned", planId, buildPlan.OutputWimPath).ConfigureAwait(false);
                    throw;
                }
            }
            finally
            {
                await DisposeSourceAsync(context).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (
            exception is PeManifestException
                or ImageAcquisitionException
                or DismException
                or IOException
                or UnauthorizedAccessException
                or ArgumentException
                or InvalidOperationException)
        {
            return Fail(exception.Message);
        }
    }

    /// <inheritdoc />
    public async Task<InjectOutcome> RollbackAsync(string injectManifestFile, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(injectManifestFile);
        try
        {
            var directory = Path.GetDirectoryName(injectManifestFile)!;
            var manifest = InjectArtifactStore.TryLoadManifest(directory, out var error);
            if (manifest is null)
            {
                return Fail(error ?? "注入清单不存在：" + injectManifestFile);
            }

            RestoreBackup(manifest.OutputWimPath);
            RestoreBackup(manifest.OutputSdiPath);
            File.Delete(injectManifestFile);
            await LogAsync("pe.inject.rolled-back", manifest.PlanId, manifest.OutputWimPath).ConfigureAwait(false);
            return new InjectOutcome(InjectStatus.Injected, null, null, manifest.InjectFingerprint, null, null, []);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Fail(exception.Message);
        }
    }

    private PeValidationResult Validate(PeSourceProbe probe, PeManifest manifest)
    {
        var skipVolumeLabel = string.IsNullOrEmpty(probe.VolumeLabel);
        return _provider.Validate(probe, manifest, skipVolumeLabel);
    }

    private PeManifest LoadManifest(string manifestDirectory)
    {
        var manifestPath = Path.Combine(
            Path.GetFullPath(manifestDirectory),
            _provider.Id + ".yaml");
        return PeManifestLoader.Load(manifestPath);
    }

    private static string ResolveHookAsset(string manifestDirectory, PeManifest manifest)
    {
        var hookAsset = manifest.Injection!.HookAsset
            ?? throw new PeManifestException("firpe.yaml", "injection.hookAsset 缺失。");
        return Path.Combine(
            Path.GetFullPath(manifestDirectory),
            hookAsset.Replace('/', Path.DirectorySeparatorChar));
    }

    private static string? ResolvePayloadDirectory(string? payloadDirectory)
    {
        if (string.IsNullOrWhiteSpace(payloadDirectory))
        {
            return null;
        }

        var full = Path.GetFullPath(payloadDirectory);
        if (!Directory.Exists(full))
        {
            throw new DirectoryNotFoundException("载荷目录不存在：" + full);
        }

        return full;
    }

    private sealed record SourceContext(PeSourceProbe Probe, IsoMountSession? Mount);

    private async Task<SourceContext> OpenSourceAsync(FirpeCarrierSource source, CancellationToken cancellationToken)
    {
        if (source.Kind is FirpeCarrierKind.Iso or FirpeCarrierKind.InjectedIso)
        {
            var mount = await _mounter.MountAsync(source.Path, cancellationToken).ConfigureAwait(false);
            var root = ResolveMountRoot(mount.DriveLetter);
            return new SourceContext(new PeSourceProbe(root, ReadVolumeLabel(root)), mount);
        }

        var directory = Path.GetFullPath(source.Path);
        return new SourceContext(new PeSourceProbe(directory, ReadVolumeLabel(directory)), null);
    }

    internal static string ResolveMountRoot(string driveLetter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(driveLetter);
        return driveLetter.TrimEnd('\\', '/') + "\\";
    }

    private static Task DisposeSourceAsync(SourceContext context)
        => context.Mount is null ? Task.CompletedTask : context.Mount.DisposeAsync().AsTask();

    private static string ReadVolumeLabel(string root)
    {
        // 只有真正的盘符根（如 C:\）才有卷标概念；普通目录路径返回空，触发跳过卷标校验。
        var pathRoot = Path.GetPathRoot(root);
        var normalized = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        if (!string.Equals(pathRoot, normalized, StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        try
        {
            return new DriveInfo(root).VolumeLabel;
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    private static string ComputeSourceFingerprint(FirpeCarrierKind kind, PeValidationResult validation)
    {
        var wimSize = validation.WimPath is not null && File.Exists(validation.WimPath)
            ? new FileInfo(validation.WimPath).Length
            : 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var input = string.Join(
            "|",
            kind.ToString(),
            validation.SourceRoot,
            validation.VolumeLabel,
            wimSize.ToString(CultureInfo.InvariantCulture));
        hash.AppendData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static void ValidateSourcePath(FirpeCarrierSource source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source.Path);
        var path = Path.GetFullPath(source.Path);
        var exists = source.Kind is FirpeCarrierKind.Iso or FirpeCarrierKind.InjectedIso
            ? File.Exists(path)
            : Directory.Exists(path);
        if (!exists)
        {
            throw new FileNotFoundException("载体源不存在：" + path, path);
        }
    }

    private static void CopyClearingReadOnly(string source, string destination)
    {
        if (File.Exists(destination))
        {
            File.SetAttributes(destination, FileAttributes.Normal);
        }

        File.Copy(source, destination, overwrite: true);
        File.SetAttributes(destination, FileAttributes.Normal);
    }

    private static void BackupExisting(string path)
    {
        if (File.Exists(path))
        {
            File.Move(path, path + ".bak", overwrite: true);
        }
    }

    private static void DeleteBackup(string path)
    {
        var backup = path + ".bak";
        if (File.Exists(backup))
        {
            File.Delete(backup);
        }
    }

    private static void RestoreBackup(string path)
    {
        var backup = path + ".bak";
        if (File.Exists(path))
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }

        if (File.Exists(backup))
        {
            File.Move(backup, path);
        }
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

    private static InjectOutcome Fail(string error) => new(InjectStatus.Failed, null, null, string.Empty, null, null, [error]);

    private static InjectOutcome Fail(IReadOnlyList<string> errors)
        => new(InjectStatus.Failed, null, null, string.Empty, null, null, errors);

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
