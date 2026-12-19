namespace DesktopOps.Infrastructure.Pe.Injection;

/// <summary>FirPE 载体注入编排：探测 → 校验 → 指纹复用判定 → 注入 → 写清单 → 回滚。</summary>
public interface IFirpeInjector
{
    /// <summary>探测载体：结构校验 + 源指纹。</summary>
    /// <param name="source">载体来源。</param>
    /// <param name="manifestDirectory">PE 清单目录（manifests/pe）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>探测结果。</returns>
    Task<CarrierProbeResult> ProbeAsync(
        FirpeCarrierSource source,
        string manifestDirectory,
        CancellationToken cancellationToken = default);

    /// <summary>执行注入（或 dry-run 探测）。</summary>
    /// <param name="request">注入请求。</param>
    /// <param name="progress">进度报告（可选）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>注入结果。</returns>
    Task<InjectOutcome> InjectAsync(
        InjectRequest request,
        IProgress<InjectProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>按注入清单回滚：删除产物并恢复备份。</summary>
    /// <param name="injectManifestFile">inject.manifest.json 路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>回滚结果。</returns>
    Task<InjectOutcome> RollbackAsync(string injectManifestFile, CancellationToken cancellationToken = default);
}
