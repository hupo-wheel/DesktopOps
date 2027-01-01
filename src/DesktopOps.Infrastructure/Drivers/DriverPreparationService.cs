using System.Text;
using System.Text.Json;
using DesktopOps.Core.Drivers;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Drivers;

/// <summary>驱动准备请求。</summary>
public sealed record DriverPreparationRequest(
    string BackupDirectory,
    bool DryRun = false,
    bool AllowWindowsUpdateDrivers = true)
{
    /// <summary>官方驱动下载/比对开关（默认 null → 关闭，保持升级前行为）。</summary>
    public DriverFeedOptions? FeedOptions { get; init; }

    /// <summary>下载暂存根目录（与 DesktopOpsDrivers 同级，默认 DesktopOpsDriverUpdates）。</summary>
    public string? UpdatesRootDirectory { get; init; }

    /// <summary>用户是否未勾选「更新时不带驱动程序」；null 时取 !关闭值推导。</summary>
    public bool? OptimizationSwitchOff { get; init; }

    /// <summary>显卡保护的全局回退开关（来自清单 allowGlobalFallback；默认 false）。</summary>
    public bool AllowGpuGlobalFallback { get; init; }
}

/// <summary>驱动准备结果。</summary>
public sealed record DriverPreparationResult(
    VirtualMachineInfo VirtualMachine,
    DriverPipelineGate Gate,
    StorageControllerInfo StorageController,
    DriverBackupResult? Backup,
    bool StorageDriverAvailable,
    IReadOnlyList<string> StorageDriverDirectories,
    IReadOnlyList<DriverSelectionDecision> SelectionDecisions,
    IReadOnlyList<string> Notes)
{
    /// <summary>是否跳过全部驱动流程（虚拟机）。</summary>
    public bool SkippedAllDrivers => Gate.SkipAllDrivers;

    /// <summary>进入 plan.DriverDirs 的未延后备份目录（不含 AudioCompanion 目录）。</summary>
    public IReadOnlyList<string> OfflineBackupDirectories { get; init; } = [];

    /// <summary>官方新版下载并校验成功的干净目录（加入 plan.DriverDirs）。</summary>
    public IReadOnlyList<string> DownloadedDriverDirectories { get; init; } = [];

    /// <summary>首登延后安装集（plan.DriverFirstLogon.DriverDirsFirstLogon）。</summary>
    public IReadOnlyList<DeferredDriverDirectory> DeferredDriverDirectories { get; init; } = [];

    /// <summary>v2 决策报告（已写 driver-decision-report.json）。</summary>
    public DriverDecisionReport? DecisionReport { get; init; }

    /// <summary>显卡保护计划节点（供首登 G1/G2/G3）。</summary>
    public GpuProtectionPlan? GpuProtection { get; init; }
}

/// <summary>可选注入的新增依赖（HTTP 客户端、进程执行器、manifests/drivers 目录）。</summary>
public sealed record DriverPreparationDependencies(
    HttpClient HttpClient,
    IProcessRunner Runner,
    string ManifestDirectory);

/// <summary>驱动准备编排：虚拟机短路 → 存储控制器探测 → 驱动备份 → 分类/官方比对下载 → 阵列驱动精确匹配。</summary>
public sealed class DriverPreparationService
{
    private readonly VirtualMachineDetector _virtualMachine;
    private readonly StorageControllerProbe _storageControllers;
    private readonly DriverBackupService _backup;
    private readonly WindowsUpdateDriverService? _windowsUpdate;
    private readonly DriverPreparationDependencies? _dependencies;

    public DriverPreparationService(
        VirtualMachineDetector virtualMachine,
        StorageControllerProbe storageControllers,
        DriverBackupService backup,
        WindowsUpdateDriverService? windowsUpdate = null,
        DriverPreparationDependencies? dependencies = null)
    {
        ArgumentNullException.ThrowIfNull(virtualMachine);
        ArgumentNullException.ThrowIfNull(storageControllers);
        ArgumentNullException.ThrowIfNull(backup);
        _virtualMachine = virtualMachine;
        _storageControllers = storageControllers;
        _backup = backup;
        _windowsUpdate = windowsUpdate;
        _dependencies = dependencies;
    }

