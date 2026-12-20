using System.Collections.ObjectModel;
using System.Globalization;
using System.Security.Principal;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using DesktopOps.App.Services;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Pe;
using DesktopOps.Infrastructure.Pe.Bcd;
using DesktopOps.Infrastructure.Pe.Guided;
using DesktopOps.Infrastructure.Pe.Injection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.ViewModels;

/// <summary>闭环一键部署的运行状态（单按钮四状态）。</summary>
public enum ClosedLoopState
{
    /// <summary>未开始，可点击“一键部署”。</summary>
    Idle,

    /// <summary>进行中（四阶段推进）。</summary>
    Running,

    /// <summary>引导已写入，等待重启进入 FirPE。</summary>
    RebootPending,

    /// <summary>失败，展示错误卡片与重试。</summary>
    Failed
}

/// <summary>闭环部署阶段（进行中时推进）。</summary>
public enum ClosedLoopStage
{
    /// <summary>无阶段。</summary>
    None,

    /// <summary>校验 FirPE 载体结构。</summary>
    ProbeCarrier,

    /// <summary>注入部署载荷（产出 WIM/BOOT.SDI）。</summary>
    InjectPayload,

    /// <summary>生成 v2 部署计划（deploy-plan.json）。</summary>
    PreparePlan,

    /// <summary>注入完成，等待二次确认写入 BCD。</summary>
    AwaitingConfirm,

    /// <summary>写入一次性 PE 引导。</summary>
    RegisterBoot,

    /// <summary>等待重启。</summary>
    WaitReboot
}

