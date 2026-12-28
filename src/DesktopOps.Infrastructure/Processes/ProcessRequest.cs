using System.Text;

namespace DesktopOps.Infrastructure.Processes;

/// <summary>启动外部进程的请求。</summary>
public sealed record ProcessRequest
{
    /// <summary>可执行文件路径或名称。</summary>
    public required string FileName { get; init; }

    /// <summary>按参数列表传递的参数，不经过 shell 拼接。</summary>
    public IReadOnlyList<string> Arguments { get; init; } = Array.Empty<string>();

    /// <summary>工作目录（可选）。</summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>超时时间（可选）。</summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>标准输出/错误解码编码（可选；缺省按系统 OEM 代码页解码，如 UTF-8 工具可显式指定）。</summary>
    public Encoding? OutputEncoding { get; init; }

    /// <summary>标准输出流式观察回调（可选；按到达顺序接收文本块，异常会被忽略，不改变最终输出捕获）。</summary>
    public Action<string>? StandardOutputReceived { get; init; }

    /// <summary>追加/覆盖到子进程环境变量的键值对（可选，不会修改父进程环境）。</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    /// <summary>生成用于审计展示的命令行文本；实际执行仍使用参数列表。</summary>
    /// <returns>命令行文本。</returns>
    public string ToCommandLine()
    {
        var builder = new StringBuilder();
        AppendQuoted(builder, FileName);
        foreach (var argument in Arguments)
        {
            builder.Append(' ');
            AppendQuoted(builder, argument);
        }

        return builder.ToString();
    }

    private static void AppendQuoted(StringBuilder builder, string value)
    {
        if (value.Length > 0 && value.IndexOfAny([' ', '\t', '"']) < 0)
        {
            builder.Append(value);
            return;
        }

        builder.Append('"')
            .Append(value.Replace("\"", "\\\"", StringComparison.Ordinal))
            .Append('"');
    }
}
