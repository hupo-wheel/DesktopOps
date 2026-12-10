using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using DesktopOps.App.Services;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Processes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.ViewModels;

/// <summary>执行中心：只读展示本机导出配置包，提供阶段指引与打开目录。</summary>
public sealed partial class DeployCenterViewModel : ObservableObject
{
    private readonly StringResources _strings;
    private readonly IProcessRunner _processRunner;
    private readonly string _deployDirectory;

    /// <summary>创建执行中心显示模型。</summary>
    /// <param name="strings">资源文案。</param>
    /// <param name="processRunner">进程执行器（打开目录）。</param>
    /// <param name="deployDirectory">配置包 staging 根目录。</param>
    public DeployCenterViewModel(
        StringResources strings,
        IProcessRunner processRunner,
        string deployDirectory)
    {
        ArgumentNullException.ThrowIfNull(strings);
        ArgumentNullException.ThrowIfNull(processRunner);
        ArgumentException.ThrowIfNullOrWhiteSpace(deployDirectory);
        _strings = strings;
        _processRunner = processRunner;
        _deployDirectory = deployDirectory;

        StatusMessage = string.Empty;
        StatusSeverity = InfoBarSeverity.Informational;
        DirectoryHint = strings.Format("DeployCenter.DirectoryHint", deployDirectory);
        EmptyMessage = strings.Get("DeployCenter.Empty");
        GuidanceLines =
        [
            strings.Get("DeployCenter.Guide1"),
            strings.Get("DeployCenter.Guide2"),
            strings.Get("DeployCenter.Guide3"),
            strings.Get("DeployCenter.Guide4")
        ];
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStatusOpen))]
    public partial string StatusMessage { get; set; }

    [ObservableProperty]
    public partial InfoBarSeverity StatusSeverity { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyVisibility))]
    public partial bool HasPackages { get; set; }

    /// <summary>配置包列表，最新在前。</summary>
    public ObservableCollection<DeployPackageItemViewModel> Packages { get; } = [];

    /// <summary>阶段指引行。</summary>
    public IReadOnlyList<string> GuidanceLines { get; }

    /// <summary>目录提示。</summary>
    public string DirectoryHint { get; }

    /// <summary>空列表提示。</summary>
    public string EmptyMessage { get; }

    /// <summary>状态栏是否打开。</summary>
    public bool IsStatusOpen => StatusMessage.Length > 0;

    /// <summary>空列表提示可见性。</summary>
    public Visibility EmptyVisibility => HasPackages ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>重新扫描配置包目录。</summary>
    public void Load()
    {
        Packages.Clear();
        try
        {
            foreach (var info in DeployPackageScanner.Scan(_deployDirectory))
            {
                Packages.Add(new DeployPackageItemViewModel(_strings, info));
            }

            HasPackages = Packages.Count > 0;
            StatusSeverity = InfoBarSeverity.Informational;
            StatusMessage = _strings.Format("DeployCenter.Scanned", Packages.Count);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            HasPackages = false;
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = _strings.Format("DeployCenter.LoadFailed", exception.Message);
        }
    }

    /// <summary>用资源管理器打开配置包目录。</summary>
    /// <param name="item">配置包条目。</param>
    public async Task OpenAsync(DeployPackageItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        try
        {
            await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = "explorer.exe",
                    Arguments = [item.DirectoryPath],
                    Timeout = TimeSpan.FromSeconds(5)
                },
                CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = _strings.Format("DeployCenter.OpenFailed", exception.Message);
        }
    }
}

/// <summary>执行中心列表条目。</summary>
public sealed class DeployPackageItemViewModel
{
    /// <summary>创建列表条目。</summary>
    /// <param name="strings">资源文案。</param>
    /// <param name="info">扫描得到的包信息。</param>
    public DeployPackageItemViewModel(StringResources strings, DeployPackageInfo info)
    {
        ArgumentNullException.ThrowIfNull(strings);
        ArgumentNullException.ThrowIfNull(info);
        PlanId = info.PlanId;
        DirectoryPath = info.DirectoryPath;
        CreatedText = strings.Format(
            "DeployCenter.Created",
            info.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture));
        ContentsText = strings.Format(
            "DeployCenter.ItemContents",
            strings.Get(info.HasUnattendXml ? "DeployCenter.Yes" : "DeployCenter.No"),
            info.OptimizationScriptCount,
            strings.Get(info.HasGenerationReport ? "DeployCenter.Yes" : "DeployCenter.No"));
    }

    /// <summary>包标识。</summary>
    public string PlanId { get; }

    /// <summary>包目录完整路径。</summary>
    public string DirectoryPath { get; }

    /// <summary>生成时间（本地）。</summary>
    public string CreatedText { get; }

    /// <summary>内容摘要。</summary>
    public string ContentsText { get; }
}
