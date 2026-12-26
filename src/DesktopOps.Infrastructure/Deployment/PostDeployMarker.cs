using System.Text;
using System.Text.Json;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>部署后首登自动安装快照（仅包含软件 ID 等非敏感信息）。</summary>
public sealed record PostDeployMarker
{
    /// <summary>当前快照 schema 版本。</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>schema 版本。</summary>
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>部署前勾选的软件 ID（按清单 ID 为准）。</summary>
    public IReadOnlyList<string> SelectedIds { get; init; } = [];

    /// <summary>生成时间（UTC）。</summary>
    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>生成快照的应用版本。</summary>
    public string AppVersion { get; init; } = string.Empty;

    /// <summary>快照来源标识。</summary>
    public string Source { get; init; } = "deploy";
}

/// <summary>部署后自动安装链路的常量与路径约定（宿主、PE、新系统应用共用）。</summary>
public static class PostDeployConstants
{
    /// <summary>介质目录下自包含应用目录名。</summary>
    public const string AppDirectoryName = "DesktopOpsApp";

    /// <summary>介质目录下快照目录名。</summary>
    public const string SnapshotDirectoryName = "DesktopOpsPostDeploy";

    /// <summary>快照文件名。</summary>
    public const string SnapshotFileName = "post-deploy.json";

    /// <summary>应用主程序文件名。</summary>
    public const string AppExecutableName = "DesktopOps.App.exe";

    /// <summary>新系统安装目录（Program Files 下）。</summary>
    public const string InstalledDirectoryName = "DesktopOps";

    /// <summary>新系统 ProgramData 下的相对目录。</summary>
    public const string ProgramDataDirectoryName = "DesktopOps";

    /// <summary>一次性交互登录计划任务名。</summary>
    public const string LaunchTaskName = "DesktopOpsPostDeploy";

    /// <summary>写入目标系统 Windows\Setup\Scripts\DesktopOps 下的任务 XML 文件名。</summary>
    public const string LaunchTaskXmlFileName = "desktopops-postdeploy.xml";

    /// <summary>目标系统内的任务 XML 路径（固定 C: 系统盘）。</summary>
    public const string InOsLaunchTaskXmlPath =
        @"C:\Windows\Setup\Scripts\DesktopOps\" + LaunchTaskXmlFileName;

    /// <summary>specialize 阶段注册一次性任务的命令。</summary>
    public const string LaunchTaskRegisterCommand =
        "cmd /c schtasks /create /f /tn " + LaunchTaskName + " /xml \"" + InOsLaunchTaskXmlPath + "\"";

    /// <summary>应用进程参数（跳转软件安装页并进入部署后模式）。</summary>
    public const string AppLaunchArguments = "--route software --post-deploy";

    /// <summary>取介质下的应用目录。</summary>
    public static string GetMediaAppDirectory(string mediaRoot)
        => Path.Combine(mediaRoot, AppDirectoryName);

    /// <summary>取介质下的软件快照文件路径。</summary>
    public static string GetMediaSnapshotPath(string mediaRoot)
        => Path.Combine(mediaRoot, SnapshotDirectoryName, SnapshotFileName);

    /// <summary>取目标 Windows 盘（如 W:）上的应用安装目录。</summary>
    public static string GetInstalledAppDirectory(string windowsDrive)
        => Path.Combine(windowsDrive, "Program Files", InstalledDirectoryName);

    /// <summary>取目标 Windows 盘（如 W:）上的快照/标记文件路径。</summary>
    public static string GetMarkerPathForWindowsDrive(string windowsDrive)
        => Path.Combine(windowsDrive, "ProgramData", ProgramDataDirectoryName, SnapshotFileName);

    /// <summary>取当前系统 ProgramData 下的快照/标记文件路径。</summary>
    public static string GetDefaultMarkerPath()
        => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            ProgramDataDirectoryName,
            SnapshotFileName);
}

/// <summary>软件选择快照的 JSON 读写/校验/删除。</summary>
public sealed class PostDeployMarkerStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    /// <summary>创建指定路径的存储。</summary>
    public PostDeployMarkerStore(string markerPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(markerPath);
        MarkerPath = Path.GetFullPath(markerPath);
    }

    /// <summary>快照文件完整路径。</summary>
    public string MarkerPath { get; }

    /// <summary>创建默认 ProgramData 路径的存储。</summary>
    public static PostDeployMarkerStore CreateDefault()
        => new(PostDeployConstants.GetDefaultMarkerPath());

    /// <summary>尝试读取并校验快照；失败返回 null 并通过 error 说明原因。</summary>
    public PostDeployMarker? TryRead(out string? error)
    {
        error = null;
        if (!File.Exists(MarkerPath))
        {
            error = "快照文件不存在：" + MarkerPath;
            return null;
        }

        try
        {
            var json = File.ReadAllText(MarkerPath);
            var marker = JsonSerializer.Deserialize<PostDeployMarker>(json, JsonOptions);
            if (marker is null)
            {
                error = "快照内容为空。";
                return null;
            }

            if (marker.SchemaVersion != PostDeployMarker.CurrentSchemaVersion)
            {
                error = "不支持的快照 schema 版本：" + marker.SchemaVersion;
                return null;
            }

            return marker with
            {
                SelectedIds = marker.SelectedIds
                    ?? []
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            error = "快照读取失败：" + exception.Message;
            return null;
        }
    }

    /// <summary>写入快照（UTF-8 无 BOM，自动创建目录）。</summary>
    public bool TryWrite(PostDeployMarker marker, out string? error)
    {
        ArgumentNullException.ThrowIfNull(marker);
        error = null;
        try
        {
            var directory = Path.GetDirectoryName(MarkerPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(marker, JsonOptions);
            File.WriteAllText(MarkerPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            error = "快照写入失败：" + exception.Message;
            return false;
        }
    }

    /// <summary>删除快照（不存在也算成功）。</summary>
    public bool TryDelete(out string? error)
    {
        error = null;
        try
        {
            if (File.Exists(MarkerPath))
            {
                File.Delete(MarkerPath);
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            error = "快照删除失败：" + exception.Message;
            return false;
        }
    }
}
