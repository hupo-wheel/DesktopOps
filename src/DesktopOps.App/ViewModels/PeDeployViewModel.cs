using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using DesktopOps.App.Services;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Pe;
using DesktopOps.Infrastructure.Pe.Bcd;
using DesktopOps.Infrastructure.Pe.Guided;
using DesktopOps.Infrastructure.Pe.Injection;
using Microsoft.UI.Dispatching;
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
    private readonly DeploymentDraft _draft;
    private readonly Func<(bool Succeeded, string? Error)>? _ensureUnattend;
    private bool _initializing;
    private CancellationTokenSource? _deployCts;
    private TaskCompletionSource? _deployCompletion;
    private DispatcherQueueTimer? _autoRebootTimer;

    /// <summary>执行轨迹事件：阶段推进、计划输出与错误信息，供执行中心终端显示。</summary>
    public event Action<ExecutionLogLevel, string>? LogEmitted;

    /// <summary>创建显示模型。</summary>
    /// <param name="strings">资源文案。</param>
    /// <param name="service">PE 引导部署服务。</param>
    /// <param name="ensureUnattend">可选：开始重装前按当前向导会话重新生成 unattend.xml 的回调。</param>
    public PeDeployViewModel(
        StringResources strings,
        PeDeployService service,
        Func<(bool Succeeded, string? Error)>? ensureUnattend = null)
    {
        ArgumentNullException.ThrowIfNull(strings);
        ArgumentNullException.ThrowIfNull(service);
        _strings = strings;
        _service = service;
        _ensureUnattend = ensureUnattend;
        _draft = service.LoadDraft();
        _initializing = true;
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
        CarrierKindIndex = _draft.CarrierKindIndex;
        CarrierPath = _draft.CarrierPath;
        PayloadDirectory = _draft.PayloadDirectory;
        StagingDirectory = string.IsNullOrWhiteSpace(_draft.StagingDirectory)
            ? PeBootOrchestrator.DefaultStagingDirectory
            : _draft.StagingDirectory;
        Description = string.IsNullOrWhiteSpace(_draft.Description)
            ? PeBootOrchestrator.DefaultDescription
            : _draft.Description;
        ConfirmToken = _draft.ConfirmToken;
        BcdToken = _draft.BcdToken;

        // 闭环默认：auto 模式（确认串留空时由服务按当前目标自动固化）+ 部署成功后自动重启进入新系统（仍由授权绑定）。
        ModeIndex = _draft.ModeIndex;
        RebootOnSuccess = _draft.RebootOnSuccess;
        EmitFirstBootEvidence = _draft.EmitFirstBootEvidence;
        Force = _draft.Force;
        WimPath = string.Empty;
        SdiPath = string.Empty;
        _injectedWimPath = string.IsNullOrWhiteSpace(_draft.InjectedWimPath) ? null : _draft.InjectedWimPath;
        _injectedSdiPath = string.IsNullOrWhiteSpace(_draft.InjectedSdiPath) ? null : _draft.InjectedSdiPath;
        TargetText = strings.Get("PeDeploy.TargetLoading");
        BootStatusText = string.Empty;
        StatusMessage = string.Empty;
        StatusSeverity = InfoBarSeverity.Informational;
        ReportText = string.Empty;
        LoopStage = ClosedLoopStage.None;
        LoopStatusText = string.Empty;
        LoopStatusSeverity = InfoBarSeverity.Informational;
        _initializing = false;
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

    /// <summary>闭环执行进度（0-100，供执行中心 GNOME 风格进度条）。</summary>
    [ObservableProperty]
    public partial double RunProgress { get; set; }

    /// <summary>当前执行到的步骤序号（1-7；0 表示未开始）。</summary>
    [ObservableProperty]
    public partial int RunStepIndex { get; set; }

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

    /// <summary>执行中心四态（来自作业状态机 + 引导状态 + 结果回读）。</summary>
    [ObservableProperty]
    public partial DeploymentCenterState CenterState { get; set; }

    /// <summary>「重装报告」对话框全文。</summary>
    [ObservableProperty]
    public partial string ReportText { get; set; }

    /// <summary>当前错误卡片（说人话 + 修复建议；无错误时为 null）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasErrorCard))]
    [NotifyPropertyChangedFor(nameof(ErrorCardVisibility))]
    public partial UserErrorCard? ErrorCard { get; set; }

    /// <summary>是否存在错误卡片。</summary>
    public bool HasErrorCard => ErrorCard is not null;

    /// <summary>错误卡片可见性。</summary>
    public Visibility ErrorCardVisibility => ErrorCard is not null ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>主按钮①「开始重装（准备安装环境）」可见性。</summary>
    public Visibility StartDeployVisibility
        => IsLoopIdle && CenterState == DeploymentCenterState.Draft ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>主按钮②「设置重启后自动安装」可见性（本次会话已就绪或上次已准备）。</summary>
    public Visibility SetBootVisibility
        => IsLoopAwaitingConfirm || (IsLoopIdle && CenterState == DeploymentCenterState.Prepared)
            ? Visibility.Visible
            : Visibility.Collapsed;

    /// <summary>主按钮③「立即重启开始安装」与「取消本次引导」可见性。</summary>
    public Visibility RebootVisibility
        => IsLoopRebootPending || (IsLoopIdle && CenterState == DeploymentCenterState.BootRegistered)
            ? Visibility.Visible
            : Visibility.Collapsed;

    /// <summary>主按钮④a「查看重装报告」可见性。</summary>
    public Visibility ReportVisibility
        => IsLoopIdle && CenterState == DeploymentCenterState.Completed ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>主按钮④b「重试安装」可见性。</summary>
    public Visibility RetryVisibility
        => IsLoopFailed || (IsLoopIdle && CenterState == DeploymentCenterState.Failed)
            ? Visibility.Visible
            : Visibility.Collapsed;

    /// <summary>是否允许取消当前准备并返回更换镜像（尚未真正开始安装）。</summary>
    public bool CanChangeImage
        => IsLoopRunning || (IsLoopIdle && CenterState is DeploymentCenterState.Prepared or DeploymentCenterState.BootRegistered);

    /// <summary>「更换镜像」按钮可见性（准备中、已准备或已设引导但尚未重启安装）。</summary>
    public Visibility ChangeImageVisibility
        => CanChangeImage ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>「更换镜像」按钮文案（准备进行中提示会取消当前准备）。</summary>
    public string ChangeImageText
        => IsLoopRunning && !IsLoopAwaitingConfirm
            ? _strings.Get("PeDeploy.CancelAndChangeImage")
            : _strings.Get("PeDeploy.ChangeImage");

    /// <summary>过程输出行。</summary>
    public ObservableCollection<string> Lines { get; } = [];

    /// <summary>驱动准备摘要行（虚拟机跳过、存储控制器、备份与版本选择）。</summary>
    public ObservableCollection<string> DriverSummaryLines { get; } = [];

    /// <summary>驱动准备摘要卡可见性（存在最近一次驱动准备结果时显示）。</summary>
    public Visibility DriverSummaryVisibility
        => _service.LastDriverPreparation is null ? Visibility.Collapsed : Visibility.Visible;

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
            await RefreshCenterStateAsync().ConfigureAwait(true);
            RefreshDriverSummary();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RefreshCenterStateAsync()
    {
        try
        {
            var snapshot = await _service.GetCenterSnapshotAsync().ConfigureAwait(true);
            CenterState = snapshot.State;
            ReportText = snapshot.ReportText;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // 状态回读失败不阻断界面刷新。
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

    /// <summary>一键部署：预检 → 校验载体 → 注入载荷 → 生成计划 →（自动模式）写 BCD → 10 秒后自动重启。</summary>
    /// <param name="autoAdvance">true 时将自动写入一次性 PE 引导并在 10 秒后自动重启，无需人工确认。</param>
    public async Task StartDeploymentAsync(bool autoAdvance = false)
    {
        if (!IsLoopIdle)
        {
            return;
        }

        StopAutoRebootCountdown();
        var cts = new CancellationTokenSource();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _deployCts = cts;
        _deployCompletion = completion;
        try
        {
            ErrorCard = null;
            ClearDriverSummary();
            RunProgress = 0;
            RunStepIndex = 1;
            Emit(ExecutionLogLevel.Info, _strings.Get("DeployCenter.TraceStart"));
            var preflight = await RunPreflightAsync().ConfigureAwait(true);
            var failures = preflight.Where(item => !item.Passed).ToList();
            if (failures.Count > 0)
            {
                FailLoop(_strings.Format(
                    "PeDeploy.PreflightFailed",
                    string.Join("；", failures.Select(item => item.Name + "：" + item.Detail))));
                return;
            }

            Emit(ExecutionLogLevel.Success, _strings.Format("DeployCenter.TracePreflightPassed", preflight.Count));
            var payloadDirectory = ResolvePayloadDirectory(out var payloadError);
            if (payloadError is not null)
            {
                FailLoop(payloadError);
                return;
            }

            var source = BuildCarrierSource(out var error);
            if (source is null)
            {
                FailLoop(error!);
                return;
            }

            // 按当前向导会话（用户名/密码/优化等）重新生成真实 unattend.xml，确保进入 v2 计划与暂存目录。
            if (_ensureUnattend is not null)
            {
                var generated = _ensureUnattend();
                if (!generated.Succeeded)
                {
                    FailLoop("生成自动安装配置文件失败：" + (generated.Error ?? "未知原因"));
                    return;
                }
            }

            _injectedWimPath = null;
            _injectedSdiPath = null;
            LoopState = ClosedLoopState.Running;
            LoopStatusSeverity = InfoBarSeverity.Informational;

            RunStepIndex = 2;
            RunProgress = 12;
            LoopStage = ClosedLoopStage.ProbeCarrier;
            LoopStatusText = _strings.Get("PeDeploy.LoopProbeCarrier");
            Emit(ExecutionLogLevel.Info, LoopStatusText);
            var probe = await _service.ProbeCarrierAsync(source, cts.Token).ConfigureAwait(true);
            if (!probe.Usable)
            {
                FailLoop(string.Join("；", probe.Errors));
                return;
            }

            RunStepIndex = 3;
            RunProgress = 25;
            LoopStage = ClosedLoopStage.InjectPayload;
            LoopStatusText = _strings.Get("PeDeploy.LoopInjectPayload");
            Emit(ExecutionLogLevel.Info, LoopStatusText);
            var inject = await _service.InjectCarrierAsync(
                new InjectRequest(
                    source,
                    payloadDirectory,
                    PeDeployService.PeManifestDirectory,
                    _service.PeBuildsDirectory,
                    ReuseIfValid: true,
                    DryRun: false),
                new Progress<InjectProgress>(OnInjectProgress),
                cts.Token).ConfigureAwait(true);
            if (inject.Status is InjectStatus.Blocked or InjectStatus.Failed)
            {
                FailLoop(string.Join("；", inject.Errors));
                return;
            }

            _injectedWimPath = inject.WimPath;
            _injectedSdiPath = inject.SdiPath;
            PersistDraft();

            RunStepIndex = 4;
            RunProgress = 55;
            LoopStage = ClosedLoopStage.PreparePlan;
            LoopStatusText = _strings.Get("DeployCenter.Step4");
            Emit(ExecutionLogLevel.Info, "开始准备安装介质并备份原系统驱动…");
            var prepare = await _service.PrepareDeploymentAsync(
                new PeDeployPlanOptions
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
                },
                progress: new Progress<string>(text =>
                {
                    // Progress<T> 可能在失败后异步回调到 UI 线程，避免覆盖已显示的错误状态。
                    if (!IsLoopRunning || LoopStage != ClosedLoopStage.PreparePlan)
                    {
                        return;
                    }

                    if (text.StartsWith("正在生成 v2 部署计划", StringComparison.Ordinal))
                    {
                        RunStepIndex = 5;
                        RunProgress = Math.Max(RunProgress, 64);
                    }

                    LoopStatusText = text;
                    Emit(ExecutionLogLevel.Info, text);
                }),
                cancellationToken: cts.Token).ConfigureAwait(true);
            RefreshDriverSummary();
            if (!prepare.Succeeded)
            {
                FailLoop(string.Join("；", prepare.Errors));
                return;
            }

            RunProgress = 72;
            RunStepIndex = 6;
            CenterState = DeploymentCenterState.Prepared;
            LoopStage = ClosedLoopStage.AwaitingConfirm;
            LoopStatusSeverity = InfoBarSeverity.Warning;
            LoopStatusText = _strings.Get("PeDeploy.LoopAwaitConfirm");
            Emit(ExecutionLogLevel.Warning, LoopStatusText);

            if (autoAdvance)
            {
                await ConfirmRegisterAsync().ConfigureAwait(true);
                if (LoopState == ClosedLoopState.RebootPending)
                {
                    StartAutoRebootCountdown();
                }
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            HandleDeployCanceled();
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
        finally
        {
            if (ReferenceEquals(_deployCts, cts))
            {
                _deployCts = null;
            }

            cts.Dispose();
            if (ReferenceEquals(_deployCompletion, completion))
            {
                _deployCompletion = null;
            }

            completion.TrySetResult();
        }
    }

    private void HandleDeployCanceled()
    {
        _service.ResetPreparation();
        ResetToDraftState();
        LoopStatusSeverity = InfoBarSeverity.Warning;
        LoopStatusText = _strings.Get("PeDeploy.LoopCanceled");
        Emit(ExecutionLogLevel.Warning, LoopStatusText);
    }

    /// <summary>取消当前准备（未真正开始安装），清除旧计划状态并允许返回更换镜像。</summary>
    /// <returns>已回到未准备状态时返回 true；取消失败返回 false。</returns>
    public async Task<bool> CancelDeploymentForImageChangeAsync()
    {
        StopAutoRebootCountdown();
        if (IsBusy)
        {
            return false;
        }

        var completion = _deployCompletion;
        if (completion is not null)
        {
            _deployCts?.Cancel();
            await completion.Task.ConfigureAwait(true);

            // 取消与收尾可能同时发生：统一把尚未注册引导的作业和界面状态回退到草稿。
            if (!_service.ResetPreparation())
            {
                Fail(_strings.Get("PeDeploy.ChangeImageResetFailed"));
                return false;
            }

            ResetToDraftState();
            LoopStatusText = string.Empty;
            return true;
        }

        if (IsLoopRebootPending || CenterState == DeploymentCenterState.BootRegistered)
        {
            IsBusy = true;
            try
            {
                var outcome = await _service.UnregisterBootAsync(apply: true).ConfigureAwait(true);
                if (!outcome.Succeeded)
                {
                    Fail(_strings.Format(
                        "PeDeploy.ChangeImageUnregisterFailed",
                        string.Join("；", outcome.Errors)));
                    return false;
                }

                Emit(ExecutionLogLevel.Success, _strings.Format(
                    "PeDeploy.UnregisterApplyOk",
                    outcome.PlanFile ?? string.Empty));
                ApplyBootOutcome(outcome, apply: true, register: false);
                await UpdateBootStatusAsync().ConfigureAwait(true);
                ResetToDraftState();
                LoopStatusText = string.Empty;
                _service.ResetPreparation();
                return true;
            }
            catch (Exception exception) when (
                exception is BcdException
                    or IOException
                    or UnauthorizedAccessException
                    or InvalidOperationException)
            {
                Fail(_strings.Format("PeDeploy.ChangeImageUnregisterFailed", exception.Message));
                return false;
            }
            finally
            {
                IsBusy = false;
            }
        }

        if (!_service.ResetPreparation())
        {
            Fail(_strings.Get("PeDeploy.ChangeImageResetFailed"));
            return false;
        }

        ResetToDraftState();
        LoopStatusText = string.Empty;
        return true;
    }

    private void ResetToDraftState()
    {
        StopAutoRebootCountdown();
        LoopStage = ClosedLoopStage.None;
        LoopState = ClosedLoopState.Idle;
        CenterState = DeploymentCenterState.Draft;
        RunProgress = 0;
        RunStepIndex = 0;
        ErrorCard = null;
        _injectedWimPath = null;
        _injectedSdiPath = null;
        ClearDriverSummary();
    }

    /// <summary>二次确认后写入一次性 PE 引导（用注入后的 WIM/BOOT.SDI）。</summary>
    public async Task ConfirmRegisterAsync()
    {
        if (!IsLoopAwaitingConfirm && !(IsLoopIdle && CenterState == DeploymentCenterState.Prepared))
        {
            return;
        }

        if (_injectedWimPath is null)
        {
            FailLoop(_strings.Get("PeDeploy.LoopMissingWim"));
            return;
        }

        ErrorCard = null;
        if (IsLoopIdle)
        {
            LoopState = ClosedLoopState.Running;
        }

        LoopStage = ClosedLoopStage.RegisterBoot;
        RunStepIndex = 7;
        RunProgress = Math.Max(RunProgress, 78);
        LoopStatusSeverity = InfoBarSeverity.Informational;
        LoopStatusText = _strings.Get("PeDeploy.LoopRegisterBoot");
        Emit(ExecutionLogLevel.Info, LoopStatusText);
        try
        {
            var request = new PeBootRegisterRequest(
                _injectedWimPath,
                _injectedSdiPath,
                StagingDirectory.Trim(),
                _service.ArtifactDirectory,
                Description,
                Apply: true,
                Force);
            var outcome = await _service.RegisterBootAsync(request).ConfigureAwait(true);
            if (!outcome.Succeeded && !Force && IsRecoverableBootConflict(outcome.Errors))
            {
                Emit(ExecutionLogLevel.Warning, "检测到上次中断留下的 PE 暂存或引导残留，正在自动覆盖修复并继续执行…");
                outcome = await _service.RegisterBootAsync(request with { Force = true }).ConfigureAwait(true);
            }
            if (!outcome.Succeeded)
            {
                FailLoop(string.Join("；", outcome.Errors));
                return;
            }

            RunStepIndex = 8;
            RunProgress = 92;
            Emit(ExecutionLogLevel.Success, _strings.Format("DeployCenter.TraceBootRegistered", outcome.PlanFile ?? string.Empty));
            LoopStage = ClosedLoopStage.WaitReboot;
            LoopState = ClosedLoopState.RebootPending;
            CenterState = DeploymentCenterState.BootRegistered;
            LoopStatusSeverity = InfoBarSeverity.Success;
            LoopStatusText = _strings.Get("PeDeploy.LoopRebootPending");
            Emit(ExecutionLogLevel.Success, LoopStatusText);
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
            FailLoop(exception.Message);
        }
    }

    /// <summary>立即重启进入自动安装环境（调用方须先完成人工确认；重启失败仅显示错误，不改状态）。</summary>
    public async Task RebootNowAsync()
    {
        StopAutoRebootCountdown();
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            StatusSeverity = InfoBarSeverity.Informational;
            StatusMessage = _strings.Get("PeDeploy.Rebooting");
            var result = await _service.RebootForInstallAsync().ConfigureAwait(true);
            if (result.Succeeded)
            {
                Emit(ExecutionLogLevel.Info, _strings.Get("PeDeploy.Rebooting"));
                StatusSeverity = InfoBarSeverity.Success;
                StatusMessage = _strings.Get("PeDeploy.Rebooting");
            }
            else
            {
                Fail(_strings.Format("PeDeploy.RebootFailed", result.Error ?? string.Empty));
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>取消本次一次性引导（按归属卸载并回到“已就绪未注册”）。</summary>
    public async Task CancelBootAsync()
    {
        StopAutoRebootCountdown();
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        StatusSeverity = InfoBarSeverity.Informational;
        StatusMessage = _strings.Format("PeDeploy.Running", _strings.Get("PeDeploy.UnregisterApply"));
        try
        {
            var outcome = await _service.UnregisterBootAsync(apply: true).ConfigureAwait(true);
            ApplyBootOutcome(outcome, apply: true, register: false);
            if (outcome.Succeeded)
            {
                Emit(ExecutionLogLevel.Success, _strings.Format("PeDeploy.UnregisterApplyOk", outcome.PlanFile ?? string.Empty));
                LoopStage = ClosedLoopStage.None;
                LoopState = ClosedLoopState.Idle;
                LoopStatusText = string.Empty;
                RunProgress = 0;
                RunStepIndex = 0;
                await UpdateBootStatusAsync().ConfigureAwait(true);
                await RefreshCenterStateAsync().ConfigureAwait(true);
            }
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

    /// <summary>失败/待重启后重置回未开始（供重试）。</summary>
    public void ResetLoop()
    {
        StopAutoRebootCountdown();
        if (IsLoopRunning || (IsLoopIdle && CenterState != DeploymentCenterState.Failed))
        {
            return;
        }

        LoopStage = ClosedLoopStage.None;
        LoopState = ClosedLoopState.Idle;
        LoopStatusText = string.Empty;
        ErrorCard = null;
        CenterState = DeploymentCenterState.Draft;
        RunProgress = 0;
        RunStepIndex = 0;
        _injectedWimPath = null;
        _injectedSdiPath = null;
        PersistDraft();
    }

    /// <summary>闭环部署前的只读预检：管理员、系统版本、镜像、目标、载体、暂存、引导与残留。</summary>
    /// <returns>预检项列表（Fail 项阻断执行，Warning 允许继续）。</returns>
    public async Task<IReadOnlyList<PreflightItem>> RunPreflightAsync()
    {
        var checks = await _service.EvaluatePreflightAsync(CarrierPath, StagingDirectory, bootConflict: false)
            .ConfigureAwait(true);
        return checks.Select(check => new PreflightItem(
            check.Title,
            check.Severity != PreflightSeverity.Fail,
            check.Severity == PreflightSeverity.Pass
                ? check.Message
                : check.Message + (string.IsNullOrWhiteSpace(check.FixHint) ? string.Empty : "（" + check.FixHint + "）"))).ToList();
    }

    private void PersistDraft()
    {
        if (_initializing)
        {
            return;
        }

        _draft.CarrierKindIndex = CarrierKindIndex;
        _draft.CarrierPath = CarrierPath ?? string.Empty;
        _draft.PayloadDirectory = PayloadDirectory ?? string.Empty;
        _draft.StagingDirectory = StagingDirectory ?? string.Empty;
        _draft.Description = Description ?? string.Empty;
        _draft.ConfirmToken = ConfirmToken ?? string.Empty;
        _draft.BcdToken = BcdToken ?? string.Empty;
        _draft.ModeIndex = ModeIndex;
        _draft.RebootOnSuccess = RebootOnSuccess;
        _draft.EmitFirstBootEvidence = EmitFirstBootEvidence;
        _draft.Force = Force;
        _draft.InjectedWimPath = _injectedWimPath;
        _draft.InjectedSdiPath = _injectedSdiPath;
        _service.SaveDraft(_draft);
    }

    partial void OnCarrierKindIndexChanged(int value) => PersistDraft();

    partial void OnCarrierPathChanged(string value) => PersistDraft();

    partial void OnPayloadDirectoryChanged(string value) => PersistDraft();

    partial void OnStagingDirectoryChanged(string value) => PersistDraft();

    partial void OnDescriptionChanged(string value) => PersistDraft();

    partial void OnModeIndexChanged(int value) => PersistDraft();

    partial void OnRebootOnSuccessChanged(bool value) => PersistDraft();

    partial void OnEmitFirstBootEvidenceChanged(bool value) => PersistDraft();

    partial void OnForceChanged(bool value) => PersistDraft();

    partial void OnConfirmTokenChanged(string value) => PersistDraft();

    partial void OnBcdTokenChanged(string value) => PersistDraft();

    partial void OnCenterStateChanged(DeploymentCenterState value) => NotifyCenterButtons();

    partial void OnLoopStateChanged(ClosedLoopState value) => NotifyCenterButtons();

    partial void OnLoopStageChanged(ClosedLoopStage value) => NotifyCenterButtons();

    private void ClearDriverSummary()
    {
        DriverSummaryLines.Clear();
        OnPropertyChanged(nameof(DriverSummaryVisibility));
    }

    private void RefreshDriverSummary()
    {
        DriverSummaryLines.Clear();
        if (_service.LastDriverPreparation is not { } driver)
        {
            OnPropertyChanged(nameof(DriverSummaryVisibility));
            return;
        }

        if (driver.SkippedAllDrivers)
        {
            DriverSummaryLines.Add(_strings.Format(
                "PeDeploy.DriverSummaryVmSkip",
                driver.VirtualMachine.Platform ?? _strings.Get("PeDeploy.None")));
            OnPropertyChanged(nameof(DriverSummaryVisibility));
            return;
        }

        DriverSummaryLines.Add(_strings.Format(
            "PeDeploy.DriverSummaryStorage",
            FormatStorageKind(driver.StorageController.Kind),
            _strings.Get(driver.StorageController.RequiresDriverInjection
                ? "PeDeploy.DriverSummaryStorageRequired"
                : "PeDeploy.DriverSummaryStorageNormal")));
        if (driver.Backup is { } backup)
        {
            DriverSummaryLines.Add(_strings.Format(
                "PeDeploy.DriverSummaryBackup",
                backup.Packages.Count,
                backup.Excluded.Count,
                backup.DestinationDirectory));
            if (backup.Errors.Count > 0)
            {
                DriverSummaryLines.Add(_strings.Format("PeDeploy.DriverSummaryBackupErrors", backup.Errors.Count));
            }
        }

        if (driver.StorageController.RequiresDriverInjection)
        {
            DriverSummaryLines.Add(_strings.Format(
                "PeDeploy.DriverSummaryStorageDriver",
                _strings.Get(driver.StorageDriverAvailable
                    ? "PeDeploy.DriverSummaryStorageReady"
                    : "PeDeploy.DriverSummaryStorageMissing"),
                driver.StorageDriverDirectories.Count));
        }

        var newer = driver.SelectionDecisions.Count(item =>
            item.SelectedSource == DesktopOps.Core.Drivers.DriverPackageSource.WindowsUpdate);
        DriverSummaryLines.Add(_strings.Format(
            "PeDeploy.DriverSummarySelection",
            driver.SelectionDecisions.Count,
            newer));
        foreach (var note in driver.Notes)
        {
            DriverSummaryLines.Add(_strings.Format("PeDeploy.DriverSummaryNote", note));
        }

        if (driver.Backup is { DryRun: false } written)
        {
            DriverSummaryLines.Add(_strings.Format(
                "PeDeploy.DriverSummaryReport",
                Path.Combine(written.DestinationDirectory, "driver-decision-report.json")));
        }

        OnPropertyChanged(nameof(DriverSummaryVisibility));
    }

    private string FormatStorageKind(DesktopOps.Core.Drivers.StorageControllerKind kind)
        => _strings.Get(kind switch
        {
            DesktopOps.Core.Drivers.StorageControllerKind.Ahci => "PeDeploy.StorageKindAhci",
            DesktopOps.Core.Drivers.StorageControllerKind.Nvme => "PeDeploy.StorageKindNvme",
            DesktopOps.Core.Drivers.StorageControllerKind.IntelVmd => "PeDeploy.StorageKindIntelVmd",
            DesktopOps.Core.Drivers.StorageControllerKind.AmdRaid => "PeDeploy.StorageKindAmdRaid",
            _ => "PeDeploy.StorageKindUnknown"
        });

    private void NotifyCenterButtons()
    {
        OnPropertyChanged(nameof(StartDeployVisibility));
        OnPropertyChanged(nameof(SetBootVisibility));
        OnPropertyChanged(nameof(RebootVisibility));
        OnPropertyChanged(nameof(ReportVisibility));
        OnPropertyChanged(nameof(RetryVisibility));
        OnPropertyChanged(nameof(LoopIdleVisibility));
        OnPropertyChanged(nameof(LoopRebootPendingVisibility));
        OnPropertyChanged(nameof(LoopFailedVisibility));
        OnPropertyChanged(nameof(CanChangeImage));
        OnPropertyChanged(nameof(ChangeImageVisibility));
        OnPropertyChanged(nameof(ChangeImageText));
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

    private void StartAutoRebootCountdown()
    {
        StopAutoRebootCountdown();
        var queue = DispatcherQueue.GetForCurrentThread();
        if (queue is null)
        {
            return;
        }

        var remaining = 10;
        LoopStatusSeverity = InfoBarSeverity.Warning;
        LoopStatusText = _strings.Format("PeDeploy.AutoRebootIn", remaining);
        Emit(ExecutionLogLevel.Warning, LoopStatusText);

        var timer = queue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1);
        timer.IsRepeating = true;
        timer.Tick += async (_, _) =>
        {
            if (!ReferenceEquals(_autoRebootTimer, timer))
            {
                return;
            }

            remaining--;
            if (remaining > 0)
            {
                LoopStatusText = _strings.Format("PeDeploy.AutoRebootIn", remaining);
                return;
            }

            StopAutoRebootCountdown();
            await RebootNowAsync().ConfigureAwait(true);
        };
        _autoRebootTimer = timer;
        timer.Start();
    }

    /// <summary>停止自动重启倒计时（离开页面、手动重启、取消引导或重置时调用）。</summary>
    public void StopAutoRebootCountdown()
    {
        var timer = _autoRebootTimer;
        _autoRebootTimer = null;
        timer?.Stop();
    }

    private string? ResolvePayloadDirectory(out string? error)
    {
        var resolution = PePayloadLocator.Resolve(
            PayloadDirectory,
            AppContext.BaseDirectory,
            requirePayload: SelectedMode != PeGuidedMode.Probe);
        error = resolution.Error;
        return resolution.Directory;
    }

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
        RunProgress = progress.Stage switch
        {
            "probe" => 28,
            "extract" => 36,
            "inject" => 44,
            "commit" => 52,
            _ => RunProgress
        };
        Emit(ExecutionLogLevel.Info, LoopStatusText);
    }

    private void Emit(ExecutionLogLevel level, string text)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            LogEmitted?.Invoke(level, text);
        }
    }

    private static bool IsRecoverableBootConflict(IEnumerable<string> errors)
        => errors.Any(error =>
            error.Contains("暂存文件已存在且内容与源不一致", StringComparison.Ordinal)
            || error.Contains("已有待执行的一次性引导", StringComparison.Ordinal)
            || error.Contains("ramdisksdipath 指向", StringComparison.Ordinal));

    private void FailLoop(string message)
    {
        StopAutoRebootCountdown();
        Emit(ExecutionLogLevel.Error, message);
        LoopStage = ClosedLoopStage.None;
        LoopState = ClosedLoopState.Failed;
        LoopStatusSeverity = InfoBarSeverity.Error;
        LoopStatusText = message;
        ErrorCard = UserErrorCatalog.FromFailure(message);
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
        if (_service.LastDriverPreparation is { } driver)
        {
            if (driver.SkippedAllDrivers)
            {
                Lines.Add(_strings.Format(
                    "PeDeploy.PlanDriverVmSkip",
                    driver.VirtualMachine.Platform ?? _strings.Get("PeDeploy.None")));
            }
            else
            {
                var packages = driver.Backup?.Packages.Count ?? 0;
                var excluded = driver.Backup?.Excluded.Count ?? 0;
                var newer = driver.SelectionDecisions.Count(item =>
                    item.SelectedSource == DesktopOps.Core.Drivers.DriverPackageSource.WindowsUpdate);
                Lines.Add(_strings.Format("PeDeploy.PlanDriverBackup", packages, excluded, newer));
                Lines.Add(_strings.Format("PeDeploy.PlanDriverStorage", driver.StorageController.Kind));
            }
        }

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
            Emit(ExecutionLogLevel.Info, Lines[^2]);
            Emit(ExecutionLogLevel.Info, Lines[^1]);
            foreach (var action in plan.Actions)
            {
                var line = string.IsNullOrWhiteSpace(action.Detail)
                    ? "  - [" + action.Kind + "] " + action.Target
                    : "  - [" + action.Kind + "] " + action.Target + "（" + action.Detail + "）";
                Lines.Add(line);
                Emit(ExecutionLogLevel.Command, line);
            }
        }

        if (outcome.Report is { } report)
        {
            var summaryLine = _strings.Format("PeDeploy.BootReportSummary", report.Summary);
            Lines.Add(summaryLine);
            Emit(ExecutionLogLevel.Info, summaryLine);
            foreach (var step in report.Steps)
            {
                Lines.Add("  · " + step);
                Emit(ExecutionLogLevel.Info, "  · " + step);
            }
        }

        foreach (var error in outcome.Errors)
        {
            var errorLine = _strings.Format("PeDeploy.ErrorLine", error);
            Lines.Add(errorLine);
            Emit(ExecutionLogLevel.Error, errorLine);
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
