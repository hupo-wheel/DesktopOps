using System.Globalization;
using System.Security;
using DesktopOps.Core.Logging;
using DesktopOps.Core.Registry;
using DesktopOps.Infrastructure.Processes;
using Microsoft.Win32;

namespace DesktopOps.Infrastructure.Registry;

/// <summary>离线注册表注入的执行闸门。</summary>
/// <param name="DryRun">是否仅生成脚本。</param>
/// <param name="AllowMutating">是否允许真正写入。</param>
public sealed record OfflineRegistryOptions(bool DryRun = true, bool AllowMutating = false);

/// <summary>单条写入项的执行结果。</summary>
/// <param name="Spec">写入项。</param>
/// <param name="Before">写入前的值文本。</param>
/// <param name="After">写入后的值文本。</param>
/// <param name="ExitCode">reg.exe 退出码。</param>
public sealed record RegistryValueResult(
    RegistryValueSpec Spec,
    string? Before,
    string? After,
    int ExitCode)
{
    /// <summary>是否成功。</summary>
    public bool Succeeded => ExitCode == 0;
}

/// <summary>一次注入执行的结果。</summary>
/// <param name="Executed">是否真正执行。</param>
/// <param name="Succeeded">是否全部成功。</param>
/// <param name="ScriptText">干跑脚本文本。</param>
/// <param name="Values">逐项结果。</param>
/// <param name="BackupDirectory">配置单元备份目录。</param>
/// <param name="Message">结果说明。</param>
public sealed record RegistryInjectionResult(
    bool Executed,
    bool Succeeded,
    string ScriptText,
    IReadOnlyList<RegistryValueResult> Values,
    string? BackupDirectory,
    string Message);

