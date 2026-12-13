using System.Text;
using System.Text.Json;

namespace DesktopOps.Infrastructure.Pe;

/// <summary>PE 引导计划/报告/状态的本机 JSON 存储。</summary>
public static class PeBootArtifactStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>保存计划到 {目录}/{planId}/plan.json。</summary>
    /// <param name="directory">工件根目录。</param>
    /// <param name="plan">计划。</param>
    /// <returns>计划文件完整路径。</returns>
    public static string SavePlan(string directory, PeBootPlan plan)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(plan);
        var target = Path.Combine(directory, plan.PlanId);
        Directory.CreateDirectory(target);
        var path = Path.Combine(target, "plan.json");
        File.WriteAllText(path, JsonSerializer.Serialize(plan, Options), Utf8NoBom);
        return path;
    }

    /// <summary>保存报告到 {目录}/{planId}/report.json。</summary>
    /// <param name="directory">工件根目录。</param>
    /// <param name="report">报告。</param>
    /// <returns>报告文件完整路径。</returns>
    public static string SaveReport(string directory, PeBootReport report)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(report);
        var target = Path.Combine(directory, report.PlanId);
        Directory.CreateDirectory(target);
        var path = Path.Combine(target, "report.json");
        File.WriteAllText(path, JsonSerializer.Serialize(report, Options), Utf8NoBom);
        return path;
    }

    /// <summary>保存状态存档到 {目录}/state.json。</summary>
    /// <param name="directory">工件根目录。</param>
    /// <param name="state">状态存档。</param>
    /// <returns>状态文件完整路径。</returns>
    public static string SaveState(string directory, PeBootStateRecord state)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(state);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "state.json");
        File.WriteAllText(path, JsonSerializer.Serialize(state, Options), Utf8NoBom);
        return path;
    }

    /// <summary>读取状态存档；不存在或损坏时返回 null。</summary>
    /// <param name="directory">工件根目录。</param>
    /// <returns>状态存档或 null。</returns>
    public static PeBootStateRecord? TryReadState(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var path = Path.Combine(directory, "state.json");
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var text = File.ReadAllText(path, Encoding.UTF8);
            return JsonSerializer.Deserialize<PeBootStateRecord>(text, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>删除状态存档（存在时）。</summary>
    /// <param name="directory">工件根目录。</param>
    public static void DeleteState(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var path = Path.Combine(directory, "state.json");
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
