using System.Net.Http;
using DesktopOps.App.ViewModels;
using DesktopOps.Core.Cleanup;
using DesktopOps.Core.Images;
using DesktopOps.Core.Logging;
using DesktopOps.Core.SelfCheck;
using DesktopOps.Core.Software;
using DesktopOps.Core.Tools;
using DesktopOps.Infrastructure.Cleanup;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Desktop;
using DesktopOps.Infrastructure.Drivers;
using DesktopOps.Infrastructure.Dism;
using DesktopOps.Infrastructure.Images;
using DesktopOps.Infrastructure.Images.P2P;
using DesktopOps.Infrastructure.Images.Routing;
using DesktopOps.Infrastructure.Imaging;
using DesktopOps.Infrastructure.Logging;
using DesktopOps.Infrastructure.Manifests;
using DesktopOps.Infrastructure.Paths;
using DesktopOps.Infrastructure.Pe;
using DesktopOps.Infrastructure.Pe.Injection;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Registry;
using DesktopOps.Infrastructure.SelfCheck;
using DesktopOps.Infrastructure.Settings;
using DesktopOps.Infrastructure.Software;
using DesktopOps.Infrastructure.Tools;
using DesktopOps.Infrastructure.Tools.FontChanger;
using DesktopOps.Infrastructure.Tools.ProfileRelocation;
using Microsoft.UI.Dispatching;

namespace DesktopOps.App.Services;

/// <summary>应用的组合根：创建日志、服务与共享 UI 状态。</summary>
public sealed class AppServices : IDisposable
{
    private readonly JsonLineFileLogSink _fileLogSink;
    private readonly HttpClient _httpClient;
    private readonly object _shutdownGate = new();
    private readonly CancellationTokenSource _shutdownRequested = new();
    private Task? _shutdownTask;
    private Task _startupTask = Task.CompletedTask;
    private int _disposed;

