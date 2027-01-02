using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopOps.Infrastructure.Deployment;

namespace DesktopOps.Infrastructure.Pe.Guided;

/// <summary>pe-guided 计划与结果的 JSON 存取（UTF-8 无 BOM，camelCase，枚举字符串）。</summary>
public static class PeGuidedPlanStore
{
    /// <summary>计划文件名。</summary>
    public const string PlanFileName = "deploy-plan.json";

    /// <summary>结果文件名。</summary>
    public const string ResultFileName = "deploy-result.json";

    /// <summary>暂存目录名（卷根下的约定目录）。</summary>
    public const string StagingDirectoryName = "DesktopOpsPE";

    /// <summary>
    /// 计划兜底暂存根（仅作最低兜底：PE 内盘符会漂移，主路径一律走 <see cref="EnumerateLiveStagingRoots"/>）。
    /// </summary>
    public static IReadOnlyList<string> DefaultStagingRoots { get; } =
    [
        @"C:\DesktopOpsPE",
        @"D:\DesktopOpsPE",
        @"E:\DesktopOpsPE",
        @"F:\DesktopOpsPE"
    ];

    /// <summary>
    /// 枚举实际存在的暂存根：本机全部就绪盘符（不限于 C-F）+ 额外根（如挂载点）+ 兜底根，按可用空间降序去重。
    /// </summary>
    /// <param name="extraRoots">额外候选根（卷根或挂载点，可选）。</param>
    /// <returns>候选暂存根列表（形如 E:\DesktopOpsPE）。</returns>
    public static IReadOnlyList<string> EnumerateLiveStagingRoots(IEnumerable<string>? extraRoots = null)
    {
        var ordered = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string root)
        {
            var normalized = root.TrimEnd('\\');
            if (normalized.Length == 0 || !seen.Add(normalized))
            {
                return;
            }

            ordered.Add(normalized + "\\" + StagingDirectoryName);
        }

        foreach (var candidate in StorageCandidateLocator.FromLogicalDrives())
        {
            Add(candidate.Root);
        }

        if (extraRoots is not null)
        {
            foreach (var root in extraRoots)
            {
                Add(root);
            }
        }

        foreach (var root in DefaultStagingRoots)
        {
            Add(Path.GetDirectoryName(root) ?? root);
        }

