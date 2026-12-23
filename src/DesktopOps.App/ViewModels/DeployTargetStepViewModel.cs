using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DesktopOps.App.Services;
using DesktopOps.Core.Deployment;
using DesktopOps.Core.Logging;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Drivers;
using DesktopOps.Infrastructure.Manifests.P4C;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DesktopOps.App.ViewModels;

/// <summary>向导第 3 步：本机只读探测与目标/安装/引导分区选择（方案 R 预检）。</summary>
public sealed partial class DeployTargetStepViewModel : ObservableObject
{
    private readonly WizardSession _session;
    private readonly LocalDiskProbe _probe;
    private readonly VirtualMachineDetector? _virtualMachine;
    private readonly StorageControllerProbe? _storageControllers;
    private readonly IStructuredLogger? _logger;
    private bool _suspendEvaluate;
    private DeployTargetLimits? _limits;
    private string? _diskpartTemplate;
    private string? _environmentError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyPropertyChangedFor(nameof(ProgressVisibility))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProbePanelVisibility))]
    [NotifyPropertyChangedFor(nameof(ManualPanelVisibility))]
    public partial bool IsManualMode { get; set; }

    [ObservableProperty]
    public partial DiskItem? SelectedDisk { get; set; }

    [ObservableProperty]
    public partial PartitionItem? SelectedWindowsPartition { get; set; }

    [ObservableProperty]
    public partial EspItem? SelectedEsp { get; set; }

    [ObservableProperty]
    public partial string ManualDiskText { get; set; }

    [ObservableProperty]
    public partial string ManualPartitionText { get; set; }

    [ObservableProperty]
    public partial string ManualEspText { get; set; }

    [ObservableProperty]
    public partial bool ManualAcknowledged { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStatusOpen))]
    public partial string StatusMessage { get; set; }

    [ObservableProperty]
    public partial InfoBarSeverity StatusSeverity { get; set; }

    [ObservableProperty]
    public partial string ProbeSummary { get; set; }

    [ObservableProperty]
    public partial string EspMessage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValidationOpen))]
    public partial string ValidationText { get; set; }

    [ObservableProperty]
    public partial InfoBarSeverity ValidationSeverity { get; set; }

    [ObservableProperty]
    public partial string TokenText { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewVisibility))]
    public partial string PreviewText { get; set; }

    [ObservableProperty]
    public partial bool CanGoNext { get; set; }

    [ObservableProperty]
    public partial bool IsVirtualMachine { get; set; }

    [ObservableProperty]
    public partial string VirtualMachinePlatform { get; set; }

    [ObservableProperty]
    public partial string StorageControllerSummary { get; set; }

    /// <summary>创建第 3 步显示模型。</summary>
    /// <param name="session">向导共享状态。</param>
    /// <param name="probe">本机只读探测器。</param>
    /// <param name="logger">结构化日志器（可选）。</param>
    /// <param name="virtualMachine">虚拟机探测器（可选）。</param>
    /// <param name="storageControllers">存储控制器探测器（可选）。</param>
    public DeployTargetStepViewModel(
        WizardSession session,
        LocalDiskProbe probe,
        IStructuredLogger? logger = null,
        VirtualMachineDetector? virtualMachine = null,
        StorageControllerProbe? storageControllers = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(probe);
        _session = session;
        _probe = probe;
        _virtualMachine = virtualMachine;
        _storageControllers = storageControllers;
        _logger = logger;
        VirtualMachinePlatform = string.Empty;
        StorageControllerSummary = string.Empty;
        StatusMessage = string.Empty;
        StatusSeverity = InfoBarSeverity.Informational;
        ProbeSummary = "进入本页后将自动探测本机磁盘（只读）…";
        EspMessage = string.Empty;
        ValidationText = string.Empty;
        ValidationSeverity = InfoBarSeverity.Informational;
        TokenText = "（尚未生成）";
        PreviewText = string.Empty;
        ManualDiskText = "0";
        ManualPartitionText = "3";
        ManualEspText = "0:1";
        LoadEnvironment();
        RestoreFromSession();
    }

    /// <summary>磁盘列表。</summary>
    public ObservableCollection<DiskItem> Disks { get; } = [];

    /// <summary>Windows 安装分区列表。</summary>
    public ObservableCollection<PartitionItem> WindowsPartitions { get; } = [];

    /// <summary>ESP 候选列表。</summary>
    public ObservableCollection<EspItem> EspCandidates { get; } = [];

    /// <summary>当前是否空闲。</summary>
    public bool IsNotBusy => !IsBusy;

    /// <summary>探测进度可见性。</summary>
    public Visibility ProgressVisibility => IsBusy ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>探测面板可见性。</summary>
    public Visibility ProbePanelVisibility => IsManualMode ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>手工面板可见性。</summary>
    public Visibility ManualPanelVisibility => IsManualMode ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>状态栏是否打开。</summary>
    public bool IsStatusOpen => StatusMessage.Length > 0;

    /// <summary>校验信息是否可见。</summary>
    public bool IsValidationOpen => ValidationText.Length > 0;

    /// <summary>diskpart 预览可见性。</summary>
    public Visibility PreviewVisibility => PreviewText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>进入本页或切回探测模式时自动执行只读磁盘探测，无需人工点击。</summary>
    /// <returns>执行任务。</returns>
    public async Task AutoProbeOnEnterAsync()
    {
        if (IsManualMode || IsBusy)
        {
            return;
        }

        await ProbeAsync().ConfigureAwait(true);
    }

    /// <summary>执行本机只读探测。</summary>
    /// <returns>执行任务。</returns>
    [RelayCommand]
    private async Task ProbeAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        SetStatus(InfoBarSeverity.Informational, "正在以管理员身份探测本机磁盘（只读）…");
        try
        {
            var snapshot = await _probe.RunAsync(CancellationToken.None);
            _session.DeployTarget.Snapshot = snapshot;
            ProbeSummary = string.Format(
                CultureInfo.CurrentCulture,
                "计算机 {0}｜系统盘 {1}｜固件 {2}｜探测于 {3:yyyy-MM-dd HH:mm:ss}",
                snapshot.ComputerName ?? "未知",
                snapshot.SystemDrive ?? "未知",
                string.IsNullOrWhiteSpace(snapshot.FirmwareType) ? "未知" : snapshot.FirmwareType,
                snapshot.CollectedAtUtc?.ToLocalTime() ?? DateTimeOffset.Now);
            PopulateFromSnapshot();
            var environment = await ProbeDriverEnvironmentAsync().ConfigureAwait(true);
            var summary = ProbeSummary + (environment.Length > 0 ? "｜" + environment : string.Empty);
            var skipDrivers = IsVirtualMachine;
            SetStatus(
                InfoBarSeverity.Success,
                skipDrivers
                    ? "已自动探测本机磁盘（只读），并预选目标磁盘、安装分区与引导分区；检测到虚拟机环境，将跳过全部驱动相关步骤。"
                    : "已自动探测本机磁盘（只读），并预选目标磁盘、安装分区与引导分区；可按需调整。");
            ProbeSummary = summary;
        }
        catch (EspProbeException exception)
        {
            SetStatus(InfoBarSeverity.Error, exception.Message);
            await LogFailureAsync(exception.Message).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // 探测失败必须显示在界面上，不能让异常中断页面
        catch (Exception exception)
        {
            SetStatus(InfoBarSeverity.Error, "本机磁盘探测失败：" + exception.Message);
            await LogFailureAsync(exception.Message).ConfigureAwait(true);
        }
#pragma warning restore CA1031
        finally
        {
            IsBusy = false;
            Evaluate();
        }
    }

    private async Task<string> ProbeDriverEnvironmentAsync()
    {
        var notes = new List<string>();
        IsVirtualMachine = false;
        VirtualMachinePlatform = string.Empty;
        StorageControllerSummary = string.Empty;
        if (_virtualMachine is not null)
        {
            var vm = await _virtualMachine.DetectAsync(CancellationToken.None).ConfigureAwait(true);
            IsVirtualMachine = vm.IsVirtualMachine;
            VirtualMachinePlatform = vm.Platform ?? string.Empty;
            if (vm.IsVirtualMachine)
            {
                notes.Add("虚拟机环境（" + (vm.Platform ?? "未知") + "）：跳过全部驱动相关步骤");
                return string.Join("｜", notes);
            }
        }

        if (_storageControllers is not null)
        {
            var storage = await _storageControllers.DetectAsync(CancellationToken.None).ConfigureAwait(true);
            StorageControllerSummary = storage.Kind switch
            {
                DesktopOps.Core.Drivers.StorageControllerKind.IntelVmd => "Intel VMD（需要阵列驱动）",
                DesktopOps.Core.Drivers.StorageControllerKind.AmdRaid => "AMD RAID（需要阵列驱动）",
                DesktopOps.Core.Drivers.StorageControllerKind.Ahci => "AHCI",
                DesktopOps.Core.Drivers.StorageControllerKind.Nvme => "NVMe",
                _ => string.Empty
            };
            if (!string.IsNullOrEmpty(StorageControllerSummary))
            {
                notes.Add("存储控制器：" + StorageControllerSummary);
            }
        }

        return string.Join("｜", notes);
    }

    partial void OnSelectedDiskChanged(DiskItem? value)
    {
        if (_suspendEvaluate)
        {
            return;
        }

        RebuildPartitionLists();
        Evaluate();
    }

    partial void OnSelectedWindowsPartitionChanged(PartitionItem? value) => Evaluate();

    partial void OnSelectedEspChanged(EspItem? value) => Evaluate();

    partial void OnIsManualModeChanged(bool value) => Evaluate();

    partial void OnManualDiskTextChanged(string value) => Evaluate();

    partial void OnManualPartitionTextChanged(string value) => Evaluate();

    partial void OnManualEspTextChanged(string value) => Evaluate();

    partial void OnManualAcknowledgedChanged(bool value) => Evaluate();

    private void LoadEnvironment()
    {
        try
        {
            var manifests = P4CManifestLoader.Load(Path.Combine(AppContext.BaseDirectory, "manifests", "p4c"));
            var partitioning = manifests.Deploy.Partitioning
                ?? throw new P4CManifestException("deploy.yaml", "缺少 partitioning 段。");
            _limits = new DeployTargetLimits(
                partitioning.WindowsMinimumSizeGb,
                partitioning.EspMinimumSizeMb,
                partitioning.RecoveryMinimumSizeMb,
                partitioning.RecoveryMinimumFreeMb);
            _diskpartTemplate = File.ReadAllText(Path.Combine(
                AppContext.BaseDirectory,
                "templates",
                "diskpart",
                P4CDeployPolicy.PlanRDiskpartTemplate));
            _environmentError = null;
        }
        catch (Exception exception) when (exception is P4CManifestException or IOException or UnauthorizedAccessException)
        {
            _limits = null;
            _diskpartTemplate = null;
            _environmentError = "部署配置加载失败：" + exception.Message;
        }
    }

    private void RestoreFromSession()
    {
        _suspendEvaluate = true;
        try
        {
            var state = _session.DeployTarget;
            IsManualMode = state.ManualMode;
            if (state.DiskNumber is int manualDisk)
            {
                ManualDiskText = manualDisk.ToString(CultureInfo.InvariantCulture);
            }

            if (state.WindowsPartitionNumber is int manualPartition)
            {
                ManualPartitionText = manualPartition.ToString(CultureInfo.InvariantCulture);
            }

            if (state.EspDiskNumber is int espDisk && state.EspPartitionNumber is int espPartition)
            {
                ManualEspText = string.Format(CultureInfo.InvariantCulture, "{0}:{1}", espDisk, espPartition);
            }

            ManualAcknowledged = state.ManualAcknowledged;
            if (state.Snapshot is not null)
            {
                var snapshot = state.Snapshot;
                ProbeSummary = string.Format(
                    CultureInfo.CurrentCulture,
                    "计算机 {0}｜系统盘 {1}｜固件 {2}｜探测于 {3:yyyy-MM-dd HH:mm:ss}",
                    snapshot.ComputerName ?? "未知",
                    snapshot.SystemDrive ?? "未知",
                    string.IsNullOrWhiteSpace(snapshot.FirmwareType) ? "未知" : snapshot.FirmwareType,
                    snapshot.CollectedAtUtc?.ToLocalTime() ?? DateTimeOffset.Now);
                PopulateFromSnapshot();
            }
        }
        finally
        {
            _suspendEvaluate = false;
        }

        Evaluate();
    }

    private void PopulateFromSnapshot()
    {
        var snapshot = _session.DeployTarget.Snapshot;
        if (snapshot is null)
        {
            return;
        }

        _suspendEvaluate = true;
        try
        {
            Disks.Clear();
            foreach (var disk in snapshot.Disks.OrderBy(item => item.Number))
            {
                Disks.Add(new DiskItem(disk));
            }

            var state = _session.DeployTarget;
            var systemPartition = DeployTargetPlanner.SystemPartition(snapshot);
            var diskNumber = state.DiskNumber
                ?? systemPartition?.DiskNumber
                ?? Disks.FirstOrDefault()?.Disk.Number;
            SelectedDisk = Disks.FirstOrDefault(item => item.Disk.Number == diskNumber);
            RebuildPartitionLists(preserveFromSession: true);
        }
        finally
        {
            _suspendEvaluate = false;
        }
    }

    private void RebuildPartitionLists() => RebuildPartitionLists(preserveFromSession: false);

    private void RebuildPartitionLists(bool preserveFromSession)
    {
        var snapshot = _session.DeployTarget.Snapshot;
        _suspendEvaluate = true;
        try
        {
            WindowsPartitions.Clear();
            EspCandidates.Clear();
            SelectedWindowsPartition = null;
            SelectedEsp = null;
            if (snapshot is null || SelectedDisk is null)
            {
                return;
            }

            var state = _session.DeployTarget;
            var diskNumber = SelectedDisk.Disk.Number;
            foreach (var partition in DeployTargetPlanner.WindowsCandidates(snapshot, diskNumber).OrderBy(item => item.PartitionNumber))
            {
                WindowsPartitions.Add(new PartitionItem(
                    partition,
                    DeployTargetPlanner.VolumeForPartition(snapshot, partition)));
            }

            var candidates = DeployTargetPlanner.EspCandidatesFor(snapshot, diskNumber);
            foreach (var candidate in candidates.OrderBy(item => item.PartitionNumber))
            {
                EspCandidates.Add(new EspItem(candidate));
            }

            var systemPartition = DeployTargetPlanner.SystemPartition(snapshot);
            var partitionNumber = preserveFromSession && state.DiskNumber == diskNumber
                ? state.WindowsPartitionNumber
                : null;
            if (partitionNumber is null && systemPartition is not null && systemPartition.DiskNumber == diskNumber)
            {
                partitionNumber = systemPartition.PartitionNumber;
            }

            SelectedWindowsPartition = WindowsPartitions.FirstOrDefault(item =>
                    item.Partition.PartitionNumber == partitionNumber)
                ?? WindowsPartitions.FirstOrDefault();

            var espSelection = EspSelector.Select(candidates);
            SelectedEsp = preserveFromSession && state.EspDiskNumber is int espDisk
                ? EspCandidates.FirstOrDefault(item =>
                    item.Candidate.DiskNumber == espDisk
                    && item.Candidate.PartitionNumber == state.EspPartitionNumber)
                : null;
            SelectedEsp ??= espSelection.Selected is { } autoSelected
                ? EspCandidates.FirstOrDefault(item =>
                    item.Candidate.DiskNumber == autoSelected.DiskNumber
                    && item.Candidate.PartitionNumber == autoSelected.PartitionNumber)
                : null;
        }
        finally
        {
            _suspendEvaluate = false;
        }
    }

    private void Evaluate()
    {
        if (_suspendEvaluate)
        {
            return;
        }

        if (_environmentError is not null || _limits is null)
        {
            CanGoNext = false;
            SetValidation(InfoBarSeverity.Error, _environmentError ?? "部署清单未加载。");
            TokenText = "（不可用）";
            PreviewText = string.Empty;
            EspMessage = string.Empty;
            return;
        }

        if (IsManualMode)
        {
            EvaluateManual();
            return;
        }

        if (_session.DeployTarget.Snapshot is null)
        {
            CanGoNext = false;
            SetValidation(
                InfoBarSeverity.Warning,
                "尚未完成本机磁盘探测：请点击“探测本机磁盘”，或切换到手工输入模式。");
            TokenText = "（点击“探测本机磁盘”并选好分区后自动生成）";
            PreviewText = string.Empty;
            EspMessage = string.Empty;
            SyncSessionState(null);
            return;
        }

        var selection = SelectedDisk is not null && SelectedWindowsPartition is not null
            ? new DeployTargetSelection(
                SelectedDisk.Disk.Number,
                SelectedWindowsPartition.Partition.PartitionNumber,
                SelectedEsp?.Candidate.DiskNumber,
                SelectedEsp?.Candidate.PartitionNumber)
            : null;
        var plan = DeployTargetPlanner.Evaluate(
            _session.DeployTarget.Snapshot,
            _limits,
            selection,
            _diskpartTemplate);

        EspMessage = plan.Esp?.Message ?? string.Empty;
        TokenText = plan.ConfirmTokenSample ?? "（选好安装分区后自动生成）";
        PreviewText = plan.DiskpartPreview ?? string.Empty;
        CanGoNext = plan.Ready;
        if (plan.Ready)
        {
            SetValidation(
                plan.Warnings.Count > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success,
                plan.Warnings.Count > 0
                    ? "检查通过（有警告）：" + string.Join("；", plan.Warnings)
                    : "检查通过：所选分区符合要求。");
        }
        else
        {
            SetValidation(InfoBarSeverity.Error, "检查未通过：" + string.Join("；", plan.BlockedReasons));
        }

        SyncSessionState(plan);
    }

    private void EvaluateManual()
    {
        var errors = new List<string>();
        if (!int.TryParse(ManualDiskText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var diskNumber))
        {
            errors.Add("磁盘序号必须是非负整数。");
        }

        if (!int.TryParse(ManualPartitionText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var partitionNumber)
            || partitionNumber < 1)
        {
            errors.Add("安装分区号必须是大于等于 1 的整数。");
        }

        int? espDisk = null;
        int? espPartition = null;
        var espText = ManualEspText.Trim();
        if (espText.Length > 0)
        {
            var match = EspPairRegex().Match(espText);
            if (!match.Success)
            {
                errors.Add("ESP 必须为“磁盘:分区”格式（例：0:1）；UEFI 启动下必须指定 ESP。");
            }
            else
            {
                espDisk = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                espPartition = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            }
        }
        else
        {
            errors.Add("UEFI 启动下必须指定 ESP（磁盘:分区）。");
        }

        if (!ManualAcknowledged)
        {
            errors.Add("请勾选“我知道手工输入未经探测校验”。");
        }

        CanGoNext = errors.Count == 0;
        TokenText = "（手工模式：执行前自动生成并核对）";
        PreviewText = string.Empty;
        EspMessage = string.Empty;
        if (errors.Count > 0)
        {
            _session.DeployTarget.IsReady = false;
            SetValidation(InfoBarSeverity.Error, "手工输入无效：" + string.Join("；", errors));
        }
        else
        {
            SetValidation(
                InfoBarSeverity.Warning,
                "手工模式：输入未经本机探测校验，执行前会由程序重新探测本机并核对。");
            SyncSessionState(
                null,
                manualDisk: diskNumber,
                manualPartition: partitionNumber,
                manualEspDisk: espDisk,
                manualEspPartition: espPartition);
        }
    }

    private void SyncSessionState(
        DeployTargetPlan? plan,
        int? manualDisk = null,
        int? manualPartition = null,
        int? manualEspDisk = null,
        int? manualEspPartition = null)
    {
        var state = _session.DeployTarget;
        state.ManualMode = IsManualMode;
        state.ManualAcknowledged = ManualAcknowledged;
        if (IsManualMode)
        {
            state.DiskNumber = manualDisk;
            state.WindowsPartitionNumber = manualPartition;
            state.EspDiskNumber = manualEspDisk;
            state.EspPartitionNumber = manualEspPartition;
            state.IsReady = CanGoNext;
            state.Summary = manualDisk is int disk && manualPartition is int partition
                ? string.Format(
                    CultureInfo.CurrentCulture,
                    "手工输入（未探测校验）：磁盘 {0} 分区 {1}｜ESP {2}",
                    disk,
                    partition,
                    manualEspDisk is int espD && manualEspPartition is int espP
                        ? string.Format(CultureInfo.InvariantCulture, "{0}:{1}", espD, espP)
                        : "（未指定）")
                : null;
            return;
        }

        state.DiskNumber = SelectedDisk?.Disk.Number;
        state.WindowsPartitionNumber = SelectedWindowsPartition?.Partition.PartitionNumber;
        state.EspDiskNumber = SelectedEsp?.Candidate.DiskNumber;
        state.EspPartitionNumber = SelectedEsp?.Candidate.PartitionNumber;
        state.IsReady = plan?.Ready == true;
        state.Summary = plan is { Ready: true } && SelectedDisk is not null && SelectedWindowsPartition is not null
            ? string.Format(
                CultureInfo.CurrentCulture,
                "磁盘 {0}｜安装分区 {1}（{2}）｜ESP {3}｜确认码 {4}",
                SelectedDisk.Disk.Number,
                SelectedWindowsPartition.Partition.PartitionNumber,
                SelectedWindowsPartition.Volume?.FileSystemLabel ?? "无卷标",
                SelectedEsp is null
                    ? "（未指定）"
                    : string.Format(
                        CultureInfo.InvariantCulture,
                        "{0}:{1}",
                        SelectedEsp.Candidate.DiskNumber,
                        SelectedEsp.Candidate.PartitionNumber),
                plan.ConfirmTokenSample ?? "（未生成）")
            : null;
    }

    private void SetStatus(InfoBarSeverity severity, string message)
    {
        StatusSeverity = severity;
        StatusMessage = message;
    }

    private void SetValidation(InfoBarSeverity severity, string message)
    {
        ValidationSeverity = severity;
        ValidationText = message;
    }

    private Task LogFailureAsync(string message)
        => _logger?.LogAsync(
            LogEntry.Create(LogLevel.Error, "wizard.deploy_target.probe.failed", properties: null, exception: message),
            CancellationToken.None) ?? Task.CompletedTask;

    [GeneratedRegex(@"^(\d{1,3}):(\d{1,3})$")]
    private static partial Regex EspPairRegex();
}

