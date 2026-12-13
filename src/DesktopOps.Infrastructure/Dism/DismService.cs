using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Dism;

/// <summary>通过 <see cref="IProcessRunner"/> 调用 DISM 的服务实现。</summary>
public sealed class DismService : IDismService
{
    private readonly IProcessRunner _runner;
    private readonly DismOptions _options;
    private readonly IStructuredLogger? _logger;

    /// <summary>创建 DISM 服务。</summary>
    /// <param name="runner">进程执行器。</param>
    /// <param name="options">DISM 选项（可选）。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    public DismService(
        IProcessRunner runner,
        DismOptions? options = null,
        IStructuredLogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(runner);
        options ??= new DismOptions();
        if (string.IsNullOrWhiteSpace(options.ExecutablePath))
        {
            throw new ArgumentException("DISM 可执行文件不能为空。", nameof(options));
        }

        if (options.Timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "DISM 超时必须大于 0。");
        }

        _runner = runner;
        _options = options;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<WimInfo> GetWimInfoAsync(
        string wimPath,
        int? imageIndex = null,
        CancellationToken cancellationToken = default)
    {
        var fullPath = RequireExistingFile(wimPath, nameof(wimPath));
        if (imageIndex is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(imageIndex), "镜像索引必须大于 0。");
        }

        var arguments = new List<string> { "/English", "/Get-WimInfo", $"/WimFile:{fullPath}" };
        if (imageIndex.HasValue)
        {
            arguments.Add($"/Index:{imageIndex.Value}");
        }

        var request = CreateRequest(arguments);
        var commandLine = request.ToCommandLine();
        await LogAsync(LogLevel.Information, "dism.get-wim-info.started", new Dictionary<string, object?>
        {
            ["command"] = commandLine,
            ["imageIndex"] = imageIndex
        }).ConfigureAwait(false);

        var result = await _runner.RunAsync(request, cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            var message = result.TimedOut
                ? "DISM Get-WimInfo 超时。"
                : $"DISM Get-WimInfo 失败，退出码 {result.ExitCode}。";
            await LogAsync(LogLevel.Error, "dism.get-wim-info.failed", new Dictionary<string, object?>
            {
                ["command"] = commandLine,
                ["exitCode"] = result.ExitCode,
                ["timedOut"] = result.TimedOut
            }, result.StandardError).ConfigureAwait(false);
            throw new DismException(message, result.ExitCode, result.StandardOutput, result.StandardError);
        }

        IReadOnlyList<WimImageInfo> images;
        try
        {
            images = WimInfoParser.Parse(result.StandardOutput);
        }
        catch (FormatException ex)
        {
            await LogAsync(LogLevel.Error, "dism.get-wim-info.parse-failed", new Dictionary<string, object?>
            {
                ["command"] = commandLine
            }, ex.ToString()).ConfigureAwait(false);
            throw new DismException(
                "无法解析 DISM Get-WimInfo 输出。",
                result.ExitCode,
                result.StandardOutput,
                result.StandardError,
                ex);
        }

        await LogAsync(LogLevel.Information, "dism.get-wim-info.completed", new Dictionary<string, object?>
        {
            ["command"] = commandLine,
            ["imageCount"] = images.Count
        }).ConfigureAwait(false);

        return new WimInfo(fullPath, images);
    }

    /// <inheritdoc />
    public Task<DismOperationResult> AddDriverAsync(
        string mountedImagePath,
        string driverPath,
        bool recurse,
        DismExecutionOptions options,
        CancellationToken cancellationToken = default)
    {
        var mountedPath = RequireExistingDirectory(mountedImagePath, nameof(mountedImagePath));
        var driverFullPath = RequireExistingFileOrDirectory(driverPath, nameof(driverPath));
        var arguments = new List<string>
        {
            "/English",
            $"/Image:{mountedPath}",
            "/Add-Driver",
            $"/Driver:{driverFullPath}"
        };
        if (recurse)
        {
            arguments.Add("/Recurse");
        }

        return ExecuteMutationAsync("Add-Driver", arguments, options, cancellationToken);
    }

    /// <inheritdoc />
    public Task<DismOperationResult> AddPackageAsync(
        string mountedImagePath,
        string packagePath,
        DismExecutionOptions options,
        CancellationToken cancellationToken = default)
    {
        var mountedPath = RequireExistingDirectory(mountedImagePath, nameof(mountedImagePath));
        var packageFullPath = RequireExistingFile(packagePath, nameof(packagePath));
        var arguments = new List<string>
        {
            "/English",
            $"/Image:{mountedPath}",
            "/Add-Package",
            $"/PackagePath:{packageFullPath}"
        };

        return ExecuteMutationAsync("Add-Package", arguments, options, cancellationToken);
    }

    /// <inheritdoc />
    public Task<DismOperationResult> MountImageAsync(
        string wimPath,
        int imageIndex,
        string mountDirectory,
        DismExecutionOptions options,
        CancellationToken cancellationToken = default)
    {
        var fullPath = RequireExistingFile(wimPath, nameof(wimPath));
        if (imageIndex < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(imageIndex), "镜像索引必须大于 0。");
        }

        var mountFullPath = Path.GetFullPath(mountDirectory);
        var arguments = new List<string>
        {
            "/English",
            "/Mount-Image",
            $"/ImageFile:{fullPath}",
            $"/Index:{imageIndex}",
            $"/MountDir:{mountFullPath}"
        };

        return ExecuteMutationAsync("Mount-Image", arguments, options, cancellationToken);
    }

    /// <inheritdoc />
    public Task<DismOperationResult> UnmountImageAsync(
        string mountDirectory,
        bool commit,
        DismExecutionOptions options,
        CancellationToken cancellationToken = default)
    {
        var mountFullPath = RequireExistingDirectory(mountDirectory, nameof(mountDirectory));
        var arguments = new List<string>
        {
            "/English",
            "/Unmount-Image",
            $"/MountDir:{mountFullPath}",
            commit ? "/Commit" : "/Discard"
        };

        return ExecuteMutationAsync("Unmount-Image", arguments, options, cancellationToken);
    }

    private async Task<DismOperationResult> ExecuteMutationAsync(
        string operation,
        IReadOnlyList<string> arguments,
        DismExecutionOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);

        var request = CreateRequest(arguments);
        var commandLine = request.ToCommandLine();
        var eventPrefix = $"dism.{operation.ToLowerInvariant()}";
        var properties = new Dictionary<string, object?>
        {
            ["command"] = commandLine,
            ["dryRun"] = options.DryRun,
            ["allowMutatingOperations"] = options.AllowMutatingOperations
        };

        if (options.DryRun)
        {
            await LogAsync(LogLevel.Information, eventPrefix + ".dry-run", properties).ConfigureAwait(false);
            return new DismOperationResult(
                Operation: operation,
                CommandLine: commandLine,
                Executed: false,
                Succeeded: true,
                Blocked: false,
                DryRun: true,
                ExitCode: null,
                StandardOutput: string.Empty,
                StandardError: string.Empty,
                Message: "Dry-run：仅生成命令，未执行变更。");
        }

        if (!options.AllowMutatingOperations)
        {
            await LogAsync(LogLevel.Warning, eventPrefix + ".blocked", properties).ConfigureAwait(false);
            return new DismOperationResult(
                Operation: operation,
                CommandLine: commandLine,
                Executed: false,
                Succeeded: false,
                Blocked: true,
                DryRun: false,
                ExitCode: null,
                StandardOutput: string.Empty,
                StandardError: string.Empty,
                Message: "变更操作需要显式授权（AllowMutatingOperations=true），已阻断。");
        }

        await LogAsync(LogLevel.Information, eventPrefix + ".started", properties).ConfigureAwait(false);
        var result = await _runner.RunAsync(request, cancellationToken).ConfigureAwait(false);
        var succeeded = result.Succeeded;
        await LogAsync(
            succeeded ? LogLevel.Information : LogLevel.Error,
            eventPrefix + ".completed",
            new Dictionary<string, object?>
            {
                ["command"] = commandLine,
                ["exitCode"] = result.ExitCode,
                ["timedOut"] = result.TimedOut,
                ["durationMs"] = result.Duration.TotalMilliseconds
            },
            succeeded ? null : result.StandardError).ConfigureAwait(false);

        return new DismOperationResult(
            Operation: operation,
            CommandLine: commandLine,
            Executed: true,
            Succeeded: succeeded,
            Blocked: false,
            DryRun: false,
            ExitCode: result.ExitCode,
            StandardOutput: result.StandardOutput,
            StandardError: result.StandardError,
            Message: succeeded ? "操作完成。" : "操作失败。",
            Duration: result.Duration);
    }

    private ProcessRequest CreateRequest(IReadOnlyList<string> arguments)
        => new()
        {
            FileName = _options.ExecutablePath,
            Arguments = arguments,
            Timeout = _options.Timeout
        };

    private static string RequireExistingFile(string path, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path, parameterName);
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"文件不存在：{fullPath}", fullPath);
        }

        return fullPath;
    }

    private static string RequireExistingDirectory(string path, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path, parameterName);
        var fullPath = Path.GetFullPath(path);
        if (!Directory.Exists(fullPath))
        {
            throw new DirectoryNotFoundException($"目录不存在：{fullPath}");
        }

        return fullPath;
    }

    private static string RequireExistingFileOrDirectory(string path, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path, parameterName);
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
        {
            throw new FileNotFoundException($"驱动文件或目录不存在：{fullPath}", fullPath);
        }

        return fullPath;
    }

    private Task LogAsync(
        LogLevel level,
        string message,
        IReadOnlyDictionary<string, object?>? properties = null,
        string? exception = null)
        => _logger?.LogAsync(
            LogEntry.Create(level, message, null, properties, exception),
            CancellationToken.None) ?? Task.CompletedTask;
}
