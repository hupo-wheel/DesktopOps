using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DesktopOps.Core.Drivers;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Drivers;

/// <summary>驱动备份清单读写（driver-backup.json）。</summary>
public static class DriverBackupManifestStore
{
    /// <summary>清单文件名。</summary>
    public const string FileName = "driver-backup.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    /// <summary>写入备份清单。</summary>
    /// <param name="directory">备份根目录。</param>
    /// <param name="manifest">清单。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public static async Task SaveAsync(
        string directory,
        DriverBackupManifest manifest,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(manifest);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, FileName);
        var json = JsonSerializer.Serialize(manifest, JsonOptions);
        await File.WriteAllTextAsync(path, json, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>读取备份清单。</summary>
    /// <param name="directory">备份根目录。</param>
    /// <returns>清单；不存在或非法时返回 null。</returns>
    public static DriverBackupManifest? Load(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return null;
        }

        var path = Path.Combine(directory, FileName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<DriverBackupManifest>(json, JsonOptions);
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>当前系统第三方驱动备份服务（pnputil 导出 + JSON 清单）。</summary>
public sealed class DriverBackupService
{
    private const string EnumerationScript = """
$items = @(Get-CimInstance Win32_PnPSignedDriver -ErrorAction SilentlyContinue | Where-Object { $_.InfName } | ForEach-Object {
  [pscustomobject]@{
    deviceName = [string]$_.DeviceName
    deviceId = [string]$_.DeviceID
    infName = [string]$_.InfName
    provider = [string]$_.DriverProviderName
    className = [string]$_.DeviceClass
    driverVersion = [string]$_.DriverVersion
    driverDate = [string]$_.DriverDate
    isSigned = [bool]$_.IsSigned
  }
})
$items | ConvertTo-Json -Compress -Depth 4
""";

    private readonly IProcessRunner _runner;
    private readonly DriverExclusionPolicy _policy;

    /// <summary>创建驱动备份服务。</summary>
    /// <param name="runner">进程执行器。</param>
    /// <param name="policy">排除策略。</param>
    public DriverBackupService(IProcessRunner runner, DriverExclusionPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(policy);
        _runner = runner;
        _policy = policy;
    }

    /// <summary>执行备份；dry-run 只枚举与过滤，不导出不写盘。</summary>
    /// <param name="request">备份请求。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>备份结果。</returns>
    public async Task<DriverBackupResult> BackupAsync(
        DriverBackupRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.DestinationDirectory))
        {
            throw new ArgumentException("驱动备份目标目录不能为空。", nameof(request));
        }

        var destination = Path.GetFullPath(request.DestinationDirectory);
        var tempRoot = destination.TrimEnd(Path.DirectorySeparatorChar) + ".new";
        var devices = await EnumerateAsync(cancellationToken).ConfigureAwait(false);
        var packages = new List<DriverPackageRecord>();
        var excluded = new List<DriverExcludedRecord>();
        var errors = new List<string>();

        if (!request.DryRun)
        {
            TryDeleteDirectory(tempRoot);
            Directory.CreateDirectory(tempRoot);
        }

        foreach (var group in devices
            .Where(item => item.Device.IsThirdPartyPublishedInf)
            .Where(item => request.IncludeUnsigned || item.Device.IsSigned)
            .GroupBy(item => item.Device.InfName, StringComparer.OrdinalIgnoreCase))
        {
            var first = group.First().Device;
            var exclusion = group
                .Select(item => _policy.GetExclusionReason(item.Device))
                .FirstOrDefault(reason => reason is not null);
            if (exclusion is not null)
            {
                excluded.Add(new DriverExcludedRecord(first.InfName, first.Provider, first.DeviceName, exclusion));
                continue;
            }

            var folderName = SanitizeDirectoryName(first.InfName);
            var exportDirectory = Path.Combine(destination, folderName);
            var exportTarget = Path.Combine(tempRoot, folderName);
            if (!request.DryRun)
            {
                try
                {
                    // pnputil /export-driver 不会自建目标目录，缺失时以退出码 2 失败（"目标目录缺失或无效"），须先创建。
                    Directory.CreateDirectory(exportTarget);
                    var result = await _runner.RunAsync(
                        new ProcessRequest
                        {
                            FileName = "pnputil.exe",
                            Arguments = ["/export-driver", first.InfName, exportTarget],
                            Timeout = TimeSpan.FromMinutes(2)
                        },
                        cancellationToken).ConfigureAwait(false);
                    if (!result.Succeeded)
                    {
                        TryDeleteDirectory(exportTarget);
                        errors.Add($"导出 {first.InfName} 失败（退出码 {result.ExitCode}）：{Tail(result.StandardError, result.StandardOutput)}");
                        continue;
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    TryDeleteDirectory(exportTarget);
                    errors.Add($"导出 {first.InfName} 失败：{exception.Message}");
                    continue;
                }
            }

            packages.Add(new DriverPackageRecord(
                PublishedName: first.InfName,
                InfName: first.InfName,
                Provider: first.Provider,
                ClassName: first.ClassName,
                DriverVersion: first.DriverVersion,
                DriverDate: first.DriverDate,
                HardwareIds: group
                    .Select(item => item.Device.DeviceId)
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                DeviceNames: group
                    .Select(item => item.Device.DeviceName)
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                ExportDirectory: exportDirectory,
                Source: DriverPackageSource.Backup));
        }

        if (!request.DryRun)
        {
            var manifest = new DriverBackupManifest(
                1,
                "drivers.backup",
                DateTimeOffset.UtcNow,
                packages,
                excluded,
                errors.Count > 0,
                errors.ToList());
            await DriverBackupManifestStore.SaveAsync(tempRoot, manifest, cancellationToken).ConfigureAwait(false);
            try
            {
                PublishDirectory(tempRoot, destination);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                TryDeleteDirectory(tempRoot);
                errors.Add("驱动备份目录原子替换失败：" + exception.Message);
            }
        }

        return new DriverBackupResult(destination, packages, excluded, errors, request.DryRun);
    }

    private static void PublishDirectory(string source, string destination)
    {
        string? oldDirectory = null;
        if (Directory.Exists(destination))
        {
            oldDirectory = destination.TrimEnd(Path.DirectorySeparatorChar) + ".old-" + Guid.NewGuid().ToString("N")[..8];
            Directory.Move(destination, oldDirectory);
        }

        try
        {
            Directory.Move(source, destination);
        }
        catch
        {
            if (oldDirectory is not null && !Directory.Exists(destination) && Directory.Exists(oldDirectory))
            {
                Directory.Move(oldDirectory, destination);
            }

            throw;
        }

        if (oldDirectory is not null)
        {
            TryDeleteDirectory(oldDirectory);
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
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>只读枚举当前系统驱动与设备。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>设备驱动列表。</returns>
    public async Task<IReadOnlyList<DriverDeviceEntry>> EnumerateAsync(
        CancellationToken cancellationToken = default)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(EnumerationScript));
        var result = await _runner.RunAsync(
            new ProcessRequest
            {
                FileName = "powershell.exe",
                Arguments =
                [
                    "-NoProfile",
                    "-NonInteractive",
                    "-ExecutionPolicy",
                    "Bypass",
                    "-EncodedCommand",
                    encoded
                ],
                Timeout = TimeSpan.FromMinutes(2)
            },
            cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                $"枚举当前系统驱动失败（退出码 {result.ExitCode}）：{Tail(result.StandardError)}");
        }

        return ParseDevices(result.StandardOutput);
    }

    /// <summary>解析枚举 JSON。</summary>
    /// <param name="json">PowerShell 输出。</param>
    /// <returns>设备条目。</returns>
    public static IReadOnlyList<DriverDeviceEntry> ParseDevices(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        var start = json.IndexOfAny(['{', '[']);
        if (start < 0)
        {
            return [];
        }

        var jsonText = json[start..].Trim();
        var closing = jsonText.StartsWith('[') ? jsonText.LastIndexOf(']') : jsonText.LastIndexOf('}');
        if (closing <= 0)
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(jsonText[..(closing + 1)]);
            var root = document.RootElement;
            var entries = new List<DriverDeviceEntry>();
            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in root.EnumerateArray())
                {
                    AddEntry(entries, item);
                }
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                AddEntry(entries, root);
            }

            return entries;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static void AddEntry(List<DriverDeviceEntry> entries, JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var infName = GetString(item, "infName");
        if (string.IsNullOrWhiteSpace(infName))
        {
            return;
        }

        entries.Add(new DriverDeviceEntry(
            new DriverDeviceInfo(
                GetString(item, "deviceName"),
                GetString(item, "deviceId"),
                infName,
                GetString(item, "provider"),
                GetString(item, "className"),
                GetString(item, "driverVersion"),
                NormalizeDate(item),
                GetBool(item, "isSigned"))));
    }

    private static string NormalizeDate(JsonElement item)
    {
        if (!item.TryGetProperty("driverDate", out var value))
        {
            return string.Empty;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? string.Empty,
            _ => value.ToString()
        };
    }

    private static string GetString(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static bool GetBool(JsonElement root, string name)
        => root.TryGetProperty(name, out var value)
            && (value.ValueKind == JsonValueKind.True
                || (value.ValueKind == JsonValueKind.String
                    && bool.TryParse(value.GetString(), out var parsed) && parsed));

    private static string SanitizeDirectoryName(string infName)
    {
        var stem = Path.GetFileNameWithoutExtension(infName);
        var builder = new StringBuilder(stem.Length);
        foreach (var character in stem)
        {
            builder.Append(char.IsLetterOrDigit(character) || character is '-' or '_' ? character : '_');
        }

        return builder.Length == 0
            ? "driver-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(infName)))[..8]
            : builder.ToString().ToLower(CultureInfo.InvariantCulture);
    }

    private static string Tail(params string[] parts)
    {
        var combined = string.Join(" ", parts
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .Select(part => part.Trim()));
        return combined.Length <= 240 ? combined : combined[^240..];
    }
}

/// <summary>枚举到的单条设备驱动记录。</summary>
/// <param name="Device">设备驱动信息。</param>
public sealed record DriverDeviceEntry(DriverDeviceInfo Device);