    /// <summary>创建服务集合。</summary>
    /// <param name="dispatcherQueue">UI 线程调度队列。</param>
    public AppServices(DispatcherQueue dispatcherQueue)
    {
        ArgumentNullException.ThrowIfNull(dispatcherQueue);

        DispatcherQueue = dispatcherQueue;
        Paths = DesktopOpsPaths.CreateDefault();
        LogStore = new ObservableLogStore(dispatcherQueue);
        _fileLogSink = new JsonLineFileLogSink(
            Path.Combine(Paths.LogDirectory, $"desktopops-{DateTime.UtcNow:yyyyMMdd}.jsonl"));
        LogFilePath = _fileLogSink.FilePath;
        Logger = new StructuredLogger(new IStructuredLogSink[] { LogStore, _fileLogSink });

        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromHours(6)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("DesktopOps/0.2");

        ProcessRunner = new ProcessRunner(Logger);
        IsoMedia = new IsoMediaMounter(ProcessRunner);
        Processor = new ProcessorProbe(ProcessRunner);
        ServerHardware = new ServerHardwareProbe(ProcessRunner);
        var oemDirectory = Path.Combine(AppContext.BaseDirectory, "manifests", "oem");
        HostEdition = new HostEditionProbe(
            ServerHardware,
            new FirmwareLicenseProbe(
                new WindowsAcpiFirmwareTableSource(),
                ProcessRunner,
                LicenseEditionKeyStore.TryLoad(Path.Combine(oemDirectory, "license-edition-keys.yaml"))),
            OemSystemBuilderLoader.TryLoad(Path.Combine(oemDirectory, "oem-system-builders.yaml")));
        DismService = new DismService(ProcessRunner, logger: Logger);
        AppxProbe = new SharedAppxImageProbe(new IsoAwareAppxImageProbe(
            new DismAppxImageProbe(
                ProcessRunner,
                Path.Combine(Paths.CacheRoot, "appx-probe"),
                Path.Combine(Paths.RootDirectory, "temp"),
                Logger,
                new WimApiAppxDirectScanner()),
            IsoMedia,
            Logger));
        var ed2kServersManifest = Path.Combine(AppContext.BaseDirectory, "manifests", "ed2k", "servers.yaml");
        var btTrackersManifest = Path.Combine(AppContext.BaseDirectory, "manifests", "bt", "trackers.yaml");
        var aria2Executable = ResolveAria2NextExecutable();
        var aria2Nodes = Path.Combine(Path.GetDirectoryName(aria2Executable) ?? string.Empty, "nodes.dat");
        IEd2kImageDownloader ed2kDownloader = new Aria2NextEd2kImageDownloader(
            new Aria2NextEd2kOptions(
                aria2Executable,
                File.Exists(aria2Nodes) ? aria2Nodes : null),
            ProcessRunner,
            ed2kServersManifest,
            Logger,
            fallback: new Ed2kImageDownloader(ed2kServersManifest));
        IBitTorrentImageDownloader torrentDownloader = new Aria2NextBitTorrentImageDownloader(
            new Aria2NextTorrentOptions(aria2Executable),
            ProcessRunner,
            btTrackersManifest,
            Logger,
            fallback: new MonoTorrentImageDownloader(_httpClient, btTrackersManifest));
        var imageAcquisition = new ImageAcquisitionService(
            new ImageCacheOptions { CacheRoot = Paths.CacheRoot },
            _httpClient,
            Logger,
            torrentDownloader,
            ed2kDownloader);
        ImageAcquisition = imageAcquisition;
        var routingPolicy = SourceRoutingPolicyLoader.Load(
            Path.Combine(AppContext.BaseDirectory, "manifests", "sources", "routing.yaml"));
        RoutedImageAcquisition = new RoutedImageAcquisitionService(
            imageAcquisition,
            new SourceProbeService(_httpClient, ed2kServersManifest, btTrackersManifest, Logger),
            new SourceMetricsStore(Path.Combine(Paths.RootDirectory, "state", "source-routing.json")),
            routingPolicy,
            Logger);
        ImageIndexes = new WimImageIndexService(DismService, Logger, IsoMedia);
        SelfCheck = new SelfCheckService(new WindowsSelfCheckProbe(), Logger);
        ShellIconOverlayRepair = new ShellIconOverlayRepairService(Logger, ProcessRunner);
        StartupSelfCheck = new StartupSelfCheckViewModel(
            SelfCheck,
            new SelfCheckOptions(Paths.CacheRoot, Paths.LogDirectory),
            Logger);
        Strings = new StringResources();
        Settings = new SettingsService(new JsonSettingsStore(Paths.SettingsFilePath, Logger));
        Theme = new ThemeService(new DesktopWallpaperSampler(), Settings, Logger, dispatcherQueue);
        var manifestDirectory = Path.Combine(AppContext.BaseDirectory, "manifests");
        var driverManifestDirectory = Path.Combine(manifestDirectory, "drivers");
        DriverBackup = new DriverBackupService(
            ProcessRunner,
            DriverManifestLoader.LoadExclusionPolicy(driverManifestDirectory));
        VirtualMachine = new VirtualMachineDetector(ProcessRunner, driverManifestDirectory);
        StorageControllers = new StorageControllerProbe(ProcessRunner, driverManifestDirectory);
        WindowsUpdateDrivers = new WindowsUpdateDriverService(ProcessRunner, driverManifestDirectory);
        DriverPreparation = new DriverPreparationService(
            VirtualMachine,
            StorageControllers,
            DriverBackup,
            WindowsUpdateDrivers,
            new DriverPreparationDependencies(_httpClient, ProcessRunner, driverManifestDirectory));
        DnsPresets = new DnsPresetStore(Path.Combine(manifestDirectory, "dns-presets.json"), Logger);
        var softwareCatalogPath = Path.Combine(manifestDirectory, "software", "catalog.yaml");
        SoftwareCatalog = new ManifestSoftwareCatalogProvider(softwareCatalogPath);
        SoftwarePlanner = new SoftwarePlanner(softwareCatalogPath);
        var routeSelector = new DownloadRouteSelector(
            new HttpDownloadRouteProbe(_httpClient, Logger),
            Logger);
        var packageDownloader = new SoftwarePackageDownloader(
            _httpClient,
            routeSelector,
            Path.Combine(Paths.RootDirectory, "cache", "software"),
            Logger);
        SoftwareInstall = new SoftwareInstallService(
            softwareCatalogPath,
            packageDownloader,
            ProcessRunner,
            Paths.SoftwareToolsDirectory,
            Logger,
            Paths.InboxDirectory,
            routeSelector: routeSelector);
        SoftwareStatus = new SoftwareStatusService(
            softwareCatalogPath,
            _httpClient,
            ProcessRunner,
            Logger);
        var cleanupDirectory = Path.Combine(manifestDirectory, "cleanup");
        Python = new BundledPythonRuntime(
            new PythonRuntimeOptions(
                Path.Combine(AppContext.BaseDirectory, "assets", "python", "python_embed_3153.zip"),
                Path.Combine(Paths.RootDirectory, "python", "3.15.3")),
            ProcessRunner,
            Logger);
        SystemCleanup = SystemCleanupService.LoadFromDirectory(
            cleanupDirectory,
            ProcessRunner,
            Logger,
            python: Python,
            cleanupScriptsDirectory: Path.Combine(cleanupDirectory, "scripts"));
        var toolsDirectory = Path.Combine(manifestDirectory, "tools");
        UrlLauncher = new ShellUrlLauncher(Logger);
        var toolProbe = new WindowsToolSystemProbe();
        var toolDownloader = new ToolArtifactDownloader(_httpClient, routeSelector, Paths.SoftwareCacheDirectory, Logger);
        var fontChanger = new FontChangerService(
            new SystemFontApi(),
            Path.Combine(Paths.RootDirectory, "tools", "font-changer-backup.json"));
        ProfileRelocation = new ProfileRelocationService(
            ProcessRunner,
            new WindowsProfileRegistry(ProcessRunner),
            new PhysicalProfileFileSystem(),
            Path.Combine(Paths.RootDirectory, "tools", "profile-relocation"));
        Tools = ToolService.LoadFromDirectory(
            toolsDirectory,
            new IToolHandler[]
            {
                new PythonToolHandler(Python, Path.Combine(toolsDirectory, "scripts")),
                new LinkToolHandler(UrlLauncher, toolProbe),
                new DownloadInstallToolHandler(toolDownloader, ProcessRunner, toolProbe),
                new FontChangerToolHandler(fontChanger, toolProbe),
                new ProfileRelocationToolHandler(ProfileRelocation)
            },
            Logger);
        RegistryManifests = new RegistryManifestStore(Path.Combine(manifestDirectory, "registry"), Logger);
        OfflineRegistry = new OfflineRegistryService(ProcessRunner, Logger);
        Wizard = new WizardSession();
        DeploymentDrafts = new DeploymentDraftStore(Paths.JobsDirectory);
        DeployPlans = new DeployPlanService(Wizard, Paths, ProcessRunner, Logger);
        var isoMounter = new PowerShellIsoMounter(ProcessRunner);
        FirpeInjector = new FirpeInjector(
            isoMounter,
            new FirPeSourceProvider(),
            new PeWimBuilder(DismService, Logger),
            Logger);
        PeDeploy = new PeDeployService(
            Wizard,
            Paths,
            ProcessRunner,
            FirpeInjector,
            Logger,
            Settings,
            isoMounter,
            DriverPreparation,
            VirtualMachine,
            StorageControllers);
    }

