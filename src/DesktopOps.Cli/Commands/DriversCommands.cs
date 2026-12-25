using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopOps.Core.Drivers;
using DesktopOps.Infrastructure.Drivers;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Cli.Commands;

/// <summary>drivers 命令组：只读探测、当前系统驱动备份、驱动准备与 Windows Update 驱动查询。</summary>
internal static class DriversCommands
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>执行 drivers。</summary>
    /// <param name="args">参数。</param>
    /// <returns>退出码：0 成功；1 执行失败；2 校验/守门阻断。</returns>
    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0)
        {
            PrintUsage();
            return 2;
        }

        if (IsHelp(args[0]))
        {
            PrintUsage();
            return 0;
        }

        var options = CommandOptions.Parse(args[1..]);
        return args[0].ToLowerInvariant() switch
        {
            "probe" => await RunProbeAsync(options).ConfigureAwait(false),
            "backup" => await RunBackupAsync(options).ConfigureAwait(false),
            "prepare" => await RunPrepareAsync(options).ConfigureAwait(false),
            "wu-search" => await RunWuSearchAsync(options).ConfigureAwait(false),
            "check-update" => await RunCheckUpdateAsync(options).ConfigureAwait(false),
            "fetch" => await RunFetchAsync(options).ConfigureAwait(false),
            _ => Unknown(args[0])
        };
    }

    private static async Task<int> RunProbeAsync(CommandOptions options)
    {
        using var sink = CliRuntime.CreateLogger(out var logger);
        var runner = new ProcessRunner(logger);
        var manifestRoot = ResolveManifestRoot(options);
        var virtualMachine = await new VirtualMachineDetector(runner, manifestRoot)
            .DetectAsync()
            .ConfigureAwait(false);
        var storage = await new StorageControllerProbe(runner, manifestRoot)
            .DetectAsync()
            .ConfigureAwait(false);

        Console.WriteLine(
            "虚拟机环境：" + (virtualMachine.IsVirtualMachine
                ? "是（" + virtualMachine.Platform + "）"
                : "否（物理机）"));
        if (!string.IsNullOrWhiteSpace(virtualMachine.Evidence))
        {
            Console.WriteLine("  依据：" + virtualMachine.Evidence);
        }

        Console.WriteLine(
            "存储控制器：" + storage.Kind
            + (storage.RequiresDriverInjection ? "（需要注入阵列/VMD 驱动）" : "（无需额外注入）"));
        if (!string.IsNullOrWhiteSpace(storage.EvidenceName) || !string.IsNullOrWhiteSpace(storage.EvidenceDeviceId))
        {
            Console.WriteLine("  证据：" + storage.EvidenceName + " / " + storage.EvidenceDeviceId);
        }

        if (Optional(options, "out") is { } outPath)
        {
            await WriteJsonAsync(
                outPath,
                new
                {
                    virtualMachine = new
                    {
                        virtualMachine.IsVirtualMachine,
                        virtualMachine.Platform,
                        virtualMachine.Evidence
                    },
                    storageController = new
                    {
                        storage.Kind,
                        storage.EvidenceDeviceId,
                        storage.EvidenceName,
                        storage.RequiresDriverInjection
                    }
                }).ConfigureAwait(false);
            Console.WriteLine("探测报告：" + Path.GetFullPath(outPath));
        }

        return 0;
    }

    private static async Task<int> RunBackupAsync(CommandOptions options)
    {
        var mutations = ResolveMutations(options);
        var destination = options.Require("out");
        using var sink = CliRuntime.CreateLogger(out var logger);
        var runner = new ProcessRunner(logger);
        var manifestRoot = ResolveManifestRoot(options);
        var policy = DriverManifestLoader.LoadExclusionPolicy(manifestRoot);
        var service = new DriverBackupService(runner, policy);

        Console.WriteLine(mutations
            ? "驱动备份（真实执行）：将用 pnputil 导出第三方 oem*.inf 驱动到 " + Path.GetFullPath(destination)
            : "驱动备份（dry-run）：只枚举与过滤，不导出不写盘。");
        var result = await service.BackupAsync(
            new DriverBackupRequest(destination, DryRun: !mutations)).ConfigureAwait(false);
        PrintBackup(result);
        return result.Succeeded ? 0 : 1;
    }

    private static async Task<int> RunPrepareAsync(CommandOptions options)
    {
        var mutations = ResolveMutations(options);
        var backupDirectory = options.Require("backup-dir");
        var allowWindowsUpdate = !options.Has("no-windows-update");
        using var sink = CliRuntime.CreateLogger(out var logger);
        var runner = new ProcessRunner(logger);
        var manifestRoot = ResolveManifestRoot(options);
        var policy = DriverManifestLoader.LoadExclusionPolicy(manifestRoot);
        var preparation = new DriverPreparationService(
            new VirtualMachineDetector(runner, manifestRoot),
            new StorageControllerProbe(runner, manifestRoot),
            new DriverBackupService(runner, policy),
            new WindowsUpdateDriverService(runner, manifestRoot));

        Console.WriteLine(mutations
            ? "驱动准备（真实执行）：将探测硬件、导出驱动备份并生成本地决策报告。"
            : "驱动准备（dry-run）：探测与版本选择照常进行，但不导出驱动、不写报告。");
        var result = await preparation
            .PrepareAsync(
                new DriverPreparationRequest(
                    backupDirectory,
                    DryRun: !mutations,
                    AllowWindowsUpdateDrivers: allowWindowsUpdate))
            .ConfigureAwait(false);
        PrintPreparation(result);

        if (Optional(options, "out") is { } outPath)
        {
            await WriteJsonAsync(outPath, result).ConfigureAwait(false);
            Console.WriteLine("准备报告：" + Path.GetFullPath(outPath));
        }

        if (result.SkippedAllDrivers)
        {
            return 0;
        }

        if (result.Backup is { Errors.Count: > 0 })
        {
            return 1;
        }

        if (result.StorageController.RequiresDriverInjection && !result.StorageDriverAvailable)
        {
            Console.Error.WriteLine("守门阻断：检测到 Intel VMD / AMD RAID，但备份中未找到匹配的阵列驱动；写盘前必须补齐。");
            return 2;
        }

        return 0;
    }

    private static async Task<int> RunCheckUpdateAsync(CommandOptions options)
    {
        var backupDir = options.Require("backup-dir");
        var manifestRoot = ResolveManifestRoot(options);
        var offline = options.Has("offline");
        using var sink = CliRuntime.CreateLogger(out var logger);
        var runner = new ProcessRunner(logger);
        using var httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");

        DriverBackupResult backup;
        var backupStore = DriverBackupManifestStore.Load(backupDir);
        if (backupStore is not null)
        {
            backup = new DriverBackupResult(backupDir, backupStore.Packages, backupStore.Excluded, [], DryRun: true);
        }
        else
        {
            var policy = DriverManifestLoader.LoadExclusionPolicy(manifestRoot);
            var service = new DriverBackupService(runner, policy);
            backup = await service.BackupAsync(new DriverBackupRequest(Path.Combine(backupDir, ".dry-run-probe"), DryRun: true))
                .ConfigureAwait(false);
        }

        if (offline)
        {
            Console.WriteLine("OfflineMode 已开启：跳过全部网络比对，仅使用备份驱动（共 " + backup.Packages.Count + " 个驱动包）。");
            return 0;
        }

        var config = DriverFeedConfigurationLoader.Load(manifestRoot);
        var wu = new WindowsUpdateDriverService(runner, manifestRoot);
        var providers = BuildFeedProviders(config, wu, includeWu: !options.Has("no-windows-update"));
        var opts = new DriverFeedOptions { AllowVendorDriverDownload = true, OfflineMode = false };
        var rows = new List<object>();

        foreach (var package in backup.Packages)
        {
            var query = new DriverFeedQuery(package.HardwareIds.Count > 0 ? package.HardwareIds[0] : "", package.InfName, package.Provider, package.ClassName, "x64", package.DriverVersion, package.DriverDate);
            foreach (var provider in providers)
            {
                var result = await provider.QueryAsync(query, opts).ConfigureAwait(false);
                var best = result.Entries
                    .OrderByDescending(e => e, Comparer<DriverFeedEntry>.Create((a, b) =>
                        DriverVersionComparer.CompareNormalized(new(a.Version, a.ReleaseDate), new(b.Version, b.ReleaseDate))))
                    .FirstOrDefault();
                if (best is not null)
                {
                    var newer = DriverVersionComparer.IsNewerNormalized(new(best.Version, best.ReleaseDate), new(package.DriverVersion, package.DriverDate));
                    Console.WriteLine($"{package.InfName} [{provider.Source}] 备份={package.DriverVersion} 最新={best.Version} 新版={newer}");
                    rows.Add(new { inf = package.InfName, source = provider.Source.ToString(), backupVersion = package.DriverVersion, remoteVersion = best.Version, newer, result.ErrorCode });
                }
            }
        }

        if (Optional(options, "out") is { } outPath)
        {
            await WriteJsonAsync(outPath, new { offline, items = rows }).ConfigureAwait(false);
        }

        return 0;
    }

    private static async Task<int> RunFetchAsync(CommandOptions options)
    {
        var mutations = ResolveMutations(options);
        var allowDownload = options.Has("allow-vendor-download") || options.Has("allow-vendor-driver-download");
        var backupDir = options.Require("backup-dir");
        var manifest = DriverBackupManifestStore.Load(backupDir)
            ?? throw new UsageException("在 " + backupDir + " 未找到 driver-backup.json：请先执行 drivers backup --allow-mutations。");
        var updatesRoot = Optional(options, "updates-root") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(backupDir).TrimEnd(Path.DirectorySeparatorChar)) ?? backupDir, "DesktopOpsDriverUpdates");
        var manifestRoot = ResolveManifestRoot(options);

        using var sink = CliRuntime.CreateLogger(out var logger);
        var runner = new ProcessRunner(logger);
        using var httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
        var config = DriverFeedConfigurationLoader.Load(manifestRoot);
        var wu = new WindowsUpdateDriverService(runner, manifestRoot);
        var providers = BuildFeedProviders(config, wu, includeWu: !options.Has("no-windows-update"));
        var classifier = new AudioComponentClassifier(DriverManifestLoader.LoadAudioCompanionManifest(manifestRoot));
        var downloader = new DriverDownloader(httpClient, runner);
        var pipeline = new DriverFeedPipeline(classifier, providers, downloader, config.AllowedHosts);
        var backupResult = new DriverBackupResult(backupDir, manifest.Packages, manifest.Excluded, [], DryRun: false);
        var realFetch = allowDownload && mutations;
        var opts = new DriverFeedOptions
        {
            AllowVendorDriverDownload = realFetch,
            OfflineMode = !realFetch,
            AllowWindowsUpdateDrivers = !options.Has("no-windows-update")
        };

        var outcome = await pipeline.RunAsync(new DriverFeedPipelineRequest(backupResult, updatesRoot, opts, null)).ConfigureAwait(false);
        Console.WriteLine((mutations ? "fetch（真实下载）" : "fetch（dry-run，未开启下载或 --allow-mutations）：只输出决策") + "：");
        foreach (var item in outcome.Report.Items)
        {
            Console.WriteLine($"  {item.InfName}: 备份={item.BackupVersion} 最新={item.RemoteLatestVersion ?? "-"} 来源={item.RemoteSource ?? "-"} 动作={item.Action} 阶段={item.InjectionStage} 原因={item.Reason} 错误={item.ErrorCode ?? "-"}");
        }

        if (mutations && allowDownload)
        {
            await DriverDecisionReportStore.SaveAsync(backupDir, outcome.Report).ConfigureAwait(false);
            Console.WriteLine("已写入决策报告：" + Path.Combine(backupDir, DriverDecisionReportStore.FileName));
        }

        Console.WriteLine("延后首登安装目录：" + outcome.DeferredDriverDirectories.Count + " 个；D09b 离线驱动目录：" + (outcome.OfflineBackupDirectories.Count + outcome.DownloadedDriverDirectories.Count) + " 个。");
        return 0;
    }

    private static List<IDriverFeedProvider> BuildFeedProviders(
        DriverFeedConfiguration config,
        WindowsUpdateDriverService wu,
        bool includeWu)
    {
        var providers = new List<IDriverFeedProvider>();
        foreach (var source in config.Providers.Where(p => p.Enabled))
        {
            if (source.Source == DriverFeedSource.UpdateCatalog)
            {
                // 复用长期存活的静态客户端，避免 HttpClient 频繁重建
                providers.Add(new UpdateCatalogFeedProvider(SharedFeedHttpClient.Instance, source, config.AllowedHosts));
            }
            else if (source.Source == DriverFeedSource.Vendor)
            {
                providers.Add(new VendorFeedProvider(SharedFeedHttpClient.Instance, source, config.AllowedHosts));
            }
        }

        if (includeWu)
        {
            providers.Add(new WindowsUpdateFeedProvider(wu));
        }

        return providers;
    }

    private sealed class SharedFeedHttpClient
    {
        public static readonly HttpClient Instance = Create();

        private static HttpClient Create()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
            return client;
        }
    }

    private static async Task<int> RunWuSearchAsync(CommandOptions options)
    {
        using var sink = CliRuntime.CreateLogger(out var logger);
        var runner = new ProcessRunner(logger);
        var manifestRoot = ResolveManifestRoot(options);
        var service = new WindowsUpdateDriverService(runner, manifestRoot);
        var candidates = await service.SearchAsync().ConfigureAwait(false);
        Console.WriteLine("Windows Update 驱动候选（已按屏蔽规则过滤，如 AMD 显卡驱动）：" + candidates.Count + " 项");
        foreach (var candidate in candidates)
        {
            Console.WriteLine(
                "  - " + candidate.Provider + " | " + candidate.InfName + " | 版本 " + candidate.Version
                + " | " + candidate.DriverDate + " | " + (candidate.DriverClass ?? "-"));
        }

        return 0;
    }

    private static void PrintBackup(DriverBackupResult result)
    {
        Console.WriteLine("  备份目录：" + result.DestinationDirectory);
        Console.WriteLine("  驱动包：" + result.Packages.Count + " 个；排除：" + result.Excluded.Count + " 个");
        foreach (var excluded in result.Excluded)
        {
            Console.WriteLine("    排除 " + excluded.InfName + "（" + excluded.DeviceName + "）：" + excluded.Reason);
        }

        foreach (var error in result.Errors)
        {
            Console.Error.WriteLine("  错误：" + error);
        }
    }

    private static void PrintPreparation(DriverPreparationResult result)
    {
        if (result.SkippedAllDrivers)
        {
            Console.WriteLine(
                "检测到虚拟机环境（" + result.VirtualMachine.Platform + "）：跳过全部驱动相关步骤。");
            foreach (var note in result.Notes)
            {
                Console.WriteLine("  " + note);
            }

            return;
        }

        Console.WriteLine(
            "存储控制器：" + result.StorageController.Kind
            + (result.StorageController.RequiresDriverInjection ? "（需要注入阵列/VMD 驱动）" : "（无需额外注入）"));
        if (!string.IsNullOrWhiteSpace(result.StorageController.EvidenceName))
        {
            Console.WriteLine("  证据：" + result.StorageController.EvidenceName + " / " + result.StorageController.EvidenceDeviceId);
        }

        Console.WriteLine(
            "阵列/VMD 驱动：" + (result.StorageController.RequiresDriverInjection
                ? (result.StorageDriverAvailable ? "已备齐" : "缺失")
                : "不需要")
            + "；匹配目录：" + result.StorageDriverDirectories.Count + " 个");
        if (result.Backup is { } backup)
        {
            Console.WriteLine(
                "驱动备份：" + backup.Packages.Count + " 个驱动包；排除 " + backup.Excluded.Count + " 个（"
                + (backup.DryRun ? "dry-run，未写盘" : backup.DestinationDirectory) + "）");
            foreach (var error in backup.Errors)
            {
                Console.Error.WriteLine("  备份错误：" + error);
            }
        }

        var newer = result.SelectionDecisions.Count(item => item.SelectedSource == DriverPackageSource.WindowsUpdate);
        Console.WriteLine(
            "版本选择：共 " + result.SelectionDecisions.Count.ToString(CultureInfo.InvariantCulture)
            + " 个硬件项，Windows Update 新版 " + newer.ToString(CultureInfo.InvariantCulture) + " 项。");
        foreach (var note in result.Notes)
        {
            Console.WriteLine("  提示：" + note);
        }
    }

    private static bool ResolveMutations(CommandOptions options)
    {
        var hasDryRun = options.Has("dry-run");
        var hasMutations = options.Has("allow-mutations");
        if (hasDryRun && hasMutations)
        {
            throw new UsageException("--dry-run 与 --allow-mutations 互斥，只能二选一。");
        }

        return hasMutations;
    }

    private static string ResolveManifestRoot(CommandOptions options)
    {
        var explicitRoot = Optional(options, "manifest-root");
        if (explicitRoot is not null)
        {
            return Path.GetFullPath(explicitRoot);
        }

        return CliRuntime.FindRepositoryDirectory(Path.Combine("manifests", "drivers"));
    }

    private static string? Optional(CommandOptions options, string key)
    {
        var value = options.Get(key);
        return string.IsNullOrWhiteSpace(value) || value == "true" ? null : value;
    }

    private static async Task WriteJsonAsync(string path, object value)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await File.WriteAllTextAsync(fullPath, JsonSerializer.Serialize(value, JsonOptions), Utf8NoBom)
            .ConfigureAwait(false);
    }

    private static bool IsHelp(string value)
        => value is "help" or "--help" or "-h";

    private static int Unknown(string command)
    {
        Console.Error.WriteLine("未知子命令：" + command);
        PrintUsage();
        return 2;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("drivers 命令组：");
        Console.WriteLine("  drivers probe     [--manifest-root <dir>] [--out <file>]（只读探测虚拟机与存储控制器）");
        Console.WriteLine("  drivers backup    --out <dir> [--dry-run | --allow-mutations] [--manifest-root <dir>]");
        Console.WriteLine("  drivers prepare   --backup-dir <dir> [--dry-run | --allow-mutations] [--no-windows-update]");
        Console.WriteLine("                    [--out <file>] [--manifest-root <dir>]");
        Console.WriteLine("  drivers wu-search [--manifest-root <dir>]（只读查询 Windows Update 驱动候选，已过滤 AMD 显卡驱动）");
        Console.WriteLine("  drivers check-update --backup-dir <dir> [--offline] [--no-windows-update] [--out <file>]（只读官方版本比对）");
        Console.WriteLine("  drivers fetch --backup-dir <dir> [--updates-root <dir>] [--allow-vendor-download] [--allow-mutations | --dry-run]（下载+SHA256+干净目录，决策回退备份）");
        Console.WriteLine();
        Console.WriteLine("默认 dry-run；导出驱动、写报告等写盘操作必须显式传入 --allow-mutations。");
    }
}
