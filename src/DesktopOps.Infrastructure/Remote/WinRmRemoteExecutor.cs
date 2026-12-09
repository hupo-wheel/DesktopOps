using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DesktopOps.Core.Logging;
using DesktopOps.Core.Remote;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Security;

namespace DesktopOps.Infrastructure.Remote;

/// <summary>远程执行选项。</summary>
public sealed record RemoteExecutorOptions
{
    /// <summary>本地 PowerShell 可执行文件（默认 Windows PowerShell 5.1）。</summary>
    public string PowerShellPath { get; init; } = "powershell.exe";

    /// <summary>默认超时。</summary>
    public TimeSpan DefaultTimeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>默认重试次数（认证失败与超时不重试）。</summary>
    public int MaxRetries { get; init; } = 1;
}

/// <summary>基于 PowerShell 远程处理（New-PSSession / Invoke-Command）的 WinRM 执行器。</summary>
public sealed class WinRmRemoteExecutor : IRemoteExecutor
{
    private const int ExcerptLength = 2000;

    private static readonly string[] AuthenticationErrorFragments =
    [
        "登录失败",
        "身份验证失败",
        "Access is denied",
        "Access denied",
        "The user name or password is incorrect",
        "凭据无效",
        "拒绝访问"
    ];

    private readonly IProcessRunner _runner;
    private readonly ICredentialStore _credentials;
    private readonly string _credentialName;
    private readonly IStructuredLogger? _logger;
    private readonly RemoteExecutorOptions _options;

    /// <summary>创建执行器。</summary>
    /// <param name="runner">进程执行器。</param>
    /// <param name="target">远程目标（必须显式且非本机）。</param>
    /// <param name="credentials">凭据存储。</param>
    /// <param name="credentialName">凭据条目名。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    /// <param name="options">执行选项（可选）。</param>
    public WinRmRemoteExecutor(
        IProcessRunner runner,
        RemoteTarget target,
        ICredentialStore credentials,
        string credentialName,
        IStructuredLogger? logger = null,
        RemoteExecutorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentException.ThrowIfNullOrWhiteSpace(credentialName);
        RemoteTargetGuard.EnsureExplicit(target);

        _runner = runner;
        _credentials = credentials;
        _credentialName = credentialName;
        _logger = logger;
        _options = options ?? new RemoteExecutorOptions();
        if (_options.MaxRetries < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "重试次数不能为负数。");
        }

