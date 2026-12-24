using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Imaging;

/// <summary>镜像探测到的单个预装 AppX 包。</summary>
/// <param name="Name">包标识名（不含版本/架构/发布者）。</param>
/// <param name="DisplayName">清单中的显示名（可能为空或 ms-resource 占位）。</param>
/// <param name="Version">版本号。</param>
/// <param name="IsDependency">是否为框架/资源包或被其他包引用的依赖。</param>
/// <param name="IsFramework">清单声明为 Framework。</param>
/// <param name="IsResourcePackage">清单声明为 ResourcePackage。</param>
/// <param name="Dependencies">清单声明的依赖包名。</param>
public sealed record AppxProbePackage(
    string Name,
    string? DisplayName,
    string? Version,
    bool IsDependency,
    bool IsFramework,
    bool IsResourcePackage,
    IReadOnlyList<string> Dependencies);

/// <summary>镜像预装 AppX 探测结果。</summary>
/// <param name="Succeeded">是否探测成功。</param>
/// <param name="ErrorMessage">失败原因（成功时为 null）。</param>
/// <param name="Packages">预装包列表（含依赖包，由调用方按 IsDependency 过滤）。</param>
/// <param name="FromCache">是否来自本地缓存。</param>
/// <param name="ProbedAtUtc">探测时间（UTC）。</param>
public sealed record AppxProbeResult(
    bool Succeeded,
    string? ErrorMessage,
    IReadOnlyList<AppxProbePackage> Packages,
    bool FromCache,
    DateTimeOffset ProbedAtUtc)
{
    /// <summary>探测失败结果。</summary>
    /// <param name="errorMessage">失败原因。</param>
    /// <returns>失败结果。</returns>
    public static AppxProbeResult Failed(string errorMessage)
        => new(false, errorMessage, [], false, DateTimeOffset.UtcNow);
}

/// <summary>镜像预装 AppX 探测器：只读挂载镜像，读取预配包与清单依赖，按镜像 SHA256 + 索引缓存。</summary>
public interface IAppxImageProbe
{
    /// <summary>探测指定镜像的预装 AppX。</summary>
    /// <param name="imagePath">WIM/ESD 绝对路径。</param>
    /// <param name="imageIndex">镜像索引（从 1 开始）。</param>
    /// <param name="cacheKey">缓存键（通常为镜像 SHA256；为空时按文件路径哈希）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>探测结果；失败时 Succeeded 为 false 并带原因。</returns>
    Task<AppxProbeResult> ProbeAsync(
        string imagePath,
        int imageIndex,
        string? cacheKey,
        CancellationToken cancellationToken = default);
}

/// <summary>DISM 输出的预配 AppX 条目。</summary>
/// <param name="PackageName">完整包名（Name_Version_Arch_..._PublisherId）。</param>
/// <param name="DisplayName">DISM 回显的显示名。</param>
/// <param name="Version">版本号。</param>
public sealed record ProvisionedAppxEntry(string PackageName, string? DisplayName, string? Version);

/// <summary>解析 `dism /Get-ProvisionedAppxPackages` 输出的预配包列表。</summary>
public static class ProvisionedAppxOutputParser
{
    /// <summary>解析 DISM 输出文本。</summary>
    /// <param name="output">标准输出。</param>
    /// <returns>按出现顺序排列的预配包列表。</returns>
    public static IReadOnlyList<ProvisionedAppxEntry> Parse(string output)
    {
        var result = new List<ProvisionedAppxEntry>();
        if (string.IsNullOrEmpty(output))
        {
            return result;
        }

        string? packageName = null;
        string? displayName = null;
        string? version = null;

        void Flush()
        {
            if (!string.IsNullOrWhiteSpace(packageName))
            {
                result.Add(new ProvisionedAppxEntry(
                    packageName!.Trim(),
                    string.IsNullOrWhiteSpace(displayName) ? null : displayName!.Trim(),
                    string.IsNullOrWhiteSpace(version) ? null : version!.Trim()));
            }

            packageName = null;
            displayName = null;
            version = null;
        }

        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                continue;
            }

