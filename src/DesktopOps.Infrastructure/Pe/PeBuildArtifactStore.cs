using System.Text;
using System.Text.Json;

namespace DesktopOps.Infrastructure.Pe;

/// <summary>PE 构建计划与报告的本地 JSON 存储（本机证据）。</summary>
public static class PeBuildArtifactStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>保存构建计划到 {目录}/{planId}/plan.json。</summary>
    /// <param name="directory">PE 构建工件根目录。</param>
    /// <param name="plan">计划。</param>
    /// <returns>计划文件完整路径。</returns>
    public static string SavePlan(string directory, PeBuildPlan plan)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(plan);
        var target = Path.Combine(directory, plan.PlanId);
        Directory.CreateDirectory(target);
        var path = Path.Combine(target, "plan.json");
        File.WriteAllText(path, JsonSerializer.Serialize(plan, Options), Utf8NoBom);
        return path;
    }

    /// <summary>保存构建报告到 {目录}/{planId}/report.json。</summary>
    /// <param name="directory">PE 构建工件根目录。</param>
    /// <param name="report">报告。</param>
    /// <returns>报告文件完整路径。</returns>
    public static string SaveReport(string directory, PeBuildReport report)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(report);
        var target = Path.Combine(directory, report.PlanId);
        Directory.CreateDirectory(target);
        var path = Path.Combine(target, "report.json");
        File.WriteAllText(path, JsonSerializer.Serialize(report, Options), Utf8NoBom);
        return path;
    }
}
