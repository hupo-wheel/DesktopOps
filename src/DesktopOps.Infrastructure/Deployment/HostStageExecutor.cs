using System.Globalization;
using DesktopOps.Infrastructure.Processes;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>宿主机段请求。</summary>
/// <param name="VmxPath">VMX 路径。</param>
/// <param name="IsoPath">ISO 路径。</param>
/// <param name="SnapshotName">快照名；缺省自动 pre-deploy-yyyyMMdd-HHmmss。</param>
public sealed record HostStageRequest(string VmxPath, string IsoPath, string? SnapshotName = null)
{
    /// <summary>默认 vmrun 路径（VMware Workstation 安装路径；vmrun 不在 PATH）。</summary>
    public const string DefaultVmrunPath = @"C:\Program Files\VMware\VMware Workstation\vmrun.exe";

    /// <summary>vmrun.exe 路径覆盖。</summary>
    public string VmrunPath { get; init; } = DefaultVmrunPath;
}

/// <summary>宿主机段执行器：快照 → 校验快照 → 关闭 VM → 挂载 ISO → 引导顺序 → 启动。</summary>
public sealed class HostStageExecutor
{
    private readonly IProcessRunner _runner;
    private readonly Func<DateTimeOffset> _clock;

    /// <summary>创建执行器。</summary>
    /// <param name="runner">进程执行器（vmrun 全部经此）。</param>
    /// <param name="clock">时钟（测试注入）。</param>
    public HostStageExecutor(IProcessRunner runner, Func<DateTimeOffset>? clock = null)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>执行宿主机段（dry-run 只渲染 vmrun 命令）。</summary>
    /// <param name="request">请求。</param>
    /// <param name="options">模式。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>阶段报告。</returns>
    public async Task<StageReport> RunAsync(
        HostStageRequest request,
        StageExecutionOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        options.EnsureConsistent();

        var vmxPath = Path.GetFullPath(request.VmxPath);
        if (!File.Exists(vmxPath))
        {
            throw new FileNotFoundException("VMX 文件不存在。", vmxPath);
        }

        var isoPath = Path.GetFullPath(request.IsoPath);
        if (!File.Exists(isoPath))
        {
            throw new FileNotFoundException("ISO 文件不存在。", isoPath);
        }

        var vmrun = string.IsNullOrWhiteSpace(request.VmrunPath) ? HostStageRequest.DefaultVmrunPath : request.VmrunPath;
        if (!options.DryRun && !File.Exists(vmrun))
        {
            throw new FileNotFoundException("vmrun.exe 不存在（可用 --vmrun 指定路径）。", vmrun);
        }

        var now = _clock();
        var snapshotName = string.IsNullOrWhiteSpace(request.SnapshotName)
            ? "pre-deploy-" + now.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
            : request.SnapshotName.Trim();
        var planId = "p4c-stage-host-"
            + now.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
            + (options.DryRun ? "-dryrun" : "-exec");

        var steps = new List<StageStepResult>();
        var reasons = new List<string>();
        var exitCode = StageExitCodes.Ok;

        StageReport Finish()
            => new("host", planId, options.DryRun, now.ToUniversalTime(), steps, reasons.Count > 0, reasons, exitCode);

        void Record(StageStepResult step)
        {
            steps.Add(step);
            if (step.IsBlocking)
            {
                reasons.Add(step.StepId + "：" + (step.Message ?? "失败"));
                if (exitCode == StageExitCodes.Ok)
                {
                    exitCode = StageExitCodes.Failure;
                }
            }
        }

        const string SnapshotTitle = "创建快照（vmrun snapshot）";
        var snapshotArgs = new[] { "-T", "ws", "snapshot", vmxPath, snapshotName };
        StageStepResult snapshotStep;
        if (options.DryRun)
        {
            snapshotStep = new StageStepResult(
                "H01.snapshot", SnapshotTitle, StageRunner.CommandLine(vmrun, snapshotArgs),
                StageStepOutcome.Planned, null, "真实执行先 listSnapshots 探测：同名快照已存在则沿用（幂等）；否则创建。");
        }
        else
        {
            var existingSnapshots = await _runner.RunAsync(
                new ProcessRequest
                {
                    FileName = vmrun,
                    Arguments = ["-T", "ws", "listSnapshots", vmxPath],
                    Timeout = TimeSpan.FromMinutes(2)
                },
                cancellationToken).ConfigureAwait(false);
            snapshotStep = existingSnapshots.Succeeded && ContainsLine(existingSnapshots.StandardOutput, snapshotName)
                ? new StageStepResult(
                    "H01.snapshot", SnapshotTitle, StageRunner.CommandLine(vmrun, snapshotArgs),
                    StageStepOutcome.Skipped, existingSnapshots.ExitCode,
                    "快照已存在（沿用为回滚基准）：" + snapshotName, null)
                : await StageRunner.RunAsync(
                    _runner, options, "H01.snapshot", SnapshotTitle, vmrun, snapshotArgs,
                    TimeSpan.FromMinutes(10), null, cancellationToken).ConfigureAwait(false);
        }

        Record(snapshotStep);
        if (!options.DryRun && snapshotStep.IsBlocking)
        {
            return Finish();
        }

        const string VerifyTitle = "校验快照存在（listSnapshots 逐行比对）";
        var verifyArgs = new[] { "-T", "ws", "listSnapshots", vmxPath };
        StageStepResult verifyStep;
        if (options.DryRun)
        {
            verifyStep = new StageStepResult(
                "H02.verify-snapshot", VerifyTitle, StageRunner.CommandLine(vmrun, verifyArgs),
                StageStepOutcome.Planned, null, "将逐行比对命中：" + snapshotName);
        }
        else
        {
            var result = await _runner.RunAsync(
                new ProcessRequest { FileName = vmrun, Arguments = verifyArgs, Timeout = TimeSpan.FromMinutes(2) },
                cancellationToken).ConfigureAwait(false);
            var found = result.Succeeded && ContainsLine(result.StandardOutput, snapshotName);
            verifyStep = new StageStepResult(
                "H02.verify-snapshot", VerifyTitle, StageRunner.CommandLine(vmrun, verifyArgs),
                found ? StageStepOutcome.Executed : StageStepOutcome.Failed,
                result.ExitCode,
                found ? "快照已命中：" + snapshotName : "listSnapshots 未命中 " + snapshotName + "（禁止继续）。");
        }

        Record(verifyStep);
        if (!options.DryRun && verifyStep.IsBlocking)
        {
            return Finish();
        }

        const string StopTitle = "关闭 VM（若运行中，vmrun stop hard）";
        var stopArgs = new[] { "-T", "ws", "stop", vmxPath, "hard" };
        StageStepResult stopStep;
        if (options.DryRun)
        {
            stopStep = new StageStepResult(
                "H03.stop", StopTitle, StageRunner.CommandLine(vmrun, stopArgs),
                StageStepOutcome.Planned, null, "真实执行先 vmrun list 探测：运行中才 stop hard，未运行跳过。");
        }
        else
        {
            var list = await _runner.RunAsync(
                new ProcessRequest { FileName = vmrun, Arguments = ["list"], Timeout = TimeSpan.FromMinutes(2) },
                cancellationToken).ConfigureAwait(false);
            if (!list.Succeeded)
            {
                stopStep = new StageStepResult(
                    "H03.stop", StopTitle, StageRunner.CommandLine(vmrun, ["list"]),
                    StageStepOutcome.Failed, list.ExitCode,
                    "无法探测 VM 运行状态：" + StageRunner.FailureMessage(list));
            }
            else if (!ContainsVmxPath(list.StandardOutput, vmxPath))
            {
                stopStep = new StageStepResult(
                    "H03.stop", StopTitle, "（跳过）",
                    StageStepOutcome.Skipped, null, "VM 未运行，无需 stop。");
            }
            else
            {
                var stop = await _runner.RunAsync(
                    new ProcessRequest { FileName = vmrun, Arguments = stopArgs, Timeout = TimeSpan.FromMinutes(5) },
                    cancellationToken).ConfigureAwait(false);
                stopStep = new StageStepResult(
                    "H03.stop", StopTitle, StageRunner.CommandLine(vmrun, stopArgs),
                    stop.Succeeded ? StageStepOutcome.Executed : StageStepOutcome.Failed,
                    stop.ExitCode, stop.Succeeded ? null : StageRunner.FailureMessage(stop));
            }
        }

        Record(stopStep);
        if (!options.DryRun && stopStep.IsBlocking)
        {
            return Finish();
        }

        const string MountTitle = "挂载 ISO 到 CD/DVD（runtime.hostDevice）";
        var mountArgs = new[] { "-T", "ws", "writeVariable", vmxPath, "runtime.hostDevice", "CD/DVD 1", "fileName", isoPath };
        StageStepResult mountStep;
        if (options.DryRun)
        {
            mountStep = new StageStepResult(
                "H04.mount-iso", MountTitle, StageRunner.CommandLine(vmrun, mountArgs),
                StageStepOutcome.Planned, null,
                "真实执行先查 VMX：cdrom-image 已指向目标 ISO 则跳过（幂等）；否则 writeVariable 挂载。");
        }
        else if (VmxConfigEditor.IsCdromImageMounted(vmxPath, isoPath))
        {
            mountStep = new StageStepResult(
                "H04.mount-iso", MountTitle, "（跳过：VMX 已指向目标 ISO）",
                StageStepOutcome.Skipped, null,
                "VMX 已有 cdrom-image 设备指向目标 ISO，无需 writeVariable（幂等）。", null);
        }
        else
        {
            mountStep = await StageRunner.RunAsync(
                _runner, options, "H04.mount-iso", MountTitle, vmrun, mountArgs,
                TimeSpan.FromMinutes(2), null, cancellationToken).ConfigureAwait(false);
        }

        Record(mountStep);
        if (!options.DryRun && mountStep.IsBlocking)
        {
            return Finish();
        }

        const string BootTitle = "设置引导顺序（VMX 编辑）";
        var bootDescription = VmxConfigEditor.DescribeBootOrderChange(vmxPath);
        StageStepResult bootStep;
        if (options.DryRun)
        {
            bootStep = new StageStepResult("H05.boot-order", BootTitle, bootDescription, StageStepOutcome.Planned);
        }
        else
        {
            try
            {
                var previousBootOrder = VmxConfigEditor.GetBootOrder(vmxPath);
                VmxConfigEditor.ApplyCdromFirstBoot(vmxPath);
                bootStep = new StageStepResult(
                    "H05.boot-order",
                    BootTitle,
                    bootDescription,
                    StageStepOutcome.Executed,
                    null,
                    "引导顺序变更：" + (previousBootOrder ?? "（原无）") + " → " + VmxConfigEditor.CdromFirstValue + "。");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                bootStep = new StageStepResult(
                    "H05.boot-order", BootTitle, bootDescription, StageStepOutcome.Failed, null, exception.Message);
            }
        }

        Record(bootStep);
        if (!options.DryRun && bootStep.IsBlocking)
        {
            return Finish();
        }

        const string StartTitle = "启动 VM（从 ISO 进入 WinRE）";
        var startArgs = new[] { "-T", "ws", "start", vmxPath, "gui" };
        StageStepResult startStep;
        if (options.DryRun)
        {
            startStep = new StageStepResult(
                "H06.start", StartTitle, StageRunner.CommandLine(vmrun, startArgs),
                StageStepOutcome.Planned, null, "真实执行先 vmrun list 探测：已在运行则跳过（幂等）；否则启动。");
        }
        else
        {
            var list = await _runner.RunAsync(
                new ProcessRequest { FileName = vmrun, Arguments = ["list"], Timeout = TimeSpan.FromMinutes(2) },
                cancellationToken).ConfigureAwait(false);
            startStep = list.Succeeded && ContainsVmxPath(list.StandardOutput, vmxPath)
                ? new StageStepResult(
                    "H06.start", StartTitle, "（跳过：VM 已在运行）",
                    StageStepOutcome.Skipped, null, "VM 已在运行，无需启动（幂等）。", null)
                : await StageRunner.RunAsync(
                    _runner, options, "H06.start", StartTitle, vmrun, startArgs,
                    TimeSpan.FromMinutes(5), null, cancellationToken).ConfigureAwait(false);
        }

        Record(startStep);

        return Finish();
    }

    private static bool ContainsLine(string output, string expected)
        => output.Split('\n').Any(line => string.Equals(line.Trim(), expected, StringComparison.OrdinalIgnoreCase));

    private static bool ContainsVmxPath(string output, string vmxPath)
    {
        var expected = vmxPath.TrimEnd('\\');
        return output.Split('\n').Any(line =>
        {
            var candidate = line.Trim().Trim('"').TrimEnd('\\');
            return string.Equals(candidate, expected, StringComparison.OrdinalIgnoreCase);
        });
    }
}
