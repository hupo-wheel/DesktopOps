using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DesktopOps.App.Services;
using DesktopOps.Core.Images;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Dism;
using DesktopOps.Infrastructure.Images;
using DesktopOps.Infrastructure.Imaging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.ViewModels;

/// <summary>向导第 2 步：枚举并选择 WIM/ESD 映像索引。</summary>
public sealed partial class ImageSelectionStepViewModel : ObservableObject
{
    private readonly IImageIndexService _indexService;
    private readonly WizardSession _session;
    private readonly IStructuredLogger? _logger;
    private readonly ServerHardwareProbe? _hardwareProbe;
    private readonly IAppxImageProbe? _appxProbe;
    private readonly IHostEditionProbe? _hostEditionProbe;
    private int _scanGeneration;
    private bool _suppressSelectionScan;
    private bool _disposed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyPropertyChangedFor(nameof(ProgressVisibility))]
    [NotifyPropertyChangedFor(nameof(EmptyVisibility))]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    public partial ImageIndexItemViewModel? SelectedIndex { get; set; }

    /// <summary>是否正在解析镜像并扫描预装应用（完成前不进入下一步）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    [NotifyPropertyChangedFor(nameof(AppxScanProgressVisibility))]
    public partial bool IsAppxScanning { get; set; }

    /// <summary>解析阶段预装应用扫描提示。</summary>
    [ObservableProperty]
    public partial string AppxScanMessage { get; set; }

    /// <summary>解析阶段预装应用扫描提示级别。</summary>
    [ObservableProperty]
    public partial InfoBarSeverity AppxScanSeverity { get; set; } = InfoBarSeverity.Informational;

    /// <summary>解析阶段预装应用扫描提示条是否显示。</summary>
    [ObservableProperty]
    public partial bool IsAppxScanOpen { get; set; }

    /// <summary>版本推荐与主机探测结果提示。</summary>
    [ObservableProperty]
    public partial string RecommendationMessage { get; set; }

    /// <summary>版本推荐提示条是否显示。</summary>
    [ObservableProperty]
    public partial bool IsRecommendationOpen { get; set; }

    /// <summary>版本推荐提示级别。</summary>
    [ObservableProperty]
    public partial InfoBarSeverity RecommendationSeverity { get; set; } = InfoBarSeverity.Informational;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStatusOpen))]
    public partial string StatusMessage { get; set; }

    [ObservableProperty]
    public partial InfoBarSeverity StatusSeverity { get; set; }

    [ObservableProperty]
    public partial string SelectionSummary { get; set; }

    [ObservableProperty]
    public partial string IndexCountText { get; set; }

    /// <summary>创建第 2 步显示模型。</summary>
    /// <param name="indexService">镜像索引服务。</param>
    /// <param name="session">向导共享状态。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    /// <param name="hardwareProbe">本机硬件平台探针（可选；用于服务器镜像的平台复核）。</param>
    /// <param name="appxProbe">预装 AppX 探测器（可选；用户确认版本后只读扫描预装应用并缓存）。</param>
    /// <param name="hostEditionProbe">本机主板/固件许可证探测器（可选；用于默认版本推荐）。</param>
    public ImageSelectionStepViewModel(
        IImageIndexService indexService,
        WizardSession session,
        IStructuredLogger? logger = null,
        ServerHardwareProbe? hardwareProbe = null,
        IAppxImageProbe? appxProbe = null,
        IHostEditionProbe? hostEditionProbe = null)
    {
        ArgumentNullException.ThrowIfNull(indexService);
        ArgumentNullException.ThrowIfNull(session);
        _indexService = indexService;
        _session = session;
        _logger = logger;
        _hardwareProbe = hardwareProbe;
        _appxProbe = appxProbe;
        _hostEditionProbe = hostEditionProbe;
        StatusMessage = string.Empty;
        StatusSeverity = InfoBarSeverity.Informational;
        SelectionSummary = "尚未选择映像索引。";
        IndexCountText = "尚未读取索引。";
        AppxScanMessage = string.Empty;
        RecommendationMessage = string.Empty;
    }

    /// <summary>索引列表。</summary>
    public ObservableCollection<ImageIndexItemViewModel> Indexes { get; } = [];

    /// <summary>当前镜像是否为 Windows Server（决定自动选择数据中心版与平台复核）。</summary>
    public bool IsServerImage { get; private set; }

    /// <summary>当前镜像是否为 LTSC / LTSB 长期服务版（跳过本机数字许可证检测，默认选 LTSC 企业版）。</summary>
    public bool IsLtscImage { get; private set; }

    /// <summary>缓存镜像摘要。</summary>
    public string ImageSummary
    {
        get
        {
            var image = _session.AcquiredImage;
            return image is null
                ? "尚未获取镜像；请先完成第 1 步。"
                : string.Format(
                    CultureInfo.CurrentCulture,
                    "{0} · {1} · SHA256 {2}…",
                    image.FileName,
                    DisplayFormat.Bytes(image.SizeBytes),
                    image.Sha256[..Math.Min(12, image.Sha256.Length)]);
        }
    }

    /// <summary>当前是否空闲。</summary>
    public bool IsNotBusy => !IsBusy;

    /// <summary>读取中进度可见性。</summary>
    public Visibility ProgressVisibility => IsBusy ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>空状态可见性。</summary>
    public Visibility EmptyVisibility
        => Indexes.Count == 0 && !IsBusy ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>状态栏是否打开。</summary>
    public bool IsStatusOpen => StatusMessage.Length > 0;

    /// <summary>解析阶段预装应用扫描进度是否可见。</summary>
    public Visibility AppxScanProgressVisibility
        => IsAppxScanning ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>是否可以进入下一步（需已读取索引并完成预装应用扫描）。</summary>
    public bool CanGoNext => !IsBusy && !IsAppxScanning && SelectedIndex is not null;

    /// <summary>读取索引并按本机主板/固件许可证给出默认版本推荐；本阶段不扫描预装应用。</summary>
    /// <returns>执行任务。</returns>
    public async Task RefreshAsync()
    {
        if (IsBusy)
        {
            return;
        }

        _suppressSelectionScan = true;
        _session.LastAppxProbe = null;
        ResetAppxScanState();
        Indexes.Clear();
        SelectedIndex = null;
        _session.SelectedIndex = null;
        IsServerImage = false;
        IsLtscImage = false;
        RecommendationMessage = string.Empty;
        IsRecommendationOpen = false;
        RecommendationSeverity = InfoBarSeverity.Informational;
        IndexCountText = "正在读取…";
        OnPropertyChanged(nameof(EmptyVisibility));

        var image = _session.AcquiredImage;
        if (image is null)
        {
            _suppressSelectionScan = false;
            IndexCountText = "尚未读取索引。";
            SetStatus(InfoBarSeverity.Warning, "尚未获取镜像；请返回第 1 步完成获取与校验。");
            return;
        }

        IsBusy = true;
        SetStatus(InfoBarSeverity.Informational, "正在读取镜像中的系统版本…");

        try
        {
            var indexes = await _indexService.GetIndexesAsync(image, CancellationToken.None);
            foreach (var index in indexes)
            {
                Indexes.Add(new ImageIndexItemViewModel(index));
            }

            IndexCountText = string.Format(
                CultureInfo.CurrentCulture,
                "共 {0} 个索引。",
                Indexes.Count);

            if (Indexes.Count > 0)
            {
                IsServerImage = _session.ImageOs?.IsServer == true
                    || ServerImageDetector.ContainsServerImage(Indexes.Select(item => item.Info));
                IsLtscImage = LtscImageDetector.ContainsLtsc(Indexes.Select(item => item.Info));
                if (IsServerImage)
                {
                    var preferred = ServerImageDetector.SelectDatacenterDesktop(Indexes.Select(item => item.Info));
                    if (preferred is not null)
                    {
                        SelectedIndex = Indexes.First(item => item.Info.Index == preferred.Index);
                        SetStatus(
                            InfoBarSeverity.Informational,
                            "检测到 Windows Server 镜像，已自动选择“数据中心版（含桌面体验）”；点击下一步继续。");
                    }
                    else
                    {
                        SelectedIndex = Indexes[0];
                        SetStatus(
                            InfoBarSeverity.Warning,
                            "检测到 Windows Server 镜像，但未找到“数据中心版（桌面体验）”版本，请手动选择要安装的版本。");
                    }

                    await CheckServerHardwareAsync(image).ConfigureAwait(true);
                }
                else if (IsLtscImage)
                {
                    ApplyLtscDefaultSelection();
                }
                else
                {
                    await ApplyEditionRecommendationAsync().ConfigureAwait(true);
                }
            }
            else
            {
                SetStatus(InfoBarSeverity.Warning, "镜像中未找到可选择的索引。");
            }
        }
        catch (OperationCanceledException)
        {
            SetStatus(InfoBarSeverity.Warning, "索引读取已取消。");
        }
        catch (NotSupportedException exception)
        {
            SetStatus(InfoBarSeverity.Error, exception.Message);
            await LogFailureAsync(exception.Message).ConfigureAwait(true);
        }
        catch (IsoMediaException exception)
        {
            SetStatus(InfoBarSeverity.Error, exception.Message);
            await LogFailureAsync(exception.Message).ConfigureAwait(true);
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or DismException)
        {
            SetStatus(
                InfoBarSeverity.Error,
                "读取索引失败。请确认镜像为完整 WIM/ESD，且应用以管理员身份运行。");
            await LogFailureAsync(exception.Message).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // 读取失败必须显示在界面上，不能让异常中断页面加载
        catch (Exception exception)
        {
            SetStatus(InfoBarSeverity.Error, $"读取索引失败：{exception.Message}");
            await LogFailureAsync(exception.Message).ConfigureAwait(true);
        }
#pragma warning restore CA1031
        finally
        {
            _suppressSelectionScan = false;
            IsBusy = false;
            OnPropertyChanged(nameof(EmptyVisibility));
        }
    }

    /// <summary>重新读取索引。</summary>
    /// <returns>执行任务。</returns>
    [RelayCommand]
    private Task ReloadAsync() => RefreshAsync();

    partial void OnSelectedIndexChanged(ImageIndexItemViewModel? value)
    {
        _session.SelectedIndex = value?.Info;
        SelectionSummary = value is null
            ? "尚未选择映像索引。"
            : string.Format(
                CultureInfo.CurrentCulture,
                "已选择：索引 {0} · {1}",
                value.Info.Index,
                value.Info.Name);
        OnPropertyChanged(nameof(CanGoNext));

        var image = _session.AcquiredImage;
        if (_session.LastAppxProbe is { } snapshot
            && (image is null || value is null || !snapshot.Matches(image, value.Info.Index)))
        {
            _session.LastAppxProbe = null;
        }

        if (_disposed || _suppressSelectionScan)
        {
            return;
        }

        // 切换版本只作废旧扫描结果，不触发扫描；扫描仅在用户点击“下一步”确认版本后执行。
        _session.LastAppxProbe = null;
        ResetAppxScanState();
        if (value is not null)
        {
            SetStatus(
                InfoBarSeverity.Informational,
                LtscImageDetector.IsLtscIndex(value.Info)
                    ? "已选择 LTSC / LTSB 长期服务版；该版本不含预装 AppX 应用，点击“下一步”后会跳过预装应用扫描。"
                    : "已选择要安装的版本；点击“下一步”后才会扫描预装应用。");
        }
    }

    private void ApplyLtscDefaultSelection()
    {
        var preferred = LtscImageDetector.SelectPreferredLtsc(Indexes.Select(item => item.Info));
        RecommendationSeverity = InfoBarSeverity.Success;
        if (preferred is null)
        {
            RecommendationMessage = "检测到 LTSC / LTSB 长期服务版镜像，无需检测本机数字许可证，请手动选择要安装的版本。";
            IsRecommendationOpen = true;
            return;
        }

        var match = Indexes.FirstOrDefault(item => item.Info.Index == preferred.Index);
        if (match is not null)
        {
            SelectedIndex = match;
        }

        RecommendationMessage = "检测到 LTSC / LTSB 长期服务版镜像，无需检测本机数字许可证，已默认选择 LTSC 企业版；可手动改选。";
        IsRecommendationOpen = true;
        SetStatus(
            InfoBarSeverity.Success,
            "索引读取完成，已默认选择 LTSC 企业版（无需检测本机数字许可证）；点击“下一步”确认。");
    }

    private async Task ApplyEditionRecommendationAsync()
    {
        var snapshot = HostEditionSnapshot.Unknown;
        if (_hostEditionProbe is not null)
        {
            SetStatus(InfoBarSeverity.Informational, "正在检测主板与固件数字许可证，用于推荐默认系统版本…");
            try
            {
                snapshot = await _hostEditionProbe.TryGetAsync(CancellationToken.None).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception) when (
                exception is IOException
                    or UnauthorizedAccessException
                    or System.ComponentModel.Win32Exception)
            {
            }
        }

        var result = EditionRecommendationPolicy.Recommend(
            Indexes.Select(item => item.Info).ToList(),
            IsServerImage || _session.ImageOs?.IsServer == true,
            snapshot);
        RecommendationMessage = result.Message + " " + result.HostSummary;
        RecommendationSeverity = result.RequiresManualSelection
            ? InfoBarSeverity.Warning
            : InfoBarSeverity.Success;
        IsRecommendationOpen = true;

        if (result.Index is not null)
        {
            var match = Indexes.FirstOrDefault(item => item.Info.Index == result.Index.Index);
            if (match is not null)
            {
                SelectedIndex = match;
            }

            SetStatus(
                InfoBarSeverity.Success,
                "索引读取完成，已按检测结果推荐版本（可手动改选）；点击“下一步”确认后才会扫描预装应用。");
        }
        else
        {
            SelectedIndex = null;
            SetStatus(InfoBarSeverity.Warning, result.Message);
        }
    }

    /// <summary>
    /// 用户点击“下一步”确认版本后调用：确保当前镜像+索引完成一次只读预装 AppX 扫描并缓存结果。
    /// </summary>
    /// <returns>扫描完成（含失败降级）且版本未变更时返回 true，可进入下一步。</returns>
    public async Task<bool> ConfirmAndScanAsync()
    {
        if (IsBusy || IsAppxScanning || SelectedIndex is null)
        {
            return false;
        }

        if (IsServerImage)
        {
            SelectPreferredServerEdition();
        }

        var image = _session.AcquiredImage;
        var index = SelectedIndex?.Info;
        if (image is null || index is null)
        {
            return false;
        }

        if (LtscImageDetector.IsLtscIndex(index))
        {
            SkipAppxScanForLtsc();
            return true;
        }

        if (_appxProbe is null)
        {
            return true;
        }

        if (_session.LastAppxProbe is { } existing && existing.Matches(image, index.Index))
        {
            return true;
        }

        await ScanSelectedAppxAsync(image, index).ConfigureAwait(true);

        // 扫描期间用户改选了版本：不跳转，要求重新确认后再扫描新版本。
        if (SelectedIndex is null
            || _session.LastAppxProbe is null
            || !_session.LastAppxProbe.Matches(image, SelectedIndex.Info.Index))
        {
            if (SelectedIndex is not null)
            {
                SetStatus(InfoBarSeverity.Warning, "版本已变更，请再次点击“下一步”确认并扫描预装应用。");
            }

            return false;
        }

        return true;
    }

    private void ResetAppxScanState()
    {
        _scanGeneration++;
        IsAppxScanning = false;
        IsAppxScanOpen = false;
        AppxScanMessage = string.Empty;
        AppxScanSeverity = InfoBarSeverity.Informational;
    }

    private void SkipAppxScanForLtsc()
    {
        _scanGeneration++;
        _session.LastAppxProbe = null;
        IsAppxScanning = false;
        IsAppxScanOpen = true;
        AppxScanSeverity = InfoBarSeverity.Informational;
        AppxScanMessage = "当前选择的是 LTSC / LTSB 长期服务版，系统不包含预装 AppX（商店）应用，已跳过预装应用扫描。";
    }

    /// <summary>对当前所选镜像索引执行预装 AppX 扫描并写入会话结果。</summary>
    private async Task ScanSelectedAppxAsync(CachedImage? imageOverride = null, ImageIndexInfo? indexOverride = null)
    {
        var image = imageOverride ?? _session.AcquiredImage;
        var index = indexOverride ?? SelectedIndex?.Info;
        if (_appxProbe is null || image is null || index is null)
        {
            return;
        }

        if (LtscImageDetector.IsLtscIndex(index))
        {
            SkipAppxScanForLtsc();
            return;
        }

        var generation = ++_scanGeneration;
        IsAppxScanning = true;
        IsAppxScanOpen = true;
        AppxScanSeverity = InfoBarSeverity.Informational;
        AppxScanMessage =
            "已确认要安装的版本，正在直接读取镜像清单并扫描预装应用（通常数秒）；完成后进入“系统优化”即可直接看到列表。";

        AppxProbeSnapshot snapshot;
        try
        {
            var result = await _appxProbe.ProbeAsync(image.FilePath, index.Index, image.Sha256, CancellationToken.None)
                .ConfigureAwait(true);
            if (generation != _scanGeneration || _disposed)
            {
                return;
            }

            snapshot = new AppxProbeSnapshot(image.Sha256, index.Index, result);
        }
        catch (OperationCanceledException)
        {
            if (generation == _scanGeneration)
            {
                IsAppxScanning = false;
            }

            return;
        }
#pragma warning disable CA1031 // 扫描失败需显示在解析页并允许在优化页重试，不能抛到 UI 线程之外
        catch (Exception exception)
        {
            if (generation != _scanGeneration || _disposed)
            {
                return;
            }

            snapshot = new AppxProbeSnapshot(image.Sha256, index.Index, AppxProbeResult.Failed(exception.Message));
        }
#pragma warning restore CA1031

        _session.LastAppxProbe = snapshot;
        IsAppxScanning = false;
        if (snapshot.Result.Succeeded)
        {
            var removable = snapshot.Result.Packages.Count(package =>
                !package.IsDependency && !package.IsFramework && !package.IsResourcePackage);
            AppxScanSeverity = InfoBarSeverity.Success;
            AppxScanMessage = string.Create(
                CultureInfo.InvariantCulture,
                $"预装应用扫描完成：发现 {removable} 个可处理的预装应用，已缓存结果；进入“系统优化”时直接显示。");
        }
        else
        {
            var reason = string.IsNullOrWhiteSpace(snapshot.Result.ErrorMessage)
                ? "未知原因"
                : snapshot.Result.ErrorMessage!.Trim();
            AppxScanSeverity = InfoBarSeverity.Warning;
            AppxScanMessage = "预装应用扫描失败：" + reason + "；进入“系统优化”后可点击“重新探测”。";
        }

        IsAppxScanOpen = true;
    }

    /// <summary>页面卸载后忽略尚未返回的扫描结果更新。</summary>
    public void Dispose()
    {
        _disposed = true;
        _scanGeneration++;
    }

    /// <summary>服务器镜像点击“下一步”时确保选中“数据中心版（含桌面体验）”。</summary>
    public void SelectPreferredServerEdition()
    {
        if (!IsServerImage || Indexes.Count == 0)
        {
            return;
        }

        var preferred = ServerImageDetector.SelectDatacenterDesktop(Indexes.Select(item => item.Info));
        if (preferred is null)
        {
            return;
        }

        var match = Indexes.FirstOrDefault(item => item.Info.Index == preferred.Index);
        if (match is not null && !ReferenceEquals(SelectedIndex, match))
        {
            SelectedIndex = match;
        }
    }

    /// <summary>服务器镜像 + 非服务器平台（且非虚拟机）时请求页面弹窗。</summary>
    private async Task CheckServerHardwareAsync(CachedImage image)
    {
        if (_hardwareProbe is null
            || string.Equals(_session.ServerHardwareWarningSha256, image.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        HardwarePlatformInfo? platform = null;
        try
        {
            platform = await _hardwareProbe.TryGetAsync().ConfigureAwait(true);
        }
        catch (Exception exception) when (
            exception is System.ComponentModel.Win32Exception or IOException)
        {
        }

        // 同一镜像只处理一次：虚拟机或服务器平台不提示；探测失败按“普通电脑”提示（保守）。
        _session.ServerHardwareWarningSha256 = image.Sha256;
        if (platform is not null && (platform.IsVirtualMachine || platform.IsServerPlatform))
        {
            return;
        }

        ServerHardwareWarningRequested?.Invoke(this, new ServerHardwareWarning(ServerHardwareWarning.DefaultMessage));
    }

    /// <summary>服务器镜像 + 非服务器平台时请求页面弹窗。</summary>
    public event EventHandler<ServerHardwareWarning>? ServerHardwareWarningRequested;

    private void SetStatus(InfoBarSeverity severity, string message)
    {
        StatusSeverity = severity;
        StatusMessage = message;
    }

    private Task LogFailureAsync(string message)
        => _logger?.LogAsync(
            LogEntry.Create(LogLevel.Error, "wizard.image_selection.failed", properties: null, exception: message),
            CancellationToken.None) ?? Task.CompletedTask;
}

/// <summary>服务器镜像 + 非服务器平台的提示事件参数。</summary>
/// <param name="Message">提示文本。</param>
public sealed record ServerHardwareWarning(string Message)
{
    /// <summary>默认提示文本。</summary>
    public const string DefaultMessage = "您正在为一台普通电脑安装服务器系统，可能适配该平台的驱动不可用，请谨慎选择安装。";
}
