using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using DesktopOps.Core.Cleanup;
using DesktopOps.Core.Logging;
using DesktopOps.Core.Tools;
using DesktopOps.Infrastructure.Processes;
using Microsoft.Win32;

namespace DesktopOps.Infrastructure.Cleanup;

/// <summary>
/// 清单驱动的系统垃圾清理服务：扫描严格只读；执行默认 dry-run，需二次确认项必须显式确认；
/// 逐项隔离失败、占用中的文件跳过、全程结构化日志与进度回调。
/// </summary>
public sealed partial class SystemCleanupService : ISystemCleanupService
{
    private readonly Func<IReadOnlyList<CleanupCatalog>> _catalogFactory;
    private readonly IProcessRunner _processRunner;
    private readonly IStructuredLogger _logger;
    private readonly string _systemDirectory;
    private readonly Func<Version> _osVersion;
    private readonly IPythonRuntime? _python;
    private readonly string? _scriptsRoot;
    private IReadOnlyList<CleanupCatalog>? _catalogs;
    private string? _loadError;

    /// <summary>使用已加载的清单创建服务。</summary>
    /// <param name="catalogs">已校验的清理清单。</param>
    /// <param name="processRunner">外部进程执行器。</param>
    /// <param name="logger">结构化日志器。</param>
    /// <param name="systemDirectory">System32 目录（默认当前系统 System32）。</param>
    /// <param name="osVersionProvider">当前系统版本提供器（默认 Environment.OSVersion）。</param>
    public SystemCleanupService(
        IReadOnlyList<CleanupCatalog> catalogs,
        IProcessRunner processRunner,
        IStructuredLogger logger,
        string? systemDirectory = null,
        Func<Version>? osVersionProvider = null,
        IPythonRuntime? python = null,
        string? cleanupScriptsDirectory = null)
        : this(() => catalogs, processRunner, logger, systemDirectory, osVersionProvider, python, cleanupScriptsDirectory)
    {
    }

    /// <summary>使用惰性清单工厂创建服务；清单加载失败时 Scan 返回 Available=false 而不抛出。</summary>
    /// <param name="catalogFactory">清单工厂。</param>
    /// <param name="processRunner">外部进程执行器。</param>
    /// <param name="logger">结构化日志器。</param>
    /// <param name="systemDirectory">System32 目录（默认当前系统 System32）。</param>
    /// <param name="osVersionProvider">当前系统版本提供器。</param>
    /// <param name="python">内置 Python 运行时（pythonScript 操作使用）。</param>
    /// <param name="cleanupScriptsDirectory">清理 Python 脚本根目录。</param>
    public SystemCleanupService(
        Func<IReadOnlyList<CleanupCatalog>> catalogFactory,
        IProcessRunner processRunner,
        IStructuredLogger logger,
        string? systemDirectory = null,
        Func<Version>? osVersionProvider = null,
        IPythonRuntime? python = null,
        string? cleanupScriptsDirectory = null)
    {
        _catalogFactory = catalogFactory ?? throw new ArgumentNullException(nameof(catalogFactory));
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _systemDirectory = systemDirectory ?? Environment.SystemDirectory;
        _osVersion = osVersionProvider ?? (() => Environment.OSVersion.Version);
        _python = python;
        _scriptsRoot = string.IsNullOrWhiteSpace(cleanupScriptsDirectory)
            ? null
            : Path.GetFullPath(cleanupScriptsDirectory);
    }

    /// <summary>从清单目录加载并创建服务。</summary>
    /// <param name="manifestsDirectory">manifests/cleanup 目录。</param>
    /// <param name="processRunner">外部进程执行器。</param>
    /// <param name="logger">结构化日志器。</param>
    /// <param name="systemDirectory">System32 目录（默认当前系统 System32）。</param>
    /// <param name="osVersionProvider">当前系统版本提供器。</param>
    /// <returns>清理服务。</returns>
    public static SystemCleanupService LoadFromDirectory(
        string manifestsDirectory,
        IProcessRunner processRunner,
        IStructuredLogger logger,
        string? systemDirectory = null,
        Func<Version>? osVersionProvider = null,
        IPythonRuntime? python = null,
        string? cleanupScriptsDirectory = null)
        => new(
            () => CleanupCatalogLoader.LoadDirectory(manifestsDirectory),
            processRunner,
            logger,
            systemDirectory,
            osVersionProvider,
            python,
            cleanupScriptsDirectory ?? Path.Combine(manifestsDirectory, "scripts"));

