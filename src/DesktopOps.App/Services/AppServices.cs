using System.Net.Http;
using DesktopOps.App.ViewModels;
using DesktopOps.Core.Images;
using DesktopOps.Core.Logging;
using DesktopOps.Core.SelfCheck;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Desktop;
using DesktopOps.Infrastructure.Dism;
using DesktopOps.Infrastructure.Images;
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
using Microsoft.UI.Dispatching;

namespace DesktopOps.App.Services;

/// <summary>应用的组合根：创建日志、服务与共享 UI 状态。</summary>
public sealed class AppServices : IDisposable
{
    private readonly JsonLineFileLogSink _fileLogSink;
    private readonly HttpClient _httpClient;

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
        DismService = new DismService(ProcessRunner, logger: Logger);
        AppxProbe = new DismAppxImageProbe(
            ProcessRunner,
            Path.Combine(Paths.CacheRoot, "appx-probe"),
            Path.Combine(Paths.RootDirectory, "temp"),
            Logger);
        ImageAcquisition = new ImageAcquisitionService(
            new ImageCacheOptions { CacheRoot = Paths.CacheRoot },
            _httpClient,
            Logger);
        ImageIndexes = new WimImageIndexService(DismService, Logger);
        SelfCheck = new SelfCheckService(new WindowsSelfCheckProbe(), Logger);
        StartupSelfCheck = new StartupSelfCheckViewModel(
            SelfCheck,
            new SelfCheckOptions(Paths.CacheRoot, Paths.LogDirectory),
            Logger);
        Strings = new StringResources();
        Settings = new SettingsService(new JsonSettingsStore(Paths.SettingsFilePath, Logger));
        Theme = new ThemeService(new DesktopWallpaperSampler(), Settings, Logger, dispatcherQueue);
        var manifestDirectory = Path.Combine(AppContext.BaseDirectory, "manifests");
        DnsPresets = new DnsPresetStore(Path.Combine(manifestDirectory, "dns-presets.json"), Logger);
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
        PeDeploy = new PeDeployService(Wizard, Paths, ProcessRunner, FirpeInjector, Logger, Settings, isoMounter);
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

    /// <summary>本机处理器探测（旧版 Windows 镜像的处理器兼容提示）。</summary>
    public ProcessorProbe Processor { get; }

    /// <summary>本机硬件平台探测（服务器镜像安装前的处理器/主板复核）。</summary>
    public ServerHardwareProbe ServerHardware { get; }

    /// <summary>DISM 服务。</summary>
    public IDismService DismService { get; }

    /// <summary>镜像预装 AppX 探测器（只读挂载 + 清单依赖解析 + 缓存）。</summary>
    public IAppxImageProbe AppxProbe { get; }

    /// <summary>镜像获取服务。</summary>
    public IImageAcquisitionService ImageAcquisition { get; }

    /// <summary>镜像索引服务。</summary>
    public IImageIndexService ImageIndexes { get; }

    /// <summary>启动自检服务。</summary>
    public ISelfCheckService SelfCheck { get; }

    /// <summary>启动自检 UI 状态。</summary>
    public StartupSelfCheckViewModel StartupSelfCheck { get; }

    /// <summary>资源文案访问器。</summary>
    public StringResources Strings { get; }

    /// <summary>持久化设置服务。</summary>
    public SettingsService Settings { get; }

    /// <summary>主题运行时（壁纸/系统色取色、实时刷新）。</summary>
    public ThemeService Theme { get; }

    /// <summary>DNS 预设清单。</summary>
    public DnsPresetStore DnsPresets { get; }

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

    /// <summary>由确认页在用户确认“开始执行”后置位：进入执行中心时自动开始执行。</summary>
    public void RequestExecutionStart() => Interlocked.Exchange(ref _pendingExecutionStart, 1);

    /// <summary>消费一次性的自动开始请求；返回是否应自动开始。</summary>
    public bool ConsumeExecutionStart() => Interlocked.Exchange(ref _pendingExecutionStart, 0) == 1;

    /// <summary>按当前向导会话重新生成 unattend.xml 并写入会话（供一键闭环在 prepare 前调用）。</summary>
    /// <returns>是否成功与失败说明。</returns>
    public (bool Succeeded, string? Error) GenerateUnattendForSession()
    {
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

    /// <summary>释放文件日志、主题运行时与 HTTP 客户端。</summary>
    public void Dispose()
    {
        Theme.Dispose();
        _fileLogSink.Dispose();
        _httpClient.Dispose();
    }
}
