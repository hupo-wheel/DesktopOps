using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DesktopOps.App.Services;
using DesktopOps.Core.Images;
using DesktopOps.Core.Logging;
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
            "从本机磁盘读取；使用绝对路径，UNC 路径请选择 SMB 源。",
            @"C:\images\install.wim"),
        new(
            ImageSourceKind.SmbShare,
            "SMB / UNC 共享",
            "从 \\\\server\\share 读取；使用当前 Windows 身份，不保存共享凭据。",
            @"\\server\share\install.wim"),
        new(
            ImageSourceKind.Http,
            "HTTP(S) 下载",
            "匿名下载，支持 Range 断点续传；URL 中不得包含用户名或密码。",
            "https://服务器地址/路径/install.wim")
    ];

    private readonly IImageAcquisitionService _acquisition;
    private readonly WizardSession _session;
    private readonly IStructuredLogger? _logger;
    private readonly IProgress<ImageTransferProgress> _progress;
    private CancellationTokenSource? _cancellation;
    private bool _initializing;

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

    /// <summary>创建第 1 步显示模型。</summary>
    /// <param name="acquisition">镜像获取服务。</param>
    /// <param name="dispatcherQueue">UI 线程调度队列。</param>
    /// <param name="session">向导共享状态。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    public ImageSourceStepViewModel(
        IImageAcquisitionService acquisition,
        DispatcherQueue dispatcherQueue,
        WizardSession session,
        IStructuredLogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(acquisition);
        ArgumentNullException.ThrowIfNull(dispatcherQueue);
        ArgumentNullException.ThrowIfNull(session);
        _acquisition = acquisition;
        _session = session;
        _logger = logger;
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

    /// <summary>获取中状态可见性。</summary>
    public Visibility BusyVisibility => IsBusy ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>进度区域可见性。</summary>
    public Visibility ProgressVisibility => IsBusy ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>已获取摘要可见性。</summary>
    public Visibility AcquiredVisibility
        => !string.IsNullOrEmpty(AcquiredSummary) ? Visibility.Visible : Visibility.Collapsed;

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

        var source = new ImageSourceDescriptor(
            SelectedSourceKind.Kind,
            Location.Trim(),
            ExpectedSha256.Trim());

        var errors = ImageSourceValidator.Validate(source);
        if (errors.Count > 0)
        {
            SetStatus(InfoBarSeverity.Warning, string.Join(" ", errors));
            return;
        }

        var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        IsBusy = true;
        ProgressIsIndeterminate = true;
        ProgressPercent = 0;
        ProgressText = "正在准备传输…";
        SetStatus(InfoBarSeverity.Informational, "正在获取镜像；大文件可能需要较长时间。");

        try
        {
            var image = await _acquisition.AcquireAsync(
                source,
                _progress,
                cancellation.Token);

            _session.AcquiredImage = image;
            _session.SelectedIndex = null;
            AcquiredSummary = BuildAcquiredSummary(image);
            AcquiredHashText = BuildAcquiredHashText(image);
            SetStatus(
                InfoBarSeverity.Success,
                image.Deduplicated ? "已在缓存中找到相同 SHA256 的镜像。" : "镜像已获取并通过 SHA256 校验。");
        }
        catch (OperationCanceledException)
        {
            SetStatus(InfoBarSeverity.Warning, "已取消。已传输的部分保留在缓存中，再次使用相同源可续传。");
        }
        catch (ImageAcquisitionException exception)
        {
            SetStatus(InfoBarSeverity.Error, exception.Message);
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
        }
    }

    /// <summary>取消当前获取；断点文件保留。</summary>
    [RelayCommand]
    private void CancelAcquire()
    {
        _cancellation?.Cancel();
    }

    /// <summary>释放取消源；页面卸载时调用，不影响再次进入向导。</summary>
    public void Dispose()
    {
        var cancellation = _cancellation;
        _cancellation = null;
        if (cancellation is null)
        {
            return;
        }

        cancellation.Cancel();
        cancellation.Dispose();
    }

    partial void OnSelectedSourceKindChanged(ImageSourceKindOption value)
    {
        ArgumentNullException.ThrowIfNull(value);
        OnPropertyChanged(nameof(Placeholder));
        OnPropertyChanged(nameof(KindDescription));
        InvalidateAcquired();
    }

    partial void OnLocationChanged(string value) => InvalidateAcquired();

    partial void OnExpectedSha256Changed(string value) => InvalidateAcquired();

    private void InvalidateAcquired()
    {
        if (_initializing)
        {
            return;
        }

        if (_session.AcquiredImage is null && string.IsNullOrEmpty(AcquiredSummary))
        {
            return;
        }

        _session.AcquiredImage = null;
        _session.SelectedIndex = null;
        AcquiredSummary = string.Empty;
        AcquiredHashText = string.Empty;
        IsStatusOpen = false;
        StatusMessage = string.Empty;
        OnPropertyChanged(nameof(CanGoNext));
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
}