        return ordered;
    }

    internal static JsonSerializerOptions JsonOptions { get; } = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>把计划写入目录下的 deploy-plan.json。</summary>
    /// <param name="plan">计划。</param>
    /// <param name="directory">目标目录。</param>
    /// <returns>计划文件完整路径。</returns>
    public static string Save(PeGuidedPlan plan, string directory)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, PlanFileName);
        File.WriteAllText(path, JsonSerializer.Serialize(plan, JsonOptions), Utf8NoBom);
        return path;
    }

    /// <summary>读取计划。</summary>
    /// <param name="path">计划文件路径。</param>
    /// <param name="error">失败说明。</param>
    /// <returns>计划；失败时为 null。</returns>
    public static PeGuidedPlan? TryLoad(string path, out string? error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            var plan = JsonSerializer.Deserialize<PeGuidedPlan>(File.ReadAllText(path), JsonOptions);
            if (plan is null)
            {
                error = "计划文件内容为空：" + path;
                return null;
            }

            error = null;
            return plan;
        }
        catch (JsonException exception)
        {
            error = "计划 JSON 解析失败：" + exception.Message;
            return null;
        }
        catch (IOException exception)
        {
            error = "计划文件读取失败：" + exception.Message;
            return null;
        }
        catch (UnauthorizedAccessException exception)
        {
            error = "计划文件读取被拒绝：" + exception.Message;
            return null;
        }
    }

    /// <summary>
    /// 定位计划文件：显式路径 → 显式暂存目录 → 暂存根枚举后取最近写入的一份。
    /// 系统盘暂存目录与介质卷容灾副本可能同时存在且内容不同步（签名信封在 prepare 之后才回写暂存目录），
    /// 而暂存根按可用空间降序（数据盘往往比系统盘空闲，容灾副本会排在前面），故不能按枚举顺序取第一个命中。
    /// </summary>
    /// <param name="explicitPlanPath">命令行 --plan。</param>
    /// <param name="explicitStaging">命令行 --staging。</param>
    /// <param name="stagingRoots">默认暂存根（测试注入）。</param>
    /// <param name="fileExists">文件存在性探测（测试注入；缺省 File.Exists）。</param>
    /// <param name="lastWriteUtc">计划最后写入时间（测试注入；缺省 File.GetLastWriteTimeUtc）。</param>
    /// <returns>计划路径；未找到时为 null。</returns>
    public static string? FindPlanFile(
        string? explicitPlanPath,
        string? explicitStaging,
        IReadOnlyList<string>? stagingRoots = null,
        Func<string, bool>? fileExists = null,
        Func<string, DateTime>? lastWriteUtc = null)
    {
        var exists = fileExists ?? File.Exists;
        if (!string.IsNullOrWhiteSpace(explicitPlanPath))
        {
            var path = Path.GetFullPath(explicitPlanPath);
            return exists(path) ? path : null;
        }

        if (!string.IsNullOrWhiteSpace(explicitStaging))
        {
            var path = Path.Combine(Path.GetFullPath(explicitStaging), PlanFileName);
            return exists(path) ? path : null;
        }

        var lastWrite = lastWriteUtc ?? SafeLastWriteUtc;
        string? newest = null;
        var newestWrite = DateTime.MinValue;
        foreach (var root in stagingRoots ?? DefaultStagingRoots)
        {
            var path = Path.Combine(root, PlanFileName);
            if (!exists(path))
            {
                continue;
            }

            var write = lastWrite(path);
            if (newest is null || write > newestWrite)
            {
                newest = path;
                newestWrite = write;
            }
        }

        return newest;
    }

    private static DateTime SafeLastWriteUtc(string path)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return DateTime.MinValue;
        }
    }

    /// <summary>把结果（摘要 + 完整报告）写入指定目录；失败返回 null（调用方逐目录 best-effort）。</summary>
    /// <param name="directory">目标目录（如 X:\DesktopOps）。</param>
    /// <param name="result">结果工件。</param>
    /// <returns>写入的文件路径；失败时为 null。</returns>
    public static string? TryWriteResult(string directory, PeGuidedResultArtifact result)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(result);
        try
        {
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, ResultFileName);
            File.WriteAllText(path, JsonSerializer.Serialize(result, JsonOptions), Utf8NoBom);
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
    }
}

/// <summary>回写的部署结果工件（不含任何凭据；auto 模式的确认串不回显）。</summary>
/// <param name="SchemaVersion">工件版本。</param>
/// <param name="Kind">工件类型。</param>
/// <param name="GeneratedAtUtc">生成时间（UTC）。</param>
/// <param name="Mode">运行模式。</param>
/// <param name="PlanFile">计划文件路径。</param>
/// <param name="Succeeded">是否成功。</param>
/// <param name="Blocked">是否阻断。</param>
/// <param name="ExitCode">退出码。</param>
/// <param name="Summary">结论摘要。</param>
/// <param name="Errors">错误列表。</param>
/// <param name="Report">部署链报告全文。</param>
public sealed record PeGuidedResultArtifact(
    int SchemaVersion,
    string Kind,
    DateTimeOffset GeneratedAtUtc,
    PeGuidedMode Mode,
    string? PlanFile,
    bool Succeeded,
    bool Blocked,
    int ExitCode,
    string Summary,
    IReadOnlyList<string> Errors,
    StageReport? Report)
{
    /// <summary>当前工件版本。</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>工件类型标识。</summary>
    public const string ResultKind = "desktopops.pe-guided-result";

    /// <summary>从执行结果组装工件。</summary>
    /// <param name="outcome">执行结果。</param>
    /// <returns>工件。</returns>
    public static PeGuidedResultArtifact From(PeGuidedOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        return new PeGuidedResultArtifact(
            CurrentSchemaVersion,
            ResultKind,
            DateTimeOffset.UtcNow,
            outcome.Plan?.Mode ?? PeGuidedMode.Manual,
            outcome.PlanFile,
            outcome.Succeeded,
            outcome.Blocked,
            outcome.ExitCode,
            outcome.Summary,
            outcome.Errors,
            outcome.Report);
    }
}
