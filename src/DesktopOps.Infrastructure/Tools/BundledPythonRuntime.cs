using System.IO.Compression;
using System.Text;
using DesktopOps.Core.Logging;
using DesktopOps.Core.Tools;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Tools;

/// <summary>内置 Python 运行时配置。</summary>
/// <param name="ArchivePath">随程序分发的官方 embeddable Python 压缩包路径。</param>
/// <param name="InstallRoot">首次使用时解压到的目录。</param>
/// <param name="Version">运行时版本标识（写入标记文件，用于升级时重新解压）。</param>
public sealed record PythonRuntimeOptions(
    string ArchivePath,
    string InstallRoot,
    string Version = "3.15.3");

/// <summary>
/// 内置 Python 运行时：首次使用把随程序分发的 embeddable 压缩包解压到持久目录，
/// 之后仅通过 IProcessRunner 调用其中的 python.exe（子进程隔离，有退出码/超时/结构化日志）。
/// </summary>
public sealed class BundledPythonRuntime : IPythonRuntime, IDisposable
{
    private const string MarkerFileName = ".desktopops-python-version";
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly PythonRuntimeOptions _options;
    private readonly IProcessRunner _processRunner;
    private readonly IStructuredLogger? _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _ready;
    private int _disposed;

    /// <summary>创建运行时。</summary>
    /// <param name="options">归档路径与解压目录。</param>
    /// <param name="processRunner">外部进程执行器。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    public BundledPythonRuntime(
        PythonRuntimeOptions options,
        IProcessRunner processRunner,
        IStructuredLogger? logger = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _logger = logger;
    }

    /// <summary>解压后的 python.exe 路径。</summary>
    public string PythonExecutablePath => Path.Combine(_options.InstallRoot, "python.exe");

    /// <inheritdoc />
    public async Task<PythonRuntimeStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (ready, error) = await EnsureRuntimeAsync(cancellationToken).ConfigureAwait(false);
        if (!ready)
        {
            return new PythonRuntimeStatus(false, string.Empty, PythonExecutablePath, error);
        }

        ProcessResult result;
        try
        {
            result = await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = PythonExecutablePath,
                    Arguments = ["-X", "utf8=1", "-E", "-s", "-B", "-c", "import sys; print(sys.version.split()[0])"],
                    WorkingDirectory = _options.InstallRoot,
                    Timeout = TimeSpan.FromSeconds(30),
                    OutputEncoding = Utf8NoBom
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpectedFailure(exception))
        {
            return new PythonRuntimeStatus(false, string.Empty, PythonExecutablePath, "Python 运行时探测失败：" + exception.Message);
        }

        if (!result.Succeeded)
        {
            var message = "Python 运行时探测失败（退出码 " + result.ExitCode + "）：" + Clip(result.StandardError.Trim(), 500);
            await LogAsync(LogLevel.Warning, "python.probe-failed", new Dictionary<string, object?>
            {
                ["exitCode"] = result.ExitCode,
                ["error"] = Clip(result.StandardError.Trim(), 1000),
                ["timedOut"] = result.TimedOut
            }).ConfigureAwait(false);
            return new PythonRuntimeStatus(false, string.Empty, PythonExecutablePath, message);
        }

        var version = result.StandardOutput.Trim();
        return new PythonRuntimeStatus(true, version, PythonExecutablePath, "内置 Python " + version + " 已就绪。");
    }

    /// <inheritdoc />
    public async Task<PythonExecutionResult> ExecuteAsync(
        PythonExecutionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        var hasScript = !string.IsNullOrWhiteSpace(request.ScriptPath);
        var hasCode = !string.IsNullOrWhiteSpace(request.Code);
        if (hasScript == hasCode)
        {
            return Failure("必须且只能指定 ScriptPath 或 Code 之一。", request.Timeout);
        }

        if (request.Timeout <= TimeSpan.Zero)
        {
            return Failure("超时必须大于 0。", request.Timeout);
        }

        var (ready, error) = await EnsureRuntimeAsync(cancellationToken).ConfigureAwait(false);
        if (!ready)
        {
            return new PythonExecutionResult(false, -1, string.Empty, string.Empty, TimeSpan.Zero, error);
        }

        string? fullScript = null;
        if (hasScript)
        {
            try
            {
                fullScript = Path.GetFullPath(request.ScriptPath!);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return Failure("Python 脚本路径非法：" + exception.Message, request.Timeout);
            }

            if (!File.Exists(fullScript))
            {
                return Failure("Python 脚本不存在：" + fullScript, request.Timeout);
            }
        }

        var arguments = new List<string> { "-X", "utf8=1", "-E", "-s", "-B" };
        if (hasScript)
        {
            arguments.Add(fullScript!);
        }
        else
        {
            arguments.Add("-c");
            arguments.Add(request.Code!);
        }

        arguments.AddRange(request.Arguments);
        var workingDirectory = request.WorkingDirectory;
        if (string.IsNullOrWhiteSpace(workingDirectory))
        {
            workingDirectory = hasScript ? Path.GetDirectoryName(fullScript)! : _options.InstallRoot;
        }

        ProcessResult result;
        try
        {
            result = await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = PythonExecutablePath,
                    Arguments = arguments,
                    WorkingDirectory = workingDirectory,
                    Timeout = request.Timeout,
                    OutputEncoding = Utf8NoBom
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpectedFailure(exception))
        {
            await LogAsync(LogLevel.Warning, "python.execute-failed", new Dictionary<string, object?>
            {
                ["script"] = fullScript,
                ["error"] = exception.Message
            }).ConfigureAwait(false);
            return Failure("Python 执行失败：" + exception.Message, request.Timeout);
        }

        var message = result.TimedOut
            ? "Python 执行超时。"
            : result.Succeeded
                ? "Python 执行成功。"
                : "Python 执行失败（退出码 " + result.ExitCode + "）。";
        await LogAsync(
            result.Succeeded ? LogLevel.Information : LogLevel.Warning,
            "python.executed",
            new Dictionary<string, object?>
            {
                ["script"] = fullScript,
                ["inline"] = hasCode,
                ["exitCode"] = result.ExitCode,
                ["durationMs"] = result.Duration.TotalMilliseconds,
                ["timedOut"] = result.TimedOut
            }).ConfigureAwait(false);
        return new PythonExecutionResult(
            result.Succeeded,
            result.ExitCode,
            result.StandardOutput,
            result.StandardError,
            result.Duration,
            message,
            result.TimedOut);
    }

    private async Task<(bool Ready, string Error)> EnsureRuntimeAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _ready) && IsExtracted())
        {
            return (true, string.Empty);
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsExtracted())
            {
                Volatile.Write(ref _ready, true);
                return (true, string.Empty);
            }

            if (!File.Exists(_options.ArchivePath))
            {
                return (false, "未找到内置 Python 压缩包：" + _options.ArchivePath);
            }

            var root = Path.GetFullPath(_options.InstallRoot);
            var staging = root + ".staging-" + Guid.NewGuid().ToString("N");
            try
            {
                await Task.Run(
                    () =>
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(root)!);
                        Directory.CreateDirectory(staging);
                        ZipFile.ExtractToDirectory(_options.ArchivePath, staging, overwriteFiles: true);
                        if (!File.Exists(Path.Combine(staging, "python.exe")))
                        {
                            throw new InvalidDataException("内置 Python 压缩包缺少 python.exe。");
                        }

                        File.WriteAllText(Path.Combine(staging, MarkerFileName), _options.Version);
                        if (Directory.Exists(root))
                        {
                            Directory.Delete(root, recursive: true);
                        }

                        Directory.Move(staging, root);
                    },
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                TryDeleteDirectory(staging);
                throw;
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                TryDeleteDirectory(staging);
                if (IsExtracted())
                {
                    Volatile.Write(ref _ready, true);
                    return (true, string.Empty);
                }

                await LogAsync(LogLevel.Warning, "python.extract-failed", new Dictionary<string, object?>
                {
                    ["archive"] = _options.ArchivePath,
                    ["installRoot"] = root,
                    ["error"] = exception.Message
                }).ConfigureAwait(false);
                return (false, "解压内置 Python 失败：" + exception.Message);
            }

            Volatile.Write(ref _ready, true);
            await LogAsync(LogLevel.Information, "python.extracted", new Dictionary<string, object?>
            {
                ["archive"] = _options.ArchivePath,
                ["installRoot"] = root,
                ["version"] = _options.Version
            }).ConfigureAwait(false);
            return (true, string.Empty);
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool IsExtracted()
    {
        try
        {
            var marker = Path.Combine(_options.InstallRoot, MarkerFileName);
            return File.Exists(Path.Combine(_options.InstallRoot, "python.exe"))
                && File.Exists(marker)
                && string.Equals(File.ReadAllText(marker).Trim(), _options.Version, StringComparison.Ordinal);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static PythonExecutionResult Failure(string message, TimeSpan timeout)
        => new(false, -1, string.Empty, string.Empty, TimeSpan.Zero, message, timeout <= TimeSpan.Zero);

    private static bool IsExpectedFailure(Exception exception)
        => exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException
            or System.ComponentModel.Win32Exception or NotSupportedException;

    private static string Clip(string text, int maxChars)
        => text.Length <= maxChars ? text : text[..maxChars] + "…";

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private Task LogAsync(LogLevel level, string message, Dictionary<string, object?> properties)
        => _logger is null
            ? Task.CompletedTask
            : _logger.LogAsync(LogEntry.Create(level, message, null, properties), CancellationToken.None);

    /// <inheritdoc />
    /// <summary>释放运行时等待锁；重复调用安全。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _gate.Dispose();
        GC.SuppressFinalize(this);
    }
}
