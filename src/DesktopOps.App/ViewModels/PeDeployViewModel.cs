using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using DesktopOps.App.Services;
using DesktopOps.Infrastructure.Pe;
using DesktopOps.Infrastructure.Pe.Bcd;
using DesktopOps.Infrastructure.Pe.Guided;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.ViewModels;

/// <summary>执行中心 → PE 引导部署显示模型：计划生成（prepare）、一次引导注册/卸载/状态与输出。</summary>
public sealed partial class PeDeployViewModel : ObservableObject
{
    private readonly StringResources _strings;
    private readonly PeDeployService _service;

    /// <summary>创建显示模型。</summary>
    /// <param name="strings">资源文案。</param>
    /// <param name="service">PE 引导部署服务。</param>
    public PeDeployViewModel(StringResources strings, PeDeployService service)
    {
        ArgumentNullException.ThrowIfNull(strings);
        ArgumentNullException.ThrowIfNull(service);
        _strings = strings;
        _service = service;
        ModeOptions =
        [
            strings.Get("PeDeploy.ModeManual"),
            strings.Get("PeDeploy.ModeProbe"),
            strings.Get("PeDeploy.ModeAuto")
        ];
        StagingDirectory = PeBootOrchestrator.DefaultStagingDirectory;
        Description = PeBootOrchestrator.DefaultDescription;
        WimPath = string.Empty;
        SdiPath = string.Empty;
        ConfirmToken = string.Empty;
        BcdToken = string.Empty;
        TargetText = strings.Get("PeDeploy.TargetLoading");
        BootStatusText = string.Empty;
        StatusMessage = string.Empty;
        StatusSeverity = InfoBarSeverity.Informational;
    }

    [ObservableProperty]
    public partial string WimPath { get; set; }

    [ObservableProperty]
    public partial string SdiPath { get; set; }

    [ObservableProperty]
    public partial string StagingDirectory { get; set; }

    [ObservableProperty]
    public partial string Description { get; set; }

    [ObservableProperty]
    public partial string ConfirmToken { get; set; }

