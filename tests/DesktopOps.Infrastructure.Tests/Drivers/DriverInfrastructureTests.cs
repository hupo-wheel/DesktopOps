using DesktopOps.Core.Drivers;
using DesktopOps.Infrastructure.Drivers;
using DesktopOps.Infrastructure.Processes;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Drivers;

public sealed class DriverInfrastructureTests
{
    [Fact]
    public void ManifestLoader_Reads_Exclusion_And_Storage_Rules()
    {
        using var temp = new TempDirectory();
        File.WriteAllText(
            Path.Combine(temp.Path, "backup-exclusions.yaml"),
            """
            schemaVersion: 1
            kind: drivers.backup-exclusions
            rules:
              - id: oray
                nameContains:
                  - 'OrayIddDriver'
            """);
        File.WriteAllText(
            Path.Combine(temp.Path, "storage-controllers.yaml"),
            """
            schemaVersion: 1
            kind: drivers.storage-controllers
            rules:
              - id: intel-vmd
                kind: IntelVmd
                vendorToken: 'VEN_8086'
                nameContains:
                  - 'Volume Management Device'
            """);

        var policy = DriverManifestLoader.LoadExclusionPolicy(temp.Path);
        policy.RuleCount.Should().Be(1);
        policy.GetExclusionReason("Oray", "OrayIddDriver Device", "Display", []).Should().NotBeNull();

        var rules = DriverManifestLoader.LoadStorageControllerRules(temp.Path);
        rules.Should().ContainSingle(rule => rule.Kind == StorageControllerKind.IntelVmd);

        File.WriteAllText(
            Path.Combine(temp.Path, "optimization-conflicts.yaml"),
            """
            schemaVersion: 1
            kind: drivers.optimization-conflicts
            items:
              - id: xy-1-28
            """);
        DriverManifestLoader.LoadWindowsUpdateDisabledOptimizationItems(temp.Path)
            .Should().Contain("xy-1-28");
    }

    [Fact]
    public void VirtualMachine_Detector_Parses_Vmware_Json()
    {
        const string json = """
        {"manufacturer":"VMware, Inc.","model":"VMware Virtual Platform","biosVendor":"VMware, Inc.","biosVersion":"6.00","hypervisorPresent":true}
        """;
        var patterns = new[] { new VirtualMachinePattern("VMware", ["VMware"]) };

        var result = VirtualMachineDetector.Parse(json, patterns);

        result.IsVirtualMachine.Should().BeTrue();
        result.Platform.Should().Be("VMware");
    }

    [Fact]
    public void StorageController_Probe_Parses_Array_And_Single_Object()
    {
        const string arrayJson = """
        [{"instanceId":"PCI\\VEN_8086&DEV_09AB","friendlyName":"Intel(R) Volume Management Device","className":"System","serviceName":"iaStorVD"}]
        """;
        var rules = new[]
        {
            new StorageControllerRule("vmd", StorageControllerKind.IntelVmd, "VEN_8086", ["Volume Management Device"], ["iaStorVD"])
        };

        var controls = StorageControllerProbe.Parse(arrayJson);
        controls.Should().ContainSingle();
        var classified = StorageControllerClassifier.Classify(controls, rules);
        classified.Kind.Should().Be(StorageControllerKind.IntelVmd);

        const string singleJson = """
        {"instanceId":"PCI\\VEN_1022&DEV_7916","friendlyName":"AMD RAID Controller","className":"SCSIAdapter","serviceName":"rcraid"}
        """;
        StorageControllerProbe.Parse(singleJson).Should().ContainSingle();
    }

