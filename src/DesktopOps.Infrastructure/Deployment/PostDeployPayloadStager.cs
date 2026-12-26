namespace DesktopOps.Infrastructure.Deployment;

/// <summary>部署后载荷暂存结果（复制自包含应用到介质盘并写入软件快照）。</summary>
/// <param name="Succeeded">是否成功。</param>
/// <param name="AppTargetDirectory">介质盘上的应用目标目录。</param>
/// <param name="SnapshotPath">介质盘上的快照文件路径。</param>
/// <param name="FileCount">已复制文件数。</param>
/// <param name="Bytes">已复制字节数。</param>
/// <param name="Errors">错误信息（中文）。</param>
public sealed record PostDeployPayloadStageResult(
    bool Succeeded,
    string AppTargetDirectory,
    string SnapshotPath,
    int FileCount,
    long Bytes,
    IReadOnlyList<string> Errors);

/// <summary>
/// 部署后载荷暂存器：把自包含 DesktopOps 应用与勾选软件快照复制到非目标介质盘，
/// 供目标系统首次登录时安装。仅复制文件，不写注册表、不启动进程。
/// </summary>
public sealed class PostDeployPayloadStager
{
    /// <summary>目标盘空间预留（64 MiB），避免写满介质盘。</summary>
    public const long ReserveBytes = 64L * 1024 * 1024;

    private readonly Func<string, long> _freeSpaceProvider;

    /// <summary>创建暂存器。</summary>
    /// <param name="freeSpaceProvider">可用空间探测（入参为盘符根或目录；缺省用 DriveInfo）。</param>
    public PostDeployPayloadStager(Func<string, long>? freeSpaceProvider = null)
    {
        _freeSpaceProvider = freeSpaceProvider ?? DefaultFreeSpace;
    }

    /// <summary>暂存自包含应用与软件快照到介质盘（幂等：先清理旧目标目录再复制）。</summary>
    /// <param name="appSourceDirectory">自包含应用源目录（须包含 DesktopOps.App.exe）。</param>
    /// <param name="mediaRoot">非目标介质根目录。</param>
    /// <param name="selectedIds">部署前勾选的软件 ID（可为空）。</param>
    /// <param name="appVersion">应用版本（可选）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>暂存结果；除取消外不抛出异常。</returns>
    public async Task<PostDeployPayloadStageResult> StageAsync(
        string appSourceDirectory,
        string mediaRoot,
        IReadOnlyList<string> selectedIds,
        string? appVersion = null,
        CancellationToken cancellationToken = default)
    {
        var errors = new List<string>();
        var targetAppDirectory = string.IsNullOrWhiteSpace(mediaRoot)
            ? string.Empty
            : PostDeployConstants.GetMediaAppDirectory(mediaRoot);
        var snapshotPath = string.IsNullOrWhiteSpace(mediaRoot)
            ? string.Empty
            : PostDeployConstants.GetMediaSnapshotPath(mediaRoot);

        if (string.IsNullOrWhiteSpace(appSourceDirectory) || !Directory.Exists(appSourceDirectory))
        {
            errors.Add("应用源目录不存在：" + appSourceDirectory);
            return new PostDeployPayloadStageResult(false, targetAppDirectory, snapshotPath, 0, 0, errors);
        }

        if (!File.Exists(Path.Combine(appSourceDirectory, PostDeployConstants.AppExecutableName)))
        {
            errors.Add("应用源目录缺少 " + PostDeployConstants.AppExecutableName + "：" + appSourceDirectory);
            return new PostDeployPayloadStageResult(false, targetAppDirectory, snapshotPath, 0, 0, errors);
        }

        if (string.IsNullOrWhiteSpace(mediaRoot))
        {
            errors.Add("介质根目录不能为空。");
            return new PostDeployPayloadStageResult(false, targetAppDirectory, snapshotPath, 0, 0, errors);
        }

        try
        {
            var sourceRoot = Path.GetFullPath(appSourceDirectory);
            var targetRoot = Path.GetFullPath(targetAppDirectory);
            if (IsSameOrInside(targetRoot, sourceRoot))
            {
                errors.Add("介质应用目录不能位于应用源目录内：" + targetRoot);
                return new PostDeployPayloadStageResult(false, targetAppDirectory, snapshotPath, 0, 0, errors);
            }

            var files = EnumerateSourceFiles(sourceRoot);
            long totalBytes = 0;
            foreach (var file in files)
            {
                totalBytes += new FileInfo(file).Length;
            }

            var needed = totalBytes + ReserveBytes;
            var probeTarget = Path.GetPathRoot(targetRoot);
            var available = _freeSpaceProvider(string.IsNullOrEmpty(probeTarget) ? targetRoot : probeTarget);
            if (available < needed)
            {
                errors.Add("介质盘可用空间不足：需要 " + needed + " 字节，可用 " + available + " 字节。");
                return new PostDeployPayloadStageResult(false, targetAppDirectory, snapshotPath, 0, 0, errors);
            }

            if (Directory.Exists(targetRoot))
            {
                Directory.Delete(targetRoot, recursive: true);
            }

            Directory.CreateDirectory(targetRoot);

            var copiedCount = 0;
            long copiedBytes = 0;
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(sourceRoot, file);
                var destination = Path.Combine(targetRoot, relative);
                var destinationDirectory = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(destinationDirectory))
                {
                    Directory.CreateDirectory(destinationDirectory);
                }

                File.Copy(file, destination, overwrite: true);
                copiedCount++;
                copiedBytes += new FileInfo(file).Length;
            }

            var marker = new PostDeployMarker
            {
                SelectedIds = (selectedIds ?? []).Distinct(StringComparer.Ordinal).ToList(),
                AppVersion = appVersion ?? string.Empty,
                Source = "deploy"
            };
            if (!new PostDeployMarkerStore(snapshotPath).TryWrite(marker, out var snapshotError))
            {
                errors.Add(snapshotError ?? "快照写入失败。");
                return new PostDeployPayloadStageResult(false, targetAppDirectory, snapshotPath, copiedCount, copiedBytes, errors);
            }

            return new PostDeployPayloadStageResult(true, targetAppDirectory, snapshotPath, copiedCount, copiedBytes, errors);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            errors.Add("暂存部署后载荷失败：" + exception.Message);
            return new PostDeployPayloadStageResult(false, targetAppDirectory, snapshotPath, 0, 0, errors);
        }
    }

    /// <summary>枚举源目录文件：跳过任意层级的 publish 目录、根级 logs/tmp 目录与 .log 文件。</summary>
    private static List<string> EnumerateSourceFiles(string sourceRoot)
    {
        var result = new List<string>();
        Collect(sourceRoot, isRoot: true, result);
        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;

        static void Collect(string directory, bool isRoot, List<string> files)
        {
            foreach (var file in Directory.GetFiles(directory))
            {
                if (string.Equals(Path.GetExtension(file), ".log", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                files.Add(file);
            }

            foreach (var child in Directory.GetDirectories(directory))
            {
                var name = Path.GetFileName(child);
                if (string.Equals(name, "publish", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (isRoot
                    && (string.Equals(name, "logs", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(name, "log", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(name, "tmp", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                Collect(child, isRoot: false, files);
            }
        }
    }

    private static bool IsSameOrInside(string candidate, string root)
    {
        var normalizedCandidate = candidate.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var normalizedRoot = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(normalizedCandidate, normalizedRoot, StringComparison.OrdinalIgnoreCase)
            || normalizedCandidate.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static long DefaultFreeSpace(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root))
            {
                return long.MaxValue;
            }

            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return long.MaxValue;
        }
    }
}
