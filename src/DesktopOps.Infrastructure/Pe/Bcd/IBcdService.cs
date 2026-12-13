namespace DesktopOps.Infrastructure.Pe.Bcd;

/// <summary>BCD 存储操作入口；bcdedit 调用全部经由 IProcessRunner。</summary>
public interface IBcdService
{
    /// <summary>枚举全部对象原始输出。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>bcdedit 合并输出。</returns>
    Task<string> EnumAllRawAsync(CancellationToken cancellationToken);

    /// <summary>枚举单个对象。</summary>
    /// <param name="identifier">对象标识符（如 {ramdiskoptions}、{bootmgr}）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>对象快照；对象不存在时为 null。</returns>
    Task<BcdObjectSnapshot?> TryEnumObjectAsync(string identifier, CancellationToken cancellationToken);

    /// <summary>创建对象。</summary>
    /// <param name="identifier">对象标识符。</param>
    /// <param name="description">对象描述。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task CreateObjectAsync(string identifier, string description, CancellationToken cancellationToken);

    /// <summary>复制 {current} 生成新加载器条目。</summary>
    /// <param name="description">新条目描述。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>新条目 GUID。</returns>
    Task<string> CopyCurrentEntryAsync(string description, CancellationToken cancellationToken);

    /// <summary>设置对象元素。</summary>
    /// <param name="identifier">对象标识符。</param>
    /// <param name="elementName">元素名。</param>
    /// <param name="value">元素值。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task SetElementAsync(string identifier, string elementName, string value, CancellationToken cancellationToken);

    /// <summary>删除对象元素（不存在时返回 false，不抛异常）。</summary>
    /// <param name="identifier">对象标识符。</param>
    /// <param name="elementName">元素名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否删除成功。</returns>
    Task<bool> TryDeleteElementAsync(string identifier, string elementName, CancellationToken cancellationToken);

    /// <summary>删除对象。</summary>
    /// <param name="identifier">对象标识符。</param>
    /// <param name="force">是否强制（/f）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task DeleteObjectAsync(string identifier, bool force, CancellationToken cancellationToken);

    /// <summary>设置 {bootmgr} 一次性引导目标。</summary>
    /// <param name="identifier">目标条目 GUID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task SetBootSequenceAsync(string identifier, CancellationToken cancellationToken);
}