/// <summary>闭环部署前的预检项。</summary>
/// <param name="Name">检查项名称。</param>
/// <param name="Passed">是否通过。</param>
/// <param name="Detail">说明。</param>
public sealed record PreflightItem(string Name, bool Passed, string Detail);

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
        CarrierKindOptions =
        [
            strings.Get("PeDeploy.CarrierKindDirectory"),
            strings.Get("PeDeploy.CarrierKindIso"),
            strings.Get("PeDeploy.CarrierKindInjectedIso")
        ];
        StagingDirectory = PeBootOrchestrator.DefaultStagingDirectory;
        Description = PeBootOrchestrator.DefaultDescription;
        WimPath = string.Empty;
        SdiPath = string.Empty;
        ConfirmToken = string.Empty;
        BcdToken = string.Empty;
        EmitFirstBootEvidence = true;
        TargetText = strings.Get("PeDeploy.TargetLoading");
        BootStatusText = string.Empty;
        StatusMessage = string.Empty;
        StatusSeverity = InfoBarSeverity.Informational;
        CarrierPath = string.Empty;
        PayloadDirectory = string.Empty;
        LoopStage = ClosedLoopStage.None;
        LoopStatusText = string.Empty;
        LoopStatusSeverity = InfoBarSeverity.Informational;
    }

    private string? _injectedWimPath;
    private string? _injectedSdiPath;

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

    /// <summary>是否在 unattend 中写入首次登录证据标记（默认开启）。</summary>
    [ObservableProperty]
    public partial bool EmitFirstBootEvidence { get; set; }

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

    /// <summary>FirPE 载体来源类型选项（本地目录 / ISO 文件 / 已注入 ISO 复用）。</summary>
    public IReadOnlyList<string> CarrierKindOptions { get; }

    /// <summary>FirPE 载体来源路径（目录或 ISO）。</summary>
    [ObservableProperty]
    public partial string CarrierPath { get; set; }

    /// <summary>载体来源类型索引（0 目录 / 1 ISO / 2 已注入 ISO）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CarrierPathHint))]
    public partial int CarrierKindIndex { get; set; }

    /// <summary>DesktopOps 载荷目录（可选；为空则仅注入钩子，探针模式）。</summary>
    [ObservableProperty]
    public partial string PayloadDirectory { get; set; }

    /// <summary>闭环运行状态。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoopIdle))]
    [NotifyPropertyChangedFor(nameof(IsLoopRunning))]
    [NotifyPropertyChangedFor(nameof(IsLoopRebootPending))]
    [NotifyPropertyChangedFor(nameof(IsLoopFailed))]
    [NotifyPropertyChangedFor(nameof(LoopIdleVisibility))]
    [NotifyPropertyChangedFor(nameof(LoopProgressVisibility))]
    [NotifyPropertyChangedFor(nameof(LoopRebootPendingVisibility))]
    [NotifyPropertyChangedFor(nameof(LoopFailedVisibility))]
    public partial ClosedLoopState LoopState { get; set; }

    /// <summary>闭环阶段（进行中推进）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoopAwaitingConfirm))]
    [NotifyPropertyChangedFor(nameof(LoopAwaitConfirmVisibility))]
    [NotifyPropertyChangedFor(nameof(LoopProgressVisibility))]
    public partial ClosedLoopStage LoopStage { get; set; }

    /// <summary>闭环过程状态文案。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoopStatusOpen))]
    public partial string LoopStatusText { get; set; }

    /// <summary>闭环状态严重性。</summary>
    [ObservableProperty]
    public partial InfoBarSeverity LoopStatusSeverity { get; set; }

    /// <summary>载体路径输入占位提示。</summary>
    public string CarrierPathHint => CarrierKindIndex switch
    {
        1 => _strings.Get("PeDeploy.CarrierIsoHint"),
        2 => _strings.Get("PeDeploy.CarrierInjectedIsoHint"),
        _ => _strings.Get("PeDeploy.CarrierDirectoryHint")
    };

    /// <summary>是否未开始（可点击一键部署）。</summary>
    public bool IsLoopIdle => LoopState == ClosedLoopState.Idle;

    /// <summary>是否进行中。</summary>
    public bool IsLoopRunning => LoopState == ClosedLoopState.Running;

    /// <summary>是否等待重启。</summary>
    public bool IsLoopRebootPending => LoopState == ClosedLoopState.RebootPending;

    /// <summary>是否失败。</summary>
    public bool IsLoopFailed => LoopState == ClosedLoopState.Failed;

    /// <summary>是否停在“等待二次确认写 BCD”。</summary>
    public bool IsLoopAwaitingConfirm => LoopStage == ClosedLoopStage.AwaitingConfirm;

    /// <summary>闭环状态栏是否打开。</summary>
    public bool IsLoopStatusOpen => LoopStatusText.Length > 0;

    /// <summary>“一键部署”主按钮可见性（未开始）。</summary>
    public Visibility LoopIdleVisibility => IsLoopIdle ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>进行中进度可见性（Running 且非二次确认）。</summary>
    public Visibility LoopProgressVisibility
        => IsLoopRunning && !IsLoopAwaitingConfirm ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>“确认写入 BCD”按钮可见性（等待二次确认）。</summary>
    public Visibility LoopAwaitConfirmVisibility => IsLoopAwaitingConfirm ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>等待重启提示可见性。</summary>
    public Visibility LoopRebootPendingVisibility => IsLoopRebootPending ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>失败重试可见性。</summary>
    public Visibility LoopFailedVisibility => IsLoopFailed ? Visibility.Visible : Visibility.Collapsed;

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
                RebootOnSuccess = RebootOnSuccess,
                EmitFirstBootEvidence = EmitFirstBootEvidence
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

    /// <summary>一键部署：预检 → 校验载体 → 注入载荷 → 生成计划 → 停在二次确认。</summary>
    public async Task StartDeploymentAsync()
    {
        if (!IsLoopIdle)
        {
            return;
        }

        var failures = RunPreflight().Where(item => !item.Passed).ToList();
        if (failures.Count > 0)
        {
            FailLoop(_strings.Format(
                "PeDeploy.PreflightFailed",
                string.Join("；", failures.Select(item => item.Name + "：" + item.Detail))));
            return;
        }

        var source = BuildCarrierSource(out var error);
        if (source is null)
        {
            FailLoop(error!);
            return;
        }

        _injectedWimPath = null;
        _injectedSdiPath = null;
        LoopState = ClosedLoopState.Running;
        LoopStatusSeverity = InfoBarSeverity.Informational;
        try
        {
            LoopStage = ClosedLoopStage.ProbeCarrier;
            LoopStatusText = _strings.Get("PeDeploy.LoopProbeCarrier");
            var probe = await _service.ProbeCarrierAsync(source).ConfigureAwait(true);
            if (!probe.Usable)
            {
                FailLoop(string.Join("；", probe.Errors));
                return;
            }

            LoopStage = ClosedLoopStage.InjectPayload;
            LoopStatusText = _strings.Get("PeDeploy.LoopInjectPayload");
            var inject = await _service.InjectCarrierAsync(
                new InjectRequest(
                    source,
                    ResolvePayloadDirectory(),
                    PeDeployService.PeManifestDirectory,
                    _service.PeBuildsDirectory,
                    ReuseIfValid: true,
                    DryRun: false),
                new Progress<InjectProgress>(OnInjectProgress)).ConfigureAwait(true);
            if (inject.Status is InjectStatus.Blocked or InjectStatus.Failed)
            {
                FailLoop(string.Join("；", inject.Errors));
                return;
            }

            _injectedWimPath = inject.WimPath;
            _injectedSdiPath = inject.SdiPath;

            LoopStage = ClosedLoopStage.PreparePlan;
            LoopStatusText = _strings.Get("PeDeploy.LoopPreparePlan");
            var prepare = await _service.PrepareDeploymentAsync(new PeDeployPlanOptions
            {
                Mode = SelectedMode,
                StagingDirectory = StagingDirectory,
                Description = Description,
                ConfirmToken = ConfirmToken,
                BcdToken = BcdToken,
                RebootOnSuccess = RebootOnSuccess,
                EmitFirstBootEvidence = EmitFirstBootEvidence,
                WimPath = _injectedWimPath,
                SdiPath = _injectedSdiPath,
                CarrierKind = source.Kind
            }).ConfigureAwait(true);
            if (!prepare.Succeeded)
            {
                FailLoop(string.Join("；", prepare.Errors));
                return;
            }

            LoopStage = ClosedLoopStage.AwaitingConfirm;
            LoopStatusSeverity = InfoBarSeverity.Warning;
            LoopStatusText = _strings.Get("PeDeploy.LoopAwaitConfirm");
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or InvalidOperationException
                or ArgumentException
                or NotSupportedException)
        {
            FailLoop(exception.Message);
        }
    }

    /// <summary>二次确认后写入一次性 PE 引导（用注入后的 WIM/BOOT.SDI）。</summary>
    public async Task ConfirmRegisterAsync()
    {
        if (!IsLoopAwaitingConfirm)
        {
            return;
        }

        if (_injectedWimPath is null)
        {
            FailLoop(_strings.Get("PeDeploy.LoopMissingWim"));
            return;
        }

        LoopStage = ClosedLoopStage.RegisterBoot;
        LoopStatusSeverity = InfoBarSeverity.Informational;
        LoopStatusText = _strings.Get("PeDeploy.LoopRegisterBoot");
        try
        {
            var outcome = await _service.RegisterBootAsync(new PeBootRegisterRequest(
                _injectedWimPath,
                _injectedSdiPath,
                StagingDirectory.Trim(),
                _service.ArtifactDirectory,
                Description,
                Apply: true,
                Force)).ConfigureAwait(true);
            if (!outcome.Succeeded)
            {
                FailLoop(string.Join("；", outcome.Errors));
                return;
            }

            LoopStage = ClosedLoopStage.WaitReboot;
            LoopState = ClosedLoopState.RebootPending;
            LoopStatusSeverity = InfoBarSeverity.Success;
            LoopStatusText = _strings.Get("PeDeploy.LoopRebootPending");
        }
        catch (Exception exception) when (
            exception is BcdException
                or IOException
                or UnauthorizedAccessException
                or InvalidOperationException
                or ArgumentException
                or NotSupportedException)
        {
            FailLoop(exception.Message);
        }
    }

    /// <summary>失败/待重启后重置回未开始（供重试）。</summary>
    public void ResetLoop()
    {
        if (IsLoopRunning || IsLoopIdle)
        {
            return;
        }

        LoopStage = ClosedLoopStage.None;
        LoopState = ClosedLoopState.Idle;
        LoopStatusText = string.Empty;
        _injectedWimPath = null;
        _injectedSdiPath = null;
    }

    /// <summary>闭环部署前的轻量预检：管理员权限、目标分区、载体路径、暂存目录。</summary>
    /// <returns>预检项列表（任一未通过即应阻断执行）。</returns>
    public IReadOnlyList<PreflightItem> RunPreflight()
    {
        var items = new List<PreflightItem>();

        var elevated = IsElevated();
        items.Add(new PreflightItem(
            _strings.Get("PeDeploy.PreflightElevation"),
            elevated,
            _strings.Get(elevated ? "PeDeploy.PreflightElevationOk" : "PeDeploy.PreflightElevationFail")));

        var target = _service.DescribeTarget();
        items.Add(new PreflightItem(_strings.Get("PeDeploy.PreflightTarget"), target.Ready, target.Message));

        var carrierOk = !string.IsNullOrWhiteSpace(CarrierPath);
        items.Add(new PreflightItem(
            _strings.Get("PeDeploy.PreflightCarrier"),
            carrierOk,
            carrierOk ? CarrierPath.Trim() : _strings.Get("PeDeploy.PreflightCarrierMissing")));

        var stagingOk = !string.IsNullOrWhiteSpace(StagingDirectory);
        items.Add(new PreflightItem(
            _strings.Get("PeDeploy.PreflightStaging"),
            stagingOk,
            stagingOk ? StagingDirectory.Trim() : _strings.Get("PeDeploy.PreflightStagingMissing")));

        return items;
    }

    private static bool IsElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception exception) when (
            exception is System.Security.SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private FirpeCarrierSource? BuildCarrierSource(out string? error)
    {
        if (string.IsNullOrWhiteSpace(CarrierPath))
        {
            error = _strings.Get("PeDeploy.CarrierRequired");
            return null;
        }

        var kind = CarrierKindIndex switch
        {
            1 => FirpeCarrierKind.Iso,
            2 => FirpeCarrierKind.InjectedIso,
            _ => FirpeCarrierKind.Directory
        };
        error = null;
        return new FirpeCarrierSource(kind, CarrierPath.Trim());
    }

    private string? ResolvePayloadDirectory()
        => string.IsNullOrWhiteSpace(PayloadDirectory) ? null : PayloadDirectory.Trim();

    private void OnInjectProgress(InjectProgress progress)
    {
        LoopStatusText = progress.Stage switch
        {
            "probe" => _strings.Get("PeDeploy.LoopInjectProbe"),
            "extract" => _strings.Get("PeDeploy.LoopInjectExtract"),
            "inject" => _strings.Get("PeDeploy.LoopInjectInject"),
            "commit" => _strings.Get("PeDeploy.LoopInjectCommit"),
            _ => _strings.Get("PeDeploy.LoopInjectPayload")
        };
    }

    private void FailLoop(string message)
    {
        LoopStage = ClosedLoopStage.None;
        LoopState = ClosedLoopState.Failed;
        LoopStatusSeverity = InfoBarSeverity.Error;
        LoopStatusText = message;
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
