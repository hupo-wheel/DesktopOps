namespace DesktopOps.Infrastructure.Deployment;

/// <summary>deploy 目录下的一个配置包快照。</summary>
/// <param name="PlanId">包标识（导出时间戳）。</param>
/// <param name="DirectoryPath">包目录完整路径。</param>
/// <param name="CreatedAtUtc">目录创建时间（UTC）。</param>
/// <param name="HasUnattendXml">是否包含 unattend.xml。</param>
/// <param name="HasGenerationReport">是否包含 generation-report.json。</param>
/// <param name="OptimizationScriptCount">optimization 目录下的 .ps1 数量。</param>
public sealed record DeployPackageInfo(
    string PlanId,
    string DirectoryPath,
    DateTimeOffset CreatedAtUtc,
    bool HasUnattendXml,
    bool HasGenerationReport,
    int OptimizationScriptCount);

/// <summary>只读扫描 deploy 目录；不修改任何文件。</summary>
public static class DeployPackageScanner
{
    /// <summary>扫描配置包目录，按 PlanId 降序（最新在前）。</summary>
    /// <param name="deployDirectory">deploy 根目录；不存在时返回空列表。</param>
    /// <returns>配置包快照列表。</returns>
    public static IReadOnlyList<DeployPackageInfo> Scan(string deployDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deployDirectory);
        if (!Directory.Exists(deployDirectory))
        {
            return [];
        }

        var packages = new List<DeployPackageInfo>();
        foreach (var directory in Directory.EnumerateDirectories(deployDirectory))
        {
            var info = new DirectoryInfo(directory);
            var optimizationDirectory = Path.Combine(directory, "optimization");
            var scriptCount = Directory.Exists(optimizationDirectory)
                ? Directory.GetFiles(optimizationDirectory, "*.ps1").Length
                : 0;
            packages.Add(new DeployPackageInfo(
                info.Name,
                info.FullName,
                new DateTimeOffset(info.CreationTimeUtc, TimeSpan.Zero),
                File.Exists(Path.Combine(directory, "unattend.xml")),
                File.Exists(Path.Combine(directory, "generation-report.json")),
                scriptCount));
        }

        return packages
            .OrderByDescending(package => package.PlanId, StringComparer.Ordinal)
            .ThenByDescending(package => package.CreatedAtUtc)
            .ToList();
    }
}