    public async Task<DriverPreparationResult> PrepareAsync(
        DriverPreparationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var virtualMachine = await _virtualMachine.DetectAsync(cancellationToken).ConfigureAwait(false);
        var gate = DriverPipelineGuard.Evaluate(virtualMachine);
        if (gate.SkipAllDrivers)
        {
            return new DriverPreparationResult(
                virtualMachine,
                gate,
                new StorageControllerInfo(StorageControllerKind.Unknown, string.Empty, string.Empty, false),
                null,
                true,
                [],
                [],
                [gate.Reason])
            {
                OfflineBackupDirectories = [],
                DownloadedDriverDirectories = [],
                DeferredDriverDirectories = [],
                GpuProtection = GpuProtectionGate.BuildPlan(
                    true, [], false, false, null)
            };
        }

        var storage = await _storageControllers.DetectAsync(cancellationToken).ConfigureAwait(false);
        var manifestDirectory = _dependencies?.ManifestDirectory
            ?? Path.Combine(AppContext.BaseDirectory, "manifests", "drivers");

        if (string.IsNullOrWhiteSpace(request.BackupDirectory))
        {
            return new DriverPreparationResult(
                virtualMachine, gate, storage, null, !storage.RequiresDriverInjection, [], [], ["未提供驱动备份目录：跳过驱动备份。"]);
        }

        var backup = await _backup.BackupAsync(
            new DriverBackupRequest(request.BackupDirectory, request.DryRun),
            cancellationToken).ConfigureAwait(false);
        var storageDirectories = StorageDriverMatcher.FindMatchingDirectories(storage, backup.Packages);
        var available = !storage.RequiresDriverInjection || storageDirectories.Count > 0;
        var notes = new List<string>();
        if (storage.RequiresDriverInjection && !available)
        {
            notes.Add("检测到阵列/VMD 控制器但备份中未找到匹配驱动（按 VEN+DEV 精确匹配）：需在写盘前阻断。");
        }

        // 双模式预注入：当前不在阵列模式（BIOS 已切 AHCI/NVMe 或从未开启）时，
        // 仍把备份中的 Intel RST/VMD、AMD RAID 驱动离线注入新系统，避免日后 BIOS 误改回阵列模式导致蓝屏。
        var arrayModeRules = DriverManifestLoader.LoadStorageControllerRules(manifestDirectory);
        var arrayModeDirectories = StorageDriverMatcher.FindArrayModeDriverDirectories(arrayModeRules, backup.Packages);
        if (arrayModeDirectories.Count > 0)
        {
            notes.Add("双模式防护：已从驱动备份识别 " + arrayModeDirectories.Count
                + " 个阵列（Intel RST/VMD、AMD RAID）驱动包，将随安装镜像离线注入新系统；"
                + "装完后 BIOS 在 AHCI 与阵列模式之间切换均可启动。");
        }
        else if (!storage.RequiresDriverInjection)
        {
            notes.Add("双模式防护：备份中未发现阵列（Intel RST/VMD、AMD RAID）驱动包；"
                + "装完后请勿在 BIOS 改回阵列模式（含清 CMOS 恢复出厂默认），否则新系统可能蓝屏（INACCESSIBLE_BOOT_DEVICE）。");
        }

        if (!backup.Succeeded)
        {
            notes.AddRange(backup.Errors);
        }

        var decisions = await SelectDriversAsync(backup, request, notes, cancellationToken).ConfigureAwait(false);

        // 显卡保护计划（9.1）：虚拟机已在上方短路；优化开关勾选状态决定 OptimizationSwitchOff。
        var blockRules = DriverManifestLoader.LoadWindowsUpdateBlockRules(manifestDirectory);
        var allowGlobalFallback = request.AllowGpuGlobalFallback || blockRules.Any(r => r.AllowGlobalFallback);
        var optimizationSwitchOff = request.OptimizationSwitchOff ?? request.AllowWindowsUpdateDrivers;
        var displayDevices = await DetectDisplayDevicesAsync(cancellationToken).ConfigureAwait(false);
        var gpuPlan = GpuProtectionGate.BuildPlan(
            false, displayDevices, optimizationSwitchOff, allowGlobalFallback, blockRules.Select(r => r.Id).ToList());
        var gpuSkip = gpuPlan.SkippedReason;
        var gpuPlanToReport = gpuSkip is null ? gpuPlan : gpuPlan with { ExplicitHideRuleIds = [] };
        if (gpuSkip is not null)
        {
            notes.Add("显卡保护跳过（" + gpuSkip + "）：首登不会写入显卡更新隐藏。");
        }

        var feedOptions = BuildEffectiveFeedOptions(request, dryRun: request.DryRun);
        var config = DriverFeedConfigurationLoader.Load(manifestDirectory);
        var classifier = new DriverComponentClassifier(DriverManifestLoader.LoadAudioCompanionManifest(manifestDirectory));
        var providers = BuildProviders(config, feedOptions);
        var downloader = _dependencies is not null
            ? new DriverDownloader(_dependencies.HttpClient, _dependencies.Runner)
            : null;
        var pipeline = new DriverFeedPipeline(classifier, providers, downloader, config.AllowedHosts);

        var updatesRoot = ResolveUpdatesRoot(request);
        var pipelineResult = await pipeline.RunAsync(
            new DriverFeedPipelineRequest(backup, updatesRoot, feedOptions, gpuPlanToReport),
            cancellationToken).ConfigureAwait(false);

        if (!request.DryRun)
        {
            await DriverDecisionReportStore.SaveAsync(backup.DestinationDirectory, pipelineResult.Report, cancellationToken)
                .ConfigureAwait(false);
        }

        return new DriverPreparationResult(
            virtualMachine,
            gate,
            storage,
            backup,
            available,
            storageDirectories,
            decisions,
            notes)
        {
            OfflineBackupDirectories = pipelineResult.OfflineBackupDirectories
                .Concat(arrayModeDirectories)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            DownloadedDriverDirectories = pipelineResult.DownloadedDriverDirectories,
            DeferredDriverDirectories = pipelineResult.DeferredDriverDirectories,
            DecisionReport = pipelineResult.Report,
            GpuProtection = gpuPlanToReport
        };
    }

