namespace DesktopOps.Infrastructure.Pe.Bcd;

/// <summary>BCD 对象快照（bcdedit enum 输出解析结果）。</summary>
/// <param name="Identifier">对象标识符（花括号形式）。</param>
/// <param name="RawText">enum 原始输出。</param>
/// <param name="Elements">已解析的元素名→值（元素名为 BCD 英文 token）。</param>
public sealed record BcdObjectSnapshot(
    string Identifier,
    string RawText,
    IReadOnlyDictionary<string, string> Elements)
{
    /// <summary>读取元素值。</summary>
    /// <param name="element">元素名（如 device、path）。</param>
    /// <returns>元素值；不存在时为 null。</returns>
    public string? GetValue(string element)
        => Elements.TryGetValue(element, out var value) ? value : null;
}

/// <summary>bcdedit 执行失败。</summary>
public sealed class BcdException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="message">错误说明。</param>
    /// <param name="exitCode">退出码。</param>
    /// <param name="standardOutput">标准输出。</param>
    /// <param name="standardError">标准错误。</param>
    public BcdException(string message, int exitCode, string standardOutput, string standardError)
        : base(message)
    {
        ExitCode = exitCode;
        StandardOutput = standardOutput;
        StandardError = standardError;
    }

    /// <summary>退出码。</summary>
    public int ExitCode { get; }

    /// <summary>标准输出。</summary>
    public string StandardOutput { get; }

    /// <summary>标准错误。</summary>
    public string StandardError { get; }
}
