using DesktopOps.Core.Drivers;
using DesktopOps.Infrastructure.Deployment;
using DesktopOps.Infrastructure.Drivers;
using DesktopOps.Infrastructure.Processes;
using FluentAssertions;
using Moq;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class FirstLogonDriverPhasesTests
{
    private static readonly StageExecutionOptions DryRunOptions = new() { DryRun = true };

    [Fact]
    public async Task DryRun_Ordinary_Physical_Machine_Snapshot()
    {
        using var ws = new Workspace();
        var nicDir = ws.AddPackageDir("oem-net", "e1d.inf");
        var result = await RunPipelineAsync(ws, [Pkg("oem1.inf", "e1d.inf", "Net", nicDir)]);
        result.DeferredDriverDirectories.Should().BeEmpty();

        var driversStep = await DriverInjectionExecutor.RunDriversAsync(
            new Mock<IProcessRunner>().Object,
            new DriverInjectionRequest(@"W:\", result.OfflineBackupDirectories.ToList(), []),
            DryRunOptions);

        driversStep.Outcome.Should().Be(StageStepOutcome.Planned);
        driversStep.CommandLine.Should().Contain("/Add-Driver").And.Contain(nicDir).And.NotContain("pnputil");
        var planNode = new DeploymentDriverFirstLogon(result.DeferredDriverDirectories, result.Report.GpuProtection);
        var script = FirstLogonScriptBuilder.BuildScript(
            false, null, new DeploymentCleanup([], null) { RunWindowsUpdateDrivers = true }, "job-ord", planNode);
        script.Should().Contain("Microsoft.Update.Session");
        script.Should().NotContain("Phase 2: audio companion components");
        script.Should().NotContain("catch { }");
    }

    [Fact]
    public async Task DryRun_Audio_And_Companion_Physical_Machine_Never_Puts_Companion_In_D09b()
    {
        using var ws = new Workspace();
        var funcDir = ws.AddPackageDir("oem-hda", "hdxrt.inf");
        var dtsDir = ws.AddPackageDir("oem-dts", "dtsapo4ultraasusextensionpkg.inf");
        var apoDir = ws.AddPackageDir("oem-apo", "a-volutenh3aposwc.inf");
        var packages = new List<DriverPackageRecord>
        {
            Pkg("oem1.inf", "hdxrt.inf", "MEDIA", funcDir, ["HDAUDIO\\FUNC"]),
            Pkg("oem2.inf", "dtsapo4ultraasusextensionpkg.inf", "MEDIA", dtsDir, ["SWD\\DTS"]),
            Pkg("oem3.inf", "a-volutenh3aposwc.inf", "MEDIA", apoDir, ["SWD\\APO"])
        };
        var result = await RunPipelineAsync(ws, packages);

        // 功能驱动离线注入，伴侣延后首登
        result.OfflineBackupDirectories.Should().Equal([funcDir]);
        result.DeferredDriverDirectories.Select(d => d.Directory).Should().BeEquivalentTo([dtsDir, apoDir]);

        // plan.DriverDirs 只含离线集：D09b 命令行绝不出现任何 AudioCompanion 目录
        var driverDirs = result.OfflineBackupDirectories;
        var driversStep = await DriverInjectionExecutor.RunDriversAsync(
            new Mock<IProcessRunner>().Object,
            new DriverInjectionRequest(@"W:\", driverDirs.ToList(), []),
            DryRunOptions);
        driversStep.CommandLine.Should().Contain(funcDir).And.NotContain(dtsDir).And.NotContain(apoDir);
        driversStep.Detail.Should().NotContain(dtsDir).And.NotContain(apoDir);
        driversStep.CommandLine.Should().NotContain("IsHidden").And.NotContain("ExcludeWUDriversInQualityUpdate");

        var gpuPlan = new GpuProtectionPlan(GpuVendor.Nvidia, "32.0.15.1000", true, false, ["nvidia-graphics"], null);
        var planNode = new DeploymentDriverFirstLogon(result.DeferredDriverDirectories, gpuPlan);
        var script = FirstLogonScriptBuilder.BuildScript(
            false, null, new DeploymentCleanup([], null) { RunWindowsUpdateDrivers = true }, "job-aud", planNode);

        // 延后目录出现在首登脚本中，且相位顺序 Phase1 -> 设备门 -> Phase2 -> G1 -> G2/WU(Phase3) 严格递增
        script.Should().Contain(dtsDir).And.Contain(apoDir);
        script.Should().Contain("/add-driver").And.Contain("first-logon-drivers.log").And.Contain("first-logon-drivers-result.json");
        script.Should().Contain("AwaitDevice").And.Contain("GpuInstallUnverified");
        script.Should().NotContain("catch { }");

        var idxPhase1 = script.IndexOf("# Phase 1:", StringComparison.Ordinal);
        var idxGate = script.IndexOf("Get-PnpDevice -Class MEDIA", StringComparison.Ordinal);
        var idxPhase2 = script.IndexOf("# Phase 2:", StringComparison.Ordinal);
        var idxG1 = script.IndexOf("Phase G1: GPU install verification", StringComparison.Ordinal);
        var idxWua = script.IndexOf("Microsoft.Update.Session", StringComparison.Ordinal);
        idxPhase1.Should().BeGreaterThan(0);
        idxPhase1.Should().BeLessThan(idxGate);
        idxGate.Should().BeLessThan(idxPhase2);
        idxPhase2.Should().BeLessThan(idxG1);
        idxG1.Should().BeLessThan(idxWua);

        // 显卡隐藏只出现在首登 G1 验证之后，绝不出现在离线注入阶段
        script.IndexOf("IsHidden", StringComparison.Ordinal).Should().BeGreaterThan(idxG1);
        script.Should().Contain("ExcludeWUDriversInQualityUpdate").And.Contain("$allowGlobalFallback = $false");
    }

    [Fact]
    public void Switch_On_Skip_And_Install_Unverified_Do_Not_Hide()
    {
        var switchOn = GpuProtectionGate.BuildPlan(false, [new GpuDeviceInfo("AMD", "PCI\\VEN_1002&DEV_1", "AMD", "1.0")], false, false);
        var script = FirstLogonScriptBuilder.BuildScript(
            false, null, new DeploymentCleanup([], null),
            null,
            new DeploymentDriverFirstLogon([], switchOn));
        script.Should().Contain("$gpuSkippedByPlan = 'switch-on'").And.Contain("'skipped:'");
        script.Should().Contain("$gpuToken = ''").And.Contain("VEN_1002").And.Contain("VEN_10DE");
        script.Should().Contain("$_.InstanceId -like ('*' + $gpuToken + '*')")
            .And.Contain("$_.PNPDeviceID -like ('*' + $gpuToken + '*')");
        script.Should().Contain("C:\\Program Files\\AMD\\CNext\\CNext\\RadeonSoftware.exe")
            .And.Contain("NvContainerLocalSystem")
            .And.Contain("NVDisplay.ContainerLocalSystem");

        // 9.5 断言：隐藏动作只命中 Display 类 + 厂商硬件 ID，其他类不受影响
        WindowsUpdateDriverService.BuildFirstLogonMergedScript(
            DriverManifestLoader.LoadWindowsUpdateBlockRules(FindDriversManifestDir()), runWuInstall: false)
            .Should().Contain("DriverClass -eq 'Display'").And.Contain("VEN_1002").And.Contain("VEN_10DE");
    }

    [Fact]
    public void Plan_Serialization_Omits_Null_DriverFirstLogon_So_Legacy_Hash_Is_Unchanged()
    {
        using var ws = new Workspace();
        var plan = DeploymentPlanFactory.Build(new DeploymentPlanInput
        {
            JobId = "legacy-hash",
            Base = new DesktopOps.Infrastructure.Pe.Guided.PeGuidedPlanInput
            {
                Mode = DesktopOps.Infrastructure.Pe.Guided.PeGuidedMode.Manual,
                DiskNumber = 0,
                WindowsPartitionNumber = 2,
                WindowsPartitionSizeBytes = 32L * 1024 * 1024 * 1024,
                InstallIndex = 1
            }
        });
        DeploymentPlanStore.Save(plan, ws.Path);
        var json = File.ReadAllText(Path.Combine(ws.Path, DeploymentPlanStore.PlanFileName));
        json.Should().NotContain("driverFirstLogon");

        var loaded = DeploymentPlanStore.TryLoad(Path.Combine(ws.Path, DeploymentPlanStore.PlanFileName), out var err);
        loaded.Should().NotBeNull(err);
        DeploymentPlanHasher.Verify(loaded!).Should().BeEmpty();

        // 非空节点可序列化往返且通过哈希与结构校验
        var node = new DeploymentDriverFirstLogon(
            [new DeferredDriverDirectory(@"D:\drv\companion", DriverFirstLogonKind.AudioCompanion, ["dts.inf"], "test")],
            null);
        var withNode = DeploymentPlanHasher.WithComputedHash(plan with { DriverFirstLogon = node });
        DeploymentPlanStore.Save(withNode, ws.Path);
        var reloaded = DeploymentPlanStore.TryLoad(Path.Combine(ws.Path, DeploymentPlanStore.PlanFileName), out _);
        reloaded!.DriverFirstLogon!.DriverDirsFirstLogon.Should().ContainSingle(d => d.Directory == @"D:\drv\companion");
        DeploymentPlanHasher.Verify(reloaded).Should().BeEmpty();
        DeploymentPlanValidator.Validate(reloaded).Should().BeEmpty();
    }

    [Fact]
    public async Task RunDrivers_Real_Mode_Rechecks_Inf_And_Skips_Invalid_Directory()
    {
        using var ws = new Workspace();
        var emptyDir = ws.AddPackageDir("empty-dir", "readme.txt");
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var step = await DriverInjectionExecutor.RunDriversAsync(
            runner.Object,
            new DriverInjectionRequest(@"W:\", [emptyDir], []),
            new StageExecutionOptions { DryRun = false, AllowMutatingOperations = true });
        step.Outcome.Should().Be(StageStepOutcome.Skipped);
        step.Message.Should().Contain("二次校验");
    }

    private static async Task<DriverFeedPipelineResult> RunPipelineAsync(Workspace ws, IReadOnlyList<DriverPackageRecord> packages)
    {
        var backup = new DriverBackupResult(ws.Path, packages, [], [], false);
        var classifier = new AudioComponentClassifier(DriverManifestLoader.LoadAudioCompanionManifest(FindDriversManifestDir()));
        var pipeline = new DriverFeedPipeline(classifier, [], null);
        return await pipeline.RunAsync(new DriverFeedPipelineRequest(
            backup, Path.Combine(ws.Path, "updates"), new DriverFeedOptions(), null));
    }

    private static DriverPackageRecord Pkg(string inf, string origInf, string cls, string dir, string[]? hwids = null)
        => new(inf, origInf, "Realtek", cls, "6.0.1.0", "2024-01-01", hwids ?? ["PCI\\VEN_8086&DEV_1234"], ["Device"], dir);

    private static string FindDriversManifestDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "manifests", "drivers");
            if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "audio-companion.yaml")))
            {
                return candidate;
            }

            dir = dir.Parent!;
        }

        throw new DirectoryNotFoundException("未找到 manifests/drivers");
    }

    private sealed class Workspace : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dops-ws-" + Guid.NewGuid().ToString("N")[..8]);

        public Workspace() => Directory.CreateDirectory(Path);

        public string AddPackageDir(string folder, string infName)
        {
            var dir = System.IO.Path.Combine(Path, folder);
            Directory.CreateDirectory(dir);
            File.WriteAllText(System.IO.Path.Combine(dir, infName), "Provider = \"Test\"");
            return dir;
        }

        public void Dispose()
        {
            try { Directory.Delete(Path, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