    [ObservableProperty]
    public partial string BcdToken { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAutoMode))]
    [NotifyPropertyChangedFor(nameof(AutoOptionsVisibility))]
    [NotifyPropertyChangedFor(nameof(ModeHint))]
    public partial int ModeIndex { get; set; }

    [ObservableProperty]
    public partial bool RebootOnSuccess { get; set; }

    [ObservableProperty]
    public partial bool Force { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStatusOpen))]
    public partial string StatusMessage { get; set; }

    [ObservableProperty]
    public partial InfoBarSeverity StatusSeverity { get; set; }

    [ObservableProperty]
    public partial string TargetText { get; set; }

    [ObservableProperty]
    public partial string BootStatusText { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    public partial bool IsBusy { get; set; }

    /// <summary>模式下拉选项（手动 / 探针 / 自动）。</summary>
    public IReadOnlyList<string> ModeOptions { get; }

    /// <summary>过程输出行。</summary>
    public ObservableCollection<string> Lines { get; } = [];

    /// <summary>状态栏是否打开。</summary>
    public bool IsStatusOpen => StatusMessage.Length > 0;

    /// <summary>是否空闲（可点击操作按钮）。</summary>
    public bool IsIdle => !IsBusy;

    /// <summary>当前是否为 auto 模式。</summary>
    public bool IsAutoMode => ModeIndex == 2;

    /// <summary>auto 专属选项可见性。</summary>
    public Visibility AutoOptionsVisibility => IsAutoMode ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>当前模式说明。</summary>
    public string ModeHint => ModeIndex switch
    {
        1 => _strings.Get("PeDeploy.ModeProbeHint"),
        2 => _strings.Get("PeDeploy.ModeAutoHint"),
        _ => _strings.Get("PeDeploy.ModeManualHint")
    };

    private PeGuidedMode SelectedMode => ModeIndex switch
    {
        1 => PeGuidedMode.Probe,
        2 => PeGuidedMode.Auto,
        _ => PeGuidedMode.Manual
    };

    /// <summary>刷新向导目标摘要与 PE 引导状态（只读）。</summary>
    public async Task RefreshAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            UpdateTargetText();
            await UpdateBootStatusAsync().ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>生成 PE 部署计划（写入暂存目录的 deploy-plan.json + diskpart 模板；不触碰磁盘与 BCD）。</summary>
    public async Task PreparePlanAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        Lines.Clear();
        StatusSeverity = InfoBarSeverity.Informational;
        StatusMessage = _strings.Get("PeDeploy.Preparing");
        try
        {
            var result = await _service.PrepareAsync(new PeDeployPlanOptions
            {
                Mode = SelectedMode,
                StagingDirectory = StagingDirectory,
                Description = Description,
                ConfirmToken = ConfirmToken,
                BcdToken = BcdToken,
                RebootOnSuccess = RebootOnSuccess
            }).ConfigureAwait(true);
            if (result.Plan is not null)
            {
                AppendPlan(result.Plan);
            }

            if (result.Succeeded)
            {
                Lines.Add(_strings.Format(
                    "PeDeploy.Prepared",
                    result.PlanFile,
                    result.CopiedTemplates,
                    result.TemplatesDirectory));
                StatusSeverity = InfoBarSeverity.Success;
                StatusMessage = _strings.Format("PeDeploy.PrepareOk", result.PlanFile);
            }
            else
            {
                foreach (var error in result.Errors)
                {
                    Lines.Add(_strings.Format("PeDeploy.ErrorLine", error));
                }

                StatusSeverity = InfoBarSeverity.Error;
                StatusMessage = _strings.Format("PeDeploy.PrepareFailed", string.Join("；", result.Errors));
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusSeverity = InfoBarSeverity.Error;
            StatusMessage = _strings.Format("PeDeploy.PrepareFailed", exception.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>注册一次性 PE 引导（apply=false 演练；apply=true 写入 BCD，调用方需已完成二次确认）。</summary>
    /// <param name="apply">是否真实写入 BCD。</param>
    public async Task RegisterBootAsync(bool apply)
    {
        if (IsBusy)
        {
            return;
        }

        var inputError = ValidateBootInputs();
        if (inputError is not null)
        {
            Fail(inputError);
            return;
        }

        IsBusy = true;
        StatusSeverity = InfoBarSeverity.Informational;
        StatusMessage = _strings.Format(
            "PeDeploy.Running",
            _strings.Get(apply ? "PeDeploy.RegisterApply" : "PeDeploy.RegisterDryRun"));
        try
        {
            var outcome = await _service.RegisterBootAsync(new PeBootRegisterRequest(
                WimPath.Trim(),
                string.IsNullOrWhiteSpace(SdiPath) ? null : SdiPath.Trim(),
                StagingDirectory.Trim(),
                _service.ArtifactDirectory,
                Description,
                apply,
                Force)).ConfigureAwait(true);
            ApplyBootOutcome(outcome, apply, register: true);
            await UpdateBootStatusAsync().ConfigureAwait(true);
        }
        catch (Exception exception) when (
            exception is BcdException
                or IOException
                or UnauthorizedAccessException
                or InvalidOperationException
                or ArgumentException
                or NotSupportedException)
        {
            Fail(_strings.Format("PeDeploy.RegisterFailed", exception.Message));
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>卸载由本应用注册的 PE 引导（apply=false 演练；apply=true 真实执行，调用方需已完成二次确认）。</summary>
    /// <param name="apply">是否真实执行。</param>
    public async Task UnregisterBootAsync(bool apply)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        StatusSeverity = InfoBarSeverity.Informational;
        StatusMessage = _strings.Format(
            "PeDeploy.Running",
            _strings.Get(apply ? "PeDeploy.UnregisterApply" : "PeDeploy.UnregisterDryRun"));
        try
        {
            var outcome = await _service.UnregisterBootAsync(apply).ConfigureAwait(true);
            ApplyBootOutcome(outcome, apply, register: false);
            await UpdateBootStatusAsync().ConfigureAwait(true);
        }
        catch (Exception exception) when (
            exception is BcdException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Fail(_strings.Format("PeDeploy.UnregisterFailed", exception.Message));
        }
        finally
        {
            IsBusy = false;
        }
    }

    private string? ValidateBootInputs()
    {
        if (string.IsNullOrWhiteSpace(WimPath))
        {
            return _strings.Get("PeDeploy.WimRequired");
        }

        if (string.IsNullOrWhiteSpace(StagingDirectory))
        {
            return _strings.Get("PeDeploy.StagingRequired");
        }

        return null;
    }

    private void UpdateTargetText()
    {
        var target = _service.DescribeTarget();
        TargetText = target.Ready
            ? _strings.Format("PeDeploy.TargetReady", target.Message)
            : _strings.Format("PeDeploy.TargetNotReady", target.Message);
    }

    private async Task UpdateBootStatusAsync()
    {
        try
        {
            var status = await _service.GetBootStatusAsync().ConfigureAwait(true);
            BootStatusText = FormatBootStatus(status);
        }
        catch (Exception exception) when (
            exception is BcdException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            BootStatusText = _strings.Format("PeDeploy.BootStatusFailed", exception.Message);
        }
    }

    private string FormatBootStatus(PeBootStatus status)
    {
        var builder = new StringBuilder();
        builder.AppendLine(_strings.Format(
            "PeDeploy.BootStatusLine",
            status.LoaderEntryExists ? _strings.Get("PeDeploy.Yes") : _strings.Get("PeDeploy.No"),
            status.LoaderGuid ?? _strings.Get("PeDeploy.None"),
            status.PendingBootSequence ?? _strings.Get("PeDeploy.None"),
            status.RamdiskOptionsExists ? _strings.Get("PeDeploy.Yes") : _strings.Get("PeDeploy.No")));
        builder.AppendLine(_strings.Format(
            "PeDeploy.BootStagingLine",
            status.StagingDirectory,
            status.StagingExists ? _strings.Get("PeDeploy.Yes") : _strings.Get("PeDeploy.No"),
            status.StagedFiles.Count));
        if (!string.IsNullOrWhiteSpace(status.HookResult))
        {
            builder.Append(_strings.Format("PeDeploy.BootHookLine", status.HookResult.Trim()));
        }

        return builder.ToString().TrimEnd();
    }

    private void AppendPlan(PeGuidedPlan plan)
    {
        var esp = plan.EspPartitionNumber is int espPartition
            ? espPartition.ToString(CultureInfo.InvariantCulture)
            : _strings.Get("PeDeploy.None");
        Lines.Add(_strings.Format("PeDeploy.PlanHeader", plan.Mode));
        Lines.Add(_strings.Format(
            "PeDeploy.PlanTarget",
            plan.DiskNumber,
            plan.WindowsPartitionNumber,
            esp,
            plan.WindowsCapacityGb,
            plan.Discriminator));
        Lines.Add(_strings.Format(
            "PeDeploy.PlanImage",
            plan.InstallIndex,
            plan.BootMode,
            string.IsNullOrWhiteSpace(plan.MediaRoot) ? _strings.Get("PeDeploy.MediaAuto") : plan.MediaRoot));
        Lines.Add(_strings.Format(
            "PeDeploy.PlanDrivers",
            plan.DriverDirs.Count,
            plan.DriverPackages.Count));
        if (plan.Mode == PeGuidedMode.Auto)
        {
            Lines.Add(_strings.Format(
                "PeDeploy.PlanTokens",
                plan.ConfirmToken ?? string.Empty,
                plan.BcdToken ?? string.Empty,
                plan.RebootOnSuccess ? _strings.Get("PeDeploy.Yes") : _strings.Get("PeDeploy.No")));
        }
    }

    private void ApplyBootOutcome(PeBootOutcome outcome, bool apply, bool register)
    {
        Lines.Clear();
        if (outcome.Plan is { } plan)
        {
            Lines.Add(_strings.Format(
                "PeDeploy.BootPlanHeader",
                plan.Operation,
                plan.PlanId,
                apply ? _strings.Get("PeDeploy.ApplyReal") : _strings.Get("PeDeploy.ApplyDryRun")));
            Lines.Add(_strings.Format("PeDeploy.BootPlanMeta", plan.Description, plan.StagingDirectory));
            foreach (var action in plan.Actions)
            {
                Lines.Add(string.IsNullOrWhiteSpace(action.Detail)
                    ? "  - [" + action.Kind + "] " + action.Target
                    : "  - [" + action.Kind + "] " + action.Target + "（" + action.Detail + "）");
            }
        }

        if (outcome.Report is { } report)
        {
            Lines.Add(_strings.Format("PeDeploy.BootReportSummary", report.Summary));
            foreach (var step in report.Steps)
            {
                Lines.Add("  · " + step);
            }
        }

        foreach (var error in outcome.Errors)
        {
            Lines.Add(_strings.Format("PeDeploy.ErrorLine", error));
        }

        if (!outcome.Succeeded)
        {
            Fail(_strings.Format(
                register ? "PeDeploy.RegisterFailed" : "PeDeploy.UnregisterFailed",
                string.Join("；", outcome.Errors)));
            return;
        }

        StatusSeverity = apply ? InfoBarSeverity.Success : InfoBarSeverity.Informational;
        StatusMessage = register
            ? _strings.Format(apply ? "PeDeploy.RegisterApplyOk" : "PeDeploy.RegisterDryRunOk", outcome.PlanFile ?? string.Empty)
            : _strings.Format(apply ? "PeDeploy.UnregisterApplyOk" : "PeDeploy.UnregisterDryRunOk", outcome.PlanFile ?? string.Empty);
        if (apply && register)
        {
            Lines.Add(_strings.Get("PeDeploy.RegisterNextStep"));
        }
        else if (apply && !register)
        {
            Lines.Add(_strings.Get("PeDeploy.UnregisterNextStep"));
        }
    }

    private void Fail(string message)
    {
        StatusSeverity = InfoBarSeverity.Error;
        StatusMessage = message;
    }
}
