using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Pe.Bcd;

/// <summary>基于 bcdedit 的 BCD 服务实现。</summary>
public sealed class BcdService : IBcdService
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(60);
    private readonly IProcessRunner _runner;
    private readonly IStructuredLogger? _logger;
    private readonly string _bcdeditPath;

    /// <summary>创建服务；bcdedit 取 System32 路径。</summary>
    /// <param name="runner">进程执行器。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    public BcdService(IProcessRunner runner, IStructuredLogger? logger = null)
        : this(runner, logger, Path.Combine(Environment.SystemDirectory, "bcdedit.exe"))
    {
    }

    /// <summary>创建服务（可注入 bcdedit 路径，测试用）。</summary>
    /// <param name="runner">进程执行器。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    /// <param name="bcdeditPath">bcdedit 可执行文件路径。</param>
    public BcdService(IProcessRunner runner, IStructuredLogger? logger, string bcdeditPath)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentException.ThrowIfNullOrWhiteSpace(bcdeditPath);
        _runner = runner;
        _logger = logger;
        _bcdeditPath = bcdeditPath;
    }

    /// <inheritdoc />
    public async Task<string> EnumAllRawAsync(CancellationToken cancellationToken)
    {
        var result = await RunAsync(["/enum", "all"], cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            throw CreateException("枚举 BCD 失败", result);
        }

        return Combine(result);
    }

    /// <inheritdoc />
    public async Task<BcdObjectSnapshot?> TryEnumObjectAsync(
        string identifier,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identifier);
        var result = await RunAsync(["/enum", identifier], cancellationToken).ConfigureAwait(false);
        var text = Combine(result);
        if (!result.Succeeded || !BcdOutputParser.IndicatesObjectPresent(text))
        {
            return null;
        }

        return new BcdObjectSnapshot(identifier, text, BcdOutputParser.ParseElements(text));
    }

    /// <inheritdoc />
    public async Task CreateObjectAsync(
        string identifier,
        string description,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identifier);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        var result = await RunAsync(["/create", identifier, "/d", description], cancellationToken)
            .ConfigureAwait(false);
        if (!result.Succeeded)
        {
            throw CreateException("创建 BCD 对象失败：" + identifier, result);
        }
    }

    /// <inheritdoc />
    public async Task<string> CopyCurrentEntryAsync(string description, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        var result = await RunAsync(["/copy", "{current}", "/d", description], cancellationToken)
            .ConfigureAwait(false);
        if (!result.Succeeded)
        {
            throw CreateException("复制引导条目失败", result);
        }

        var guid = BcdOutputParser.TryExtractFirstGuid(Combine(result));
        if (string.IsNullOrEmpty(guid))
        {
            throw CreateException("复制引导条目成功但未能解析新 GUID", result);
        }

        return guid;
    }

    /// <inheritdoc />
    public async Task SetElementAsync(
        string identifier,
        string elementName,
        string value,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identifier);
        ArgumentException.ThrowIfNullOrWhiteSpace(elementName);
        ArgumentNullException.ThrowIfNull(value);
        var result = await RunAsync(["/set", identifier, elementName, value], cancellationToken)
            .ConfigureAwait(false);
        if (!result.Succeeded)
        {
            throw CreateException($"设置元素失败：{identifier} {elementName}={value}", result);
        }
    }

    /// <inheritdoc />
    public async Task<bool> TryDeleteElementAsync(
        string identifier,
        string elementName,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identifier);
        ArgumentException.ThrowIfNullOrWhiteSpace(elementName);
        var result = await RunAsync(["/deletevalue", identifier, elementName], cancellationToken)
            .ConfigureAwait(false);
        return result.Succeeded;
    }

    /// <inheritdoc />
    public async Task DeleteObjectAsync(string identifier, bool force, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identifier);
        string[] arguments = force ? ["/delete", identifier, "/f"] : ["/delete", identifier];
        var result = await RunAsync(arguments, cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            throw CreateException("删除 BCD 对象失败：" + identifier, result);
        }
    }

    /// <inheritdoc />
    public Task SetBootSequenceAsync(string identifier, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identifier);
        return SetElementAsync("{bootmgr}", "bootsequence", identifier, cancellationToken);
    }

    private async Task<ProcessResult> RunAsync(
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        var request = new ProcessRequest
        {
            FileName = _bcdeditPath,
            Arguments = arguments,
            Timeout = CommandTimeout
        };
        var result = await _runner.RunAsync(request, cancellationToken).ConfigureAwait(false);
        if (_logger is not null && !result.Succeeded)
        {
            await _logger.LogAsync(
                LogEntry.Create(
                    LogLevel.Warning,
                    "bcd.command-failed",
                    null,
                    new Dictionary<string, object?>
                    {
                        ["command"] = request.ToCommandLine(),
                        ["exitCode"] = result.ExitCode
                    }) ,
                CancellationToken.None).ConfigureAwait(false);
        }

        return result;
    }

    private static string Combine(ProcessResult result)
        => result.StandardOutput + (string.IsNullOrWhiteSpace(result.StandardError) ? string.Empty : "\n" + result.StandardError);

    private static BcdException CreateException(string message, ProcessResult result)
        => new(message, result.ExitCode, result.StandardOutput, result.StandardError);
}
