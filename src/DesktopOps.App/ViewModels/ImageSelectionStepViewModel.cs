using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DesktopOps.App.Services;
using DesktopOps.Core.Images;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Dism;
using DesktopOps.Infrastructure.Images;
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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyPropertyChangedFor(nameof(ProgressVisibility))]
    [NotifyPropertyChangedFor(nameof(EmptyVisibility))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial ImageIndexItemViewModel? SelectedIndex { get; set; }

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
    public ImageSelectionStepViewModel(
        IImageIndexService indexService,
        WizardSession session,
        IStructuredLogger? logger = null,
        ServerHardwareProbe? hardwareProbe = null)
    {
        ArgumentNullException.ThrowIfNull(indexService);
        ArgumentNullException.ThrowIfNull(session);
        _indexService = indexService;
        _session = session;
        _logger = logger;
        _hardwareProbe = hardwareProbe;
        StatusMessage = string.Empty;
        StatusSeverity = InfoBarSeverity.Informational;
        SelectionSummary = "尚未选择映像索引。";
        IndexCountText = "尚未读取索引。";
    }

    /// <summary>索引列表。</summary>
    public ObservableCollection<ImageIndexItemViewModel> Indexes { get; } = [];

    /// <summary>当前镜像是否为 Windows Server（决定自动选择数据中心版与平台复核）。</summary>
    public bool IsServerImage { get; private set; }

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

    /// <summary>读取索引；重复调用会被忽略。</summary>
    /// <returns>执行任务。</returns>
    public async Task RefreshAsync()
    {
        if (IsBusy)
        {
            return;
        }

        Indexes.Clear();
        SelectedIndex = null;
        _session.SelectedIndex = null;
        IsServerImage = false;
        IndexCountText = "正在读取…";
        OnPropertyChanged(nameof(EmptyVisibility));

        var image = _session.AcquiredImage;
        if (image is null)
        {
            IndexCountText = "尚未读取索引。";
            SetStatus(InfoBarSeverity.Warning, "尚未获取镜像；请返回第 1 步完成获取与校验。");
            return;
        }

        IsBusy = true;
        SetStatus(InfoBarSeverity.Informational, "正在通过 DISM 读取镜像索引…");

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
                else
                {
                    SelectedIndex = Indexes[0];
                    SetStatus(InfoBarSeverity.Success, "索引读取完成；请选择要安装的映像。");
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