    /// <summary>解析存储驱动匹配目录（公开供外部校验复用，逻辑为 VEN+DEV 精确匹配）。</summary>
    public static IReadOnlyList<string> ResolveStorageDriverDirectories(
        StorageControllerInfo storage,
        IReadOnlyList<DriverPackageRecord> packages)
        => StorageDriverMatcher.FindMatchingDirectories(storage, packages);

    private static string ResolveUpdatesRoot(DriverPreparationRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.UpdatesRootDirectory))
        {
            return Path.GetFullPath(request.UpdatesRootDirectory.Trim());
        }

        var fullBackup = Path.GetFullPath(request.BackupDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var parent = Path.GetDirectoryName(fullBackup);
        return string.IsNullOrWhiteSpace(parent)
            ? Path.Combine(fullBackup, "updates")
            : Path.Combine(parent, "DesktopOpsDriverUpdates");
    }

    private static DriverFeedOptions BuildEffectiveFeedOptions(DriverPreparationRequest request, bool dryRun)
    {
        var baseOptions = request.FeedOptions ?? new DriverFeedOptions();
        var allowDownload = baseOptions.AllowVendorDriverDownload && !dryRun;
        return baseOptions with
        {
            AllowVendorDriverDownload = allowDownload,
            OfflineMode = baseOptions.OfflineMode || dryRun,
            AllowWindowsUpdateDrivers = request.AllowWindowsUpdateDrivers && baseOptions.AllowWindowsUpdateDrivers
        };
    }

    private List<IDriverFeedProvider> BuildProviders(DriverFeedConfiguration config, DriverFeedOptions options)
    {
        var providers = new List<IDriverFeedProvider>();
        if (_dependencies is null)
        {
            return providers;
        }

        foreach (var source in config.Providers.Where(s => s.Enabled))
        {
            switch (source.Source)
            {
                case DriverFeedSource.Vendor:
                    providers.Add(new VendorFeedProvider(_dependencies.HttpClient, source, config.AllowedHosts));
                    break;
                case DriverFeedSource.UpdateCatalog:
                    providers.Add(new UpdateCatalogFeedProvider(_dependencies.HttpClient, source, config.AllowedHosts));
                    break;
            }
        }

        if (_windowsUpdate is not null && options.AllowWindowsUpdateDrivers)
        {
            providers.Add(new WindowsUpdateFeedProvider(_windowsUpdate));
        }

        return providers;
    }

    private async Task<IReadOnlyList<GpuDeviceInfo>> DetectDisplayDevicesAsync(CancellationToken cancellationToken)
    {
        if (_dependencies is null)
        {
            return [];
        }

        const string script = """
$items = @(Get-CimInstance Win32_PnPSignedDriver -Filter "DeviceClass='Display'" -ErrorAction SilentlyContinue | ForEach-Object {
  [pscustomobject]@{ name = [string]$_.DeviceName; hardwareId = [string]$_.DeviceID; provider = [string]$_.DriverProviderName; driverVersion = [string]$_.DriverVersion }
})
$items | ConvertTo-Json -Compress
""";
        try
        {
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            var result = await _dependencies.Runner.RunAsync(
                new ProcessRequest
                {
                    FileName = "powershell.exe",
                    Arguments = ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", encoded],
                    Timeout = TimeSpan.FromSeconds(45)
                },
                cancellationToken).ConfigureAwait(false);
            return result.Succeeded ? ParseGpuDevices(result.StandardOutput) : [];
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException)
        {
            return [];
        }
    }

    public static IReadOnlyList<GpuDeviceInfo> ParseGpuDevices(string json)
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

        var slice = json[start..].Trim();
        var end = slice.StartsWith('[') ? slice.LastIndexOf(']') : slice.LastIndexOf('}');
        if (end <= 0)
        {
            return [];
        }

        try
        {
            using var doc = JsonDocument.Parse(slice[..(end + 1)]);
            var elements = new List<JsonElement>();
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                elements.AddRange(doc.RootElement.EnumerateArray());
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                elements.Add(doc.RootElement);
            }

            return elements.Select(e => new GpuDeviceInfo(Get(e, "name"), Get(e, "hardwareId"), Get(e, "provider"), Get(e, "driverVersion")))
                .ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string Get(JsonElement element, string property)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private async Task<IReadOnlyList<DriverSelectionDecision>> SelectDriversAsync(
        DriverBackupResult backup,
        DriverPreparationRequest request,
        List<string> notes,
        CancellationToken cancellationToken)
    {
        if (backup.Packages.Count == 0)
        {
            return [];
        }

        var backupCandidates = backup.Packages
            .Select(package => new DriverCandidate(
                DriverPackageSource.Backup,
                package.PublishedName,
                package.Provider,
                package.DriverVersion,
                package.DriverDate,
                package.HardwareIds,
                IsSigned: true,
                Architecture: "x64",
                LocalDirectory: package.ExportDirectory))
            .ToList();
        IReadOnlyList<DriverCandidate> newerCandidates = [];
        if (!request.AllowWindowsUpdateDrivers)
        {
            notes.Add("已禁用 Windows Update 驱动新版查询：跳过 WU 查询，使用备份驱动。");
        }
        else if (_windowsUpdate is not null)
        {
            try
            {
                newerCandidates = await _windowsUpdate.SearchAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is InvalidOperationException or IOException)
            {
                notes.Add("Windows Update 驱动查询失败，已回退使用备份驱动：" + exception.Message);
            }
        }

        var decisions = DriverSelectionService.Select(new DriverSelectionRequest(backupCandidates, newerCandidates));
        var newerCount = decisions.Count(item => item.SelectedSource == DriverPackageSource.WindowsUpdate);
        if (newerCount > 0)
        {
            notes.Add("发现 " + newerCount + " 项更新版驱动：将在新系统联网更新时优先使用新版。");
        }

        return decisions;
    }
}