/// <summary>磁盘下拉项。</summary>
public sealed class DiskItem
{
    /// <summary>创建磁盘项。</summary>
    /// <param name="disk">探测磁盘。</param>
    public DiskItem(ProbeDisk disk)
    {
        ArgumentNullException.ThrowIfNull(disk);
        Disk = disk;
        var role = disk.IsSystem == true ? "系统盘" : disk.IsBoot == true ? "启动盘" : "数据盘";
        var readOnly = disk.IsReadOnly == true ? "｜只读" : string.Empty;
        Display = string.Format(
            CultureInfo.CurrentCulture,
            "磁盘 {0}｜{1}｜{2}｜{3}{4}",
            disk.Number,
            disk.PartitionStyle ?? "未知分区表",
            disk.Size is long size ? DisplayFormat.Bytes(size) : "未知容量",
            role,
            readOnly);
    }

    /// <summary>探测磁盘。</summary>
    public ProbeDisk Disk { get; }

    /// <summary>显示文本。</summary>
    public string Display { get; }
}

/// <summary>Windows 安装分区下拉项。</summary>
public sealed class PartitionItem
{
    /// <summary>创建分区项。</summary>
    /// <param name="partition">探测分区。</param>
    /// <param name="volume">分区对应卷（可选）。</param>
    public PartitionItem(ProbePartition partition, ProbeVolume? volume)
    {
        ArgumentNullException.ThrowIfNull(partition);
        Partition = partition;
        Volume = volume;
        var parts = new List<string>
        {
            "分区 " + partition.PartitionNumber.ToString(CultureInfo.InvariantCulture),
            partition.Size is long size ? DisplayFormat.Bytes(size) : "未知容量"
        };
        if (!string.IsNullOrWhiteSpace(volume?.DriveLetter))
        {
            parts.Add(volume.DriveLetter + ":");
        }

        if (!string.IsNullOrWhiteSpace(volume?.FileSystemType))
        {
            parts.Add(volume.FileSystemType);
        }

        if (!string.IsNullOrWhiteSpace(volume?.FileSystemLabel))
        {
            parts.Add(volume.FileSystemLabel);
        }

        Display = string.Join("｜", parts);
    }

    /// <summary>探测分区。</summary>
    public ProbePartition Partition { get; }

    /// <summary>分区对应卷。</summary>
    public ProbeVolume? Volume { get; }

    /// <summary>显示文本。</summary>
    public string Display { get; }
}

/// <summary>ESP 候选下拉项。</summary>
public sealed class EspItem
{
    /// <summary>创建 ESP 项。</summary>
    /// <param name="candidate">ESP 候选。</param>
    public EspItem(EspCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        Candidate = candidate;
        Display = candidate.Display;
    }

    /// <summary>ESP 候选。</summary>
    public EspCandidate Candidate { get; }

    /// <summary>显示文本。</summary>
    public string Display { get; }
}
