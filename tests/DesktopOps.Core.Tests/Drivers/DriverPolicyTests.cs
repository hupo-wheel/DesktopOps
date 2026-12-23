using DesktopOps.Core.Drivers;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Drivers;

public sealed class DriverPolicyTests
{
    [Fact]
    public void Exclusion_Blocks_Oray_And_Virtual_Adapters()
    {
        var policy = new DriverExclusionPolicy(
        [
            new DriverExclusionRule(
                "oray",
                [],
                ["OrayIddDriver", "OrayUSBVHCI"],
                null,
                []),
            new DriverExclusionRule(
                "vpn",
                [],
                ["TAP-Windows", "WireGuard"],
                null,
                [])
        ]);

        policy.GetExclusionReason("Oray", "OrayIddDriver Device", "Display", [])
            .Should().Contain("oray");
        policy.GetExclusionReason("", "TAP-Windows Adapter V9", "Net", [])
            .Should().Contain("vpn");
        policy.GetExclusionReason("Realtek", "Realtek PCIe GbE Family Controller", "Net", [])
            .Should().BeNull();
    }

    [Fact]
    public void VersionComparer_Prefers_Higher_Version_Then_Date()
    {
        DriverVersionComparer.CompareVersionText("2.10.0.1", "2.9.9.9").Should().BePositive();
        DriverVersionComparer.CompareVersionText("10.0.22000.1", "10.0.22000.1").Should().Be(0);
        DriverVersionComparer.IsNewer(
                new DriverVersionInfo("1.0.0.0", "2025-01-01"),
                new DriverVersionInfo("1.0.0.0", "2024-01-01"))
            .Should().BeTrue();
        DriverVersionComparer.IsNewer(
                new DriverVersionInfo(string.Empty, "2025-06-01"),
                new DriverVersionInfo("1.0.0.0", "2024-01-01"))
            .Should().BeTrue();
    }

    [Fact]
    public void Selection_Uses_Newer_Signed_Candidate_And_Falls_Back_To_Backup()
    {
        var backup = new DriverCandidate(
            DriverPackageSource.Backup,
            "oem1.inf",
            "Realtek",
            "1.0.0.0",
            "2023-01-01",
            ["PCI\\VEN_10EC&DEV_8168"],
            true);
        var newer = new DriverCandidate(
            DriverPackageSource.WindowsUpdate,
            "oem2.inf",
            "Realtek",
            "2.0.0.0",
            "2025-01-01",
            ["PCI\\VEN_10EC&DEV_8168"],
            true,
            "x64");
        var unsigned = new DriverCandidate(
            DriverPackageSource.WindowsUpdate,
            "oem3.inf",
            "Realtek",
            "3.0.0.0",
            "2026-01-01",
            ["PCI\\VEN_10EC&DEV_8168"],
            false);

        var withNewer = DriverSelectionPolicy.Select(new DriverSelectionRequest(
            [backup],
            [newer, unsigned],
            "x64"));
        withNewer.Should().ContainSingle();
        withNewer[0].SelectedSource.Should().Be(DriverPackageSource.WindowsUpdate);
        withNewer[0].Version.Should().Be("2.0.0.0");
        withNewer[0].Rejected.Should().ContainSingle(candidate => candidate.InfName == "oem3.inf");

        var fallback = DriverSelectionPolicy.Select(new DriverSelectionRequest(
            [backup],
            [unsigned],
            "x64"));
        fallback[0].SelectedSource.Should().Be(DriverPackageSource.Backup);
        fallback[0].Reason.Should().Contain("回退备份");
    }

    [Fact]
    public void Storage_Classifier_Detects_IntelVmd_And_AmdRaid()
    {
        var rules = new[]
        {
            new StorageControllerRule("intel-vmd", StorageControllerKind.IntelVmd, "VEN_8086", ["Volume Management Device"], ["iaStorVD"]),
            new StorageControllerRule("amd-raid", StorageControllerKind.AmdRaid, "VEN_1022", ["AMD RAID"], ["rcraid"])
        };

        var vmd = StorageControllerClassifier.Classify(
        [
            new StorageControllerEvidence(
                "PCI\\VEN_8086&DEV_09AB&CC_0880",
                "Intel(R) Volume Management Device Controller",
                "System",
                "iaStorVD")
        ], rules);
        vmd.Kind.Should().Be(StorageControllerKind.IntelVmd);
        vmd.RequiresDriverInjection.Should().BeTrue();

        var amd = StorageControllerClassifier.Classify(
        [
            new StorageControllerEvidence(
                "PCI\\VEN_1022&DEV_7916",
                "AMD RAID Controller",
                "SCSIAdapter",
                "rcraid")
        ], rules);
        amd.Kind.Should().Be(StorageControllerKind.AmdRaid);
        amd.RequiresDriverInjection.Should().BeTrue();

        var normal = StorageControllerClassifier.Classify(
        [
            new StorageControllerEvidence(
                "PCI\\VEN_8086&DEV_7A62",
                "Intel SATA AHCI Controller",
                "IDE",
                "storahci")
        ], rules);
        normal.Kind.Should().Be(StorageControllerKind.Ahci);
        normal.RequiresDriverInjection.Should().BeFalse();
    }

    [Fact]
    public void VirtualMachine_Identifier_Matches_And_Does_Not_Flag_Physical()
    {
        var patterns = new[]
        {
            new VirtualMachinePattern("VMware", ["VMware"]),
            new VirtualMachinePattern("Hyper-V", ["Hyper-V", "Virtual Machine"])
        };

        var vm = VirtualMachineIdentifier.Identify(
            new VirtualizationFacts("VMware, Inc.", "VMware Virtual Platform", "VMware, Inc.", "6.00", true),
            patterns);
        vm.IsVirtualMachine.Should().BeTrue();
        vm.Platform.Should().Be("VMware");
        DriverPipelineGuard.Evaluate(vm).SkipAllDrivers.Should().BeTrue();

        var physical = VirtualMachineIdentifier.Identify(
            new VirtualizationFacts("ASUS", "ROG STRIX B760", "American Megatrends", "F1", false),
            patterns);
        physical.IsVirtualMachine.Should().BeFalse();
        DriverPipelineGuard.Evaluate(physical).SkipAllDrivers.Should().BeFalse();
    }
}
