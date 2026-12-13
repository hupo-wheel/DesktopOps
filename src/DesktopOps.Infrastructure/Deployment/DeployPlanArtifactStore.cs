using System.Text;
using System.Text.Json;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>部署计划工件的本地 JSON 存储（本机证据，不写目标机）。</summary>
public static class DeployPlanArtifactStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    /// <summary>保存工件到目录（文件名 = 计划编号.json）。</summary>
    /// <param name="directory">计划目录。</param>
    /// <param name="artifact">工件。</param>
    /// <returns>工件完整路径。</returns>
    public static string Save(string directory, DeployPlanArtifact artifact)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(artifact);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, artifact.PlanId + ".json");
        File.WriteAllText(
            path,
            JsonSerializer.Serialize(artifact, Options),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    /// <summary>读取目录下全部工件，最新在前；目录缺失或单个文件损坏时跳过。</summary>
    /// <param name="directory">计划目录。</param>
    /// <returns>工件列表。</returns>
    public static IReadOnlyList<DeployPlanArtifact> LoadAll(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!Directory.Exists(directory))
        {
            return [];
        }

        var artifacts = new List<DeployPlanArtifact>();
        foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
        {
            try
            {
                var artifact = JsonSerializer.Deserialize<DeployPlanArtifact>(
                    File.ReadAllText(file),
                    Options);
                if (artifact is not null && artifact.SchemaVersion == DeployPlanArtifactFactory.CurrentSchemaVersion)
                {
                    artifacts.Add(artifact);
                }
            }
            catch (Exception exception) when (
                exception is JsonException or IOException or UnauthorizedAccessException)
            {
                // 单个损坏文件不影响其余计划展示。
            }
        }

        return artifacts
            .OrderByDescending(item => item.GeneratedAtUtc)
            .ToArray();
    }
}
