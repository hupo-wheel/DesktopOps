namespace DesktopOps.Infrastructure.Dism;

/// <summary>DISM 只读查询与变更操作封装。</summary>
public interface IDismService
{
    /// <summary>读取 WIM 文件信息（只读操作）。</summary>
    /// <param name="wimPath">WIM 文件路径。</param>
    /// <param name="imageIndex">可选镜像索引；为空时读取全部镜像。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>WIM 信息。</returns>
    /// <exception cref="DismException">DISM 调用或输出解析失败时抛出。</exception>
    Task<WimInfo> GetWimInfoAsync(
        string wimPath,
        int? imageIndex = null,
        CancellationToken cancellationToken = default);

    /// <summary>向已挂载镜像注入驱动。</summary>
    /// <param name="mountedImagePath">已挂载镜像目录。</param>
    /// <param name="driverPath">驱动文件或目录。</param>
    /// <param name="recurse">是否递归处理驱动目录。</param>
    /// <param name="options">执行策略；默认 dry-run，变更需显式授权。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>操作结果；未执行时包含计划命令。</returns>
    Task<DismOperationResult> AddDriverAsync(
        string mountedImagePath,
        string driverPath,
        bool recurse,
        DismExecutionOptions options,
        CancellationToken cancellationToken = default);

    /// <summary>向已挂载镜像添加程序包。</summary>
    /// <param name="mountedImagePath">已挂载镜像目录。</param>
    /// <param name="packagePath">程序包文件路径。</param>
    /// <param name="options">执行策略；默认 dry-run，变更需显式授权。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>操作结果；未执行时包含计划命令。</returns>
    Task<DismOperationResult> AddPackageAsync(
        string mountedImagePath,
        string packagePath,
        DismExecutionOptions options,
        CancellationToken cancellationToken = default);
}
