using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DesktopOps.App.Services;
using DesktopOps.Core.Images;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Images;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.ViewModels;

/// <summary>向导第 1 步：配置镜像源并获取、校验、缓存镜像。</summary>
public sealed partial class ImageSourceStepViewModel : ObservableObject, IDisposable
{
    private static readonly ImageSourceKindOption[] KindOptions =
    [
        new(
            ImageSourceKind.LocalFile,
            "本地文件",
            "从本机磁盘读取；可用“浏览…”选择 WIM/ESD/ISO，ISO 会自动挂载、定位安装映像并自动缓存校验。",
            @"C:\images\install.wim"),
        new(
            ImageSourceKind.SmbShare,
            "SMB / UNC 共享",
            "从 \\\\server\\share 读取；使用当前 Windows 身份，不保存共享凭据。",
            @"\\server\share\install.wim"),
        new(
            ImageSourceKind.Http,
            "HTTP(S) 下载",
            "匿名下载，支持 Range 断点续传，大文件自动多线程分段加速；URL 中不得包含用户名或密码。",
            "https://服务器地址/路径/install.wim"),
        new(
            ImageSourceKind.Ed2k,
            "ED2K 链接",
            "粘贴 ed2k://|file|文件名|大小|哈希|/ 链接；可同时粘贴同镜像的磁力链接（每行一条），工具会自动探测各源并选择最佳路线，无进度时自动切换。",
            "ed2k://|file|镜像文件名.iso|文件字节数|32位哈希|/"),
        new(
            ImageSourceKind.BitTorrent,
            "BitTorrent / 磁力链接",
            "粘贴 magnet:?xt=urn:btih:... 磁力链接，或浏览/填写 .torrent 文件；可与 ED2K 链接同时填写（每行一条）自动多源选路与失败切换。仅支持单文件资源。",
            "magnet:?xt=urn:btih:40位十六进制信息哈希&dn=镜像文件名.iso")
    ];

    private readonly IImageAcquisitionService _acquisition;
    private readonly IRoutedImageAcquisitionService? _routedAcquisition;
    private readonly WizardSession _session;
    private readonly IStructuredLogger? _logger;
    private readonly IProgress<ImageTransferProgress> _progress;
    private readonly IsoMediaMounter? _isoMedia;
    private readonly ProcessorProbe? _processorProbe;
    private CancellationTokenSource? _cancellation;
    private CancellationTokenSource? _autoStartDebounce;
    private bool _autoKindSwitch;
    private string? _mountedIsoPath;
    private string? _mountedIsoRoot;
    private string? _osWarning;
    private bool _cpuWarningIssued;
    private bool _initializing;
    private bool _nextAcquireIsAuto;
    private bool _currentAcquireIsAuto;
    private bool _restartPending;
    private int _activeCandidateCount;

    [ObservableProperty]
    public partial ImageSourceKindOption SelectedSourceKind { get; set; }

    [ObservableProperty]
    public partial string Location { get; set; }

    [ObservableProperty]
    public partial string ExpectedSha256 { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyPropertyChangedFor(nameof(BusyVisibility))]
    [NotifyPropertyChangedFor(nameof(ProgressVisibility))]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string StatusMessage { get; set; }

    [ObservableProperty]
    public partial InfoBarSeverity StatusSeverity { get; set; }

    [ObservableProperty]
    public partial bool IsStatusOpen { get; set; }

    [ObservableProperty]
    public partial double ProgressPercent { get; set; }

    [ObservableProperty]
    public partial bool ProgressIsIndeterminate { get; set; }

