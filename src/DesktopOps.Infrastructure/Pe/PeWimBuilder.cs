using System.Security.Cryptography;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Dism;

namespace DesktopOps.Infrastructure.Pe;

/// <summary>在已提取的 WIM 副本上注入钩子与载荷并提交（DISM 读写挂载）。</summary>
public sealed class PeWimBuilder
{
    private readonly IDismService _dism;
    private readonly IStructuredLogger? _logger;

    /// <summary>创建 WIM 构建器。</summary>
    /// <param name="dism">DISM 服务。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    public PeWimBuilder(IDismService dism, IStructuredLogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(dism);
        _dism = dism;
        _logger = logger;
    }

    /// <summary>执行注入并生成构建报告。</summary>
    /// <param name="plan">构建计划。</param>
    /// <param name="options">DISM 执行策略；必须为真实执行（DryRun=false 且 AllowMutatingOperations=true）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>构建报告。</returns>
    public async Task<PeBuildReport> BuildAsync(
        PeBuildPlan plan,
        DismExecutionOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(options);
        if (options.DryRun || !options.AllowMutatingOperations)
        {
            throw new InvalidOperationException("PeWimBuilder 只接受真实执行策略（DryRun=false 且 AllowMutatingOperations=true）。");
        }

        if (!File.Exists(plan.OutputWimPath))
        {
            throw new FileNotFoundException("待注入的 WIM 副本不存在：" + plan.OutputWimPath);
        }

        var hook = plan.Injections.FirstOrDefault(item => item.Kind == "hook")
            ?? throw new InvalidOperationException("构建计划缺少 hook 注入项。");
        if (!File.Exists(hook.SourcePath))
        {
            throw new FileNotFoundException("钩子脚本资产不存在：" + hook.SourcePath);
        }

        var payload = plan.Injections.FirstOrDefault(item => item.Kind == "payload");
        if (payload is not null && !Directory.Exists(payload.SourcePath))
        {
            throw new DirectoryNotFoundException("载荷目录不存在：" + payload.SourcePath);
        }

        var mountDirectory = Path.Combine(plan.OutputDirectory, ".mount-" + plan.PlanId);
        if (Directory.Exists(mountDirectory) && Directory.EnumerateFileSystemEntries(mountDirectory).Any())
        {
            // 上次中断的残留：先尝试 Discard 卸载，再清理目录，避免卡死无法重试。
            await CleanupStaleMountAsync(mountDirectory, options, cancellationToken).ConfigureAwait(false);
        }

        Directory.CreateDirectory(mountDirectory);

        var mounted = false;
        var unmounted = false;
        try
        {
            var mount = await _dism.MountImageAsync(
                plan.OutputWimPath,
                plan.WimIndex,
                mountDirectory,
                options,
                cancellationToken).ConfigureAwait(false);
            if (!mount.Succeeded)
            {
                throw new DismException(
                    "WIM 挂载失败：" + mount.Message,
                    mount.ExitCode,
                    mount.StandardOutput,
                    mount.StandardError);
            }

            mounted = true;
            await LogAsync("pe.build.mounted", plan.PlanId, mount.CommandLine).ConfigureAwait(false);

            var injected = new List<PeInjectedFileRecord>();
            injected.Add(await InjectHookAsync(hook, mountDirectory, cancellationToken).ConfigureAwait(false));
            if (payload is not null)
            {
                injected.Add(await InjectPayloadAsync(payload, mountDirectory, cancellationToken).ConfigureAwait(false));
            }

            var unmount = await _dism.UnmountImageAsync(mountDirectory, commit: true, options, cancellationToken)
                .ConfigureAwait(false);
            if (!unmount.Succeeded)
            {
                throw new DismException(
                    "WIM 提交失败：" + unmount.Message,
                    unmount.ExitCode,
                    unmount.StandardOutput,
                    unmount.StandardError);
            }

            unmounted = true;
            await LogAsync("pe.build.committed", plan.PlanId, unmount.CommandLine).ConfigureAwait(false);

            var sha256 = await ComputeFileSha256Async(plan.OutputWimPath, cancellationToken).ConfigureAwait(false);
            var size = new FileInfo(plan.OutputWimPath).Length;
            await LogAsync("pe.build.completed", plan.PlanId, $"bytes={size} sha256={sha256}").ConfigureAwait(false);
            return new PeBuildReport
            {
                BuildId = plan.PlanId,
                PlanId = plan.PlanId,
                CompletedAtUtc = DateTimeOffset.UtcNow,
                OutputWimPath = plan.OutputWimPath,
                OutputWimBytes = size,
                OutputWimSha256 = sha256,
                InjectedFiles = injected,
                Summary = $"注入 {injected.Count} 项；输出 {size} 字节。"
            };
        }
        finally
        {
            if (mounted && !unmounted)
            {
                try
                {
                    await _dism.UnmountImageAsync(mountDirectory, commit: false, options, CancellationToken.None)
                        .ConfigureAwait(false);
                    await LogAsync("pe.build.discarded", plan.PlanId, "异常路径已 Discard 卸载。")
                        .ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is DismException or IOException)
                {
                    await LogAsync("pe.build.discard-failed", plan.PlanId, exception.ToString())
                        .ConfigureAwait(false);
                }
            }

            try
            {
                if (Directory.Exists(mountDirectory) && !Directory.EnumerateFileSystemEntries(mountDirectory).Any())
                {
                    Directory.Delete(mountDirectory);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private async Task CleanupStaleMountAsync(
        string mountDirectory,
        DismExecutionOptions options,
        CancellationToken cancellationToken)
    {
        try
        {
            var unmount = await _dism.UnmountImageAsync(mountDirectory, commit: false, options, cancellationToken)
                .ConfigureAwait(false);
            await LogAsync("pe.build.stale-mount-discarded", mountDirectory, unmount.CommandLine).ConfigureAwait(false);
        }
        catch (DismException)
        {
            // 残留目录可能已不是有效挂载点，忽略卸载失败并继续清理目录本身。
        }

        try
        {
            Directory.Delete(mountDirectory, recursive: true);
        }
        catch (IOException exception)
        {
            throw new InvalidOperationException("挂载目录残留无法清理（可能被占用）：" + mountDirectory, exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new InvalidOperationException("挂载目录残留无法清理（权限不足）：" + mountDirectory, exception);
        }
    }

    private static async Task<PeInjectedFileRecord> InjectHookAsync(
        PeInjectionRecord hook,
        string mountDirectory,
        CancellationToken cancellationToken)
    {
        var targetPath = Path.Combine(mountDirectory, hook.TargetPath);
        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
        File.Copy(hook.SourcePath, targetPath, overwrite: true);
        var sha256 = await ComputeFileSha256Async(targetPath, cancellationToken).ConfigureAwait(false);
        return new PeInjectedFileRecord(hook.TargetPath, new FileInfo(targetPath).Length, sha256);
    }

    private static async Task<PeInjectedFileRecord> InjectPayloadAsync(
        PeInjectionRecord payload,
        string mountDirectory,
        CancellationToken cancellationToken)
    {
        var targetRoot = Path.Combine(mountDirectory, payload.TargetPath);
        var sourceRoot = Path.GetFullPath(payload.SourcePath);
        long totalBytes = 0;
        var files = 0;
        var treeHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var entries = new List<string>();
        foreach (var sourceFile in Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(sourceRoot, sourceFile);
            var targetFile = Path.Combine(targetRoot, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
            File.Copy(sourceFile, targetFile, overwrite: true);
            var sha256 = await ComputeFileSha256Async(targetFile, cancellationToken).ConfigureAwait(false);
            var size = new FileInfo(targetFile).Length;
            totalBytes += size;
            files++;
            entries.Add(relative.Replace('\\', '/') + "|" + sha256);
        }

        entries.Sort(StringComparer.Ordinal);
        treeHash.AppendData(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', entries)));
        var aggregate = Convert.ToHexStringLower(treeHash.GetHashAndReset());
        treeHash.Dispose();
        return new PeInjectedFileRecord(
            payload.TargetPath + $" ({files} files)",
            totalBytes,
            aggregate);
    }

    private static async Task<string> ComputeFileSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    private Task LogAsync(string message, string planId, string? detail)
        => _logger?.LogAsync(
            LogEntry.Create(
                LogLevel.Information,
                message,
                null,
                new Dictionary<string, object?>
                {
                    ["planId"] = planId,
                    ["detail"] = detail
                }),
            CancellationToken.None) ?? Task.CompletedTask;
}