    /// <summary>UI 线程调度队列。</summary>
    public DispatcherQueue DispatcherQueue { get; }

    /// <summary>目录布局。</summary>
    public DesktopOpsPaths Paths { get; }

    /// <summary>UI 实时日志集合。</summary>
    public ObservableLogStore LogStore { get; }

    /// <summary>JSONL 日志文件路径。</summary>
    public string LogFilePath { get; }

    /// <summary>结构化日志器。</summary>
    public IStructuredLogger Logger { get; }

    /// <summary>外部进程执行器。</summary>
    public IProcessRunner ProcessRunner { get; }

    /// <summary>ISO 挂载与安装映像定位。</summary>
    public IsoMediaMounter IsoMedia { get; }

    /// <summary>Shell 图标角标自愈服务。</summary>
    public ShellIconOverlayRepairService ShellIconOverlayRepair { get; }

    /// <summary>本机处理器探测（旧版 Windows 镜像的处理器兼容提示）。</summary>
    public ProcessorProbe Processor { get; }

    /// <summary>本机硬件平台探测（服务器镜像安装前的处理器/主板复核）。</summary>
    public ServerHardwareProbe ServerHardware { get; }

    /// <summary>本机主板/OEM 判定与固件数字许可证探测（系统版本默认推荐）。</summary>
    public IHostEditionProbe HostEdition { get; }

