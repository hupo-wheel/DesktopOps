using System.ComponentModel;
using System.Text;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Software;

/// <summary>PowerShell 补全配置结果。</summary>
public sealed record PwshCompletionOutcome(
    string Message,
    IReadOnlyList<string> WrittenFiles,
    bool RequiresExecutionPolicyHint);

/// <summary>
/// PowerShell 7（pwsh）zsh 风格补全配置器：向受管 profile 区块写入 PSReadLine 交互增强，
/// 并为已安装 CLI 生成 PowerShell 补全脚本（uv / pip / ww）。
/// </summary>
public sealed class ShellCompletionPostInstaller
{
    public const string ManagedBlockStart = "# >>> DesktopOps shell completion >>>";
    public const string ManagedBlockEnd = "# <<< DesktopOps shell completion <<<";

    private readonly IProcessRunner _processRunner;
    private readonly string _profileDirectory;
    private readonly string? _pythonExecutablePath;
    private readonly IStructuredLogger? _logger;

    /// <summary>创建补全配置器。</summary>
    public ShellCompletionPostInstaller(
        IProcessRunner processRunner,
        string? profileDirectory = null,
        string? pythonExecutablePath = null,
        IStructuredLogger? logger = null)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _profileDirectory = string.IsNullOrWhiteSpace(profileDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents", "PowerShell")
            : Path.GetFullPath(profileDirectory);
        _pythonExecutablePath = string.IsNullOrWhiteSpace(pythonExecutablePath) ? null : pythonExecutablePath;
        _logger = logger;
    }