    [Fact]
    public async Task DriverBackup_Exports_Physical_And_Excludes_Oray()
    {
        using var temp = new TempDirectory();
        var devicesJson = """
        [
          {"deviceName":"Realtek PCIe GbE","deviceId":"PCI\\VEN_10EC&DEV_8168","infName":"oem12.inf","provider":"Realtek","className":"Net","driverVersion":"10.0.1.0","driverDate":"2024-01-02","isSigned":true},
          {"deviceName":"Intel Chipset","deviceId":"PCI\\VEN_8086&DEV_7A00","infName":"oem15.inf","provider":"Intel","className":"System","driverVersion":"10.0.2.0","driverDate":"2024-02-03","isSigned":true},
          {"deviceName":"OrayIddDriver Device","deviceId":"ROOT\\DISPLAY\\0000","infName":"oem30.inf","provider":"Oray","className":"Display","driverVersion":"1.0.0.0","driverDate":"2024-03-04","isSigned":true}
        ]
        """;
        var runner = new FakeRunner(request =>
        {
            if (request.FileName == "powershell.exe")
            {
                return new ProcessResult(0, devicesJson, string.Empty, TimeSpan.Zero);
            }

            if (request.FileName == "pnputil.exe")
            {
                return new ProcessResult(0, "exported", string.Empty, TimeSpan.Zero);
            }

            throw new InvalidOperationException("未处理的命令：" + request.FileName);
        });
        var policy = new DriverExclusionPolicy(
        [
            new DriverExclusionRule("oray", [], ["OrayIddDriver"], null, [])
        ]);
        var service = new DriverBackupService(runner, policy);

        var result = await service.BackupAsync(new DriverBackupRequest(Path.Combine(temp.Path, "backup")));

        result.Succeeded.Should().BeTrue();
        result.Packages.Should().HaveCount(2);
        result.Excluded.Should().ContainSingle(item => item.InfName == "oem30.inf");
        runner.Requests.Count(request => request.FileName == "pnputil.exe").Should().Be(2);
        runner.Requests.Where(request => request.FileName == "pnputil.exe")
            .Should().OnlyContain(request => !request.Arguments.Contains("oem30.inf"));

        var manifest = DriverBackupManifestStore.Load(Path.Combine(temp.Path, "backup"));
        manifest.Should().NotBeNull();
        manifest!.Packages.Should().HaveCount(2);
        manifest.Packages.Should().Contain(item => item.InfName == "oem12.inf" && item.DriverVersion == "10.0.1.0");
    }

    [Fact]
    public async Task DriverBackup_Manifest_RoundTrips()
    {
        using var temp = new TempDirectory();
        var manifest = new DriverBackupManifest(
            1,
            "drivers.backup",
            DateTimeOffset.UtcNow,
            [new DriverPackageRecord("oem1.inf", "oem1.inf", "Realtek", "Net", "1.0.0.0", "2024-01-01", ["PCI\\VEN_10EC"], ["NIC"], temp.Path)],
            []);
        await DriverBackupManifestStore.SaveAsync(temp.Path, manifest);
        var loaded = DriverBackupManifestStore.Load(temp.Path);
        loaded!.Packages.Should().ContainSingle(item => item.PublishedName == "oem1.inf");
    }

    [Fact]
    public async Task DriverPreparation_Skips_Everything_On_VirtualMachine()
    {
        using var temp = new TempDirectory();
        var manifestDir = Path.Combine(temp.Path, "manifests");
        Directory.CreateDirectory(manifestDir);
        File.WriteAllText(
            Path.Combine(manifestDir, "virtualization.yaml"),
            "schemaVersion: 1\nkind: drivers.virtualization\npatterns:\n  - platform: VMware\n    keywords:\n      - 'VMware'\n");
        var runner = new FakeRunner(request =>
        {
            var script = DecodeScript(request);
            if (script.Contains("Win32_ComputerSystem", StringComparison.Ordinal))
            {
                return new ProcessResult(
                    0,
                    """{"manufacturer":"VMware, Inc.","model":"VMware Virtual Platform","biosVendor":"VMware, Inc.","biosVersion":"6.00","hypervisorPresent":true}""",
                    string.Empty,
                    TimeSpan.Zero);
            }

            throw new InvalidOperationException("虚拟机环境不应继续调用：" + request.FileName);
        });
        var detector = new VirtualMachineDetector(runner, manifestDir);
        var storage = new StorageControllerProbe(runner, manifestDir);
        var backup = new DriverBackupService(runner, DriverExclusionPolicy.Empty);
        var service = new DriverPreparationService(detector, storage, backup);

        var result = await service.PrepareAsync(new DriverPreparationRequest(Path.Combine(temp.Path, "backup")));

        result.SkippedAllDrivers.Should().BeTrue();
        result.VirtualMachine.Platform.Should().Be("VMware");
        result.Backup.Should().BeNull();
        Directory.Exists(Path.Combine(temp.Path, "backup")).Should().BeFalse();
    }

    [Fact]
    public void WindowsUpdate_Service_Parses_Driver_Candidates()
    {
        const string json = """
        [{"title":"Realtek Semiconductor Corp. - Net - 10.0.2.5","driverClass":"Net","hardwareId":"PCI\\VEN_10EC&DEV_8168","provider":"Realtek","driverDate":"2025-05-01T00:00:00"}]
        """;

        var candidates = WindowsUpdateDriverService.Parse(json);

        candidates.Should().ContainSingle();
        candidates[0].Source.Should().Be(DriverPackageSource.WindowsUpdate);
        candidates[0].Version.Should().Be("10.0.2.5");
        candidates[0].HardwareIds.Should().Contain("PCI\\VEN_10EC&DEV_8168");

        const string allJson = """
        [
          {"title":"Advanced Micro Devices, Inc. - Display - 31.0.1.1","driverClass":"Display","hardwareId":"PCI\\VEN_1002&DEV_744C","provider":"Advanced Micro Devices, Inc.","driverDate":"2025-06-01"},
          {"title":"Realtek Semiconductor Corp. - Net - 10.0.2.5","driverClass":"Net","hardwareId":"PCI\\VEN_10EC&DEV_8168","provider":"Realtek","driverDate":"2025-05-01"}
        ]
        """;
        var rules = new[]
        {
            new WindowsUpdateDriverBlockRule("amd-gpu", "block", ["Display"], ["AMD", "Radeon"], ["VEN_1002"])
        };
        var filtered = WindowsUpdateDriverService.Filter(WindowsUpdateDriverService.Parse(allJson), rules);
        filtered.Should().ContainSingle();
        filtered[0].HardwareIds.Should().Contain("PCI\\VEN_10EC&DEV_8168");
    }

