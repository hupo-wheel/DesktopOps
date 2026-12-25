using System.Diagnostics;
using DesktopOps.Core.Logging;
using DesktopOps.Core.Tools;

namespace DesktopOps.Infrastructure.Tools;

/// <summary>基于系统默认程序打开 HTTPS 网址（经 ShellExecute 分发，不经过 shell 拼接）。</summary>
public sealed class ShellUrlLauncher : IUrlLauncher
{
    private readonly IStructuredLogger? _logger;

    /// <summary>创建启动器。</summary>
    public ShellUrlLauncher(IStructuredLogger? logger = null) => _logger = logger;

    /// <inheritdoc />
    public async Task<bool> OpenAsync(Uri uri, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uri);
        cancellationToken.ThrowIfCancellationRequested();
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        try
        {
            var startInfo = new ProcessStartInfo(uri.AbsoluteUri)
            {
                UseShellExecute = true
            };
            using var process = Process.Start(startInfo);
            await LogAsync("tools.url.opened", new Dictionary<string, object?>
            {
                ["host"] = uri.Host,
                ["succeeded"] = process is not null
            }).ConfigureAwait(false);
            return process is not null;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            await LogAsync("tools.url.failed", new Dictionary<string, object?>
            {
                ["host"] = uri.Host,
                ["error"] = exception.Message
            }).ConfigureAwait(false);
            return false;
        }
    }

    private Task LogAsync(string message, Dictionary<string, object?> properties)
        => _logger?.LogAsync(LogEntry.Create(LogLevel.Information, message, null, properties), CancellationToken.None)
            ?? Task.CompletedTask;
}
