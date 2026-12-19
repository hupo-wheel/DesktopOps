using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>闭环部署计划（v2）的 JSON 存取（UTF-8 无 BOM，camelCase，枚举字符串）。</summary>
public static class DeploymentPlanStore
{
    /// <summary>计划文件名。</summary>
    public const string PlanFileName = "deploy-plan.json";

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
    public static string Save(DeploymentPlan plan, string directory)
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
    public static DeploymentPlan? TryLoad(string path, out string? error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            var plan = JsonSerializer.Deserialize<DeploymentPlan>(File.ReadAllText(path), JsonOptions);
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
}