    [ObservableProperty]
    public partial string ProgressText { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AcquiredVisibility))]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    public partial string AcquiredSummary { get; set; }

    [ObservableProperty]
    public partial string AcquiredHashText { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RoutePlanVisibility))]
    public partial string RoutePlanText { get; set; }

    /// <summary>创建第 1 步显示模型。</summary>
    /// <param name="acquisition">镜像获取服务。</param>
    /// <param name="dispatcherQueue">UI 线程调度队列。</param>
    /// <param name="session">向导共享状态。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    /// <param name="isoMedia">ISO 挂载器（可选；为 null 时浏览 ISO 将提示不支持）。</param>
    /// <param name="processorProbe">本机处理器探针（可选；用于锐龙 / 酷睿 8 代+ 的旧版 Windows 弹窗）。</param>
    /// <param name="routedAcquisition">多源选路获取服务（可选；多行链接时需要）。</param>
    public ImageSourceStepViewModel(
        IImageAcquisitionService acquisition,
        DispatcherQueue dispatcherQueue,
        WizardSession session,
        IStructuredLogger? logger = null,
        IsoMediaMounter? isoMedia = null,
        ProcessorProbe? processorProbe = null,
        IRoutedImageAcquisitionService? routedAcquisition = null)
    {
        ArgumentNullException.ThrowIfNull(acquisition);
        ArgumentNullException.ThrowIfNull(dispatcherQueue);
        ArgumentNullException.ThrowIfNull(session);
        _acquisition = acquisition;
        _routedAcquisition = routedAcquisition;
        _session = session;
        _logger = logger;
        _isoMedia = isoMedia;
        _processorProbe = processorProbe;
        _progress = new UiProgress<ImageTransferProgress>(dispatcherQueue, ApplyProgress);

        _initializing = true;
        try
        {
            SelectedSourceKind = KindOptions[0];
            Location = string.Empty;
            ExpectedSha256 = string.Empty;
            StatusMessage = string.Empty;
            StatusSeverity = InfoBarSeverity.Informational;
            ProgressIsIndeterminate = true;
            ProgressText = string.Empty;
            AcquiredSummary = string.Empty;
            AcquiredHashText = string.Empty;
            RoutePlanText = string.Empty;

            if (session.AcquiredImage is { } acquired)
            {
                SelectedSourceKind = KindOptions.First(option => option.Kind == acquired.SourceKind);
                // HTTP 显示文本已去除查询参数，不能直接作为再次下载的地址，因此不回填。
                if (acquired.SourceKind != ImageSourceKind.Http)
                {
                    Location = acquired.SourceDisplay;
                }

                AcquiredSummary = BuildAcquiredSummary(acquired);
                AcquiredHashText = BuildAcquiredHashText(acquired);
                SetStatus(
                    InfoBarSeverity.Success,
                    "本次会话已获取该镜像，可直接进入下一步；修改源或地址将重新获取。");
            }
        }
        finally
        {
            _initializing = false;
        }
    }

    /// <summary>源类型选项。</summary>
    public IReadOnlyList<ImageSourceKindOption> SourceKinds { get; } = KindOptions;

    /// <summary>地址格式提示。</summary>
    public string Placeholder => SelectedSourceKind.Placeholder;

    /// <summary>当前源类型说明。</summary>
    public string KindDescription => SelectedSourceKind.Description;

    /// <summary>缓存根目录。</summary>
    public string CacheRoot => _acquisition.CacheRoot;

    /// <summary>当前是否空闲。</summary>
    public bool IsNotBusy => !IsBusy;

    /// <summary>浏览按钮可见性：本地文件与 BitTorrent（选择 .torrent）支持文件选择。</summary>
    public Visibility BrowseVisibility
        => SelectedSourceKind.Kind is ImageSourceKind.LocalFile or ImageSourceKind.BitTorrent
            ? Visibility.Visible
            : Visibility.Collapsed;

    /// <summary>获取中状态可见性。</summary>
    public Visibility BusyVisibility => IsBusy ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>进度区域可见性。</summary>
    public Visibility ProgressVisibility => IsBusy ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>已获取摘要可见性。</summary>
    public Visibility AcquiredVisibility
        => !string.IsNullOrEmpty(AcquiredSummary) ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>选路结果可见性。</summary>
    public Visibility RoutePlanVisibility
        => string.IsNullOrWhiteSpace(RoutePlanText) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>是否可以进入下一步。</summary>
    public bool CanGoNext => _session.AcquiredImage is not null && !IsBusy;

    /// <summary>获取并校验镜像；取消后保留断点。</summary>
    /// <returns>执行任务。</returns>
    [RelayCommand]
    private async Task AcquireAsync()
    {
        if (IsBusy)
        {
            return;
        }

        var isAutoStart = _nextAcquireIsAuto;
        _nextAcquireIsAuto = false;
        _currentAcquireIsAuto = isAutoStart;
        var expectedSha256 = ExpectedSha256.Trim();
        var parsed = ImageSourceBatchParser.Parse(Location, SelectedSourceKind.Kind, expectedSha256);
        if (!parsed.Succeeded)
        {
            _currentAcquireIsAuto = false;
            _activeCandidateCount = 0;
            SetStatus(InfoBarSeverity.Warning, string.Join(" ", parsed.Errors));
            return;
        }

        _activeCandidateCount = parsed.Candidates.Count;
        var singleSource = parsed.Candidates.Count == 1
            ? new ImageSourceDescriptor(
                parsed.Candidates[0].Kind,
                parsed.Candidates[0].Location,
                expectedSha256)
            : null;
        if (singleSource is null && _routedAcquisition is null)
        {
            _currentAcquireIsAuto = false;
            _activeCandidateCount = 0;
            SetStatus(InfoBarSeverity.Warning, "当前版本不支持多源选路，请只填写一个源地址。");
            return;
        }

        // 本地直选的 WIM/ESD 在传输前先做版本检测：XP 及更早直接拒绝，Vista/7/8/8.1 记录处理器兼容警告。
        if (singleSource?.Kind == ImageSourceKind.LocalFile)
        {
            var localInfo = WimOsVersionReader.TryRead(singleSource.Location);
            if (localInfo is { IsUnsupportedLegacy: true })
            {
                _currentAcquireIsAuto = false;
                _activeCandidateCount = 0;
                SetStatus(InfoBarSeverity.Error, localInfo.UnsupportedInstallMessage);
                return;
            }

            if (localInfo?.CpuWarningMessage is { } localWarning)
            {
                _osWarning = localWarning;
            }

            if (localInfo is not null)
            {
                await CheckLegacyOsCpuAsync(localInfo).ConfigureAwait(true);
            }
        }

        var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        IsBusy = true;
        RoutePlanText = string.Empty;
        ProgressIsIndeterminate = true;
        ProgressPercent = 0;
        ProgressText = "正在准备传输…";
        SetStatus(InfoBarSeverity.Informational, "正在获取镜像；大文件可能需要较长时间。");

        try
        {
            var image = singleSource is not null
                ? await _acquisition.AcquireAsync(singleSource, _progress, cancellation.Token)
                : await _routedAcquisition!.AcquireAsync(
                    new ImageSourceBatch(parsed.Candidates, expectedSha256),
                    _progress,
                    cancellation.Token);

            // 对缓存文件再检测一次：覆盖 SMB/HTTP 来源，并确保任何入口都无法绕过 XP 拒绝。
            var cachedInfo = Path.GetExtension(image.FilePath).Equals(".iso", StringComparison.OrdinalIgnoreCase)
                ? await ReadCachedIsoOsInfoAsync(image.FilePath, cancellation.Token).ConfigureAwait(true)
                : WimOsVersionReader.TryRead(image.FilePath);
            if (cachedInfo is { IsUnsupportedLegacy: true })
            {
                SetStatus(InfoBarSeverity.Error, cachedInfo.UnsupportedInstallMessage);
                return;
            }

            _osWarning ??= cachedInfo?.CpuWarningMessage;
            if (cachedInfo is not null)
            {
                await CheckLegacyOsCpuAsync(cachedInfo).ConfigureAwait(true);
            }

            _session.AcquiredImage = image;
            _session.ImageOs = cachedInfo;
            _session.SelectedIndex = null;
            _session.LastAppxProbe = null;
            AcquiredSummary = BuildAcquiredSummary(image);
            AcquiredHashText = BuildAcquiredHashText(image);
            var acquiredMessage = image.Deduplicated
                ? "已在缓存中找到相同 SHA256 的镜像。"
                : "镜像已获取并通过 SHA256 校验。";
            SetStatus(
                _osWarning is null ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
                _osWarning is null ? acquiredMessage : $"{_osWarning} {acquiredMessage}");
            ImageAcquired?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException)
        {
            SetStatus(InfoBarSeverity.Warning, "已取消。已传输的部分保留在缓存中，再次使用相同源可续传。");
        }
        catch (ImageAcquisitionException exception)
        {
            SetStatus(InfoBarSeverity.Error, exception.Message);
        }
        catch (IsoMediaException exception)
        {
            SetStatus(InfoBarSeverity.Error, exception.Message);
            await LogFailureAsync(exception.Message).ConfigureAwait(true);
        }
        catch (NotSupportedException exception)
        {
            SetStatus(InfoBarSeverity.Error, exception.Message);
            await LogFailureAsync(exception.Message).ConfigureAwait(true);
        }
        catch (ArgumentException exception)
        {
            SetStatus(InfoBarSeverity.Warning, exception.Message);
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or HttpRequestException
                or NotSupportedException)
        {
            SetStatus(InfoBarSeverity.Error, "获取失败，请检查源地址、访问权限和缓存目录。");
            await LogFailureAsync(exception.Message).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // 获取失败必须显示在界面上，不能让异步命令把异常抛到 UI 线程之外
        catch (Exception exception)
        {
            SetStatus(InfoBarSeverity.Error, $"获取失败：{exception.Message}");
            await LogFailureAsync(exception.Message).ConfigureAwait(true);
        }
#pragma warning restore CA1031
        finally
        {
            cancellation.Dispose();
            if (ReferenceEquals(_cancellation, cancellation))
            {
                _cancellation = null;
            }

            IsBusy = false;
            _currentAcquireIsAuto = false;
            _activeCandidateCount = 0;
            if (_restartPending && !IsDisposed)
            {
                _restartPending = false;
                _nextAcquireIsAuto = true;
                _ = AcquireAsync();
            }
        }
    }

    private async Task<ImageOsInfo?> ReadCachedIsoOsInfoAsync(
        string isoPath,
        CancellationToken cancellationToken)
    {
        if (_isoMedia is null)
        {
            throw new NotSupportedException("当前版本不支持 ISO 挂载，请直接选择 WIM/ESD 镜像。");
        }

        var mounted = await _isoMedia.MountAndLocateAsync(isoPath, cancellationToken).ConfigureAwait(true);
        try
        {
            return mounted.OsInfo;
        }
        finally
        {
            try
            {
                await _isoMedia.DismountAsync(mounted.IsoPath, CancellationToken.None).ConfigureAwait(true);
            }
            catch (IsoMediaException exception)
            {
                await LogUnmountFailureAsync(mounted.IsoPath, exception.Message).ConfigureAwait(true);
            }
        }
    }

    /// <summary>应用文件选择器结果；选择 ISO 时自动挂载并定位 sources\install.wim 或 install.esd。</summary>
    /// <param name="pickedPath">已选择的本地文件完整路径。</param>
    /// <returns>执行任务。</returns>
    public async Task ApplyPickedPathAsync(string pickedPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pickedPath);
        if (IsBusy)
        {
            return;
        }

        var extension = Path.GetExtension(pickedPath);
        if (extension.Equals(".torrent", StringComparison.OrdinalIgnoreCase))
        {
            var torrentOption = KindOptions.First(item => item.Kind == ImageSourceKind.BitTorrent);
            if (SelectedSourceKind.Kind != ImageSourceKind.BitTorrent)
            {
                SelectedSourceKind = torrentOption;
            }

            Location = pickedPath;
            return;
        }

        if (SelectedSourceKind.Kind != ImageSourceKind.LocalFile)
        {
            SelectedSourceKind = KindOptions[0];
        }

        var isIso = extension.Equals(".iso", StringComparison.OrdinalIgnoreCase);
        if (!isIso)
        {
            await UnmountMountedIsoAsync().ConfigureAwait(true);
            Location = pickedPath;
            if (!await ShowLocalImageVersionStatusAsync(pickedPath).ConfigureAwait(true))
            {
                return;
            }

            _nextAcquireIsAuto = true;
            await AcquireAsync().ConfigureAwait(true);
            return;
        }

        if (_isoMedia is null)
        {
            SetStatus(InfoBarSeverity.Error, "当前版本不支持 ISO 挂载，请直接选择 install.wim 或 install.esd。");
            return;
        }

        var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        IsBusy = true;
        ProgressIsIndeterminate = true;
        ProgressPercent = 0;
        ProgressText = "正在挂载 ISO 并查找安装映像…";
        SetStatus(InfoBarSeverity.Informational, "正在挂载 ISO；首次挂载可能需要几秒钟。");

        var located = false;
        try
        {
            await UnmountMountedIsoAsync().ConfigureAwait(true);
            _osWarning = null;
            var result = await _isoMedia.MountAndLocateAsync(pickedPath, cancellation.Token)
                .ConfigureAwait(true);
            _mountedIsoPath = result.IsoPath;
            _mountedIsoRoot = result.DriveRoot;
            _osWarning = result.OsWarning;
            if (result.OsInfo is not null)
            {
                await CheckLegacyOsCpuAsync(result.OsInfo).ConfigureAwait(true);
            }
            Location = result.InstallImagePath;
            located = true;
            var locatedMessage =
                $"已挂载 {Path.GetFileName(result.IsoPath)} 并定位到 {result.InstallImagePath}；正在自动复制到本地缓存并校验 SHA256。";
            SetStatus(
                result.OsWarning is null ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
                result.OsWarning is null ? locatedMessage : $"{result.OsWarning} {locatedMessage}");
        }
        catch (OperationCanceledException)
        {
            SetStatus(InfoBarSeverity.Warning, "已取消挂载。");
        }
        catch (IsoMediaException exception)
        {
            SetStatus(InfoBarSeverity.Error, exception.Message);
            await LogFailureAsync(exception.Message).ConfigureAwait(true);
        }
        catch (ArgumentException exception)
        {
            SetStatus(InfoBarSeverity.Warning, exception.Message);
        }
        finally
        {
            cancellation.Dispose();
            if (ReferenceEquals(_cancellation, cancellation))
            {
                _cancellation = null;
            }

            ProgressText = string.Empty;
            IsBusy = false;
        }

        if (located)
        {
            // ISO 挂载并定位成功后自动缓存镜像，用户无需再点“获取并校验”；传输中可随时取消。
            await AcquireAsync().ConfigureAwait(true);
        }
    }

    /// <summary>取消当前获取；断点文件保留。</summary>
    [RelayCommand]
    private void CancelAcquire()
    {
        _cancellation?.Cancel();
    }

    /// <summary>释放取消源并卸载本页挂载的 ISO；页面卸载时调用，不影响再次进入向导。</summary>
    public void Dispose()
    {
        IsDisposed = true;
        _autoStartDebounce?.Cancel();
        _autoStartDebounce?.Dispose();
        _autoStartDebounce = null;
        var cancellation = _cancellation;
        _cancellation = null;
        cancellation?.Cancel();
        cancellation?.Dispose();
        if (_mountedIsoPath is not null)
        {
            _ = UnmountMountedIsoAsync();
        }
    }

    /// <summary>浏览选择本地 WIM/ESD 后立即做版本检测并显示提示（含处理器兼容弹窗）；无法继续时返回 false。</summary>
    private async Task<bool> ShowLocalImageVersionStatusAsync(string pickedPath)
    {
        var extension = Path.GetExtension(pickedPath);
        if (!extension.Equals(".wim", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".esd", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var info = WimOsVersionReader.TryRead(pickedPath);
        if (info is { IsUnsupportedLegacy: true })
        {
            SetStatus(InfoBarSeverity.Error, info.UnsupportedInstallMessage);
            return false;
        }

        if (info?.CpuWarningMessage is { } warning)
        {
            _osWarning = warning;
            SetStatus(InfoBarSeverity.Warning, $"{warning} 如确认继续，将自动获取并校验；如不需要可点击“取消”。");
        }

        if (info is not null)
        {
            await CheckLegacyOsCpuAsync(info).ConfigureAwait(true);
        }

        return true;
    }

    /// <summary>检测本机处理器：锐龙 / 酷睿 8 代+ 且镜像为 Windows 7/8/8.1 时请求弹窗（每次选择只提示一次）。</summary>
    private async Task CheckLegacyOsCpuAsync(ImageOsInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        if (_processorProbe is null || _cpuWarningIssued || !info.IsLegacyWindowsPlatform)
        {
            return;
        }

        ProcessorCompatibility? processor;
        try
        {
            processor = await _processorProbe.TryGetAsync().ConfigureAwait(true);
        }
        catch (Exception exception) when (
            exception is System.ComponentModel.Win32Exception or IOException)
        {
            return;
        }

        if (processor is not { LacksLegacyWindowsDrivers: true })
        {
            return;
        }

        _cpuWarningIssued = true;
        LegacyOsCpuWarningRequested?.Invoke(
            this,
            new LegacyOsCpuWarning(processor.LegacyWindowsInstallWarning(info)));
    }

    /// <summary>旧版 Windows（7/8/8.1）镜像 + 锐龙 / 酷睿 8 代及以上处理器时请求页面弹窗。</summary>
    public event EventHandler<LegacyOsCpuWarning>? LegacyOsCpuWarningRequested;

    /// <summary>镜像获取并通过校验后触发（页面据此自动进入下一步选择系统版本）。</summary>
    public event EventHandler? ImageAcquired;

    partial void OnSelectedSourceKindChanged(ImageSourceKindOption value)
    {
        ArgumentNullException.ThrowIfNull(value);
        OnPropertyChanged(nameof(Placeholder));
        OnPropertyChanged(nameof(KindDescription));
        OnPropertyChanged(nameof(BrowseVisibility));
        if (!_autoKindSwitch)
        {
            InvalidateAcquired();
        }
    }

    partial void OnLocationChanged(string value)
    {
        if (!_autoKindSwitch)
        {
            InvalidateAcquired();
        }

        TryDetectAndAutoDownload(value);
    }

    partial void OnExpectedSha256Changed(string value) => InvalidateAcquired();

    private void TryDetectAndAutoDownload(string value)
    {
        if (_initializing || string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        var kind = DetectFirstP2PKind(value);
        if (kind is null)
        {
            return;
        }

        if (IsBusy)
        {
            // 自动下载启动时用户又粘贴了备用链接：取消当前自动任务并按完整多源重新选路。
            if (_currentAcquireIsAuto && !_restartPending)
            {
                var parsed = ImageSourceBatchParser.Parse(value, SelectedSourceKind.Kind, ExpectedSha256.Trim());
                if (parsed.Succeeded && parsed.Candidates.Count > Math.Max(1, _activeCandidateCount))
                {
                    _restartPending = true;
                    _cancellation?.Cancel();
                }
            }

            return;
        }

        if (SelectedSourceKind.Kind != kind.Value)
        {
            var option = KindOptions.FirstOrDefault(item => item.Kind == kind.Value);
            if (option is null)
            {
                return;
            }

            _autoKindSwitch = true;
            try
            {
                SelectedSourceKind = option;
            }
            finally
            {
                _autoKindSwitch = false;
            }

            InvalidateAcquired();
        }

        var pending = _autoStartDebounce;
        _autoStartDebounce = new CancellationTokenSource();
        pending?.Cancel();
        pending?.Dispose();
        _ = AutoStartAfterDebounceAsync(value.Trim(), _autoStartDebounce.Token);
    }

    private static ImageSourceKind? DetectFirstP2PKind(string text)
    {
        foreach (var line in text.Replace((char)13, (char)10).Split((char)10))
        {
            var kind = P2PLinkParser.DetectKind(line.Trim());
            if (kind is not null)
            {
                return kind;
            }
        }

        return null;
    }

    private async Task AutoStartAfterDebounceAsync(string link, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(1200, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (cancellationToken.IsCancellationRequested || IsBusy || IsDisposed)
        {
            return;
        }

        if (!string.Equals(link, Location.Trim(), StringComparison.Ordinal))
        {
            return;
        }

        var parsed = ImageSourceBatchParser.Parse(link, SelectedSourceKind.Kind, ExpectedSha256.Trim());
        if (!parsed.Succeeded)
        {
            return;
        }

        _nextAcquireIsAuto = true;
        await AcquireAsync().ConfigureAwait(true);
    }

    /// <summary>页面释放后阻止防抖自动下载继续触发。</summary>
    public bool IsDisposed { get; private set; }

    private void InvalidateAcquired()
    {
        if (_initializing)
        {
            return;
        }

        MaybeUnmountIso();
        _osWarning = null;
        _cpuWarningIssued = false;

        if (_session.AcquiredImage is null && string.IsNullOrEmpty(AcquiredSummary))
        {
            return;
        }

        _session.AcquiredImage = null;
        _session.ImageOs = null;
        _session.SelectedIndex = null;
        _session.LastAppxProbe = null;
        AcquiredSummary = string.Empty;
        AcquiredHashText = string.Empty;
        IsStatusOpen = false;
        StatusMessage = string.Empty;
        OnPropertyChanged(nameof(CanGoNext));
    }

    private void MaybeUnmountIso()
    {
        if (IsBusy || _mountedIsoPath is null)
        {
            return;
        }

        if (_mountedIsoRoot is not null
            && Location.Trim().StartsWith(_mountedIsoRoot, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _ = UnmountMountedIsoAsync();
    }

    private async Task UnmountMountedIsoAsync()
    {
        var isoPath = _mountedIsoPath;
        _mountedIsoPath = null;
        _mountedIsoRoot = null;
        if (isoPath is null || _isoMedia is null)
        {
            return;
        }

        try
        {
            await _isoMedia.DismountAsync(isoPath, CancellationToken.None).ConfigureAwait(true);
        }
        catch (IsoMediaException exception)
        {
            await LogUnmountFailureAsync(isoPath, exception.Message).ConfigureAwait(true);
        }
    }

    private void ApplyProgress(ImageTransferProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        ProgressText = progress.Percent is double percent
            ? string.Format(
                CultureInfo.CurrentCulture,
                "{0}：{1} / {2}（{3:F0}%）",
                progress.Stage,
                DisplayFormat.Bytes(progress.BytesTransferred),
                DisplayFormat.Bytes(progress.TotalBytes!.Value),
                percent)
            : string.Format(
                CultureInfo.CurrentCulture,
                "{0}：{1}",
                progress.Stage,
                DisplayFormat.Bytes(progress.BytesTransferred));

        if (progress.Percent is double value)
        {
            ProgressIsIndeterminate = false;
            ProgressPercent = value;
        }
        else
        {
            ProgressIsIndeterminate = true;
        }

        if (!string.IsNullOrWhiteSpace(progress.Message))
        {
            ProgressText = $"{ProgressText} · {progress.Message}";
        }

        if (string.Equals(progress.Stage, "选路", StringComparison.Ordinal)
            && progress.Message is not null
            && progress.Message.StartsWith("选路结果", StringComparison.Ordinal))
        {
            RoutePlanText = progress.Message;
        }
    }

    private static string BuildAcquiredSummary(CachedImage image)
        => string.Format(
            CultureInfo.CurrentCulture,
            "{0} · {1}{2}",
            image.FileName,
            DisplayFormat.Bytes(image.SizeBytes),
            image.Deduplicated ? " · 缓存命中，已复用" : string.Empty);

    private static string BuildAcquiredHashText(CachedImage image)
        => string.Format(
            CultureInfo.CurrentCulture,
            "SHA256：{0}\n来源：{1}",
            image.Sha256,
            image.SourceDisplay);

    private void SetStatus(InfoBarSeverity severity, string message)
    {
        StatusSeverity = severity;
        StatusMessage = message;
        IsStatusOpen = message.Length > 0;
    }

    private Task LogFailureAsync(string message)
        => _logger?.LogAsync(
            LogEntry.Create(LogLevel.Error, "wizard.image_source.failed", properties: null, exception: message),
            CancellationToken.None) ?? Task.CompletedTask;

    private Task LogUnmountFailureAsync(string isoPath, string message)
        => _logger?.LogAsync(
            LogEntry.Create(
                LogLevel.Warning,
                "wizard.image_source.unmount_failed",
                properties: new Dictionary<string, object?> { ["isoPath"] = isoPath },
                exception: message),
            CancellationToken.None) ?? Task.CompletedTask;
}

/// <summary>旧版 Windows 镜像 + 新平台处理器的兼容提示事件参数。</summary>
/// <param name="Message">面向用户的提示文本。</param>
public sealed record LegacyOsCpuWarning(string Message);