            var key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            switch (key)
            {
                case "PackageName":
                    Flush();
                    packageName = value;
                    break;
                case "DisplayName" when displayName is null:
                    displayName = value;
                    break;
                case "Version" when version is null:
                    version = value;
                    break;
            }
        }

        Flush();
        return result;
    }

    /// <summary>从完整包名中取标识名（首个下划线之前的部分）。</summary>
    /// <param name="packageFullName">完整包名。</param>
    /// <returns>包标识名。</returns>
    public static string ToIdentityName(string packageFullName)
    {
        ArgumentNullException.ThrowIfNull(packageFullName);
        var trimmed = packageFullName.Trim();
        var underscore = trimmed.IndexOf('_', StringComparison.Ordinal);
        return underscore > 0 ? trimmed[..underscore] : trimmed;
    }
}

/// <summary>挂载镜像中的 AppxManifest 摘要。</summary>
/// <param name="Name">Identity Name。</param>
/// <param name="DisplayName">Properties 中的 DisplayName（可能为 ms-resource 占位）。</param>
/// <param name="IsFramework">是否声明 Framework。</param>
/// <param name="IsResourcePackage">是否声明 ResourcePackage。</param>
/// <param name="Dependencies">Dependencies 中声明的包名。</param>
public sealed record AppxManifestInfo(
    string Name,
    string? DisplayName,
    bool IsFramework,
    bool IsResourcePackage,
    IReadOnlyList<string> Dependencies,
    string? Version = null);

/// <summary>扫描挂载镜像中 SystemApps 与 WindowsApps 的 AppxManifest.xml。</summary>
public static class AppxManifestScanner
{
    private static readonly string[] RelativeRoots =
    [
        Path.Combine("Windows", "SystemApps"),
        Path.Combine("Program Files", "WindowsApps")
    ];

    /// <summary>扫描挂载目录下的全部 AppxManifest.xml。</summary>
    /// <param name="mountDirectory">镜像挂载根目录。</param>
    /// <returns>包标识名 → 清单摘要（忽略大小写）。</returns>
    public static IReadOnlyDictionary<string, AppxManifestInfo> Scan(string mountDirectory)
    {
        var result = new Dictionary<string, AppxManifestInfo>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(mountDirectory) || !Directory.Exists(mountDirectory))
        {
            return result;
        }

        foreach (var relative in RelativeRoots)
        {
            var root = Path.Combine(mountDirectory, relative);
            string[] directories;
            try
            {
                if (!Directory.Exists(root))
                {
                    continue;
                }

                directories = Directory.GetDirectories(root);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var directory in directories)
            {
                var manifestPath = Path.Combine(directory, "AppxManifest.xml");
                try
                {
                    if (!File.Exists(manifestPath))
                    {
                        continue;
                    }

                    using var stream = File.OpenRead(manifestPath);
                    var info = Parse(stream);
                    if (info is not null)
                    {
                        result.TryAdd(info.Name, info);
                    }
                }
                catch (Exception exception) when (
                    exception is IOException or UnauthorizedAccessException or System.Xml.XmlException)
                {
                    // 忽略个别不可读清单，保留其余探测结果。
                }
            }
        }

        return result;
    }

    /// <summary>解析 AppxManifest.xml 流。</summary>
    /// <param name="stream">清单内容流。</param>
    /// <returns>清单摘要；缺少 Identity Name 时返回 null。</returns>
    public static AppxManifestInfo? Parse(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var document = XDocument.Load(stream, LoadOptions.None);
        var root = document.Root;
        if (root is null)
        {
            return null;
        }

        var identity = root.Elements()
            .FirstOrDefault(element => string.Equals(element.Name.LocalName, "Identity", StringComparison.Ordinal));
        var name = identity?.Attribute("Name")?.Value;
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var version = identity?.Attribute("Version")?.Value;

        var properties = root.Elements()
            .FirstOrDefault(element => string.Equals(element.Name.LocalName, "Properties", StringComparison.Ordinal));
        var displayName = properties?.Elements()
            .FirstOrDefault(element => string.Equals(element.Name.LocalName, "DisplayName", StringComparison.Ordinal))
            ?.Value;
        var isFramework = root.Elements()
            .Any(element => string.Equals(element.Name.LocalName, "Framework", StringComparison.Ordinal));
        var isResource = root.Elements()
            .Any(element => string.Equals(element.Name.LocalName, "ResourcePackage", StringComparison.Ordinal));
        var dependencies = root.Elements()
            .FirstOrDefault(element => string.Equals(element.Name.LocalName, "Dependencies", StringComparison.Ordinal))
            ?.Elements()
            .Where(element => string.Equals(element.Name.LocalName, "PackageDependency", StringComparison.Ordinal))
            .Select(element => element.Attribute("Name")?.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray() ?? [];
        return new AppxManifestInfo(
            name.Trim(),
            displayName?.Trim(),
            isFramework,
            isResource,
            dependencies,
            string.IsNullOrWhiteSpace(version) ? null : version.Trim());
    }
}

