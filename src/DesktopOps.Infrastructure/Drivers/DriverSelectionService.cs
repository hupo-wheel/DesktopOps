using System.Text;
using System.Text.Json;
using DesktopOps.Core.Drivers;

namespace DesktopOps.Infrastructure.Drivers;

/// <summary>驱动版本选择服务：包装纯策略并输出决策报告。</summary>
public static class DriverSelectionService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    /// <summary>执行选择。</summary>
    /// <param name="request">候选驱动。</param>
    /// <returns>选择决策。</returns>
    public static IReadOnlyList<DriverSelectionDecision> Select(DriverSelectionRequest request)
        => DriverSelectionPolicy.Select(request);

    /// <summary>写入决策报告（driver-decision-report.json）。</summary>
    /// <param name="path">报告文件路径。</param>
    /// <param name="decisions">决策列表。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public static async Task WriteReportAsync(
        string path,
        IReadOnlyList<DriverSelectionDecision> decisions,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(decisions);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(decisions, JsonOptions);
        await File.WriteAllTextAsync(path, json, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
    }
}
