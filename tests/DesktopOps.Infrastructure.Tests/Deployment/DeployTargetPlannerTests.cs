using DesktopOps.Core.Deployment;
using DesktopOps.Infrastructure.Deployment;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class DeployTargetPlannerTests
{
    private const long Gib = 1024L * 1024 * 1024;
    private const long Mib = 1024L * 1024;

    private const string Template = """
        select disk {{DISK_NUMBER}}
        select partition {{WINDOWS_PARTITION_INDEX}}
        detail partition
        format fs=ntfs quick label="{{WINDOWS_LABEL}}"
        assign letter={{WINDOWS_LETTER}}
        """;

    private static readonly DeployTargetLimits Limits = new(
        WindowsMinimumSizeGb: 20,
        EspMinimumSizeMb: 100,
        RecoveryMinimumSizeMb: 300,
        RecoveryMinimumFreeMb: 50);

    private static EspProbeSnapshot Snapshot(
        string? firmwareType = "UEFI",
        string partitionStyle = "GPT",
        bool isReadOnly = false,
        long windowsSizeBytes = 63 * Gib,
        string? windowsFileSystem = "NTFS",
        string windowsLabel = "WINDOWS",
        bool includeMsr = true,
        bool includeRecovery = true,
        bool attachWindowsVolume = true,
        bool includeSecondEsp = false,
        int recoveryPartitionNumber = 4,
        long espSizeBytes = 311 * Mib)
    {
        var partitions = new List<ProbePartition>
        {
            new(0, 1, espSizeBytes, 0, "System", "{" + GptPartitionTypes.Esp + "}", [@"\\?\Volume{esp}\"])
        };
        if (includeMsr)
        {
            partitions.Add(new(0, 2, 16 * Mib, 0, "Reserved", "{" + GptPartitionTypes.Msr + "}", []));
        }

        partitions.Add(new(
            0,
            3,
            windowsSizeBytes,
            0,
            "Basic",
            "{ebd0a0a2-b9e5-4433-87c0-68b6b72699c7}",
            attachWindowsVolume ? [@"\\?\Volume{win}\"] : []));

        if (includeRecovery)
        {
            partitions.Add(new(
                0,
                recoveryPartitionNumber,
                500 * Mib,
                0,
                "Recovery",
                "{" + GptPartitionTypes.Recovery + "}",
                [@"\\?\Volume{rec}\"]));
        }

        if (includeSecondEsp)
        {
            partitions.Add(new(0, 5, 260 * Mib, 0, "System", "{" + GptPartitionTypes.Esp + "}", [@"\\?\Volume{esp2}\"]));
        }

        var volumes = new List<ProbeVolume>
        {
            new(null, "FAT32", "SYSTEM", espSizeBytes, espSizeBytes / 2, @"\\?\Volume{esp}\"),
            new("C", windowsFileSystem, windowsLabel, windowsSizeBytes, windowsSizeBytes / 2, @"\\?\Volume{win}\")
        };
        if (includeRecovery)
        {
            volumes.Add(new(null, "NTFS", "Recovery", 500 * Mib, 450 * Mib, @"\\?\Volume{rec}\"));
        }

        if (includeSecondEsp)
        {
            volumes.Add(new(null, "FAT32", "SYSTEM2", 260 * Mib, 200 * Mib, @"\\?\Volume{esp2}\"));
        }

        var candidates = new List<EspCandidate> { new(0, 1, espSizeBytes, "FAT32", true) };
        if (includeSecondEsp)
        {
            candidates.Add(new(0, 5, 260 * Mib, "FAT32", true));
        }

        return new EspProbeSnapshot(
            "TEST-PC",
            "C:",
            firmwareType,
            DateTimeOffset.Parse("2026-12-10T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
            [new ProbeDisk(0, "Test Disk", partitionStyle, "NVMe", true, true, 512 * Gib, isReadOnly)],
            partitions,
            volumes,
            candidates);
    }

    [Fact]
    public void Ready_Plan_Builds_Token_And_Diskpart_Preview()
    {
        var plan = DeployTargetPlanner.Evaluate(Snapshot(), Limits, new DeployTargetSelection(0, 3), Template);

        plan.Ready.Should().BeTrue();
        plan.BlockedReasons.Should().BeEmpty();
        plan.ConfirmTokenSample.Should().Be("DEPLOY-R-0-3-WINDOWS-63");
        plan.Esp.Should().NotBeNull();
        plan.Esp!.Kind.Should().Be(EspSelectionKind.AutoSelected);
        plan.Esp.Selected!.PartitionNumber.Should().Be(1);
        plan.MsrPresent.Should().BeTrue();
        plan.RecoveryPresent.Should().BeTrue();
        plan.RecoveryAdjacent.Should().BeTrue();
        plan.DiskpartPreview.Should().Contain("select disk 0")
            .And.Contain("select partition 3")
            .And.Contain("format fs=ntfs quick label=\"WINDOWS\"")
            .And.Contain("assign letter=W");
    }

    [Fact]
    public void Null_Snapshot_Blocks()
    {
        var plan = DeployTargetPlanner.Evaluate(null, Limits, new DeployTargetSelection(0, 3), Template);

        plan.Ready.Should().BeFalse();
        plan.BlockedReasons.Should().Contain(message => message.Contains("探测"));
    }

    [Fact]
    public void Null_Selection_Blocks()
    {
        var plan = DeployTargetPlanner.Evaluate(Snapshot(), Limits, null, Template);

        plan.Ready.Should().BeFalse();
        plan.BlockedReasons.Should().Contain(message => message.Contains("尚未选择"));
    }

    [Fact]
    public void Unknown_Disk_Blocks()
    {
        var plan = DeployTargetPlanner.Evaluate(Snapshot(), Limits, new DeployTargetSelection(9, 3), Template);

        plan.Ready.Should().BeFalse();
        plan.BlockedReasons.Should().Contain(message => message.Contains("磁盘 9 不存在"));
    }

    [Fact]
    public void Mbr_Disk_Blocks_With_Plan_R_Message()
    {
        var plan = DeployTargetPlanner.Evaluate(
            Snapshot(partitionStyle: "MBR"),
            Limits,
            new DeployTargetSelection(0, 3),
            Template);

        plan.Ready.Should().BeFalse();
        plan.BlockedReasons.Should().Contain(message => message.Contains("方案 R"));
    }

    [Fact]
    public void Bios_Firmware_Blocks()
    {
        var plan = DeployTargetPlanner.Evaluate(
            Snapshot(firmwareType: "BIOS"),
            Limits,
            new DeployTargetSelection(0, 3),
            Template);

        plan.Ready.Should().BeFalse();
        plan.BlockedReasons.Should().Contain(message => message.Contains("UEFI"));
    }

    [Fact]
    public void Blank_Firmware_With_Gpt_Passes()
    {
        var plan = DeployTargetPlanner.Evaluate(
            Snapshot(firmwareType: null),
            Limits,
            new DeployTargetSelection(0, 3),
            Template);

        plan.Ready.Should().BeTrue();
    }

    [Fact]
    public void ReadOnly_Disk_Blocks()
    {
        var plan = DeployTargetPlanner.Evaluate(
            Snapshot(isReadOnly: true),
            Limits,
            new DeployTargetSelection(0, 3),
            Template);

        plan.Ready.Should().BeFalse();
        plan.BlockedReasons.Should().Contain(message => message.Contains("只读"));
    }

    [Fact]
    public void Selecting_System_Partition_Blocks()
    {
        var plan = DeployTargetPlanner.Evaluate(Snapshot(), Limits, new DeployTargetSelection(0, 1), Template);

        plan.Ready.Should().BeFalse();
        plan.BlockedReasons.Should().Contain(message => message.Contains("系统/保留分区"));
    }

    [Fact]
    public void Missing_Partition_Blocks()
    {
        var plan = DeployTargetPlanner.Evaluate(Snapshot(), Limits, new DeployTargetSelection(0, 9), Template);

        plan.Ready.Should().BeFalse();
        plan.BlockedReasons.Should().Contain(message => message.Contains("不存在分区 9"));
    }

    [Fact]
    public void Partition_Without_Volume_Blocks()
    {
        var plan = DeployTargetPlanner.Evaluate(
            Snapshot(attachWindowsVolume: false),
            Limits,
            new DeployTargetSelection(0, 3),
            Template);

        plan.Ready.Should().BeFalse();
        plan.BlockedReasons.Should().Contain(message => message.Contains("未关联卷"));
    }

    [Fact]
    public void Non_Ntfs_Partition_Warns_But_Stays_Ready()
    {
        var plan = DeployTargetPlanner.Evaluate(
            Snapshot(windowsFileSystem: "ReFS"),
            Limits,
            new DeployTargetSelection(0, 3),
            Template);

        plan.Ready.Should().BeTrue();
        plan.Warnings.Should().Contain(message => message.Contains("预期 NTFS"));
    }

    [Fact]
    public void Too_Small_Windows_Partition_Blocks()
    {
        var plan = DeployTargetPlanner.Evaluate(
            Snapshot(windowsSizeBytes: 10 * Gib),
            Limits,
            new DeployTargetSelection(0, 3),
            Template);

        plan.Ready.Should().BeFalse();
        plan.BlockedReasons.Should().Contain(message => message.Contains("低于清单下限 20 GB"));
    }

    [Fact]
    public void Multiple_Esp_Without_Selection_Blocks()
    {
        var plan = DeployTargetPlanner.Evaluate(
            Snapshot(includeSecondEsp: true),
            Limits,
            new DeployTargetSelection(0, 3),
            Template);

        plan.Ready.Should().BeFalse();
        plan.BlockedReasons.Should().Contain(message => message.Contains("多个合法 ESP"));
        plan.ConfirmTokenSample.Should().BeNull();
    }

    [Fact]
    public void Multiple_Esp_With_Explicit_Selection_Is_UserSelected_And_Ready()
    {
        var plan = DeployTargetPlanner.Evaluate(
            Snapshot(includeSecondEsp: true),
            Limits,
            new DeployTargetSelection(0, 3, EspDiskNumber: 0, EspPartitionNumber: 5),
            Template);

        plan.Ready.Should().BeTrue();
        plan.Esp.Should().NotBeNull();
        plan.Esp!.Kind.Should().Be(EspSelectionKind.UserSelected);
        plan.Esp.Selected!.PartitionNumber.Should().Be(5);
    }

    [Fact]
    public void Explicit_Esp_Not_In_Candidates_Blocks()
    {
        var plan = DeployTargetPlanner.Evaluate(
            Snapshot(),
            Limits,
            new DeployTargetSelection(0, 3, EspDiskNumber: 0, EspPartitionNumber: 9),
            Template);

        plan.Ready.Should().BeFalse();
        plan.BlockedReasons.Should().Contain(message => message.Contains("不在候选列表中"));
    }

    [Fact]
    public void Missing_Msr_Warns_But_Stays_Ready()
    {
        var plan = DeployTargetPlanner.Evaluate(
            Snapshot(includeMsr: false),
            Limits,
            new DeployTargetSelection(0, 3),
            Template);

        plan.Ready.Should().BeTrue();
        plan.MsrPresent.Should().BeFalse();
        plan.Warnings.Should().Contain(message => message.Contains("MSR"));
    }

    [Fact]
    public void Missing_Recovery_Warns_But_Stays_Ready()
    {
        var plan = DeployTargetPlanner.Evaluate(
            Snapshot(includeRecovery: false),
            Limits,
            new DeployTargetSelection(0, 3),
            Template);

        plan.Ready.Should().BeTrue();
        plan.RecoveryPresent.Should().BeFalse();
        plan.Warnings.Should().Contain(message => message.Contains("恢复分区"));
    }

    [Fact]
    public void Displaced_Recovery_Warns()
    {
        var plan = DeployTargetPlanner.Evaluate(
            Snapshot(recoveryPartitionNumber: 5),
            Limits,
            new DeployTargetSelection(0, 3),
            Template);

        plan.Ready.Should().BeTrue();
        plan.RecoveryPresent.Should().BeTrue();
        plan.RecoveryAdjacent.Should().BeFalse();
        plan.Warnings.Should().Contain(message => message.Contains("未紧邻"));
    }

    [Fact]
    public void Small_Esp_Warns_But_Stays_Ready()
    {
        var plan = DeployTargetPlanner.Evaluate(
            Snapshot(espSizeBytes: 50 * Mib),
            Limits,
            new DeployTargetSelection(0, 3),
            Template);

        plan.Ready.Should().BeTrue();
        plan.Warnings.Should().Contain(message => message.Contains("ESP 容量"));
    }
}