/// <summary>通过 DISM 只读挂载镜像探测预装 AppX 的实现。</summary>
public sealed class DismAppxImageProbe : IAppxImageProbe
{
    private const string DismExecutable = "dism.exe";
    private const int CacheSchemaVersion = 2;

    private static readonly string[] KnownDependencyPrefixes =
    [
        "Microsoft.VCLibs",
        "Microsoft.NET.Native",
        "Microsoft.UI.Xaml",
        "Microsoft.Services.Store.Engagement",
        "Microsoft.WindowsAppRuntime",
        "Microsoft.DirectXRuntime",
        "Microsoft.Winget.Source"
    ];

    private static readonly TimeSpan MountTimeout = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan UnmountTimeout = TimeSpan.FromMinutes(5);

    private static readonly JsonSerializerOptions CacheJsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false
    };

    private readonly IProcessRunner _runner;
    private readonly string? _cacheDirectory;
    private readonly string _workRoot;
    private readonly IStructuredLogger? _logger;
    private readonly IAppxDirectScanner? _directScanner;

    /// <summary>创建探测器。</summary>
    /// <param name="runner">进程执行器。</param>
    /// <param name="cacheDirectory">缓存目录（为空时不缓存）。</param>
    /// <param name="workRoot">临时挂载根目录（为空时用系统临时目录）。</param>
    /// <param name="logger">结构化日志器。</param>
    /// <param name="directScanner">WIMGAPI 直读扫描器（为空时直接走 DISM 挂载）。</param>
    public DismAppxImageProbe(
        IProcessRunner runner,
        string? cacheDirectory = null,
        string? workRoot = null,
        IStructuredLogger? logger = null,
        IAppxDirectScanner? directScanner = null)
    {
        ArgumentNullException.ThrowIfNull(runner);
        _runner = runner;
        _cacheDirectory = cacheDirectory;
        _workRoot = workRoot ?? Path.GetTempPath();
        _logger = logger;
        _directScanner = directScanner;
    }

    /// <inheritdoc />
    public async Task<AppxProbeResult> ProbeAsync(
        string imagePath,
        int imageIndex,
        string? cacheKey,
        CancellationToken cancellationToken = default)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(imagePath);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return AppxProbeResult.Failed("镜像路径无效：" + exception.Message);
        }

        if (!File.Exists(fullPath))
        {
            return AppxProbeResult.Failed("镜像文件不存在：" + fullPath);
        }

        if (imageIndex < 1)
        {
            return AppxProbeResult.Failed("镜像索引无效：" + imageIndex);
        }

        var cachePath = BuildCachePath(fullPath, imageIndex, cacheKey);
        if (cachePath is not null && TryReadCache(cachePath, imageIndex, out var cached))
        {
            await LogAsync(
                LogLevel.Information,
                "appx-probe.cache-hit",
                new Dictionary<string, object?> { ["image"] = fullPath, ["index"] = imageIndex }).ConfigureAwait(false);
            return cached!;
        }

        var direct = await TryProbeDirectAsync(fullPath, imageIndex, cachePath, cacheKey, cancellationToken)
            .ConfigureAwait(false);
        if (direct is not null)
        {
            return direct;
        }

        var mountDirectory = Path.Combine(_workRoot, "DesktopOps-appxprobe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(mountDirectory);
        var mounted = false;
        try
        {
            var mount = await RunDismAsync(
                ["/English", "/Mount-Image", $"/ImageFile:{fullPath}", $"/Index:{imageIndex}", "/ReadOnly", $"/MountDir:{mountDirectory}"],
                MountTimeout,
                cancellationToken).ConfigureAwait(false);
            if (!mount.Succeeded)
            {
                await LogAsync(
                    LogLevel.Warning,
                    "appx-probe.mount-failed",
                    new Dictionary<string, object?> { ["image"] = fullPath, ["index"] = imageIndex, ["exitCode"] = mount.ExitCode },
                    mount.StandardError).ConfigureAwait(false);
                return AppxProbeResult.Failed(DescribeFailure("挂载镜像", mount));
            }

            mounted = true;
            var list = await RunDismAsync(
                ["/English", $"/Image:{mountDirectory}", "/Get-ProvisionedAppxPackages"],
                CommandTimeout,
                cancellationToken).ConfigureAwait(false);
            if (!list.Succeeded)
            {
                await LogAsync(
                    LogLevel.Warning,
                    "appx-probe.list-failed",
                    new Dictionary<string, object?> { ["image"] = fullPath, ["index"] = imageIndex, ["exitCode"] = list.ExitCode },
                    list.StandardError).ConfigureAwait(false);
                return AppxProbeResult.Failed(DescribeFailure("读取预配应用列表", list));
            }

            var provisioned = ProvisionedAppxOutputParser.Parse(list.StandardOutput);
            var manifests = AppxManifestScanner.Scan(mountDirectory);
            var packages = BuildPackages(provisioned, manifests);
            var result = new AppxProbeResult(true, null, packages, false, DateTimeOffset.UtcNow);
            if (cachePath is not null)
            {
                TryWriteCache(cachePath, fullPath, imageIndex, cacheKey, result);
            }

            await LogAsync(
                LogLevel.Information,
                "appx-probe.completed",
                new Dictionary<string, object?>
                {
                    ["image"] = fullPath,
                    ["index"] = imageIndex,
                    ["provisioned"] = packages.Count,
                    ["manifestScanned"] = manifests.Count
                }).ConfigureAwait(false);
            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            await LogAsync(
                LogLevel.Error,
                "appx-probe.error",
                new Dictionary<string, object?> { ["image"] = fullPath, ["index"] = imageIndex },
                exception.ToString()).ConfigureAwait(false);
            return AppxProbeResult.Failed(exception.Message);
        }
        finally
        {
            if (mounted)
            {
                try
                {
                    await RunDismAsync(
                        ["/English", "/Unmount-Image", $"/MountDir:{mountDirectory}", "/Discard"],
                        UnmountTimeout,
                        CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    await LogAsync(
                        LogLevel.Warning,
                        "appx-probe.unmount-failed",
                        new Dictionary<string, object?> { ["mountDir"] = mountDirectory },
                        exception.Message).ConfigureAwait(false);
                }
            }

            try
            {
                if (Directory.Exists(mountDirectory))
                {
                    Directory.Delete(mountDirectory, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>把预配包列表与清单信息合并为探测包（含依赖判定）。</summary>
    /// <param name="provisioned">DISM 预配包列表。</param>
    /// <param name="manifests">清单摘要（键为包标识名）。</param>
    /// <returns>按出现顺序去重后的包列表。</returns>
    public static IReadOnlyList<AppxProbePackage> BuildPackages(
        IReadOnlyList<ProvisionedAppxEntry> provisioned,
        IReadOnlyDictionary<string, AppxManifestInfo> manifests)
    {
        ArgumentNullException.ThrowIfNull(provisioned);
        ArgumentNullException.ThrowIfNull(manifests);
        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var manifest in manifests.Values)
        {
            foreach (var dependency in manifest.Dependencies)
            {
                referenced.Add(dependency);
            }
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var packages = new List<AppxProbePackage>(provisioned.Count);
        foreach (var entry in provisioned)
        {
            var name = ProvisionedAppxOutputParser.ToIdentityName(entry.PackageName);
            if (string.IsNullOrWhiteSpace(name) || !seen.Add(name))
            {
                continue;
            }

            manifests.TryGetValue(name, out var manifest);
            var isFramework = manifest?.IsFramework ?? false;
            var isResource = manifest?.IsResourcePackage ?? false;
            var isDependency = isFramework
                || isResource
                || referenced.Contains(name)
                || KnownDependencyPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            var displayName = manifest?.DisplayName;
            if (string.IsNullOrWhiteSpace(displayName)
                || displayName.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
            {
                displayName = null;
            }

            packages.Add(new AppxProbePackage(
                name,
                displayName,
                entry.Version,
                isDependency,
                isFramework,
                isResource,
                manifest?.Dependencies ?? []));
        }

        return packages;
    }

    /// <summary>由 WIMGAPI 直读得到的 WindowsApps 清单构建探测包（不挂载镜像）。</summary>
    /// <param name="windowsAppsManifests">WindowsApps 根下的清单（仅这些包进入候选列表）。</param>
    /// <param name="allManifests">WindowsApps 与 SystemApps 的全部清单（用于依赖引用判定）。</param>
    /// <returns>按包名排序的探测包列表。</returns>
    public static IReadOnlyList<AppxProbePackage> BuildPackagesFromManifests(
        IReadOnlyDictionary<string, AppxManifestInfo> windowsAppsManifests,
        IReadOnlyDictionary<string, AppxManifestInfo> allManifests)
    {
        ArgumentNullException.ThrowIfNull(windowsAppsManifests);
        ArgumentNullException.ThrowIfNull(allManifests);
        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var manifest in allManifests.Values)
        {
            foreach (var dependency in manifest.Dependencies)
            {
                referenced.Add(dependency);
            }
        }

        var packages = new List<AppxProbePackage>(windowsAppsManifests.Count);
        foreach (var manifest in windowsAppsManifests.Values.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase))
        {
            var displayName = manifest.DisplayName;
            if (string.IsNullOrWhiteSpace(displayName)
                || displayName.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
            {
                displayName = null;
            }

            packages.Add(new AppxProbePackage(
                manifest.Name,
                displayName,
                manifest.Version,
                IsDependencyPackage(manifest, referenced),
                manifest.IsFramework,
                manifest.IsResourcePackage,
                manifest.Dependencies));
        }

        return packages;
    }

    private static bool IsDependencyPackage(AppxManifestInfo manifest, HashSet<string> referenced)
        => manifest.IsFramework
            || manifest.IsResourcePackage
            || referenced.Contains(manifest.Name)
            || KnownDependencyPrefixes.Any(prefix =>
                manifest.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private async Task<AppxProbeResult?> TryProbeDirectAsync(
        string fullPath,
        int imageIndex,
        string? cachePath,
        string? cacheKey,
        CancellationToken cancellationToken)
    {
        if (_directScanner is null)
        {
            return null;
        }

        var scanRoot = Path.Combine(_workRoot, "DesktopOps-appxwim-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(scanRoot);
            var outcome = await Task.Run(
                () => _directScanner.TryScan(fullPath, imageIndex, scanRoot, cancellationToken),
                cancellationToken).ConfigureAwait(false);
            if (outcome.Result is not { } scan || scan.WindowsAppsManifests.Count == 0)
            {
                await LogAsync(
                    LogLevel.Information,
                    "appx-probe.direct-fallback",
                    new Dictionary<string, object?>
                    {
                        ["image"] = fullPath,
                        ["index"] = imageIndex,
                        ["reason"] = outcome.Error ?? "empty-manifests"
                    }).ConfigureAwait(false);
                return null;
            }

            var packages = BuildPackagesFromManifests(scan.WindowsAppsManifests, scan.AllManifests);
            var result = new AppxProbeResult(true, null, packages, false, DateTimeOffset.UtcNow);
            if (cachePath is not null)
            {
                TryWriteCache(cachePath, fullPath, imageIndex, cacheKey, result);
            }

            await LogAsync(
                LogLevel.Information,
                "appx-probe.completed",
                new Dictionary<string, object?>
                {
                    ["image"] = fullPath,
                    ["index"] = imageIndex,
                    ["route"] = "wimapi",
                    ["provisioned"] = packages.Count,
                    ["manifestScanned"] = scan.AllManifests.Count
                }).ConfigureAwait(false);
            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or DllNotFoundException
                or EntryPointNotFoundException
                or InvalidOperationException)
        {
            await LogAsync(
                LogLevel.Warning,
                "appx-probe.direct-error",
                new Dictionary<string, object?> { ["image"] = fullPath, ["index"] = imageIndex },
                exception.Message).ConfigureAwait(false);
            return null;
        }
        finally
        {
            try
            {
                if (Directory.Exists(scanRoot))
                {
                    Directory.Delete(scanRoot, recursive: true);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // 临时目录清理失败不影响探测结果。
            }
        }
    }

    private string? BuildCachePath(string fullPath, int imageIndex, string? cacheKey)
    {
        if (string.IsNullOrWhiteSpace(_cacheDirectory))
        {
            return null;
        }

        string key;
        if (!string.IsNullOrWhiteSpace(cacheKey))
        {
            var builder = new StringBuilder(cacheKey.Length);
            foreach (var ch in cacheKey.Trim().ToLowerInvariant())
            {
                if (char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_')
                {
                    builder.Append(ch);
                }
            }

            key = builder.ToString();
        }
        else
        {
            key = string.Empty;
        }

        if (key.Length == 0)
        {
            key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fullPath))).ToLowerInvariant();
        }

        return Path.Combine(_cacheDirectory, $"appx-probe-{key}-{imageIndex}.json");
    }

    private static bool TryReadCache(string path, int imageIndex, out AppxProbeResult? result)
    {
        result = null;
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            var file = JsonSerializer.Deserialize<ProbeCacheFile>(File.ReadAllText(path), CacheJsonOptions);
            if (file is null
                || file.SchemaVersion != CacheSchemaVersion
                || file.ImageIndex != imageIndex
                || file.Packages is null)
            {
                return false;
            }

            result = new AppxProbeResult(true, null, file.Packages, true, file.ProbedAtUtc);
            return true;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void TryWriteCache(
        string path,
        string fullPath,
        int imageIndex,
        string? cacheKey,
        AppxProbeResult result)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var file = new ProbeCacheFile
            {
                SchemaVersion = CacheSchemaVersion,
                ImageSha256 = cacheKey,
                ImageIndex = imageIndex,
                ProbedAtUtc = result.ProbedAtUtc,
                Packages = result.Packages.ToList()
            };
            File.WriteAllText(path, JsonSerializer.Serialize(file, CacheJsonOptions));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // 缓存写入失败不影响探测结果。
        }
    }

    private async Task<ProcessResult> RunDismAsync(
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var request = new ProcessRequest
        {
            FileName = DismExecutable,
            Arguments = arguments,
            Timeout = timeout
        };
        return await _runner.RunAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private static string DescribeFailure(string operation, ProcessResult result)
    {
        if (result.TimedOut)
        {
            return $"DISM {operation}超时。";
        }

        var detail = string.IsNullOrWhiteSpace(result.StandardError)
            ? result.StandardOutput
            : result.StandardError;
        detail = detail.Trim();
        if (detail.Length > 240)
        {
            detail = detail[^240..];
        }

        return string.IsNullOrEmpty(detail)
            ? $"DISM {operation}失败（退出码 {result.ExitCode}）。"
            : $"DISM {operation}失败（退出码 {result.ExitCode}）：{detail}";
    }

    private Task LogAsync(
        LogLevel level,
        string message,
        IReadOnlyDictionary<string, object?>? properties = null,
        string? exception = null)
        => _logger?.LogAsync(
            LogEntry.Create(level, message, null, properties, exception),
            CancellationToken.None) ?? Task.CompletedTask;

    private sealed class ProbeCacheFile
    {
        public int SchemaVersion { get; set; }

        public string? ImageSha256 { get; set; }

        public int ImageIndex { get; set; }

        public DateTimeOffset ProbedAtUtc { get; set; }

        public List<AppxProbePackage>? Packages { get; set; }
    }
}