/// <summary>通过 <see cref="IProcessRunner"/> 执行 reg load/add/unload 的离线 hive 注入服务。</summary>
public sealed class OfflineRegistryService
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromMinutes(1);

    private readonly IProcessRunner _runner;
    private readonly IStructuredLogger? _logger;

    /// <summary>创建注入服务。</summary>
    /// <param name="runner">进程执行器。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    public OfflineRegistryService(IProcessRunner runner, IStructuredLogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(runner);
        _runner = runner;
        _logger = logger;
    }

    /// <summary>执行或干跑注入。</summary>
    /// <param name="offlineWindowsDirectory">离线 Windows 目录。</param>
    /// <param name="items">清单项。</param>
    /// <param name="options">执行闸门。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>执行结果。</returns>
    public async Task<RegistryInjectionResult> ApplyAsync(
        string offlineWindowsDirectory,
        IReadOnlyList<RegistryValueSpec> items,
        OfflineRegistryOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(offlineWindowsDirectory);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(options);

        var enabled = items.Where(item => item.Enabled).ToList();
        foreach (var item in enabled)
        {
            if (!item.IsValid(out var error))
            {
                throw new ArgumentException($"Invalid registry item {item.Id}: {error}", nameof(items));
            }
        }

        var windowsDirectory = Path.GetFullPath(offlineWindowsDirectory);
        var script = RegistryCommands.BuildScript(windowsDirectory, enabled);
        if (options.DryRun || !options.AllowMutating)
        {
            var reason = options.DryRun
                ? "Blocked: dry-run"
                : "Blocked: mutating operations not allowed";
            await LogAsync(LogLevel.Information, "registry.injection.blocked", new Dictionary<string, object?>
            {
                ["reason"] = reason,
                ["itemCount"] = enabled.Count
            }).ConfigureAwait(false);
            return new RegistryInjectionResult(false, false, script, [], null, reason);
        }

        var configDirectory = Path.Combine(windowsDirectory, "System32", "config");
        if (!Directory.Exists(configDirectory))
        {
            throw new InvalidOperationException("Offline Windows directory does not contain System32\\config.");
        }

        var hives = enabled
            .Select(item => item.Hive.ToUpperInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        foreach (var hive in hives)
        {
            if (!File.Exists(RegistryCommands.HiveFilePath(windowsDirectory, hive)))
            {
                throw new InvalidOperationException("Hive file not found: " + hive);
            }
        }

        if (enabled.Count == 0)
        {
            return new RegistryInjectionResult(true, true, script, [], null, "No enabled registry items.");
        }

        var backupDirectory = CreateBackupDirectory(windowsDirectory);
        foreach (var hive in hives)
        {
            File.Copy(
                RegistryCommands.HiveFilePath(windowsDirectory, hive),
                Path.Combine(backupDirectory, hive + ".bak"),
                overwrite: true);
        }

        var results = new List<RegistryValueResult>(enabled.Count);
        var allSucceeded = true;
        foreach (var group in enabled.GroupBy(item => item.Hive.ToUpperInvariant(), StringComparer.Ordinal))
        {
            var hive = group.Key;
            var loadedRoot = RegistryCommands.LoadedRoot(hive);
            var hiveFile = RegistryCommands.HiveFilePath(windowsDirectory, hive);
            var load = await RunRegAsync(["load", loadedRoot, hiveFile], cancellationToken).ConfigureAwait(false);
            await LogAsync(
                load.Succeeded ? LogLevel.Information : LogLevel.Error,
                "registry.injection.load",
                new Dictionary<string, object?>
                {
                    ["hive"] = hive,
                    ["exitCode"] = load.ExitCode,
                    ["timedOut"] = load.TimedOut
                },
                load.Succeeded ? null : load.StandardError).ConfigureAwait(false);

            if (!load.Succeeded)
            {
                allSucceeded = false;
                foreach (var item in group)
                {
                    results.Add(new RegistryValueResult(item, null, null, load.ExitCode));
                }

                continue;
            }

            try
            {
                foreach (var item in group)
                {
                    var before = ReadValue(loadedRoot, item);
                    var add = await RunRegAsync(
                        RegistryCommands.BuildAddArguments(loadedRoot, item),
                        cancellationToken).ConfigureAwait(false);
                    var after = add.Succeeded ? ReadValue(loadedRoot, item) : null;
                    if (!add.Succeeded)
                    {
                        allSucceeded = false;
                    }

                    results.Add(new RegistryValueResult(item, before, after, add.ExitCode));
                }
            }
            finally
            {
                var unload = await RunRegAsync(["unload", loadedRoot], cancellationToken).ConfigureAwait(false);
                if (!unload.Succeeded)
                {
                    allSucceeded = false;
                }

                await LogAsync(
                    unload.Succeeded ? LogLevel.Information : LogLevel.Error,
                    "registry.injection.unload",
                    new Dictionary<string, object?>
                    {
                        ["hive"] = hive,
                        ["exitCode"] = unload.ExitCode
                    },
                    unload.Succeeded ? null : unload.StandardError).ConfigureAwait(false);
            }
        }

        return new RegistryInjectionResult(
            true,
            allSucceeded,
            script,
            results,
            backupDirectory,
            allSucceeded
                ? $"Injected {results.Count.ToString(CultureInfo.InvariantCulture)} value(s)."
                : "One or more registry operations failed.");
    }

    private async Task<ProcessResult> RunRegAsync(
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        var request = new ProcessRequest
        {
            FileName = "reg.exe",
            Arguments = arguments,
            Timeout = CommandTimeout
        };
        return await _runner.RunAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private static string? ReadValue(string loadedRoot, RegistryValueSpec spec)
    {
        try
        {
            var subKey = loadedRoot["HKLM\\".Length..]
                + "\\"
                + spec.KeyPath.Trim().TrimStart('\\');
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(subKey, writable: false);
            return key?.GetValue(spec.ValueName)?.ToString();
        }
        catch (Exception exception) when (
            exception is SecurityException
                or UnauthorizedAccessException
                or IOException)
        {
            return null;
        }
    }

    private static string CreateBackupDirectory(string windowsDirectory)
    {
        var trimmed = windowsDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Directory.GetParent(trimmed)?.FullName ?? trimmed;
        var backupDirectory = Path.Combine(
            root,
            "DesktopOpsBackup",
            DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(backupDirectory);
        return backupDirectory;
    }

    private Task LogAsync(
        LogLevel level,
        string message,
        IReadOnlyDictionary<string, object?>? properties = null,
        string? exception = null)
        => _logger?.LogAsync(
            LogEntry.Create(level, message, properties: properties, exception: exception),
            CancellationToken.None) ?? Task.CompletedTask;
}