        Target = target;
    }

    /// <inheritdoc />
    public RemoteTarget Target { get; }

    /// <inheritdoc />
    public async Task<RemoteResult> RunAsync(
        RemoteRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Name);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ScriptText);

        if (!_credentials.Exists(_credentialName))
        {
            throw new InvalidOperationException(
                $"未找到远程凭据 '{_credentialName}'。请先在本机运行 scripts\\vm-credential.ps1 -Name {_credentialName} 完成 DPAPI 凭据登记。");
        }

        var credentialPath = _credentials.ResolvePath(_credentialName);
        var payloadPath = Path.Combine(
            Path.GetTempPath(),
            "desktoppops-payload-" + Guid.NewGuid().ToString("N") + ".ps1");
        await File.WriteAllTextAsync(
            payloadPath,
            request.ScriptText,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            CancellationToken.None).ConfigureAwait(false);

        try
        {
            return await RunCoreAsync(request, credentialPath, payloadPath, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            try
            {
                File.Delete(payloadPath);
            }
#pragma warning disable CA1031 // 临时文件清理失败不影响执行结果
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }
    }

    private async Task<RemoteResult> RunCoreAsync(
        RemoteRequest request,
        string credentialPath,
        string payloadPath,
        CancellationToken cancellationToken)
    {
        var wrapper = RemoteScriptBuilder.BuildWrapperFileScript(Target, credentialPath, payloadPath);
        var encodedCommand = Convert.ToBase64String(Encoding.Unicode.GetBytes(wrapper));
        var timeout = request.Timeout ?? _options.DefaultTimeout;
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "超时必须大于 0。");
        }

        var maxRetries = Math.Max(0, request.MaxRetries ?? _options.MaxRetries);
        var scriptHash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(request.ScriptText)))[..16];

        var totalDuration = TimeSpan.Zero;
        var attempts = 0;
        ProcessResult? lastResult = null;

        for (var attempt = 0; attempt <= maxRetries; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            attempts++;

            var run = await _runner.RunAsync(
                new ProcessRequest
                {
                    FileName = _options.PowerShellPath,
                    Arguments =
                    [
                        "-NoProfile",
                        "-NonInteractive",
                        "-ExecutionPolicy",
                        "Bypass",
                        "-EncodedCommand",
                        encodedCommand
                    ],
                    Timeout = timeout
                },
                cancellationToken).ConfigureAwait(false);

            lastResult = run;
            totalDuration += run.Duration;
            await LogCallAsync(request.Name, scriptHash, run, attempts).ConfigureAwait(false);

            if (run.TimedOut)
            {
                return new RemoteResult(
                    false,
                    run.ExitCode,
                    null,
                    Excerpt(run.StandardOutput),
                    Excerpt(run.StandardError),
                    totalDuration,
                    attempts,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"远程执行超时（{timeout.TotalSeconds:0} 秒）后终止。"));
            }

            if (run.Succeeded && RemoteScriptBuilder.TryExtractPayload(run.StandardOutput, out var json))
            {
                return new RemoteResult(
                    true,
                    run.ExitCode,
                    json,
                    Excerpt(run.StandardOutput),
                    Excerpt(run.StandardError),
                    totalDuration,
                    attempts);
            }

            var message = BuildErrorMessage(run);
            if (IsAuthenticationError(message) || attempt >= maxRetries)
            {
                return new RemoteResult(
                    false,
                    run.ExitCode,
                    null,
                    Excerpt(run.StandardOutput),
                    Excerpt(run.StandardError),
                    totalDuration,
                    attempts,
                    message);
            }

            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
        }

        var final = lastResult ?? throw new InvalidOperationException("远程执行未产生任何结果。");
        return new RemoteResult(
            false,
            final.ExitCode,
            null,
            Excerpt(final.StandardOutput),
            Excerpt(final.StandardError),
            totalDuration,
            attempts,
            BuildErrorMessage(final));
    }

    private static string BuildErrorMessage(ProcessResult run)
    {
        var error = RemoteScriptBuilder.TryExtractError(run.StandardError, out var decoded)
            ? decoded!.Trim()
            : run.StandardError.Trim();
        if (error.Length == 0)
        {
            error = string.Create(
                CultureInfo.InvariantCulture,
                $"远程包装进程失败（退出码 {run.ExitCode}），且未取得结构化结果。");
        }

        return error;
    }

    private static bool IsAuthenticationError(string message)
        => AuthenticationErrorFragments.Any(fragment =>
            message.Contains(fragment, StringComparison.OrdinalIgnoreCase));

    private static string Excerpt(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        return text.Length <= ExcerptLength ? text : text[..ExcerptLength];
    }

    private Task LogCallAsync(string scriptName, string scriptHash, ProcessResult run, int attempt)
        => _logger?.LogAsync(
            LogEntry.Create(
                run.Succeeded ? LogLevel.Information : LogLevel.Warning,
                "remote.call",
                null,
                new Dictionary<string, object?>
                {
                    ["target"] = Target.Host,
                    ["port"] = Target.Port,
                    ["script"] = scriptName,
                    ["scriptHash"] = scriptHash,
                    ["exitCode"] = run.ExitCode,
                    ["timedOut"] = run.TimedOut,
                    ["attempt"] = attempt,
                    ["durationMs"] = run.Duration.TotalMilliseconds
                }),
            CancellationToken.None) ?? Task.CompletedTask;
}
