using System.ComponentModel;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Software;

/// <summary>单条软件源镜像写入结果。</summary>
public sealed record SourceMirrorPostInstallOutcome(
    string GroupId,
    string Message,
    MirrorSelectionStatus? Status,
    IReadOnlyList<string> Commands)
{
    /// <summary>是否回退官方源（只读兼容属性）。</summary>
    public bool FellBackToOfficial => Status == MirrorSelectionStatus.OfficialFallback;

    /// <summary>是否未实测降级排序（只读兼容属性）。</summary>
    public bool DegradedFallback => Status == MirrorSelectionStatus.ProbelessDegraded;
}

/// <summary>安装后软件源镜像配置器：按实测选优结果幂等写入 scoop config / bucket 源。</summary>
public sealed class SourceMirrorPostInstaller
{
    private readonly IProcessRunner _processRunner;
    private readonly ISourceMirrorSelector _selector;
    private readonly string _scoopRoot;
    private readonly string _scoopExecutable;
    private readonly string? _pythonExecutablePath;
    private readonly IStructuredLogger? _logger;

    /// <summary>创建配置器。</summary>
    public SourceMirrorPostInstaller(
        IProcessRunner processRunner,
        ISourceMirrorSelector selector,
        string? scoopRoot = null,
        IStructuredLogger? logger = null,
        string? pythonExecutable = null)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _selector = selector ?? throw new ArgumentNullException(nameof(selector));
        _scoopRoot = string.IsNullOrWhiteSpace(scoopRoot)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "scoop")
            : scoopRoot!;
        var shim = Path.Combine(_scoopRoot, "shims", "scoop.cmd");
        _scoopExecutable = File.Exists(shim) ? shim : "scoop";
        _pythonExecutablePath = string.IsNullOrWhiteSpace(pythonExecutable) ? null : pythonExecutable;
        _logger = logger;
    }

    /// <summary>逐条选优并写入；失败只降级为告警文案，不抛出。</summary>
    public async Task<IReadOnlyList<SourceMirrorPostInstallOutcome>> ApplyAsync(
        IReadOnlyList<SourceMirrorPostInstallDefinition> entries,
        CancellationToken cancellationToken = default)
    {
        var outcomes = new List<SourceMirrorPostInstallOutcome>();
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var groupId = entry.Group ?? string.Empty;
            MirrorGroupChoice choice;
            try
            {
                choice = await _selector.SelectAsync(groupId, cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidOperationException exception)
            {
                outcomes.Add(new SourceMirrorPostInstallOutcome(groupId, "跳过：" + exception.Message, null, []));
                continue;
            }

            var url = choice.Best.Url!;
            var winnerId = choice.Best.Id ?? groupId;
            var notes = new List<string>();
            var commands = new List<string>();
            if (!string.IsNullOrWhiteSpace(entry.ConfigKey))
            {
                notes.Add(await ApplyConfigAsync(entry.ConfigKey!, url, winnerId, commands, cancellationToken).ConfigureAwait(false));
            }

            if (!string.IsNullOrWhiteSpace(entry.Bucket))
            {
                notes.Add(await ApplyBucketAsync(entry.Bucket!, url, winnerId, commands, cancellationToken).ConfigureAwait(false));
            }

            if (!string.IsNullOrWhiteSpace(entry.PipConfigKey))
            {
                notes.Add(await ApplyPipConfigAsync(entry.PipConfigKey!, url, winnerId, commands, cancellationToken).ConfigureAwait(false));
            }

            var statusLabel = choice.Status switch
            {
                MirrorSelectionStatus.MeasuredBest => "实测胜出",
                MirrorSelectionStatus.ProbelessDegraded => "未实测降级排序",
                _ => "实测失败回退官方源"
            };
            notes.Insert(0, statusLabel + (choice.Status == MirrorSelectionStatus.MeasuredBest
                ? string.Empty
                : "（" + choice.Reason + "）"));

            await LogAsync(LogLevel.Information, "software.install.sourceMirrorConfig", new Dictionary<string, object?>
            {
                ["group"] = groupId,
                ["winner"] = winnerId,
                ["status"] = choice.Status.ToString(),
                ["fellBack"] = choice.FellBackToOfficial,
                ["commands"] = commands
            }).ConfigureAwait(false);
            outcomes.Add(new SourceMirrorPostInstallOutcome(
                groupId,
                string.Join("；", notes.Where(note => note.Length > 0)),
                choice.Status,
                commands));
        }

        return outcomes;
    }

    private async Task<string> ApplyConfigAsync(
        string key,
        string url,
        string winnerId,
        List<string> commands,
        CancellationToken cancellationToken)
    {
        try
        {
            var current = await RunAsync(_scoopExecutable, ["config", key], cancellationToken).ConfigureAwait(false);
            if (current.ExitCode == 0 && string.Equals(current.StandardOutput.Trim(), url, StringComparison.OrdinalIgnoreCase))
            {
                return $"{key} 已是当前最优源（{winnerId}）";
            }

            var set = await RunAsync(_scoopExecutable, ["config", key, url], cancellationToken).ConfigureAwait(false);
            if (set.ExitCode == 0)
            {
                commands.Add($"scoop config {key} {url}");
                return $"已配置 {key} → {winnerId}";
            }

            return $"{key} 写入失败（退出码 {set.ExitCode}），保留现值";
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
        {
            return $"{key} 配置失败：{exception.Message}";
        }
    }

    private async Task<string> ApplyBucketAsync(
        string bucket,
        string url,
        string winnerId,
        List<string> commands,
        CancellationToken cancellationToken)
    {
        try
        {
            var bucketDirectory = Path.Combine(_scoopRoot, "buckets", bucket);
            string? previousUrl = null;
            if (Directory.Exists(bucketDirectory))
            {
                if (!Directory.Exists(Path.Combine(bucketDirectory, ".git")))
                {
                    return $"{bucket} bucket 为 zip 解压安装（无 .git），保留安装时镜像源";
                }

                previousUrl = ReadBucketRemoteUrl(Path.Combine(bucketDirectory, ".git", "config"));
                if (string.IsNullOrWhiteSpace(previousUrl))
                {
                    return $"{bucket} bucket 无法读取当前 remote，保留现值";
                }

                if (string.Equals(previousUrl, url, StringComparison.OrdinalIgnoreCase))
                {
                    return $"{bucket} bucket 已是当前最优源（{winnerId}）";
                }

                var remove = await RunAsync(_scoopExecutable, ["bucket", "rm", bucket], cancellationToken).ConfigureAwait(false);
                if (remove.ExitCode != 0)
                {
                    return $"{bucket} bucket 切换失败（删除旧 bucket 退出码 {remove.ExitCode}），保留现值";
                }

                commands.Add($"scoop bucket rm {bucket}");
            }

            var add = await RunAsync(_scoopExecutable, ["bucket", "add", bucket, url], cancellationToken).ConfigureAwait(false);
            if (add.ExitCode == 0)
            {
                commands.Add($"scoop bucket add {bucket} {url}");
                return $"已将 {bucket} bucket 指向 {winnerId}";
            }

            if (previousUrl is null)
            {
                return $"{bucket} bucket 添加失败（退出码 {add.ExitCode}）";
            }

            if (Directory.Exists(bucketDirectory))
            {
                var cleanup = await RunAsync(_scoopExecutable, ["bucket", "rm", bucket], cancellationToken).ConfigureAwait(false);
                if (cleanup.ExitCode == 0)
                {
                    commands.Add($"scoop bucket rm {bucket}");
                }
            }

            var restore = await RunAsync(_scoopExecutable, ["bucket", "add", bucket, previousUrl], cancellationToken).ConfigureAwait(false);
            if (restore.ExitCode == 0)
            {
                commands.Add($"scoop bucket add {bucket} {previousUrl}");
                return $"{bucket} bucket 切换失败（添加新源退出码 {add.ExitCode}），已恢复原源";
            }

            return $"{bucket} bucket 切换失败（添加新源退出码 {add.ExitCode}，恢复旧源退出码 {restore.ExitCode}），原 bucket 可能缺失；请手动执行 scoop bucket add {bucket} {previousUrl}";
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
        {
            return $"{bucket} bucket 切换失败：{exception.Message}";
        }
    }

    private async Task<string> ApplyPipConfigAsync(
        string configKey,
        string url,
        string winnerId,
        List<string> commands,
        CancellationToken cancellationToken)
    {
        try
        {
            var python = SoftwareExecutableResolver.ResolvePythonExecutable(_pythonExecutablePath);
            var current = await RunAsync(python, ["-m", "pip", "config", "get", configKey], cancellationToken).ConfigureAwait(false);
            if (current.ExitCode == 0)
            {
                var currentValue = ParsePipConfigValue(current.StandardOutput, configKey);
                if (currentValue is not null
                    && string.Equals(NormalizeIndexUrl(currentValue), NormalizeIndexUrl(url), StringComparison.OrdinalIgnoreCase))
                {
                    return $"{configKey} 已是当前最优源（{winnerId}）";
                }
            }
            else if (!IsPipConfigMissingKeyError(current))
            {
                return $"{configKey} 读取失败（退出码 {current.ExitCode}），保留现值";
            }

            var set = await RunAsync(python, ["-m", "pip", "config", "set", configKey, url], cancellationToken).ConfigureAwait(false);
            if (set.ExitCode == 0)
            {
                commands.Add($"python -m pip config set {configKey} {url}");
                return $"已配置 {configKey} → {winnerId}";
            }

            return $"{configKey} 写入失败（退出码 {set.ExitCode}），保留现值";
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
        {
            return $"{configKey} 配置失败：{exception.Message}";
        }
    }

    private static string NormalizeIndexUrl(string? value)
        => (value ?? string.Empty).Trim().Trim('\'', '"').TrimEnd('/');

    private static string? ParsePipConfigValue(string? output, string configKey)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }

        var lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var line in lines)
        {
            var equalsIndex = line.IndexOf('=');
            if (equalsIndex < 0)
            {
                continue;
            }

            var key = line[..equalsIndex].Trim();
            if (key.Length > 0 && !string.Equals(key, configKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = line[(equalsIndex + 1)..].Trim();
            return value.Length == 0 ? null : value;
        }

        var single = lines.Length > 0 ? lines[0].Trim() : null;
        return string.IsNullOrWhiteSpace(single) ? null : single;
    }

    private static bool IsPipConfigMissingKeyError(ProcessResult result)
    {
        var text = (result.StandardOutput + "\n" + result.StandardError).Trim();
        return text.Contains("No such key", StringComparison.OrdinalIgnoreCase)
            || text.Contains("No section", StringComparison.OrdinalIgnoreCase)
            || text.Contains("does not exist", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>直接读取 bucket 的 .git/config 中 origin 远程地址（不依赖 git 可执行文件）。</summary>
    private static string? ReadBucketRemoteUrl(string gitConfigPath)
    {
        if (!File.Exists(gitConfigPath))
        {
            return null;
        }

        var text = File.ReadAllText(gitConfigPath);
        var match = System.Text.RegularExpressions.Regex.Match(
            text,
            @"\[remote ""origin""\][^\[]*?url\s*=\s*(\S+)",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        return match.Success ? match.Groups[1].Value : null;
    }

    private Task<ProcessResult> RunAsync(List<string> arguments, CancellationToken cancellationToken)
        => _processRunner.RunAsync(
            new ProcessRequest
            {
                FileName = _scoopExecutable,
                Arguments = arguments,
                Timeout = TimeSpan.FromMinutes(1)
            },
            cancellationToken);

    private Task<ProcessResult> RunAsync(string fileName, List<string> arguments, CancellationToken cancellationToken)
        => _processRunner.RunAsync(
            new ProcessRequest
            {
                FileName = fileName,
                Arguments = arguments,
                Timeout = TimeSpan.FromMinutes(1)
            },
            cancellationToken);

    private Task LogAsync(LogLevel level, string message, IReadOnlyDictionary<string, object?> properties)
        => _logger?.LogAsync(LogEntry.Create(level, message, null, properties), CancellationToken.None)
            ?? Task.CompletedTask;
}
