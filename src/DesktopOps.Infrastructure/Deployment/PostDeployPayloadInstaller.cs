namespace DesktopOps.Infrastructure.Deployment;

/// <summary>部署后载荷安装结果。</summary>
/// <param name="Enabled">介质是否包含载荷（含应用与快照）并启用安装。</param>
/// <param name="Succeeded">安装（或 dry-run 规划）是否成功。</param>
/// <param name="Message">说明（中文）。</param>
/// <param name="AppTargetDirectory">目标系统上的应用安装目录。</param>
/// <param name="MarkerTargetPath">目标系统上的快照/标记文件路径。</param>
public sealed record PostDeployPayloadInstallResult(
    bool Enabled,
    bool Succeeded,
    string Message,
    string AppTargetDirectory,
    string MarkerTargetPath);

/// <summary>
/// 部署后载荷安装器：PE 内把介质盘上的自包含应用与快照复制到目标 Windows 盘
/// （Program Files\DesktopOps 与 ProgramData\DesktopOps\post-deploy.json）。
/// </summary>
public static class PostDeployPayloadInstaller
{
    /// <summary>载荷未启用时的固定提示。</summary>
    public const string DisabledMessage = "未启用部署后自动安装（介质未包含 DesktopOps 载荷）。";

    /// <summary>取介质盘上的应用源目录。</summary>
    public static string GetSourceAppDirectory(string mediaRoot)
        => string.IsNullOrWhiteSpace(mediaRoot) ? string.Empty : PostDeployConstants.GetMediaAppDirectory(mediaRoot);

    /// <summary>取介质盘上的快照文件路径。</summary>
    public static string GetSourceSnapshotPath(string mediaRoot)
        => string.IsNullOrWhiteSpace(mediaRoot) ? string.Empty : PostDeployConstants.GetMediaSnapshotPath(mediaRoot);

    /// <summary>介质是否包含 DesktopOps 载荷（以 DesktopOps.App.exe 存在为准）。</summary>
    public static bool HasPayload(string mediaRoot)
    {
        if (string.IsNullOrWhiteSpace(mediaRoot))
        {
            return false;
        }

        return File.Exists(Path.Combine(GetSourceAppDirectory(mediaRoot), PostDeployConstants.AppExecutableName));
    }

    /// <summary>尝试把介质上的载荷安装（复制）到目标 Windows 盘。</summary>
    /// <param name="mediaRoot">非目标介质根目录。</param>
    /// <param name="windowsDrive">目标 Windows 盘符（如 W:）。</param>
    /// <param name="dryRun">为 true 时不写盘，只返回计划说明。</param>
    /// <returns>安装结果；除极端参数问题外不抛异常。</returns>
    public static PostDeployPayloadInstallResult TryInstall(string mediaRoot, string windowsDrive, bool dryRun = false)
    {
        var appTarget = string.IsNullOrWhiteSpace(windowsDrive)
            ? string.Empty
            : PostDeployConstants.GetInstalledAppDirectory(windowsDrive);
        var markerTarget = string.IsNullOrWhiteSpace(windowsDrive)
            ? string.Empty
            : PostDeployConstants.GetMarkerPathForWindowsDrive(windowsDrive);

        if (!HasPayload(mediaRoot))
        {
            return new PostDeployPayloadInstallResult(false, true, DisabledMessage, appTarget, markerTarget);
        }

        var sourceApp = GetSourceAppDirectory(mediaRoot);
        var sourceSnapshot = GetSourceSnapshotPath(mediaRoot);
        try
        {
            if (!File.Exists(sourceSnapshot) || new FileInfo(sourceSnapshot).Length == 0)
            {
                return new PostDeployPayloadInstallResult(
                    true,
                    false,
                    "部署后载荷不完整：缺少软件快照文件或文件为空：" + sourceSnapshot,
                    appTarget,
                    markerTarget);
            }

            if (string.IsNullOrWhiteSpace(windowsDrive))
            {
                return new PostDeployPayloadInstallResult(
                    true,
                    false,
                    "未提供目标 Windows 盘符，无法安装部署后载荷。",
                    appTarget,
                    markerTarget);
            }

            if (dryRun)
            {
                return new PostDeployPayloadInstallResult(
                    true,
                    true,
                    "dry-run：将复制载荷到 " + appTarget + " 并写入快照 " + markerTarget + "。",
                    appTarget,
                    markerTarget);
            }

            if (Directory.Exists(appTarget))
            {
                Directory.Delete(appTarget, recursive: true);
            }

            CopyDirectoryRecursive(sourceApp, appTarget);

            var markerDirectory = Path.GetDirectoryName(markerTarget);
            if (!string.IsNullOrEmpty(markerDirectory))
            {
                Directory.CreateDirectory(markerDirectory);
            }

            File.Copy(sourceSnapshot, markerTarget, overwrite: true);

            return new PostDeployPayloadInstallResult(
                true,
                true,
                "已复制部署后载荷到 " + appTarget + " 并写入快照 " + markerTarget + "。",
                appTarget,
                markerTarget);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return new PostDeployPayloadInstallResult(
                true,
                false,
                "安装部署后载荷失败：" + exception.Message,
                appTarget,
                markerTarget);
        }
    }

    private static void CopyDirectoryRecursive(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        }

        foreach (var directory in Directory.GetDirectories(source))
        {
            CopyDirectoryRecursive(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }
    }
}
