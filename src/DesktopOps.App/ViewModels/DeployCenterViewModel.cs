using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using DesktopOps.App.Services;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Processes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.ViewModels;

/// <summary>执行中心：展示本机导出配置包与部署计划（dry-run），提供阶段指引与打开目录。</summary>
public sealed partial class DeployCenterViewModel : ObservableObject
{
    private readonly StringResources _strings;
    private readonly IProcessRunner _processRunner;
    private readonly string _deployDirectory;
    private readonly string _plansDirectory;

    /// <summary>创建执行中心显示模型。</summary>
    /// <param name="strings">资源文案。</param>
    /// <param name="processRunner">进程执行器（打开目录）。</param>
    /// <param name="deployDirectory">配置包 staging 根目录。</param>
    /// <param name="plansDirectory">部署计划工件目录。</param>
    public DeployCenterViewModel(
        StringResources strings,
        IProcessRunner processRunner,
        string deployDirectory,
        string plansDirectory)
    {
        ArgumentNullException.ThrowIfNull(strings);
        ArgumentNullException.ThrowIfNull(processRunner);
        ArgumentException.ThrowIfNullOrWhiteSpace(deployDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(plansDirectory);
        _strings = strings;
        _processRunner = processRunner;
        _deployDirectory = deployDirectory;
        _plansDirectory = plansDirectory;

        StatusMessage = string.Empty;
        StatusSeverity = InfoBarSeverity.Informational;
        DirectoryHint = strings.Format("DeployCenter.DirectoryHint", deployDirectory);
        PlansDirectoryHint = strings.Format("DeployCenter.PlansDirectoryHint", plansDirectory);
        EmptyMessage = strings.Get("DeployCenter.Empty");
        PlansEmptyMessage = strings.Get("DeployCenter.PlansEmpty");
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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlansEmptyVisibility))]
    public partial bool HasPlans { get; set; }

    /// <summary>配置包列表，最新在前。</summary>
    public ObservableCollection<DeployPackageItemViewModel> Packages { get; } = [];

    /// <summary>部署计划列表，最新在前。</summary>
    public ObservableCollection<DeployPlanItemViewModel> Plans { get; } = [];

    /// <summary>阶段指引行。</summary>
    public IReadOnlyList<string> GuidanceLines { get; }

    /// <summary>目录提示。</summary>
    public string DirectoryHint { get; }

    /// <summary>计划目录提示。</summary>
    public string PlansDirectoryHint { get; }

    /// <summary>空列表提示。</summary>
    public string EmptyMessage { get; }

    /// <summary>无部署计划提示。</summary>
    public string PlansEmptyMessage { get; }

    /// <summary>状态栏是否打开。</summary>
    public bool IsStatusOpen => StatusMessage.Length > 0;

    /// <summary>空列表提示可见性。</summary>
    public Visibility EmptyVisibility => HasPackages ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>无部署计划提示可见性。</summary>
    public Visibility PlansEmptyVisibility => HasPlans ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>重新扫描配置包与部署计划目录。</summary>
    public void Load()
    {
        Packages.Clear();
        Plans.Clear();
        try
        {
            foreach (var info in DeployPackageScanner.Scan(_deployDirectory))
            {
                Packages.Add(new DeployPackageItemViewModel(_strings, info));
            }

            foreach (var artifact in DeployPlanArtifactStore.LoadAll(_plansDirectory))
            {
                Plans.Add(new DeployPlanItemViewModel(_strings, artifact));
            }

            HasPackages = Packages.Count > 0;
            HasPlans = Plans.Count > 0;
            StatusSeverity = InfoBarSeverity.Informational;
            StatusMessage = _strings.Format("DeployCenter.Scanned", Packages.Count, Plans.Count);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            HasPackages = false;
            HasPlans = false;
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = _strings.Format("DeployCenter.LoadFailed", exception.Message);
        }
    }

    /// <summary>用资源管理器打开配置包目录。</summary>
    /// <param name="item">配置包条目。</param>
    public async Task OpenAsync(DeployPackageItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        await OpenDirectoryAsync(item.DirectoryPath).ConfigureAwait(true);
    }

    /// <summary>用资源管理器打开部署计划目录。</summary>
    public async Task OpenPlansDirectoryAsync()
    {
        try
        {
            Directory.CreateDirectory(_plansDirectory);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = _strings.Format("DeployCenter.OpenFailed", exception.Message);
            return;
        }

        await OpenDirectoryAsync(_plansDirectory).ConfigureAwait(true);
    }

    private async Task OpenDirectoryAsync(string path)
    {
        try
        {
            await _processRunner.RunAsync(
                new ProcessRequest
                {
                    FileName = "explorer.exe",
                    Arguments = [path],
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

/// <summary>部署计划（dry-run）列表条目。</summary>
public sealed class DeployPlanItemViewModel
{
    /// <summary>创建列表条目。</summary>
    /// <param name="strings">资源文案。</param>
    /// <param name="artifact">计划工件。</param>
    public DeployPlanItemViewModel(StringResources strings, DeployPlanArtifact artifact)
    {
        ArgumentNullException.ThrowIfNull(strings);
        ArgumentNullException.ThrowIfNull(artifact);
        PlanId = artifact.PlanId;
        CreatedText = strings.Format(
            "DeployCenter.Created",
            artifact.GeneratedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture));
        StatusText = artifact.Blocked
            ? strings.Format("DeployCenter.PlanStatusBlocked", artifact.BlockedReasons.Count)
            : strings.Get("DeployCenter.PlanStatusReady");
        var esp = artifact.Target.EspPartitionNumber is int espPartition
            ? espPartition.ToString(CultureInfo.CurrentCulture)
            : strings.Get("DeployCenter.No");
        TargetText = strings.Format(
            "DeployCenter.PlanTarget",
            artifact.Target.DiskNumber,
            artifact.Target.WindowsPartitionNumber,
            artifact.Target.WindowsCapacityGb,
            esp);
        StepsText = strings.Format("DeployCenter.PlanSteps", artifact.Steps.Count);
        DetailText = BuildDetail(artifact);
    }

    /// <summary>计划编号。</summary>
    public string PlanId { get; }

    /// <summary>生成时间（本地）。</summary>
    public string CreatedText { get; }

    /// <summary>状态文案。</summary>
    public string StatusText { get; }

    /// <summary>目标摘要。</summary>
    public string TargetText { get; }

    /// <summary>步骤数摘要。</summary>
    public string StepsText { get; }

    /// <summary>详情对话框全文。</summary>
    public string DetailText { get; }

    private static string BuildDetail(DeployPlanArtifact artifact)
    {
        var builder = new StringBuilder();
        builder.AppendLine("计划：" + artifact.PlanId);
        builder.AppendLine("模式：dry-run（零写盘）");
        builder.AppendLine(
            "目标：磁盘 " + artifact.Target.DiskNumber
            + " / 分区 " + artifact.Target.WindowsPartitionNumber
            + "；ESP：" + (artifact.Target.EspPartitionNumber?.ToString(CultureInfo.CurrentCulture) ?? "无")
            + "；容量 " + artifact.Target.WindowsCapacityGb + " GB"
            + "；判别串 " + artifact.Target.Discriminator);
        builder.AppendLine(
            "镜像：" + artifact.Image.FileName + "（索引 " + artifact.Image.Index + "）");
        builder.AppendLine(
            "驱动目录：" + artifact.DriverDirs.Count + " 个；驱动包：" + artifact.DriverPackages.Count + " 个");
        if (artifact.Blocked)
        {
            builder.AppendLine("阻断：");
            foreach (var reason in artifact.BlockedReasons)
            {
                builder.AppendLine("  - " + reason);
            }
        }

        builder.AppendLine("步骤：");
        foreach (var step in artifact.Steps)
        {
            builder.AppendLine("[" + step.Outcome + "] " + step.StepId + " " + step.Title);
            builder.AppendLine("    命令：" + step.CommandLine);
            if (!string.IsNullOrWhiteSpace(step.Message))
            {
                builder.AppendLine("    说明：" + step.Message);
            }
        }

        return builder.ToString();
    }
}