    /// <summary>DISM 服务。</summary>
    public IDismService DismService { get; }

    /// <summary>镜像预装 AppX 探测器（只读挂载 + 清单依赖解析 + 缓存）。</summary>
    public IAppxImageProbe AppxProbe { get; }

    /// <summary>镜像获取服务（单源下载、校验与缓存）。</summary>
    public IImageAcquisitionService ImageAcquisition { get; }

    /// <summary>多源选路获取服务（多候选探测、排序与自动切换）。</summary>
    public IRoutedImageAcquisitionService RoutedImageAcquisition { get; }

    /// <summary>镜像索引服务。</summary>
    public IImageIndexService ImageIndexes { get; }

    /// <summary>启动自检服务。</summary>
    public ISelfCheckService SelfCheck { get; }

    /// <summary>启动自检 UI 状态。</summary>
    public StartupSelfCheckViewModel StartupSelfCheck { get; }

    /// <summary>当前系统驱动备份服务（排除虚拟显示/虚拟网卡）。</summary>
    public DriverBackupService DriverBackup { get; }

    /// <summary>虚拟机环境探测器（命中后跳过全部驱动流程）。</summary>
    public VirtualMachineDetector VirtualMachine { get; }

    /// <summary>存储控制器（Intel VMD / AMD RAID）探测器。</summary>
    public StorageControllerProbe StorageControllers { get; }

    /// <summary>Windows Update 驱动更新查询服务。</summary>
    public WindowsUpdateDriverService WindowsUpdateDrivers { get; }

    /// <summary>驱动准备编排（虚拟机短路、阵列探测、备份与版本选择）。</summary>
    public DriverPreparationService DriverPreparation { get; }

    /// <summary>资源文案访问器。</summary>
    public StringResources Strings { get; }

    /// <summary>持久化设置服务。</summary>
    public SettingsService Settings { get; }

    /// <summary>主题运行时（壁纸/系统色取色、实时刷新）。</summary>
    public ThemeService Theme { get; }

    /// <summary>DNS 预设清单。</summary>
    public DnsPresetStore DnsPresets { get; }

    /// <summary>软件目录提供程序（由 manifests/software/catalog.yaml 驱动）。</summary>
    public ISoftwareCatalogProvider SoftwareCatalog { get; }

    /// <summary>软件安装计划生成器（依赖/随带/互斥/阶段排序）。</summary>
    public ISoftwarePlanner SoftwarePlanner { get; }

    /// <summary>软件安装服务；不内置安装包，均为下载后安装。</summary>
    public ISoftwareInstallService SoftwareInstall { get; }

    /// <summary>软件安装状态检测与卸载服务。</summary>
    public ISoftwareStatusService SoftwareStatus { get; }

