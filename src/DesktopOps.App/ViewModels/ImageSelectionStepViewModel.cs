using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DesktopOps.App.Services;
using DesktopOps.Core.Images;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Dism;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.ViewModels;

/// <summary>向导第 2 步：枚举并选择 WIM/ESD 映像索引。</summary>
public sealed partial class ImageSelectionStepViewModel : ObservableObject
{
    private readonly IImageIndexService _indexService;
    private readonly WizardSession _session;
    private readonly IStructuredLogger? _logger;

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
    public ImageSelectionStepViewModel(
        IImageIndexService indexService,
        WizardSession session,
        IStructuredLogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(indexService);
        ArgumentNullException.ThrowIfNull(session);
        _indexService = indexService;
        _session = session;
        _logger = logger;
        StatusMessage = string.Empty;
        StatusSeverity = InfoBarSeverity.Informational;
        SelectionSummary = "尚未选择映像索引。";
        IndexCountText = "尚未读取索引。";
    }

    /// <summary>索引列表。</summary>
    public ObservableCollection<ImageIndexItemViewModel> Indexes { get; } = [];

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
                SelectedIndex = Indexes[0];
                SetStatus(InfoBarSeverity.Success, "索引读取完成；请选择要安装的映像。");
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