    [Fact]
    public void WindowsUpdate_Scripts_Install_And_Hide_With_Blocked_Filter()
    {
        var rules = new[]
        {
            new WindowsUpdateDriverBlockRule("amd-gpu", "block", ["Display"], ["AMD", "Radeon"], ["VEN_1002"])
        };

        var install = WindowsUpdateDriverService.BuildInstallScript(rules);
        install.Should().Contain("VEN_1002").And.Contain("CreateUpdateInstaller").And.Contain("Test-Blocked");
        var hide = WindowsUpdateDriverService.BuildHideBlockedScript(rules);
        hide.Should().Contain("IsHidden").And.Contain("Radeon");

        var result = WindowsUpdateDriverService.ParseInstallResult(
            """{"installed":2,"blocked":1,"rebootRequired":true,"errors":["x"]}""");
        result.Installed.Should().Be(2);
        result.Blocked.Should().Be(1);
        result.RebootRequired.Should().BeTrue();
        result.Errors.Should().ContainSingle();
        WindowsUpdateDriverService.ParseHiddenCount("""{"hidden":1}""").Should().Be(1);
    }

    [Fact]
    public async Task PeDriverInjector_Mounts_Adds_Driver_And_Commits()
    {
        using var temp = new TempDirectory();
        var wim = Path.Combine(temp.Path, "boot.wim");
        var driverDirectory = Path.Combine(temp.Path, "iaStorVD");
        var mountDirectory = Path.Combine(temp.Path, "mount");
        await File.WriteAllTextAsync(wim, "wim");
        Directory.CreateDirectory(driverDirectory);
        await File.WriteAllTextAsync(Path.Combine(driverDirectory, "iaStorVD.inf"), "inf");
        var runner = new FakeRunner(_ => new ProcessResult(0, "ok", string.Empty, TimeSpan.Zero));
        var injector = new PeDriverInjector(runner);

        var result = await injector.InjectAsync(wim, 1, driverDirectory, mountDirectory);

        result.Succeeded.Should().BeTrue();
        runner.Requests.Should().HaveCount(3);
        runner.Requests[0].Arguments.Should().Contain("/Mount-Image");
        runner.Requests[1].Arguments.Should().Contain("/Add-Driver").And.Contain("/Recurse");
        runner.Requests[2].Arguments.Should().Contain("/Commit");
    }

    [Fact]
    public async Task PeDriverInjector_Discards_Mount_When_AddDriver_Fails()
    {
        using var temp = new TempDirectory();
        var wim = Path.Combine(temp.Path, "boot.wim");
        var driverDirectory = Path.Combine(temp.Path, "iaStorVD");
        var mountDirectory = Path.Combine(temp.Path, "mount");
        await File.WriteAllTextAsync(wim, "wim");
        Directory.CreateDirectory(driverDirectory);
        await File.WriteAllTextAsync(Path.Combine(driverDirectory, "iaStorVD.inf"), "inf");
        var call = 0;
        var runner = new FakeRunner(_ =>
        {
            call++;
            return call == 2
                ? new ProcessResult(1, string.Empty, "add failed", TimeSpan.Zero)
                : new ProcessResult(0, "ok", string.Empty, TimeSpan.Zero);
        });
        var injector = new PeDriverInjector(runner);

        var result = await injector.InjectAsync(wim, 1, driverDirectory, mountDirectory);

        result.Succeeded.Should().BeFalse();
        runner.Requests.Last().Arguments.Should().Contain("/Discard");
    }

    private static string DecodeScript(ProcessRequest request)
    {
        var index = request.Arguments.ToList().IndexOf("-EncodedCommand");
        return index >= 0 && index + 1 < request.Arguments.Count
            ? System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(request.Arguments[index + 1]))
            : string.Empty;
    }

    private sealed class FakeRunner(Func<ProcessRequest, ProcessResult> handler) : IProcessRunner
    {
        public List<ProcessRequest> Requests { get; } = [];

        public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(handler(request));
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "desktopops-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
