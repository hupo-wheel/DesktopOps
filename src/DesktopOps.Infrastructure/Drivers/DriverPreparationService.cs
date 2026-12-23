using System.Text.RegularExpressions;
using DesktopOps.Core.Drivers;

namespace DesktopOps.Infrastructure.Drivers;

/// <summary>驱动准备请求。</summary>
/// <param name="BackupDirectory">驱动备份目录（虚拟机环境不写入）。</param>
/// <param name="DryRun">是否仅规划不导出。</param>
/// <param name="AllowWindowsUpdateDrivers">是否允许查询 Windows Update 新版驱动（系统优化关闭驱动更新时应为 false）。</param>
public sealed record DriverPreparationRequest(
    string BackupDirectory,
    bool DryRun = false,
    bool AllowWindowsUpdateDrivers = true);

/// <summary>驱动准备结果。</summary>
/// <param name="VirtualMachine">虚拟机探测结果。</param>
/// <param name="Gate">虚拟机短路判定。</param>
/// <param name="StorageController">存储控制器分类。</param>
/// <param name="Backup">驱动备份结果（虚拟机环境为 null）。</param>
/// <param name="StorageDriverAvailable">阵列/VMD 所需驱动是否可用。</param>
/// <param name="StorageDriverDirectories">匹配到的阵列驱动导出目录。</param>
/// <param name="SelectionDecisions">驱动版本选择结果。</param>
/// <param name="Notes">提示信息。</param>
public sealed record DriverPreparationResult(
    VirtualMachineInfo VirtualMachine,
    DriverPipelineGate Gate,
    StorageControllerInfo StorageController,
    DriverBackupResult? Backup,
    bool StorageDriverAvailable,
    IReadOnlyList<string> StorageDriverDirectories,
    IReadOnlyList<DriverSelectionDecision> SelectionDecisions,
    IReadOnlyList<string> Notes)
{
    /// <summary>是否跳过全部驱动流程（虚拟机）。</summary>
    public bool SkippedAllDrivers => Gate.SkipAllDrivers;
}

/// <summary>驱动准备编排：虚拟机短路 → 存储控制器探测 → 驱动备份 → 阵列驱动可用性判断。</summary>
public sealed partial class DriverPreparationService
{
    private readonly VirtualMachineDetector _virtualMachine;
    private readonly StorageControllerProbe _storageControllers;
    private readonly DriverBackupService _backup;
    private readonly WindowsUpdateDriverService? _windowsUpdate;

    /// <summary>创建驱动准备服务。</summary>
    /// <param name="virtualMachine">虚拟机探测器。</param>
    /// <param name="storageControllers">存储控制器探测器。</param>
    /// <param name="backup">驱动备份服务。</param>
    /// <param name="windowsUpdate">Windows Update 驱动更新查询（可选）。</param>
    public DriverPreparationService(
        VirtualMachineDetector virtualMachine,
        StorageControllerProbe storageControllers,
        DriverBackupService backup,
        WindowsUpdateDriverService? windowsUpdate = null)
    {
        ArgumentNullException.ThrowIfNull(virtualMachine);
        ArgumentNullException.ThrowIfNull(storageControllers);
        ArgumentNullException.ThrowIfNull(backup);
        _virtualMachine = virtualMachine;
        _storageControllers = storageControllers;
        _backup = backup;
        _windowsUpdate = windowsUpdate;
    }

    /// <summary>执行驱动准备。</summary>
    /// <param name="request">请求。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>准备结果。</returns>
    public async Task<DriverPreparationResult> PrepareAsync(
        DriverPreparationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var virtualMachine = await _virtualMachine.DetectAsync(cancellationToken).ConfigureAwait(false);
        var gate = DriverPipelineGuard.Evaluate(virtualMachine);
        if (gate.SkipAllDrivers)
        {
            return new DriverPreparationResult(
                virtualMachine,
                gate,
                new StorageControllerInfo(StorageControllerKind.Unknown, string.Empty, string.Empty, false),
                null,
                true,
                [],
                [],
                [gate.Reason]);
        }

        var storage = await _storageControllers.DetectAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(request.BackupDirectory))
        {
            return new DriverPreparationResult(
                virtualMachine,
                gate,
                storage,
                null,
                !storage.RequiresDriverInjection,
                [],
                [],
                ["未提供驱动备份目录：跳过驱动备份。"]);
        }