    /// <summary>系统垃圾清理服务（由 manifests/cleanup/*.yaml 驱动；扫描只读、执行需确认、默认 dry-run）。</summary>
    public ISystemCleanupService SystemCleanup { get; }

    /// <summary>重装后「小工具」服务（由 manifests/tools/*.yaml 驱动）。</summary>
    public IToolService Tools { get; }

    /// <summary>家目录迁移服务（界面配置对话框与状态预填使用）。</summary>
    public ProfileRelocationService ProfileRelocation { get; }

    /// <summary>外部 HTTPS 链接启动器（官方页面/主题站跳转）。</summary>
    public IUrlLauncher UrlLauncher { get; }

    /// <summary>内置 Python 运行时（随程序分发的 embeddable Python，经 IProcessRunner 子进程隔离执行）。</summary>
    public IPythonRuntime Python { get; }

    /// <summary>离线注册表注入清单。</summary>
    public RegistryManifestStore RegistryManifests { get; }

    /// <summary>离线注册表注入服务。</summary>
    public OfflineRegistryService OfflineRegistry { get; }

    /// <summary>向导共享状态；不持久化源地址或凭据。</summary>
    public WizardSession Wizard { get; }

    /// <summary>部署草稿持久化（jobs\{jobId}\draft.json；向导与执行中心共用）。</summary>
    public DeploymentDraftStore DeploymentDrafts { get; }

    /// <summary>部署计划（dry-run）服务。</summary>
    public DeployPlanService DeployPlans { get; }

    /// <summary>PE 引导部署服务（计划生成与一次性 PE 引导注册/卸载/状态）。</summary>
    public PeDeployService PeDeploy { get; }

    /// <summary>FirPE 载体注入编排（探测、注入、回滚）。</summary>
    public IFirpeInjector FirpeInjector { get; }

    private int _pendingExecutionStart;
    private int _pendingImageSourceStep;
    private int _pendingPostDeploySoftwarePage;
    private string? _initialRoute;

    /// <summary>由确认页在用户确认“开始执行”后置位：进入执行中心时自动开始执行。</summary>
    public void RequestExecutionStart() => Interlocked.Exchange(ref _pendingExecutionStart, 1);

    /// <summary>消费一次性的自动开始请求；返回是否应自动开始。</summary>
    public bool ConsumeExecutionStart() => Interlocked.Exchange(ref _pendingExecutionStart, 0) == 1;

    /// <summary>由执行中心“更换镜像”置位：进入向导时直接打开镜像来源步骤。</summary>
    public void RequestImageSourceStep() => Interlocked.Exchange(ref _pendingImageSourceStep, 1);

    /// <summary>消费一次性的“打开镜像来源步骤”请求。</summary>
    public bool ConsumeImageSourceStep() => Interlocked.Exchange(ref _pendingImageSourceStep, 0) == 1;

    /// <summary>部署后首登启动时置位：软件安装页加载后应用快照勾选并弹出一次确认对话框。</summary>
    public void RequestPostDeploySoftwarePage() => Interlocked.Exchange(ref _pendingPostDeploySoftwarePage, 1);

    /// <summary>消费一次性的“部署后软件安装”请求；返回是否处于部署后模式。</summary>
    public bool ConsumePostDeploySoftwarePage() => Interlocked.Exchange(ref _pendingPostDeploySoftwarePage, 0) == 1;

    /// <summary>设置主窗口启动时的初始页面标识（如 software）；空白值视为未指定。</summary>
    public void SetInitialRoute(string? route)
        => Interlocked.Exchange(ref _initialRoute, string.IsNullOrWhiteSpace(route) ? null : route.Trim());

    /// <summary>消费一次性的初始页面标识；未指定时返回 null。</summary>
    public string? ConsumeInitialRoute() => Interlocked.Exchange(ref _initialRoute, null);