    /// <summary>应用补全配置；失败项仅降级为文案，不抛出。</summary>
    public async Task<PwshCompletionOutcome> ApplyAsync(
        PwshCompletionDefinition definition,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var profilePath = Path.Combine(_profileDirectory, "Profile.ps1");
        var completionsDirectory = Path.Combine(_profileDirectory, "completions");
        var writtenFiles = new List<string>();
        var notes = new List<string>();
        var failures = new List<string>();

        foreach (var tool in definition.Tools
                     .Where(tool => !string.IsNullOrWhiteSpace(tool))
                     .Select(tool => tool.Trim().ToLowerInvariant())
                     .Distinct(StringComparer.Ordinal))
        {
            var generated = await GenerateToolCompletionAsync(tool, completionsDirectory, cancellationToken).ConfigureAwait(false);
            if (generated.FilePath is not null)
            {
                writtenFiles.Add(generated.FilePath);
                notes.Add(tool);
            }
            else
            {
                failures.Add($"{tool}（{generated.Error}）");
            }
        }

        try
        {
            var block = BuildManagedBlock(definition.ZshStyle == true);
            WriteManagedBlock(profilePath, block);
            writtenFiles.Add(profilePath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
            failures.Add($"profile 写入失败（{exception.Message}）");
        }

        var requiresPolicyHint = definition.ZshStyle == true && await IsExecutionPolicyRestrictedAsync(cancellationToken).ConfigureAwait(false);
        var messageParts = new List<string>();
        if (notes.Count > 0)
        {
            messageParts.Add("已生成补全脚本：" + string.Join("、", notes));
        }

        if (definition.ZshStyle == true && !failures.Any(item => item.StartsWith("profile", StringComparison.Ordinal)))
        {
            messageParts.Add("已写入 pwsh 的 PSReadLine zsh 风格配置");
        }

        if (failures.Count > 0)
        {
            messageParts.Add("未完成：" + string.Join("；", failures));
            await LogAsync(LogLevel.Warning, "software.install.pwshCompletionFailed", new Dictionary<string, object?>
            {
                ["failures"] = failures.ToArray(),
                ["profileDirectory"] = _profileDirectory
            }).ConfigureAwait(false);
        }

        if (requiresPolicyHint)
        {
            messageParts.Add("当前 PowerShell 执行策略为 Restricted，profile 不会自动运行，请执行 Set-ExecutionPolicy -Scope CurrentUser RemoteSigned 后重开终端");
        }

        var message = messageParts.Count == 0 ? "未配置任何 PowerShell 补全项" : string.Join("；", messageParts);
        await LogAsync(LogLevel.Information, "software.install.pwshCompletionConfig", new Dictionary<string, object?>
        {
            ["zshStyle"] = definition.ZshStyle == true,
            ["tools"] = definition.Tools.ToArray(),
            ["writtenFiles"] = writtenFiles.ToArray(),
            ["requiresExecutionPolicyHint"] = requiresPolicyHint
        }).ConfigureAwait(false);
        return new PwshCompletionOutcome(message, writtenFiles, requiresPolicyHint);
    }

    private async Task<(string? FilePath, string? Error)> GenerateToolCompletionAsync(
        string tool,
        string completionsDirectory,
        CancellationToken cancellationToken)
    {
        string executable;
        switch (tool)
        {
            case "uv":
                executable = SoftwareExecutableResolver.ResolveUvExecutable(_pythonExecutablePath);
                return await TryGenerateCompletionAsync(tool, executable, ["generate-shell-completion", "powershell"], null, completionsDirectory, cancellationToken).ConfigureAwait(false);
            case "pip":
                executable = SoftwareExecutableResolver.ResolvePythonExecutable(_pythonExecutablePath);
                return await TryGenerateCompletionAsync(tool, executable, ["-m", "pip", "completion", "--powershell"], null, completionsDirectory, cancellationToken).ConfigureAwait(false);
            case "ww":
                var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                var localWw = string.IsNullOrWhiteSpace(userProfile)
                    ? string.Empty
                    : Path.Combine(userProfile, ".local", "bin", "ww.exe");
                executable = File.Exists(localWw) ? localWw : SoftwareExecutableResolver.ResolveExecutablePath("ww", _pythonExecutablePath);
                var direct = await TryGenerateCompletionAsync(tool, executable, ["--show-completion", "powershell"], null, completionsDirectory, cancellationToken).ConfigureAwait(false);
                if (direct.FilePath is not null)
                {
                    return direct;
                }

                // Typer 新版在非交互父进程（无 shell 可识别）下 --show-completion 会报 "Shell not supported"，
                // 回退到 Click/Typer 兼容补全指令（环境变量注入，不修改父进程环境）。
                var viaEnv = await TryGenerateCompletionAsync(
                    tool,
                    executable,
                    [],
                    new Dictionary<string, string> { ["_WW_COMPLETE"] = "source_powershell" },
                    completionsDirectory,
                    cancellationToken).ConfigureAwait(false);
                return viaEnv.FilePath is not null ? viaEnv : direct;
            default:
                return (null, "不支持的工具");
        }
    }

    private async Task<(string? FilePath, string? Error)> TryGenerateCompletionAsync(
        string tool,
        string executable,
        List<string> arguments,
        IReadOnlyDictionary<string, string>? environment,
        string completionsDirectory,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = executable,
                    Arguments = arguments,
                    Environment = environment,
                    Timeout = TimeSpan.FromMinutes(1)
                },
                cancellationToken).ConfigureAwait(false);
            if (result.ExitCode != 0)
            {
                return (null, $"退出码 {result.ExitCode}");
            }

            var script = result.StandardOutput;
            if (string.IsNullOrWhiteSpace(script))
            {
                return (null, "输出为空");
            }

