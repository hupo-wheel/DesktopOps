using System.Globalization;
using DesktopOps.Infrastructure.Imaging;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>介质落位请求。</summary>
/// <param name="SourcePath">已校验的镜像文件（ISO / WIM / ESD）。</param>
/// <param name="TargetDriveRoot">将被格式化的目标分区盘符根（如 C:）；介质不得落在该分区。</param>
/// <param name="SourceSha256">源镜像 SHA256（可选；用于确认已有暂存介质属于同一镜像，避免同大小换镜像时误复用）。</param>
public sealed record MediaStageRequest(string SourcePath, string TargetDriveRoot, string? SourceSha256 = null);

/// <summary>介质落位结果。</summary>
/// <param name="Succeeded">是否成功。</param>
/// <param name="MediaRoot">PE 可见的介质根（如 D: 或 D:\DesktopOpsMedia）。</param>
/// <param name="InstallRelativePath">介质根下 install 映像相对路径（sources\install.wim|esd）。</param>
/// <param name="ImagePath">落位后的 install 映像完整路径。</param>
/// <param name="Bytes">install 映像字节数。</param>
/// <param name="Reused">是否复用已有介质（未发生复制）。</param>
/// <param name="Errors">错误列表。</param>
public sealed record MediaStageResult(
    bool Succeeded,
    string MediaRoot,
    string InstallRelativePath,
    string? ImagePath,
    long Bytes,
    bool Reused,
    IReadOnlyList<string> Errors);

/// <summary>可写固定磁盘候选。</summary>
/// <param name="Root">盘符根（如 D:）。</param>
/// <param name="FreeBytes">可用空间（字节）。</param>
public sealed record MediaDriveCandidate(string Root, long FreeBytes);

/// <summary>介质落位规划（纯函数，供单测）。</summary>
public static class MediaStagingPlanner
{
    /// <summary>约定的介质目录名（PE 侧 MediaLocator 会在 &lt;盘符&gt;\DesktopOpsMedia 下兜底查找）。</summary>
    public const string MediaDirectoryName = MediaLocator.MediaDirectoryName;

    /// <summary>落位后保留的空间余量（字节）。</summary>
    public const long ReserveBytes = 512L * 1024 * 1024;

    /// <summary>归一化盘符根（C / C: / C:\ → C:）；非法输入返回空串。</summary>
    /// <param name="root">原始盘符文本。</param>
    /// <returns>归一化盘符根；非法为空串。</returns>
    public static string NormalizeRoot(string? root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return string.Empty;
        }

        var text = root.Trim().TrimEnd('\\', '/');
        if (text.Length == 1 && char.IsAsciiLetter(text[0]))
        {
            text += ":";
        }