    /// <summary>按当前向导会话重新生成 unattend.xml 并写入会话（供一键闭环在 prepare 前调用）。</summary>
    /// <returns>是否成功与失败说明。</returns>
    public (bool Succeeded, string? Error) GenerateUnattendForSession()
    {
        OptimizationSelectionMaterializer.EnsureMaterialized(Wizard, AppContext.BaseDirectory);
        var review = new ReviewExportViewModel(
            Wizard,
            Strings,
            DnsPresets,
            RegistryManifests,
            OfflineRegistry,
            ProcessRunner,
            DeployPlans,
            Paths.DeployDirectory);
        return review.Generate() ? (true, null) : (false, review.StatusMessage);
    }

    private string ResolveAria2NextExecutable()
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "assets", "aria2", "aria2-next.exe");
        if (File.Exists(bundled))
        {
            return bundled;
        }

        var installed = Path.Combine(Paths.RootDirectory, "tools", "aria2-next", "aria2-next.exe");
        return File.Exists(installed) ? installed : bundled;
    }

    /// <summary>应用关闭时触发，用于取消仍在进行的启动初始化。</summary>
    public CancellationToken ShutdownRequested => _shutdownRequested.Token;

    /// <summary>登记启动初始化任务，关闭时会有界等待它结束再释放服务。</summary>
    /// <param name="task">启动任务。</param>
    public void TrackStartup(Task task)
    {
        ArgumentNullException.ThrowIfNull(task);
        Volatile.Write(ref _startupTask, task);
    }

    /// <summary>窗口关闭：取消启动初始化、未在复制暂存介质时清理缓存并释放服务；重复调用只清理一次。</summary>
    /// <param name="cancellationToken">关闭流程取消令牌（由关闭协调器控制超时）。</param>
    public Task ShutdownAsync(CancellationToken cancellationToken = default)
    {
        lock (_shutdownGate)
        {
            _shutdownTask ??= ShutdownCoreAsync(cancellationToken);
            return _shutdownTask;
        }
    }

    private async Task ShutdownCoreAsync(CancellationToken cancellationToken)
    {
        _shutdownRequested.Cancel();
        await WaitForStartupAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!PeDeploy.IsPreparingDeploymentMedia)
            {
                var cleanup = await Task.Run(
                    () => CacheCleanupService.Clear(Paths.CacheRoot),
                    cancellationToken).ConfigureAwait(false);
                await Logger.LogAsync(
                    LogEntry.Create(
                        cleanup.Succeeded ? LogLevel.Information : LogLevel.Warning,
                        "app.cache.cleared",
                        properties: new Dictionary<string, object?>
                        {
                            ["cacheRoot"] = Paths.CacheRoot,
                            ["succeeded"] = cleanup.Succeeded,
                            ["filesDeleted"] = cleanup.FilesDeleted,
                            ["bytesFreed"] = cleanup.BytesFreed,
                            ["error"] = cleanup.Error
                        }),
                    cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await Logger.LogAsync(
                    LogEntry.Create(
                        LogLevel.Information,
                        "app.cache.kept",
                        properties: new Dictionary<string, object?>
                        {
                            ["cacheRoot"] = Paths.CacheRoot,
                            ["reason"] = "preparing-media"
                        }),
                    cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 关闭超时/取消：不再等待缓存清理与收尾日志。
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // 退出清理失败不阻断关闭。
        }
        finally
        {
            Dispose();
        }
    }

    private async Task WaitForStartupAsync(CancellationToken cancellationToken)
    {
        var startup = Volatile.Read(ref _startupTask);
        if (startup.IsCompleted)
        {
            return;
        }

        try
        {
            await startup.WaitAsync(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is TimeoutException or OperationCanceledException or IOException
                or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // 启动任务未能及时收尾时仍继续释放服务，避免退出卡死。
        }
    }

    /// <summary>释放文件日志、主题运行时与 HTTP 客户端；重复调用安全。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Theme.Dispose();
        (Python as IDisposable)?.Dispose();
        _fileLogSink.Dispose();
        _httpClient.Dispose();
    }
}
