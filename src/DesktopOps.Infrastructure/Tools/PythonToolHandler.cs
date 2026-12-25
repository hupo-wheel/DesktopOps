using DesktopOps.Core.Tools;

namespace DesktopOps.Infrastructure.Tools;

/// <summary>
/// kind=python 的小工具处理器：把清单中的 script 解析到 manifests/tools/scripts 下，
/// 经内置 Python 运行时以子进程方式执行；dry-run 只返回计划而不运行脚本。
/// </summary>
public sealed class PythonToolHandler : IToolHandler
{
    /// <summary>处理器类型标识。</summary>
    public const string HandlerKind = "python";

    private readonly IPythonRuntime _python;
    private readonly string _scriptsRoot;

    /// <summary>创建处理器。</summary>
    /// <param name="python">内置 Python 运行时。</param>
    /// <param name="scriptsRootDirectory">Python 脚本根目录（manifests/tools/scripts）。</param>
    public PythonToolHandler(IPythonRuntime python, string scriptsRootDirectory)
    {
        _python = python ?? throw new ArgumentNullException(nameof(python));
        ArgumentException.ThrowIfNullOrWhiteSpace(scriptsRootDirectory);
        _scriptsRoot = Path.GetFullPath(scriptsRootDirectory);
    }

    /// <inheritdoc />
    public string Kind => HandlerKind;

    /// <inheritdoc />
    public async Task<ToolExecutionResult> ExecuteAsync(
        ToolDescriptor tool,
        ToolExecutionRequest request,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(tool.Script))
        {
            return new ToolExecutionResult(false, request.DryRun, "python 小工具缺少脚本路径。");
        }

        string scriptPath;
        try
        {
            scriptPath = Path.GetFullPath(Path.Combine(_scriptsRoot, tool.Script));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new ToolExecutionResult(false, request.DryRun, "脚本路径非法：" + exception.Message);
        }

        var rootPrefix = _scriptsRoot.EndsWith(Path.DirectorySeparatorChar)
            ? _scriptsRoot
            : _scriptsRoot + Path.DirectorySeparatorChar;
        if (!scriptPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return new ToolExecutionResult(false, request.DryRun, "脚本路径越界：" + tool.Script);
        }

        if (!File.Exists(scriptPath))
        {
            return new ToolExecutionResult(false, request.DryRun, "未找到 Python 脚本：" + tool.Script);
        }

        if (request.DryRun)
        {
            progress?.Report(1);
            return new ToolExecutionResult(true, true, "预演：将使用内置 Python 执行脚本 " + tool.Script + "（未实际运行）。");
        }

        var result = await _python.ExecuteAsync(
            new PythonExecutionRequest
            {
                ScriptPath = scriptPath,
                Arguments = tool.Arguments,
                WorkingDirectory = _scriptsRoot,
                Timeout = TimeSpan.FromMinutes(tool.TimeoutMinutes)
            },
            cancellationToken).ConfigureAwait(false);
        progress?.Report(1);

        var message = result.Succeeded ? "Python 脚本执行成功。" : result.Message;
        var stdout = result.StandardOutput.Trim();
        var stderr = result.StandardError.Trim();
        if (stdout.Length > 0)
        {
            message += "\n" + Clip(stdout, 4000);
        }

        if (stderr.Length > 0)
        {
            message += "\n[stderr] " + Clip(stderr, 2000);
        }

        return new ToolExecutionResult(result.Succeeded, false, message);
    }

    private static string Clip(string text, int maxChars)
        => text.Length <= maxChars ? text : text[..maxChars] + "…";
}