        return text.Length == 2 && char.IsAsciiLetter(text[0]) && text[1] == ':'
            ? text
            : string.Empty;
    }

    /// <summary>判断源镜像是否已位于非目标分区的 sources\install.wim|esd 标准布局（PE 可直接自动探测，无需复制）。</summary>
    /// <param name="sourcePath">源镜像路径。</param>
    /// <param name="targetDriveRoot">将被格式化的目标分区盘符根。</param>
    /// <param name="mediaRoot">命中的介质根。</param>
    /// <param name="installRelativePath">介质根下相对路径。</param>
    /// <returns>是否可直接复用。</returns>
    public static bool TryUseExistingLayout(
        string sourcePath,
        string targetDriveRoot,
        out string mediaRoot,
        out string installRelativePath)
    {
        mediaRoot = string.Empty;
        installRelativePath = string.Empty;
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return false;
        }

        string full;
        try
        {
            full = Path.GetFullPath(sourcePath.Trim());
        }
        catch (ArgumentException)
        {
            return false;
        }

        var fileName = Path.GetFileName(full);
        if (!string.Equals(fileName, "install.wim", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(fileName, "install.esd", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var sourcesDir = Path.GetDirectoryName(full);
        if (sourcesDir is null
            || !string.Equals(Path.GetFileName(sourcesDir), "sources", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var target = NormalizeRoot(targetDriveRoot);
        var pathRoot = Path.GetPathRoot(full);
        if (target.Length == 0 || pathRoot is null
            || string.Equals(pathRoot.TrimEnd('\\'), target, StringComparison.OrdinalIgnoreCase))
        {
            return false; // 位于将被格式化的分区上：不可直接复用。
        }

        var parent = Path.GetDirectoryName(sourcesDir);
        if (parent is null)
        {
            return false;
        }

        mediaRoot = parent.TrimEnd('\\');
        installRelativePath = "sources\\" + fileName.ToLowerInvariant();
        return true;
    }

    /// <summary>在候选固定磁盘中选择可用空间最大的非目标分区（需满足 imageBytes + ReserveBytes）。</summary>
    /// <param name="targetDriveRoot">目标分区盘符根。</param>
    /// <param name="candidates">固定磁盘候选。</param>
    /// <param name="imageBytes">install 映像字节数。</param>
    /// <param name="sourceImagePath">源镜像路径（可选）；承载该路径的候选被排除，避免同盘复制出两份镜像。</param>
    /// <returns>选中的盘符根（如 D:）；无可用时为 null。</returns>
    public static string? ChooseDestinationRoot(
        string targetDriveRoot,
        IEnumerable<MediaDriveCandidate> candidates,
        long imageBytes,
        string? sourceImagePath = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var target = NormalizeRoot(targetDriveRoot);
        var required = Math.Max(0, imageBytes) + ReserveBytes;
        string? best = null;
        long bestFree = -1;
        foreach (var candidate in candidates)
        {
            var normalized = NormalizeCandidateRoot(candidate.Root);
            if (normalized.Length == 0
                || string.Equals(normalized, target, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(sourceImagePath)
                && StorageCandidateLocator.Covers(normalized, sourceImagePath))
            {
                continue; // 源镜像就在该卷上：再复制一份等于同盘两份。
            }

            if (candidate.FreeBytes < required)
            {
                continue;
            }

            if (candidate.FreeBytes > bestFree)
            {
                best = normalized;
                bestFree = candidate.FreeBytes;
            }
        }

        return best;
    }

    internal static string NormalizeCandidateRoot(string? root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return string.Empty;
        }

        var drive = NormalizeRoot(root);
        if (drive.Length > 0)
        {
            return drive;
        }

        try
        {
            return Path.GetFullPath(root.Trim()).TrimEnd('\\');
        }
        catch (ArgumentException)
        {
            return string.Empty;
        }
    }
}

/// <summary>把安装镜像落位到非目标分区的 DesktopOpsMedia\sources\install.wim|esd，使 PE 格式化目标分区后仍可读取。</summary>
public sealed class DeploymentMediaStager
{
    private readonly IIsoMounter? _mounter;
    private readonly Func<IReadOnlyList<MediaDriveCandidate>> _drives;

    /// <summary>创建落位器。</summary>
    /// <param name="mounter">ISO 只读挂载器（ISO 源需要；WIM/ESD 源可为 null）。</param>
    /// <param name="drives">固定磁盘候选枚举（测试注入；缺省枚举本机就绪固定磁盘）。</param>
    public DeploymentMediaStager(IIsoMounter? mounter, Func<IReadOnlyList<MediaDriveCandidate>>? drives = null)
    {
        _mounter = mounter;
        _drives = drives ?? EnumerateFixedDrives;
    }

    /// <summary>枚举本机就绪固定磁盘（含可用空间）。</summary>
    /// <returns>候选列表。</returns>
    public static IReadOnlyList<MediaDriveCandidate> EnumerateFixedDrives()
        => EnumerateDrivesAndMountPoints(null);

    /// <summary>枚举候选卷：就绪磁盘盘符 + 快照中的 NTFS 挂载点（挂载点卷无盘符时仍可选用）。</summary>
    /// <param name="snapshot">磁盘布局快照（可选；向导探测结果，用于发现挂载点卷）。</param>
    /// <returns>候选列表（按可用空间降序）。</returns>
    public static IReadOnlyList<MediaDriveCandidate> EnumerateDrivesAndMountPoints(EspProbeSnapshot? snapshot)
    {
        var merged = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in StorageCandidateLocator.FromLogicalDrives())
        {
            merged[candidate.Root] = candidate.FreeBytes;
        }

        if (snapshot is not null)
        {
            foreach (var candidate in StorageCandidateLocator.FromSnapshot(snapshot))
            {
                if (candidate.Kind != StorageCandidateKind.MountPoint)
                {
                    continue;
                }

                if (!merged.TryGetValue(candidate.Root, out var known) || candidate.FreeBytes > known)
                {
                    merged[candidate.Root] = candidate.FreeBytes;
                }
            }
        }

        return merged
            .Select(entry => new MediaDriveCandidate(entry.Key, entry.Value))
            .OrderByDescending(item => item.FreeBytes)
            .ToList();
    }

    /// <summary>执行落位（幂等：已有同大小文件直接复用；目标分区永不被选用）。</summary>
    /// <param name="request">落位请求。</param>
    /// <param name="progress">进度文本回调（可选）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>落位结果。</returns>
    public async Task<MediaStageResult> StageAsync(
        MediaStageRequest request,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var target = MediaStagingPlanner.NormalizeRoot(request.TargetDriveRoot);
        if (target.Length == 0)
        {
            return Fail("目标分区盘符为空或非法（期望形如 C:）：无法选择非目标分区存放安装介质。");
        }

        if (string.IsNullOrWhiteSpace(request.SourcePath) || !File.Exists(request.SourcePath))
        {
            return Fail("镜像源文件不存在：" + request.SourcePath);
        }

        var sourceFull = Path.GetFullPath(request.SourcePath.Trim());
        var extension = Path.GetExtension(sourceFull).ToLowerInvariant();

        if (extension is ".wim" or ".esd")
        {
            if (MediaStagingPlanner.TryUseExistingLayout(sourceFull, target, out var mediaRoot, out var relative))
            {
                return new MediaStageResult(
                    true, mediaRoot, relative, sourceFull, new FileInfo(sourceFull).Length, Reused: true, []);
            }

            return await Task.Run(
                () => CopyImage(sourceFull, extension, target, progress, request.SourceSha256, sourceFull),
                cancellationToken).ConfigureAwait(false);
        }

        if (extension == ".iso")
        {
            if (_mounter is null)
            {
                return Fail("未配置 ISO 挂载器：无法从 ISO 提取 sources\\install.wim|esd。");
            }

            await using var mount = await _mounter.MountAsync(sourceFull, cancellationToken).ConfigureAwait(false);
            var mountedRoot = mount.DriveLetter.TrimEnd('\\');
            var wim = mountedRoot + "\\sources\\install.wim";
            if (File.Exists(wim))
            {
                // 排除 ISO 文件所在卷：否则大 ISO 与解出的 wim 同盘共存。
                return await Task.Run(
                    () => CopyImage(wim, ".wim", target, progress, request.SourceSha256, sourceFull),
                    cancellationToken).ConfigureAwait(false);
            }

            var esd = mountedRoot + "\\sources\\install.esd";
            if (File.Exists(esd))
            {
                return await Task.Run(
                    () => CopyImage(esd, ".esd", target, progress, request.SourceSha256, sourceFull),
                    cancellationToken).ConfigureAwait(false);
            }

            return Fail("ISO 内未找到 sources\\install.wim 或 sources\\install.esd：" + sourceFull);
        }

        return Fail("不支持的镜像文件类型（仅支持 .iso / .wim / .esd）：" + sourceFull);
    }

    private MediaStageResult CopyImage(
        string sourceImageFile,
        string extension,
        string targetRoot,
        IProgress<string>? progress,
        string? sourceSha256,
        string? excludePath)
    {
        var size = new FileInfo(sourceImageFile).Length;
        var destination = MediaStagingPlanner.ChooseDestinationRoot(targetRoot, _drives(), size, excludePath);
        if (destination is null)
        {
            var requiredGb = (size + MediaStagingPlanner.ReserveBytes) / (1024d * 1024 * 1024);
            return Fail(string.Create(
                CultureInfo.InvariantCulture,
                $"未找到可存放安装介质的非目标分区（需要至少 {requiredGb:F1} GB 可用空间；目标分区与镜像源所在卷都会被排除。请准备数据分区或外接磁盘）。"));
        }

        var mediaRoot = destination + "\\" + MediaStagingPlanner.MediaDirectoryName;
        var relative = "sources\\install" + extension;
        var destinationFile = mediaRoot + "\\" + relative;
        var sidecarFile = destinationFile + SourceHashSidecarSuffix;
        var existing = new FileInfo(destinationFile);
        if (existing.Exists
            && existing.Length == size
            && IsSameSource(sourceImageFile, destinationFile, sidecarFile, sourceSha256))
        {
            return new MediaStageResult(true, mediaRoot, relative, destinationFile, size, Reused: true, []);
        }

        progress?.Report(string.Create(
            CultureInfo.InvariantCulture,
            $"正在复制安装映像到 {mediaRoot}（{size / (1024d * 1024 * 1024):F1} GB）…"));
        Directory.CreateDirectory(mediaRoot + "\\sources");
        TryDeleteFile(sidecarFile);
        // 直接写入目标文件，避免大文件复制后被杀毒/索引扫描短暂占用导致二次改名失败；占用时自动重试。
        ExecuteWithFileRetry(() => File.Copy(sourceImageFile, destinationFile, overwrite: true));

        if (IsSha256Hex(sourceSha256))
        {
            TryWriteSourceHash(sidecarFile, sourceSha256!);
        }
        else
        {
            TryDeleteFile(sidecarFile);
        }

        return new MediaStageResult(true, mediaRoot, relative, destinationFile, size, Reused: false, []);
    }

    private const string SourceHashSidecarSuffix = ".source.sha256";

    private const int FileRetryAttempts = 12;

    private static void ExecuteWithFileRetry(Action action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (IOException exception) when (attempt < FileRetryAttempts && IsSharingViolation(exception))
            {
                Thread.Sleep(TimeSpan.FromMilliseconds(Math.Min(2000, 250 * attempt)));
            }
        }
    }

    private static bool IsSharingViolation(IOException exception)
    {
        var code = exception.HResult & 0xFFFF;
        return code is 32 or 33;
    }

    private static bool IsSameSource(
        string sourceImageFile,
        string destinationFile,
        string sidecarFile,
        string? sourceSha256)
    {
        if (IsSha256Hex(sourceSha256) && TryReadSourceHash(sidecarFile) is { } recorded
            && string.Equals(recorded, sourceSha256, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!FilesHaveSameContent(sourceImageFile, destinationFile))
        {
            return false;
        }

        if (IsSha256Hex(sourceSha256))
        {
            TryWriteSourceHash(sidecarFile, sourceSha256!);
        }

        return true;
    }

    private static bool FilesHaveSameContent(string leftPath, string rightPath)
    {
        const int bufferSize = 81920;
        try
        {
            using var left = new FileStream(
                leftPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, FileOptions.SequentialScan);
            using var right = new FileStream(
                rightPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, FileOptions.SequentialScan);
            if (left.Length != right.Length)
            {
                return false;
            }

            var leftBuffer = new byte[bufferSize];
            var rightBuffer = new byte[bufferSize];
            while (true)
            {
                var leftRead = left.Read(leftBuffer, 0, bufferSize);
                var rightRead = right.Read(rightBuffer, 0, bufferSize);
                if (leftRead != rightRead)
                {
                    return false;
                }

                if (leftRead == 0)
                {
                    return true;
                }

                if (!leftBuffer.AsSpan(0, leftRead).SequenceEqual(rightBuffer.AsSpan(0, rightRead)))
                {
                    return false;
                }
            }
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsSha256Hex(string? value)
        => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    private static string? TryReadSourceHash(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void TryWriteSourceHash(string path, string sha256)
    {
        try
        {
            File.WriteAllText(path, sha256.Trim().ToLowerInvariant());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 记录来源哈希失败只影响下次是否复用，不阻断介质落位。
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static MediaStageResult Fail(string error)
        => new(false, string.Empty, string.Empty, null, 0, false, [error]);
}
