using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DesktopOps.Core.Drivers;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Drivers;

/// <summary>驱动下载校验结果。</summary>
public sealed record DriverDownloadResult(
    bool Succeeded,
    string? CleanDirectory,
    string? Sha256,
    long SizeBytes,
    DateTimeOffset DownloadedAtUtc,
    string? ErrorCode,
    string? Message);

/// <summary>驱动下载器抽象（便于故障注入测试）。</summary>
public interface IDriverDownloader
{
    Task<DriverDownloadResult> DownloadAsync(
        DriverFeedEntry entry,
        string packageDirectory,
        DriverFeedOptions options,
        string hardwareId,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// 驱动下载器：HTTPS 强制 → 域名白名单 → 大小上限 → 重试退避 → SHA256 强制比对 → tar 解包 → 仅保留 .inf 及同目录依赖的干净目录。
/// 任何失败均清理半成品并返回失败原因（由上层回退 UseBackup），绝不动备份导出目录。
/// </summary>
public sealed class DriverDownloader : IDriverDownloader
{
    private static readonly TimeSpan ExtractTimeout = TimeSpan.FromMinutes(10);
    private readonly HttpClient _httpClient;
    private readonly IProcessRunner _runner;

    public DriverDownloader(HttpClient httpClient, IProcessRunner runner)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
    }

    public async Task<DriverDownloadResult> DownloadAsync(
        DriverFeedEntry entry,
        string packageDirectory,
        DriverFeedOptions options,
        string hardwareId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
        ArgumentNullException.ThrowIfNull(options);

        Directory.CreateDirectory(packageDirectory);
        var cabPath = Path.Combine(packageDirectory, "package.cab");
        var extractDirectory = Path.Combine(packageDirectory, "extract");
        var cleanDirectory = Path.Combine(packageDirectory, "package");
        var now = DateTimeOffset.UtcNow;

        async Task<DriverDownloadResult> Fail(string code, string message)
        {
            await WriteMetadataAsync(packageDirectory, new DownloadMetadata(
                entry.Source.ToString(),
                entry.ProviderId,
                hardwareId,
                entry.Version,
                optionsKeySha(entry),
                entry.DownloadUrl is null ? null : Sha256Text(entry.DownloadUrl),
                now,
                entry.ExpectedSha256,
                0,
                false,
                code,
                message), cancellationToken).ConfigureAwait(false);
            return new DriverDownloadResult(false, null, null, 0, now, code, message);
        }

        if (string.IsNullOrWhiteSpace(entry.DownloadUrl))
        {
            return await Fail("NoDownloadUrl", "候选没有已解析的下载直链。").ConfigureAwait(false);
        }

        if (!Uri.TryCreate(entry.DownloadUrl, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
        {
            return await Fail("HttpsRequired", "仅允许 HTTPS 下载地址。").ConfigureAwait(false);
        }

        if (!options.AllowedHosts.Any(host => DriverFeedConfigurationLoader.IsHostMatch(uri.Host, host)))
        {
            return await Fail("HostNotAllowed", "下载域名不在白名单内：" + uri.Host).ConfigureAwait(false);
        }

        if (!DriverFeedConfigurationLoader.IsSha256Hex(entry.ExpectedSha256))
        {
            return await Fail("MissingExpectedSha256", "缺少清单/来源给出的期望 SHA-256，按强制校验门禁拒绝下载。").ConfigureAwait(false);
        }

        string? lastErrorCode = "DownloadFailed";
        string? lastMessage = null;
        for (var attempt = 0; attempt <= options.MaxRetries; attempt++)
        {
            if (attempt > 0 && options.RetryBackoff > TimeSpan.Zero)
            {
                var backoff = TimeSpan.FromTicks(options.RetryBackoff.Ticks * (1L << Math.Min(attempt - 1, 5)));
                await Task.Delay(backoff, cancellationToken).ConfigureAwait(false);
            }

            TryDeleteFile(cabPath + ".partial");
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(options.DownloadTimeout > TimeSpan.Zero ? options.DownloadTimeout : TimeSpan.FromMinutes(10));
                using var response = await _httpClient
                    .SendAsync(new HttpRequestMessage(HttpMethod.Get, entry.DownloadUrl), HttpCompletionOption.ResponseHeadersRead, cts.Token)
                    .ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    var status = (int)response.StatusCode;
                    lastErrorCode = "Http" + status.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    lastMessage = $"下载返回 HTTP {status}。";
                    if (status is >= 400 and < 500 and not 408 and not 429)
                    {
                        break; // 404 等确定性客户端错误不重试
                    }

                    continue;
                }

                long total = 0;
                string fileHash;
                await using (var input = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false))
                await using (var output = File.Create(cabPath + ".partial"))
                {
                    var buffer = new byte[128 * 1024];
                    while (true)
                    {
                        var read = await input.ReadAsync(buffer, cts.Token).ConfigureAwait(false);
                        if (read <= 0)
                        {
                            break;
                        }

                        total += read;
                        if (total > options.MaxDownloadBytes)
                        {
                            throw new DownloadSizeExceededException();
                        }

                        await output.WriteAsync(buffer.AsMemory(0, read), cts.Token).ConfigureAwait(false);
                    }

                    await output.FlushAsync(cts.Token).ConfigureAwait(false);
                }

                fileHash = await ComputeFileSha256Async(cabPath + ".partial", cancellationToken).ConfigureAwait(false);
                if (!string.Equals(fileHash, entry.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteFile(cabPath + ".partial");
                    lastErrorCode = "Sha256Mismatch";
                    lastMessage = "SHA256 不匹配（期望 " + entry.ExpectedSha256 + "，实际 " + fileHash + "）。";
                    continue;
                }

                File.Move(cabPath + ".partial", cabPath, overwrite: true);
                TryDeleteDirectory(extractDirectory);
                Directory.CreateDirectory(extractDirectory);
                var extract = await _runner.RunAsync(
                    new ProcessRequest
                    {
                        FileName = "tar.exe",
                        Arguments = ["-xf", cabPath, "-C", extractDirectory],
                        Timeout = ExtractTimeout
                    },
                    cancellationToken).ConfigureAwait(false);
                if (!extract.Succeeded)
                {
                    lastErrorCode = "ExtractFailed";
                    lastMessage = "解包驱动包失败（tar 退出码 " + extract.ExitCode + "）：" + extract.StandardError;
                    continue;
                }

                TryDeleteDirectory(cleanDirectory);
                var infFiles = Directory.GetFiles(extractDirectory, "*.inf", SearchOption.AllDirectories);
                if (infFiles.Length == 0)
                {
                    lastErrorCode = "NoInfAfterExtract";
                    lastMessage = "解包目录中未找到 .inf 文件。";
                    continue;
                }

                Directory.CreateDirectory(cleanDirectory);
                foreach (var group in infFiles.GroupBy(inf => Path.GetDirectoryName(inf)!))
                {
                    foreach (var file in Directory.GetFiles(group.Key))
                    {
                        var name = Path.GetFileName(file);
                        if (name.EndsWith(".pnf", StringComparison.OrdinalIgnoreCase) || name.StartsWith("._", StringComparison.Ordinal))
                        {
                            continue;
                        }

                        // 多子目录来源时按子目录隔离保留依赖结构，单目录平铺
                        var target = Directory.GetDirectories(extractDirectory, "*", SearchOption.TopDirectoryOnly).Length > 0
                            && !string.Equals(group.Key, extractDirectory, StringComparison.OrdinalIgnoreCase)
                            ? Path.Combine(cleanDirectory, Path.GetFileName(group.Key.TrimEnd(Path.DirectorySeparatorChar)), name)
                            : Path.Combine(cleanDirectory, name);
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        File.Copy(file, target, overwrite: true);
                    }
                }

                TryDeleteDirectory(extractDirectory);
                var finalSize = new FileInfo(cabPath).Length;
                var completedAt = DateTimeOffset.UtcNow;
                await WriteMetadataAsync(packageDirectory, new DownloadMetadata(
                    entry.Source.ToString(),
                    entry.ProviderId,
                    hardwareId,
                    entry.Version,
                    fileHash,
                    Sha256Text(entry.DownloadUrl),
                    completedAt,
                    entry.ExpectedSha256,
                    finalSize,
                    true,
                    null,
                    null), cancellationToken).ConfigureAwait(false);

                return new DriverDownloadResult(true, cleanDirectory, fileHash, finalSize, completedAt, null, null);
            }
            catch (DownloadSizeExceededException)
            {
                TryDeleteFile(cabPath + ".partial");
                return await Fail("SizeLimitExceeded", "下载内容超过大小上限。").ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                TryDeleteFile(cabPath + ".partial");
                throw;
            }
            catch (OperationCanceledException)
            {
                lastErrorCode = "DownloadTimeout";
                lastMessage = "下载超时。";
            }
            catch (HttpRequestException exception)
            {
                lastErrorCode = "NetworkError";
                lastMessage = "网络下载失败：" + exception.Message;
            }
            catch (IOException exception)
            {
                lastErrorCode = "IoError";
                lastMessage = exception.Message;
            }
        }

        return await Fail(lastErrorCode!, lastMessage ?? "下载失败。").ConfigureAwait(false);
    }

    internal static string Sha256Text(string text)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static string? optionsKeySha(DriverFeedEntry entry)
        => string.IsNullOrWhiteSpace(entry.DownloadUrl) ? null : Sha256Text(entry.DownloadUrl);

    private static async Task<string> ComputeFileSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    private static async Task WriteMetadataAsync(string directory, DownloadMetadata metadata, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(metadata, MetadataJsonOptions);
        var path = Path.Combine(directory, "_download.json");
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, json, Encoding.UTF8, ct).ConfigureAwait(false);
        File.Move(temp, path, overwrite: true);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static readonly JsonSerializerOptions MetadataJsonOptions = new() { WriteIndented = true };

    private sealed record DownloadMetadata(
        string Source,
        string ProviderId,
        string HardwareId,
        string Version,
        string? Sha256,
        string? DownloadUrlSha256,
        DateTimeOffset DownloadedAtUtc,
        string? ExpectedSha256,
        long SizeBytes,
        bool Succeeded,
        string? ErrorCode,
        string? FailureReason);

    private sealed class DownloadSizeExceededException : Exception;
}