        var backup = await _backup.BackupAsync(
            new DriverBackupRequest(request.BackupDirectory, request.DryRun),
            cancellationToken).ConfigureAwait(false);
        var storageDirectories = FindMatchingStorageDrivers(storage, backup.Packages);
        var available = !storage.RequiresDriverInjection || storageDirectories.Count > 0;
        var notes = new List<string>();
        if (storage.RequiresDriverInjection && !available)
        {
            notes.Add("检测到阵列/VMD 控制器但备份中未找到匹配驱动：需在写盘前阻断。");
        }

        if (!backup.Succeeded)
        {
            notes.AddRange(backup.Errors);
        }

        var decisions = await SelectDriversAsync(
                backup,
                request,
                notes,
                cancellationToken)
            .ConfigureAwait(false);
        return new DriverPreparationResult(
            virtualMachine,
            gate,
            storage,
            backup,
            available,
            storageDirectories,
            decisions,
            notes);
    }

    private async Task<IReadOnlyList<DriverSelectionDecision>> SelectDriversAsync(
        DriverBackupResult backup,
        DriverPreparationRequest request,
        List<string> notes,
        CancellationToken cancellationToken)
    {
        if (backup.Packages.Count == 0)
        {
            return [];
        }

        var dryRun = request.DryRun;
        var backupCandidates = backup.Packages
            .Select(package => new DriverCandidate(
                DriverPackageSource.Backup,
                package.PublishedName,
                package.Provider,
                package.DriverVersion,
                package.DriverDate,
                package.HardwareIds,
                IsSigned: true,
                Architecture: "x64",
                LocalDirectory: package.ExportDirectory))
            .ToList();
        IReadOnlyList<DriverCandidate> newerCandidates = [];
        if (!request.AllowWindowsUpdateDrivers)
        {
            notes.Add("已禁用 Windows Update 驱动新版查询：跳过 WU 查询，使用备份驱动。");
        }
        else if (_windowsUpdate is not null)
        {
            try
            {
                newerCandidates = await _windowsUpdate.SearchAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is InvalidOperationException or IOException)
            {
                notes.Add("Windows Update 驱动查询失败，已回退使用备份驱动：" + exception.Message);
            }
        }

        var decisions = DriverSelectionService.Select(new DriverSelectionRequest(backupCandidates, newerCandidates));
        var newerCount = decisions.Count(item => item.SelectedSource == DriverPackageSource.WindowsUpdate);
        if (newerCount > 0)
        {
            notes.Add("发现 " + newerCount + " 项更新版驱动：将在新系统联网更新时优先使用新版。");
        }

        if (!dryRun)
        {
            await DriverSelectionService.WriteReportAsync(
                Path.Combine(backup.DestinationDirectory, "driver-decision-report.json"),
                decisions,
                cancellationToken).ConfigureAwait(false);
        }

        return decisions;
    }

    private static List<string> FindMatchingStorageDrivers(
        StorageControllerInfo storage,
        IReadOnlyList<DriverPackageRecord> packages)
    {
        if (!storage.RequiresDriverInjection)
        {
            return [];
        }

        var match = VendorTokenRegex().Match(storage.EvidenceDeviceId);
        if (!match.Success)
        {
            return [];
        }

        var vendorToken = match.Value;
        return packages
            .Where(package => package.HardwareIds.Any(id =>
                id.Contains(vendorToken, StringComparison.OrdinalIgnoreCase)))
            .Select(package => package.ExportDirectory)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    [GeneratedRegex(@"VEN_[0-9A-Fa-f]{4}", RegexOptions.CultureInvariant)]
    private static partial Regex VendorTokenRegex();
}
