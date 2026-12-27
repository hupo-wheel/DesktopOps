using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>登录后首登重任务的状态常量。</summary>
public static class PostLogonConstants
{
    /// <summary>一次性登录任务名。</summary>
    public const string TaskName = "DesktopOpsPostLogon";

    /// <summary>协调脚本文件名。</summary>
    public const string CoordinatorFileName = "desktopops-postlogon.ps1";

    /// <summary>目标系统内协调脚本路径。</summary>
    public const string InOsCoordinatorPath =
        @"C:\Windows\Setup\Scripts\DesktopOps\" + CoordinatorFileName;

    /// <summary>ProgramData 下状态目录名。</summary>
    public const string StateDirectoryName = "postlogon";

    /// <summary>状态文件名。</summary>
    public const string StateFileName = "state.json";

    /// <summary>任务 XML 文件名。</summary>
    public const string TaskXmlFileName = "desktopops-postlogon.xml";

    /// <summary>步骤状态：等待。</summary>
    public const string StatusPending = "Pending";

    /// <summary>步骤状态：执行中。</summary>
    public const string StatusRunning = "Running";

    /// <summary>步骤状态：完成。</summary>
    public const string StatusCompleted = "Completed";

    /// <summary>步骤状态：失败。</summary>
    public const string StatusFailed = "Failed";

    /// <summary>当前系统 ProgramData 下的状态目录。</summary>
    public static string GetDefaultStateDirectory()
        => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "DesktopOps",
            StateDirectoryName);

    /// <summary>当前系统默认状态文件路径。</summary>
    public static string GetDefaultStatePath()
        => Path.Combine(GetDefaultStateDirectory(), StateFileName);
}

/// <summary>登录后首登重任务单步状态。</summary>
public sealed record PostLogonStepState
{
    /// <summary>步骤序号（从 1 开始）。</summary>
    public int Index { get; init; }

    /// <summary>步骤描述。</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>步骤脚本文件名。</summary>
    public string FileName { get; init; } = string.Empty;

    /// <summary>状态（Pending / Running / Completed / Failed）。</summary>
    public string Status { get; init; } = PostLogonConstants.StatusPending;

    /// <summary>子进程退出码。</summary>
    public int? ExitCode { get; init; }

    /// <summary>耗时（毫秒）。</summary>
    public long DurationMs { get; init; }

    /// <summary>失败错误信息。</summary>
    public string? Error { get; init; }
}

/// <summary>登录后首登重任务总体状态（与协调脚本写入的 state.json 同构）。</summary>
public sealed record PostLogonState
{
    /// <summary>当前 schema 版本。</summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>总体状态（Pending / Running / Completed / Failed）。</summary>
    public string Status { get; init; } = PostLogonConstants.StatusPending;

    /// <summary>当前步骤描述。</summary>
    public string? CurrentStep { get; init; }

    /// <summary>当前步骤序号。</summary>
    public int CurrentIndex { get; init; }

    /// <summary>已完成步骤文件名。</summary>
    public IReadOnlyList<string> CompletedSteps { get; init; } = [];

    /// <summary>全部步骤状态。</summary>
    public IReadOnlyList<PostLogonStepState> Steps { get; init; } = [];

    /// <summary>失败信息。</summary>
    public string? Error { get; init; }

    /// <summary>最近更新时间（UTC）。</summary>
    public DateTimeOffset UpdatedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>全部完成时间（UTC）；仅 Completed 状态存在。</summary>
    public DateTimeOffset? CompletedAtUtc { get; init; }
}

/// <summary>登录后首登状态 JSON 读写；供协调脚本、应用等待窗口与部署后启动门禁共用。</summary>
public sealed class PostLogonStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        WriteIndented = true,
        Converters = { new TolerantNullableDateTimeOffsetConverter() }
    };

    /// <summary>创建指定路径的存储。</summary>
    public PostLogonStateStore(string statePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(statePath);
        StatePath = Path.GetFullPath(statePath);
    }

    /// <summary>状态文件完整路径。</summary>
    public string StatePath { get; }

    /// <summary>使用当前系统默认 ProgramData 路径。</summary>
    public static PostLogonStateStore CreateDefault()
        => new(PostLogonConstants.GetDefaultStatePath());

    /// <summary>读取状态；不存在或损坏返回 null。</summary>
    public PostLogonState? TryRead(out string? error)
    {
        error = null;
        if (!File.Exists(StatePath))
        {
            error = "状态文件不存在：" + StatePath;
            return null;
        }

        try
        {
            var json = File.ReadAllText(StatePath);
            var state = JsonSerializer.Deserialize<PostLogonState>(json, JsonOptions);
            if (state is null)
            {
                error = "状态文件内容为空。";
                return null;
            }

            if (state.SchemaVersion != 1)
            {
                error = "不支持的状态 schema 版本：" + state.SchemaVersion;
                return null;
            }

            return state with
            {
                CompletedSteps = state.CompletedSteps ?? [],
                Steps = state.Steps ?? []
            };
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            error = "状态读取失败：" + exception.Message;
            return null;
        }
    }

    /// <summary>写入状态（UTF-8 无 BOM，自动创建目录）。</summary>
    public bool TryWrite(PostLogonState state, out string? error)
    {
        ArgumentNullException.ThrowIfNull(state);
        error = null;
        try
        {
            var directory = Path.GetDirectoryName(StatePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(StatePath, JsonSerializer.Serialize(state, JsonOptions), new UTF8Encoding(false));
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            error = "状态写入失败：" + exception.Message;
            return false;
        }
    }

    /// <summary>当前开机时间（UTC）。</summary>
    public static DateTimeOffset GetCurrentBootTimeUtc()
        => DateTimeOffset.UtcNow.AddMilliseconds(-Environment.TickCount64);

    /// <summary>状态是否仍处于等待或执行中。</summary>
    public static bool IsUnfinished(PostLogonState state)
        => string.Equals(state.Status, PostLogonConstants.StatusPending, StringComparison.OrdinalIgnoreCase)
            || string.Equals(state.Status, PostLogonConstants.StatusRunning, StringComparison.OrdinalIgnoreCase);

    /// <summary>是否已完成但尚未重启（当前开机时间早于完成时间）。</summary>
    public static bool IsCompletedAwaitingReboot(PostLogonState state)
        => string.Equals(state.Status, PostLogonConstants.StatusCompleted, StringComparison.OrdinalIgnoreCase)
            && state.CompletedAtUtc.HasValue
            && GetCurrentBootTimeUtc() <= state.CompletedAtUtc.Value;

    /// <summary>是否已完成且已经历重启（开机时间晚于完成时间）。</summary>
    public static bool IsCompletedAfterReboot(PostLogonState state)
        => string.Equals(state.Status, PostLogonConstants.StatusCompleted, StringComparison.OrdinalIgnoreCase)
            && state.CompletedAtUtc.HasValue
            && GetCurrentBootTimeUtc() > state.CompletedAtUtc.Value;
}

/// <summary>兼容 PowerShell 空字符串形式的可空时间字段。</summary>
internal sealed class TolerantNullableDateTimeOffsetConverter : JsonConverter<DateTimeOffset?>
{
    public override DateTimeOffset? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        if (reader.TokenType == JsonTokenType.String)
        {
            var text = reader.GetString();
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            if (DateTimeOffset.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var parsed))
            {
                return parsed;
            }
        }

        throw new JsonException("无效的时间字段值。");
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset? value, JsonSerializerOptions options)
    {
        if (value.HasValue)
        {
            writer.WriteStringValue(value.Value);
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}