    /// <inheritdoc />
    public async Task<CleanupScanResult> ScanAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var catalogs = EnsureCatalogs();
        if (catalogs is null)
        {
            return new CleanupScanResult(false, "清理清单加载失败：" + _loadError, Array.Empty<CleanupCategoryItem>());
        }

        var items = new List<CleanupCategoryItem>();
        var nowUtc = DateTime.UtcNow;
        foreach (var group in catalogs.SelectMany(catalog => catalog.Groups))
        {
            foreach (var item in group.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!EvaluateCondition(item.Condition))
                {
                    continue;
                }

                long estimated;
                try
                {
                    estimated = await Task.Run(
                        () => MeasureItemAsync(item, nowUtc, cancellationToken),
                        cancellationToken).ConfigureAwait(false);
                }
                catch (CleanupPathException exception)
                {
                    await LogAsync(LogLevel.Warning, "cleanup.scan.path-rejected", item.Id, new Dictionary<string, object?>
                    {
                        ["categoryId"] = item.Id,
                        ["error"] = exception.Message
                    }).ConfigureAwait(false);
                    estimated = 0;
                }

                items.Add(new CleanupCategoryItem(
                    item.Id!,
                    item.Name!,
                    item.Description!,
                    ParseRiskLevel(item.RiskLevel!),
                    item.RequiresConfirmation,
                    estimated,
                    group.Id!,
                    group.Name!,
                    item.DefaultSelected,
                    item.Recovery));
            }
        }

        var totalBytes = items.Sum(item => item.EstimatedBytes);
        var message = string.Create(
            CultureInfo.CurrentCulture,
            $"扫描完成：共 {items.Count} 项，预计可释放 {CleanupFormat.Bytes(totalBytes)}。");
        await LogAsync(LogLevel.Information, "cleanup.scanned", null, new Dictionary<string, object?>
        {
            ["itemCount"] = items.Count,
            ["estimatedBytes"] = totalBytes
        }).ConfigureAwait(false);
        return new CleanupScanResult(true, message, items);
    }

    /// <inheritdoc />
    public async Task<CleanupExecutionResult> ExecuteAsync(
        CleanupRequest request,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        var catalogs = EnsureCatalogs();
        if (catalogs is null)
        {
            return new CleanupExecutionResult(false, request.DryRun, "清理清单加载失败：" + _loadError, Array.Empty<CleanupItemResult>());
        }

        var allItems = catalogs.SelectMany(catalog => catalog.Groups).SelectMany(group => group.Items).ToList();
        var byId = allItems.ToDictionary(item => item.Id!, StringComparer.Ordinal);
        var requested = (request.CategoryIds ?? [])
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (requested.Count == 0)
        {
            return new CleanupExecutionResult(false, request.DryRun, "未选择任何清理项。", Array.Empty<CleanupItemResult>());
        }

        var unknown = requested.Where(id => !byId.ContainsKey(id)).ToList();
        if (unknown.Count > 0)
        {
            return new CleanupExecutionResult(
                false,
                request.DryRun,
                "未知清理项：" + string.Join("、", unknown),
                Array.Empty<CleanupItemResult>());
        }

        var selected = allItems.Where(item => requested.Contains(item.Id!, StringComparer.Ordinal)).ToList();
        if (!request.DryRun)
        {
            var confirmed = request.ConfirmedCategoryIds?.ToHashSet(StringComparer.Ordinal) ?? [];
            var unconfirmed = selected
                .Where(item => item.RequiresConfirmation && !confirmed.Contains(item.Id!))
                .Select(item => item.Id!)
                .ToList();
            if (unconfirmed.Count > 0)
            {
                return new CleanupExecutionResult(
                    false,
                    false,
                    "以下清理项需要显式确认后才能执行：" + string.Join("、", unconfirmed),
                    Array.Empty<CleanupItemResult>());
            }
        }

        var results = new List<CleanupItemResult>();
        var total = selected.Count;
        try
        {
            for (var index = 0; index < selected.Count; index++)
            {
                var item = selected[index];
                cancellationToken.ThrowIfCancellationRequested();
                var itemIndex = index;
                void ItemProgress(int done, int count)
                {
                    if (count > 0)
                    {
                        progress?.Report(Math.Min(1d, (itemIndex + (double)done / count) / total));
                    }
                }

                var result = request.DryRun
                    ? await Task.Run(() => BuildDryRunResultAsync(item, ItemProgress, cancellationToken), cancellationToken).ConfigureAwait(false)
                    : await Task.Run(
                        () => ExecuteItemAsync(item, DateTime.UtcNow, ItemProgress, cancellationToken),
                        cancellationToken).ConfigureAwait(false);
                results.Add(result);
                progress?.Report((double)(index + 1) / total);
                await LogAsync(
                    result.Succeeded ? LogLevel.Information : LogLevel.Warning,
                    "cleanup.item.executed",
                    item.Id,
                    new Dictionary<string, object?>
                    {
                        ["categoryId"] = item.Id,
                        ["dryRun"] = request.DryRun,
                        ["succeeded"] = result.Succeeded,
                        ["freedBytes"] = result.FreedBytes,
                        ["message"] = result.Message
                    }).ConfigureAwait(false);
            }

            var succeededCount = results.Count(result => result.Succeeded);
            var freed = results.Sum(result => result.FreedBytes);
            var message = request.DryRun
                ? string.Create(
                    CultureInfo.CurrentCulture,
                    $"预演完成：共 {results.Count} 项，预计可释放 {CleanupFormat.Bytes(freed)}（未执行任何删除）。")
                : string.Create(
                    CultureInfo.CurrentCulture,
                    $"清理完成：{succeededCount} 项成功，{results.Count - succeededCount} 项失败，共释放 {CleanupFormat.Bytes(freed)}。");
            progress?.Report(1d);
            return new CleanupExecutionResult(succeededCount == results.Count, request.DryRun, message, results);
        }
        catch (OperationCanceledException)
        {
            foreach (var item in selected.Skip(results.Count))
            {
                results.Add(new CleanupItemResult(item.Id!, false, "已取消，未处理。"));
            }

            return new CleanupExecutionResult(false, request.DryRun, "清理已取消。", results);
        }
    }

    /// <summary>解析 vssadmin list shadows 输出中的卷影副本（非集合）数量。</summary>
    /// <param name="output">命令输出文本。</param>
    /// <returns>卷影副本数量。</returns>
    internal static int ParseShadowCopyCount(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return 0;
        }

        var count = 0;
        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (!ShadowCopyIdRegex().IsMatch(line))
            {
                continue;
            }

            if (line.Contains("set", StringComparison.OrdinalIgnoreCase)
                || line.Contains('集')
                || line.Contains("Provider", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            count++;
        }

        return count;
    }

    private IReadOnlyList<CleanupCatalog>? EnsureCatalogs()
    {
        if (_catalogs is not null)
        {
            return _catalogs;
        }

        if (_loadError is not null)
        {
            return null;
        }

        try
        {
            _catalogs = _catalogFactory();
        }
        catch (Exception exception) when (
            exception is CleanupCatalogException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            _loadError = exception.Message;
        }

        return _catalogs;
    }

    private async Task<CleanupItemResult> BuildDryRunResultAsync(CleanupItem item, Action<int, int> itemProgress, CancellationToken cancellationToken)
    {
        var estimated = await MeasureItemAsync(item, DateTime.UtcNow, cancellationToken).ConfigureAwait(false);
        var details = new List<string>();
        foreach (var operation in item.Operations)
        {
            if (operation.Kind == "pythonScript")
            {
                details.Add((await RunPythonScriptAsync(operation, "scan", cancellationToken).ConfigureAwait(false)).Message);
            }
        }

        itemProgress(1, 1);
        var message = string.Create(
            CultureInfo.CurrentCulture,
            $"预演：预计可释放 {CleanupFormat.Bytes(estimated)}，未执行任何删除。");
        var nonEmpty = details.Where(detail => !string.IsNullOrWhiteSpace(detail)).ToList();
        if (nonEmpty.Count > 0)
        {
            message += " " + string.Join("；", nonEmpty);
        }

        return new CleanupItemResult(item.Id!, true, message, estimated);
    }

    private async Task<long> MeasureItemAsync(CleanupItem item, DateTime nowUtc, CancellationToken cancellationToken)
    {
        long bytes = 0;
        foreach (var operation in item.Operations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (operation.Kind)
            {
                case "folderContents":
                    bytes += CleanupFileEngine.MeasureFolderContents(operation.Path!, ToFolderRules(operation), nowUtc).Bytes;
                    break;
                case "file":
                    bytes += CleanupFileEngine.MeasureFiles(operation.Path!, ToFileRules(operation), nowUtc).Bytes;
                    break;
                case "recycleBin":
                    bytes += CleanupFileEngine.MeasureRecycleBin(CleanupFileEngine.FindRecycleBinRoots(), nowUtc).Bytes;
                    break;
                case "pythonScript":
                    bytes += (await RunPythonScriptAsync(operation, "scan", cancellationToken).ConfigureAwait(false)).FreedBytes;
                    break;
                case "shellNewOrphans":
                case "restorePointsKeepLatest":
                case "thisPcNamespaceLinks":
                case "command":
                    break;
            }
        }

        return bytes;
    }

    private async Task<CleanupItemResult> ExecuteItemAsync(
        CleanupItem item,
        DateTime nowUtc,
        Action<int, int> itemProgress,
        CancellationToken cancellationToken)
    {
        long freed = 0;
        var failed = false;
        var messages = new List<string>();
        foreach (var operation in item.Operations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (operation.Kind)
            {
                case "folderContents":
                {
                    var outcome = CleanupFileEngine.DeleteFolderContents(
                        operation.Path!,
                        ToFolderRules(operation),
                        nowUtc,
                        itemProgress,
                        cancellationToken);
                    freed += outcome.FreedBytes;
                    if (!outcome.Succeeded)
                    {
                        failed = true;
                        messages.Add($"{operation.Path}：{(string.IsNullOrEmpty(outcome.Error) ? "清理失败" : outcome.Error)}");
                    }
                    else
                    {
                        messages.Add($"{operation.Path}：删除 {outcome.DeletedFiles} 个文件，释放 {CleanupFormat.Bytes(outcome.FreedBytes)}"
                            + FormatSkipped(outcome.SkippedFiles));
                    }

                    break;
                }

                case "file":
                {
                    var outcome = CleanupFileEngine.DeleteFiles(
                        operation.Path!,
                        ToFileRules(operation),
                        nowUtc,
                        itemProgress,
                        cancellationToken);
                    freed += outcome.FreedBytes;
                    if (!outcome.Succeeded)
                    {
                        failed = true;
                        messages.Add($"{operation.Path}：{(string.IsNullOrEmpty(outcome.Error) ? "清理失败" : outcome.Error)}");
                    }
                    else
                    {
                        messages.Add($"{operation.Path}：删除 {outcome.DeletedFiles} 个文件，释放 {CleanupFormat.Bytes(outcome.FreedBytes)}"
                            + FormatSkipped(outcome.SkippedFiles));
                    }

                    break;
                }

                case "recycleBin":
                {
                    var outcome = CleanupFileEngine.DeleteRecycleBin(
                        CleanupFileEngine.FindRecycleBinRoots(),
                        nowUtc,
                        itemProgress,
                        cancellationToken);
                    freed += outcome.FreedBytes;
                    if (!outcome.Succeeded)
                    {
                        failed = true;
                        messages.Add("回收站：" + (string.IsNullOrEmpty(outcome.Error) ? "清理失败" : outcome.Error));
                    }
                    else
                    {
                        messages.Add($"回收站：删除 {outcome.DeletedFiles} 个文件，释放 {CleanupFormat.Bytes(outcome.FreedBytes)}"
                            + FormatSkipped(outcome.SkippedFiles));
                    }

                    break;
                }

                case "shellNewOrphans":
                {
                    var hive = ParseHive(operation.Hive!);
                    var rootKey = operation.RootKey ?? "Software\\Classes";
                    var outcome = CleanupRegistryEngine.DeleteShellNewOrphans(hive, rootKey, cancellationToken);
                    if (!outcome.Succeeded)
                    {
                        failed = true;
                        messages.Add($"{operation.Hive}: {(string.IsNullOrEmpty(outcome.Error) ? "注册表清理失败" : outcome.Error)}");
                    }
                    else
                    {
                        messages.Add($"{operation.Hive}: 清理 {outcome.DeletedCount} 个 ShellNew 残留项");
                    }

                    break;
                }

                case "restorePointsKeepLatest":
                {
                    var outcome = await DeleteOldRestorePointsAsync(cancellationToken).ConfigureAwait(false);
                    if (!outcome.Succeeded)
                    {
                        failed = true;
                    }

                    messages.Add(outcome.Message);
                    break;
                }

                case "thisPcNamespaceLinks":
                {
                    var outcome = CleanupRegistryEngine.DeleteThirdPartyThisPcNamespaceLinks();
                    if (!outcome.Succeeded)
                    {
                        failed = true;
                        messages.Add("此电脑第三方快捷方式：" + (string.IsNullOrEmpty(outcome.Error) ? "清理失败" : outcome.Error));
                    }
                    else if (outcome.DeletedCount == 0)
                    {
                        messages.Add("此电脑：未发现第三方注入的快捷方式入口。");
                    }
                    else
                    {
                        var shown = string.Join("、", outcome.DeletedEntries.Take(5));
                        var suffix = outcome.DeletedCount > 5 ? $" 等 {outcome.DeletedCount} 项" : string.Empty;
                        messages.Add($"此电脑：已删除 {outcome.DeletedCount} 个第三方快捷方式入口（{shown}{suffix}）；重新打开此电脑或重启资源管理器后生效");
                    }

                    break;
                }

                case "pythonScript":
                {
                    var outcome = await RunPythonScriptAsync(operation, "execute", cancellationToken).ConfigureAwait(false);
                    freed += outcome.FreedBytes;
                    if (!outcome.Succeeded)
                    {
                        failed = true;
                    }

                    messages.Add(outcome.Message);
                    break;
                }

                case "command":
                {
                    var outcome = await RunCommandAsync(operation, cancellationToken).ConfigureAwait(false);
                    if (!outcome.Succeeded)
                    {
                        failed = true;
                    }

                    messages.Add(outcome.Message);
                    break;
                }
            }
        }

        return new CleanupItemResult(
            item.Id!,
            !failed,
            messages.Count == 0 ? "该清理项没有可执行的操作。" : string.Join("；", messages),
            freed);
    }

    private async Task<(bool Succeeded, long FreedBytes, string Message)> RunPythonScriptAsync(
        CleanupOperation operation,
        string mode,
        CancellationToken cancellationToken)
    {
        if (_python is null || string.IsNullOrWhiteSpace(_scriptsRoot))
        {
            return (false, 0, "未配置内置 Python 运行时，无法执行脚本清理项。");
        }

        string fullScript;
        try
        {
            fullScript = Path.GetFullPath(Path.Combine(_scriptsRoot, operation.Script!.Trim()));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return (false, 0, "脚本路径非法：" + exception.Message);
        }

        var rootPrefix = _scriptsRoot.EndsWith(Path.DirectorySeparatorChar)
            ? _scriptsRoot
            : _scriptsRoot + Path.DirectorySeparatorChar;
        if (!fullScript.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return (false, 0, "脚本路径越界：" + operation.Script);
        }

        if (!File.Exists(fullScript))
        {
            return (false, 0, "未找到 Python 清理脚本：" + operation.Script);
        }

        var arguments = new List<string> { mode };
        arguments.AddRange(operation.Args ?? []);
        var timeoutMinutes = operation.TimeoutMinutes is > 0 and <= 240 ? operation.TimeoutMinutes : 10;
        PythonExecutionResult result;
        try
        {
            result = await _python.ExecuteAsync(
                new PythonExecutionRequest
                {
                    ScriptPath = fullScript,
                    Arguments = arguments,
                    WorkingDirectory = _scriptsRoot,
                    Timeout = TimeSpan.FromMinutes(timeoutMinutes)
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return (false, 0, "Python 清理脚本执行失败：" + exception.Message);
        }

        if (!result.Succeeded)
        {
            return (false, 0, $"Python 清理脚本执行失败：{result.Message} {Snippet(result.StandardError, result.StandardOutput)}".Trim());
        }

        var line = result.StandardOutput
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .LastOrDefault(candidate => !string.IsNullOrWhiteSpace(candidate));
        if (line is null)
        {
            return (false, 0, "Python 清理脚本没有输出结果。");
        }

        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            var ok = !root.TryGetProperty("ok", out var okElement)
                || okElement.ValueKind != JsonValueKind.False;
            var bytes = root.TryGetProperty("bytes", out var bytesElement) && bytesElement.TryGetInt64(out var parsedBytes)
                ? parsedBytes
                : 0;
            var message = root.TryGetProperty("message", out var messageElement) && messageElement.ValueKind == JsonValueKind.String
                ? messageElement.GetString() ?? string.Empty
                : string.Empty;
            return (ok, bytes, string.IsNullOrWhiteSpace(message) ? (ok ? "清理完成。" : "清理失败。") : message);
        }
        catch (JsonException exception)
        {
            return (false, 0, "Python 清理脚本输出无法解析：" + exception.Message);
        }
    }

    private async Task<(bool Succeeded, string Message)> RunCommandAsync(CleanupOperation operation, CancellationToken cancellationToken)
    {
        var timeoutMinutes = operation.TimeoutMinutes > 0 ? operation.TimeoutMinutes : 30;
        var result = await RunProcessAsync(operation.FileName!, operation.Args ?? [], timeoutMinutes, cancellationToken).ConfigureAwait(false);
        var okCodes = operation.OkExitCodes is { Count: > 0 } ? operation.OkExitCodes : [0];
        if (result.TimedOut)
        {
            return (false, $"{operation.FileName} 执行超时（{timeoutMinutes} 分钟）。");
        }

        if (okCodes.Contains(result.ExitCode))
        {
            return (true, $"{operation.FileName} 执行完成（退出码 {result.ExitCode}）。");
        }

        return (false, $"{operation.FileName} 执行失败（退出码 {result.ExitCode}）：{Snippet(result.StandardError, result.StandardOutput)}");
    }

    private async Task<(bool Succeeded, string Message)> DeleteOldRestorePointsAsync(CancellationToken cancellationToken)
    {
        var drive = GetSystemDriveSpec();
        var listResult = await RunProcessAsync("vssadmin", ["list", "shadows", $"/for={drive}"], 2, cancellationToken).ConfigureAwait(false);
        if (!listResult.Succeeded)
        {
            return (false, $"读取系统还原点失败（退出码 {listResult.ExitCode}）：{Snippet(listResult.StandardError, listResult.StandardOutput)}");
        }

        var count = ParseShadowCopyCount(listResult.StandardOutput);
        if (count <= 1)
        {
            return (true, $"当前系统盘还原点 {count} 个，无需清理（保留最新 1 个）。");
        }

        var toDelete = count - 1;
        for (var index = 0; index < toDelete; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var deleteResult = await RunProcessAsync(
                "vssadmin",
                ["delete", "shadows", $"/for={drive}", "/oldest", "/quiet"],
                15,
                cancellationToken).ConfigureAwait(false);
            if (!deleteResult.Succeeded)
            {
                return (false, $"删除旧还原点失败（已删除 {index}/{toDelete}，退出码 {deleteResult.ExitCode}）：{Snippet(deleteResult.StandardError, deleteResult.StandardOutput)}");
            }
        }

        return (true, $"已删除 {toDelete} 个较旧的系统还原点，保留最新 1 个。");
    }

    private Task<ProcessResult> RunProcessAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        int timeoutMinutes,
        CancellationToken cancellationToken)
    {
        var request = new ProcessRequest
        {
            FileName = Path.Combine(_systemDirectory, fileName + ".exe"),
            Arguments = arguments,
            Timeout = TimeSpan.FromMinutes(timeoutMinutes)
        };
        return _processRunner.RunAsync(request, cancellationToken);
    }

    private string GetSystemDriveSpec()
    {
        var root = Path.GetPathRoot(_systemDirectory);
        return string.IsNullOrEmpty(root) ? "C:" : root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private bool EvaluateCondition(CleanupCondition? condition)
    {
        if (condition is null)
        {
            return true;
        }

        return condition.Kind switch
        {
            "os" => CompareOsVersion(condition),
            "file" => !string.IsNullOrWhiteSpace(condition.Path) && File.Exists(CleanupPathGuard.Expand(condition.Path)),
            "and" => condition.Children.All(EvaluateCondition),
            "or" => condition.Children.Any(EvaluateCondition),
            "not" => condition.Children.Count == 0 || !EvaluateCondition(condition.Children[0]),
            _ => false
        };
    }

    private bool CompareOsVersion(CleanupCondition condition)
    {
        if (string.IsNullOrWhiteSpace(condition.Version))
        {
            return false;
        }

        var actual = _osVersion();
        int[] actualParts = [actual.Major, actual.Minor, actual.Build, actual.Revision];
        var parts = condition.Version.Split('.');
        var compare = 0;
        for (var index = 0; index < parts.Length && index < actualParts.Length; index++)
        {
            var expected = int.Parse(parts[index], CultureInfo.InvariantCulture);
            if (actualParts[index] < expected)
            {
                compare = -1;
                break;
            }

            if (actualParts[index] > expected)
            {
                compare = 1;
                break;
            }
        }

        return condition.Op switch
        {
            null or "" or "=" => compare == 0,
            "<" => compare < 0,
            "<=" => compare <= 0,
            ">" => compare > 0,
            ">=" => compare >= 0,
            "<>" => compare != 0,
            _ => false
        };
    }

    private static CleanupFolderRules ToFolderRules(CleanupOperation operation)
        => new(
            operation.Include is { Count: > 0 } ? operation.Include : ["*"],
            operation.Exclude ?? [],
            operation.Recurse,
            operation.MinAgeHours);

    private static CleanupFolderRules ToFileRules(CleanupOperation operation)
        => new([], operation.Exclude ?? [], Recurse: false, operation.MinAgeHours);

    private static CleanupRiskLevel ParseRiskLevel(string riskLevel) => riskLevel switch
    {
        "low" => CleanupRiskLevel.Low,
        "medium" => CleanupRiskLevel.Medium,
        _ => CleanupRiskLevel.High
    };

    private static RegistryHive ParseHive(string hive)
        => string.Equals(hive, "HKCU", StringComparison.Ordinal) ? RegistryHive.CurrentUser : RegistryHive.LocalMachine;

    private static string FormatSkipped(int skipped)
        => skipped > 0 ? $"，跳过 {skipped} 个占用或失败文件" : string.Empty;

    private static string Snippet(string standardError, string standardOutput)
    {
        var text = string.IsNullOrWhiteSpace(standardError) ? standardOutput : standardError;
        if (string.IsNullOrWhiteSpace(text))
        {
            return "无输出。";
        }

        var singleLine = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return singleLine.Length <= 200 ? singleLine : singleLine[..200] + "…";
    }

    private Task LogAsync(LogLevel level, string message, string? stepId, IReadOnlyDictionary<string, object?> properties)
        => _logger.LogAsync(LogEntry.Create(level, message, stepId, properties), CancellationToken.None);

    [GeneratedRegex(@"\bID\s*[:：]\s*\{[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}\s*$")]
    private static partial Regex ShadowCopyIdRegex();
}

/// <summary>清理模块的字节格式化。</summary>
internal static class CleanupFormat
{
    /// <summary>把字节数格式化为 GB/MB/KB/B。</summary>
    /// <param name="bytes">字节数。</param>
    /// <returns>显示文本。</returns>
    public static string Bytes(long bytes)
    {
        const double Gib = 1024d * 1024d * 1024d;
        const double Mib = 1024d * 1024d;
        const double Kib = 1024d;
        return bytes >= Gib
            ? string.Create(CultureInfo.CurrentCulture, $"{bytes / Gib:F2} GB")
            : bytes >= Mib
                ? string.Create(CultureInfo.CurrentCulture, $"{bytes / Mib:F1} MB")
                : bytes >= Kib
                    ? string.Create(CultureInfo.CurrentCulture, $"{bytes / Kib:F0} KB")
                    : string.Create(CultureInfo.CurrentCulture, $"{bytes} B");
    }
}
