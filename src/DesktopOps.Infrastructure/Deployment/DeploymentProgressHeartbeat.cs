using System.Text;
using System.Text.Json;
using DesktopOps.Infrastructure.Pe.Guided;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>v2 计划 Progress 节点默认值（心跳文件名与阶段顺序）。</summary>
public static class DeploymentProgressDefaults
{
    /// <summary>心跳文件名（相对暂存目录/暂存根）。</summary>
    public const string HeartbeatFileName = "progress.json";

    /// <summary>PE 内阶段顺序（与部署链步骤对应）。</summary>
    public static IReadOnlyList<string> Stages { get; } =
        ["preflight", "format", "apply-image", "drivers", "packages", "bcdboot", "feature", "unattend", "done"];

    /// <summary>构造默认 Progress 节点。</summary>
    /// <returns>Progress 节点。</returns>
    public static DeploymentProgress CreateDefault() => new(HeartbeatFileName, Stages);
}

/// <summary>PE 内进度心跳工件（写 &lt;staging&gt;\progress.json 与 X:\DesktopOps\progress.json）。</summary>
/// <param name="Kind">工件类型。</param>
/// <param name="JobId">作业标识（可空）。</param>
/// <param name="StageId">当前阶段/步骤标识（如 D09.apply-image）。</param>
/// <param name="Title">阶段标题（人话）。</param>
/// <param name="Outcome">阶段状态（running/Executed/Skipped/Blocked/Failed/succeeded/failed）。</param>
/// <param name="UpdatedAtUtc">更新时间（UTC）。</param>
public sealed record DeploymentProgressHeartbeat(
    string Kind,
    string? JobId,
    string StageId,
    string Title,
    string Outcome,
    DateTimeOffset UpdatedAtUtc)
{
    /// <summary>类型标识。</summary>
    public const string HeartbeatKind = "desktopops.deployment-progress";
}

/// <summary>进度心跳读写（best-effort：写失败不影响部署链；读失败返回 null+错误）。</summary>
public static class DeploymentProgressStore
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>把心跳写入目录下的 progress.json（失败返回 null）。</summary>
    /// <param name="directory">目标目录。</param>
    /// <param name="heartbeat">心跳。</param>
    /// <returns>写入的文件路径；失败时为 null。</returns>
    public static string? TryWrite(string directory, DeploymentProgressHeartbeat heartbeat)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(heartbeat);
        try
        {
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, DeploymentProgressDefaults.HeartbeatFileName);
            File.WriteAllText(path, JsonSerializer.Serialize(heartbeat, DeploymentPlanStore.JsonOptions), Utf8NoBom);
            return path;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>读取目录下的 progress.json。</summary>
    /// <param name="directory">目录。</param>
    /// <param name="error">失败说明（不存在时为 null）。</param>
    /// <returns>心跳；不存在或损坏时为 null。</returns>
    public static DeploymentProgressHeartbeat? TryLoad(string directory, out string? error)
    {
        try
        {
            return TryLoadPath(Path.Combine(directory, DeploymentProgressDefaults.HeartbeatFileName), out error);
        }
        catch (ArgumentException)
        {
            error = null;
            return null;
        }
    }

    /// <summary>按完整路径读取心跳文件。</summary>
    /// <param name="path">progress.json 路径。</param>
    /// <param name="error">失败说明。</param>
    /// <returns>心跳；不存在或损坏时为 null。</returns>
    public static DeploymentProgressHeartbeat? TryLoadPath(string path, out string? error)
    {
        if (!File.Exists(path))
        {
            error = null;
            return null;
        }

        try
        {
            var heartbeat = JsonSerializer.Deserialize<DeploymentProgressHeartbeat>(
                File.ReadAllText(path), DeploymentPlanStore.JsonOptions);
            error = null;
            return heartbeat;
        }
        catch (JsonException exception)
        {
            error = "进度心跳 JSON 解析失败：" + exception.Message;
            return null;
        }
        catch (IOException exception)
        {
            error = "进度心跳读取失败：" + exception.Message;
            return null;
        }
        catch (UnauthorizedAccessException exception)
        {
            error = "进度心跳读取被拒绝：" + exception.Message;
            return null;
        }
    }
}
