using System.Globalization;
using System.Text;
using System.Text.Json;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>BCD 授权一次性消费账本记录（位于 ESP 或目标系统卷，跨 PE 重启保留）。</summary>
/// <param name="Nonce">授权信封 nonce。</param>
/// <param name="PlanSha256">授权绑定的计划哈希。</param>
/// <param name="JobId">授权绑定的作业标识。</param>
/// <param name="ConsumedAtUtc">消费时间（UTC）。</param>
public sealed record BcdApprovalConsumptionRecord(
    string Nonce,
    string PlanSha256,
    string JobId,
    DateTimeOffset ConsumedAtUtc);

/// <summary>BCD 授权消费结果。</summary>
/// <param name="Succeeded">是否允许继续（首次消费或同作业幂等重试）。</param>
/// <param name="AlreadyConsumedBySameJob">是否为同一作业/计划的中断重试幂等命中。</param>
/// <param name="LedgerPath">账本路径。</param>
/// <param name="Error">失败说明。</param>
public sealed record BcdApprovalConsumeResult(
    bool Succeeded,
    bool AlreadyConsumedBySameJob,
    string LedgerPath,
    string? Error);

/// <summary>BCD 授权一次性消费账本：原子落盘；跨作业/跨计划重放拒绝；账本写失败 fail-closed。</summary>
public static class BcdApprovalConsumptionStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private static readonly object Gate = new();

    /// <summary>在 BCD 变更前消费授权：首次写入账本；同 job/plan 重试幂等；其他重放或写入失败均拒绝。</summary>
    /// <param name="ledgerPath">账本文件路径。</param>
    /// <param name="nonce">授权 nonce。</param>
    /// <param name="planSha256">计划哈希。</param>
    /// <param name="jobId">作业标识。</param>
    /// <param name="nowUtc">当前时间（UTC）。</param>
    /// <returns>消费结果。</returns>
    public static BcdApprovalConsumeResult Consume(
        string ledgerPath,
        string nonce,
        string planSha256,
        string jobId,
        DateTimeOffset nowUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ledgerPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(nonce);
        ArgumentException.ThrowIfNullOrWhiteSpace(planSha256);
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        var fullPath = Path.GetFullPath(ledgerPath);
        lock (Gate)
        {
            BcdApprovalConsumptionRecord? existing = null;
            if (File.Exists(fullPath))
            {
                try
                {
                    existing = JsonSerializer.Deserialize<BcdApprovalConsumptionRecord>(
                        File.ReadAllText(fullPath),
                        JsonOptions);
                }
                catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
                {
                    return new BcdApprovalConsumeResult(
                        false,
                        false,
                        fullPath,
                        "BCD 授权消费账本无法读取或已损坏（fail-closed）：" + exception.Message);
                }

                if (existing is null
                    || string.IsNullOrWhiteSpace(existing.Nonce)
                    || string.IsNullOrWhiteSpace(existing.PlanSha256)
                    || string.IsNullOrWhiteSpace(existing.JobId))
                {
                    return new BcdApprovalConsumeResult(
                        false, false, fullPath, "BCD 授权消费账本记录不完整（fail-closed）：拒绝继续。");
                }
            }

            if (existing is not null)
            {
                var sameJob = string.Equals(existing.JobId, jobId, StringComparison.Ordinal)
                    && string.Equals(existing.PlanSha256, planSha256, StringComparison.OrdinalIgnoreCase);
                if (!sameJob)
                {
                    return new BcdApprovalConsumeResult(
                        false,
                        false,
                        fullPath,
                        "BCD 授权消费账本已由其他部署作业（jobId=" + existing.JobId + "）消费：拒绝跨作业/跨计划重放。");
                }

                if (string.Equals(existing.Nonce, nonce, StringComparison.Ordinal))
                {
                    return new BcdApprovalConsumeResult(true, true, fullPath, null);
                }
            }

            var record = new BcdApprovalConsumptionRecord(
                nonce,
                planSha256,
                jobId,
                nowUtc.ToUniversalTime());
            string? tempPath = null;
            try
            {
                var directory = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                tempPath = fullPath + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllText(tempPath, JsonSerializer.Serialize(record, JsonOptions), Utf8NoBom);
                File.Move(tempPath, fullPath, overwrite: true);
                tempPath = null;
                return new BcdApprovalConsumeResult(true, false, fullPath, null);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return new BcdApprovalConsumeResult(
                    false,
                    false,
                    fullPath,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"写入 BCD 授权消费账本失败（fail-closed，已在任何 BCD 修改前终止）：{exception.Message}"));
            }
            finally
            {
                if (tempPath is not null)
                {
                    try
                    {
                        if (File.Exists(tempPath))
                        {
                            File.Delete(tempPath);
                        }
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                    }
                }
            }
        }
    }

    /// <summary>读取账本记录（测试/诊断用）；不存在或损坏返回 null。</summary>
    /// <param name="ledgerPath">账本路径。</param>
    /// <returns>记录或 null。</returns>
    public static BcdApprovalConsumptionRecord? TryRead(string ledgerPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ledgerPath);
        try
        {
            return File.Exists(ledgerPath)
                ? JsonSerializer.Deserialize<BcdApprovalConsumptionRecord>(File.ReadAllText(ledgerPath), JsonOptions)
                : null;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