            Directory.CreateDirectory(completionsDirectory);
            var filePath = Path.Combine(completionsDirectory, tool + ".ps1");
            var normalized = script.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal);
            File.WriteAllText(filePath, normalized, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return (filePath, null);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return (null, exception.Message);
        }
    }

    private async Task<bool> IsExecutionPolicyRestrictedAsync(CancellationToken cancellationToken)
    {
        try
        {
            var result = await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = "pwsh",
                    Arguments = ["-NoProfile", "-NonInteractive", "-Command", "Get-ExecutionPolicy"],
                    Timeout = TimeSpan.FromSeconds(30)
                },
                cancellationToken).ConfigureAwait(false);
            return result.ExitCode == 0 && string.Equals(result.StandardOutput.Trim(), "Restricted", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    private static string BuildManagedBlock(bool zshStyle)
    {
        var builder = new StringBuilder();
        builder.AppendLine(ManagedBlockStart);
        if (zshStyle)
        {
            builder.AppendLine("if (Get-Module -ListAvailable PSReadLine) {");
            builder.AppendLine("    try {");
            builder.AppendLine("        Import-Module PSReadLine -ErrorAction Stop");
            builder.AppendLine("        Set-PSReadLineKeyHandler -Key Tab -Function MenuComplete");
            builder.AppendLine("        Set-PSReadLineKeyHandler -Key UpArrow -Function HistorySearchBackward");
            builder.AppendLine("        Set-PSReadLineKeyHandler -Key DownArrow -Function HistorySearchForward");
            builder.AppendLine("        if ((Get-Module PSReadLine).Version -ge [version]'2.2.0') {");
            builder.AppendLine("            Set-PSReadLineOption -PredictionSource History -PredictionViewStyle ListView");
            builder.AppendLine("        }");
            builder.AppendLine("    } catch { }");
            builder.AppendLine("}");
        }

        builder.AppendLine("$dopsCompletionDir = Join-Path $PSScriptRoot 'completions'");
        builder.AppendLine("if (Test-Path -LiteralPath $dopsCompletionDir) {");
        builder.AppendLine("    Get-ChildItem -LiteralPath $dopsCompletionDir -Filter '*.ps1' -ErrorAction SilentlyContinue | ForEach-Object { . $_.FullName }");
        builder.AppendLine("}");
        builder.AppendLine(ManagedBlockEnd);
        return builder.ToString();
    }

    private static void WriteManagedBlock(string profilePath, string block)
    {
        var directory = Path.GetDirectoryName(profilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var existing = File.Exists(profilePath) ? File.ReadAllText(profilePath) : string.Empty;
        var normalizedBlock = block.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal);
        var startCount = CountOccurrences(existing, ManagedBlockStart);
        var endCount = CountOccurrences(existing, ManagedBlockEnd);
        string merged;
        if (startCount == 0 && endCount == 0)
        {
            var separator = existing.Length == 0
                ? string.Empty
                : existing.EndsWith("\r\n", StringComparison.Ordinal) || existing.EndsWith('\n')
                    ? Environment.NewLine
                    : Environment.NewLine + Environment.NewLine;
            merged = existing + separator + normalizedBlock;
        }
        else if (startCount == 1 && endCount == 1)
        {
            var startIndex = existing.IndexOf(ManagedBlockStart, StringComparison.Ordinal);
            var endIndex = existing.IndexOf(ManagedBlockEnd, startIndex, StringComparison.Ordinal);
            if (endIndex < startIndex)
            {
                throw new InvalidOperationException("Profile.ps1 受管区块结束标记位于开始标记之前，请手动修复后再试。");
            }

            var afterEnd = endIndex + ManagedBlockEnd.Length;
            if (afterEnd < existing.Length && existing[afterEnd] == '\r')
            {
                afterEnd++;
            }

            if (afterEnd < existing.Length && existing[afterEnd] == '\n')
            {
                afterEnd++;
            }

            merged = existing[..startIndex] + normalizedBlock + existing[afterEnd..];
        }
        else
        {
            throw new InvalidOperationException(
                $"Profile.ps1 受管区块标记异常（开始 {startCount} 个、结束 {endCount} 个），请手动修复后再试。");
        }

        WriteAllTextAtomic(profilePath, merged);
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    private static void WriteAllTextAtomic(string path, string content)
    {
        var tempPath = path + ".tmp-" + Guid.NewGuid().ToString("N");
        var backupPath = path + ".desktopops.bak";
        try
        {
            File.WriteAllText(tempPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            if (File.Exists(path))
            {
                File.Replace(tempPath, path, backupPath, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tempPath, path);
            }
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    private Task LogAsync(LogLevel level, string message, IReadOnlyDictionary<string, object?> properties)
        => _logger?.LogAsync(LogEntry.Create(level, message, null, properties), CancellationToken.None)
            ?? Task.CompletedTask;
}
