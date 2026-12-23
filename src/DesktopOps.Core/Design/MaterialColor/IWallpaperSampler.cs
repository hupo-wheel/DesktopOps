namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>一次壁纸采样的结果。</summary>
/// <param name="Path">采样所用壁纸路径；未找到壁纸时为 null。</param>
/// <param name="Stamp">壁纸文件指纹（修改时间与大小组合），用于缓存判断。</param>
/// <param name="Pixels">降采样后的 ARGB 像素。</param>
public sealed record WallpaperSample(string? Path, long Stamp, IReadOnlyList<uint> Pixels);

/// <summary>桌面壁纸采样器抽象（基础设施实现，便于测试替身）。</summary>
public interface IWallpaperSampler
{
    /// <summary>快速检查当前壁纸指纹（仅文件元数据，不解码），用于跳过重复采样。</summary>
    /// <param name="stamp">壁纸指纹；无壁纸时为 0。</param>
    bool TryGetStamp(out long stamp);

    /// <summary>读取当前桌面壁纸并降采样为少量像素；不可用时返回 null。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    Task<WallpaperSample?> SampleAsync(CancellationToken cancellationToken = default);
}
