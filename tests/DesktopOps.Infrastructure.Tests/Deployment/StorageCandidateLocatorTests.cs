using DesktopOps.Infrastructure.Deployment;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class StorageCandidateLocatorTests
{
    private const long OneGb = 1024L * 1024 * 1024;

    private static EspProbeSnapshot Snapshot(
        (string? Letter, long Free)[] volumes,
        string[][] partitionAccessPaths,
        ProbeDisk[]? disks = null)
    {
        var volumeList = new List<ProbeVolume>();
        var partitionList = new List<ProbePartition>();
        for (var index = 0; index < volumes.Length; index++)
        {
            var letter = volumes[index].Letter;
            volumeList.Add(new ProbeVolume(
                letter,
                "NTFS",
                "VOL" + index,
                200L * OneGb,
                volumes[index].Free,
                @"\\?\Volume{" + index + "-guid}" + "\\"));
        }

        for (var index = 0; index < partitionAccessPaths.Length; index++)
        {
            partitionList.Add(new ProbePartition(
                0,
                index + 1,
                200L * OneGb,
                0,
                "Basic",
                null,
                partitionAccessPaths[index]));
        }

        // 卷 Path 与分区 AccessPaths 需一致才能关联（VolumeForPartition 按 Path 匹配）。
        var linkedVolumes = volumeList
            .Select((volume, index) => volume with
            {
                Path = partitionAccessPaths[index].Length > 0 ? partitionAccessPaths[index][0] : volume.Path
            })
            .ToList();

        return new EspProbeSnapshot(
            "TEST-PC",
            "C:",
            "UEFI",
            DateTimeOffset.UnixEpoch,
            disks ?? [new ProbeDisk(0, "Disk", "GPT", "NVMe", true, true, 200L * OneGb, false)],
            partitionList,
            linkedVolumes,
            []);
    }

    [Fact]
    public void FromSnapshot_IncludesDriveLetters_And_MountPoints_SortedByFreeSpace()
    {
        var snapshot = Snapshot(
            [(@"C:", 20L * OneGb), (null, 300L * OneGb)],
            [[@"C:\"], [@"D:\Mount\Data\"]]);

        var candidates = StorageCandidateLocator.FromSnapshot(snapshot);

        candidates.Should().Contain(item => item.Root == @"D:\Mount\Data"
            && item.Kind == StorageCandidateKind.MountPoint
            && item.FreeBytes == 300L * OneGb);
        candidates.Should().Contain(item => item.Root == "C:" && item.Kind == StorageCandidateKind.DriveLetter);
        candidates[0].Root.Should().Be(@"D:\Mount\Data");
    }

    [Fact]
    public void FromSnapshot_SkipsVolumeGuidPaths_And_BareRoots_As_MountPoints()
    {
        var snapshot = Snapshot(
            [(null, 100L * OneGb)],
            [[@"\\?\Volume{abc-guid}\"]]);

        StorageCandidateLocator.FromSnapshot(snapshot).Should().BeEmpty();
    }

    [Fact]
    public void FromSnapshot_ExcludesUsbDiskMountPoints()
    {
        var disks = new[]
        {
            new ProbeDisk(0, "Internal", "GPT", "NVMe", true, true, 500L * OneGb, false),
            new ProbeDisk(1, "Portable", "GPT", "USB", false, false, 1000L * OneGb, false),
        };
        var snapshot = Snapshot(
            [(@"C:", 20L * OneGb), (@"G:", 800L * OneGb)],
            [[@"C:\"], [@"G:\"]],
            disks);

        // Override partition DiskNumber for the USB partition
        var partitions = snapshot.Partitions.Select((p, i) => i == 1 ? p with { DiskNumber = 1 } : p).ToList();
        var volumes = snapshot.Volumes;
        var usbSnapshot = snapshot with { Partitions = partitions, Disks = disks, Volumes = volumes };

        var candidates = StorageCandidateLocator.FromSnapshot(usbSnapshot);

        candidates.Should().NotContain(item => item.Root == "G:");
        candidates.Should().Contain(item => item.Root == "C:");
    }

    [Fact]
    public void Covers_MatchesDriveLetterAndMountPointPrefixes()
    {
        StorageCandidateLocator.Covers("E:", @"E:\images\install.wim").Should().BeTrue();
        StorageCandidateLocator.Covers("E:", @"D:\images\install.wim").Should().BeFalse();
        StorageCandidateLocator.Covers(@"C:\Mount\Data", @"C:\Mount\Data\iso\win.iso").Should().BeTrue();
        StorageCandidateLocator.Covers(@"C:\Mount\Data", @"C:\Mount\DataX\win.iso").Should().BeFalse();
        StorageCandidateLocator.Covers(@"C:\Mount\Data", @"C:\Other\win.iso").Should().BeFalse();
    }

    [Fact]
    public void Exclude_RemovesRootsCoveringExcludedPaths()
    {
        var candidates = new[]
        {
            new StorageCandidate("E:", 300L * OneGb, StorageCandidateKind.DriveLetter),
            new StorageCandidate("D:", 100L * OneGb, StorageCandidateKind.DriveLetter),
            new StorageCandidate(@"C:\Mount\Data", 50L * OneGb, StorageCandidateKind.MountPoint)
        };

        var result = StorageCandidateLocator.Exclude(candidates, ["C:", @"E:\images\install.wim"]);

        result.Select(item => item.Root).Should().BeEquivalentTo(["D:", @"C:\Mount\Data"]);
    }

    [Theory]
    [InlineData("USB", true)]
    [InlineData("SD", true)]
    [InlineData("MMC", true)]
    [InlineData("NVMe", false)]
    [InlineData("SCSI", false)]
    [InlineData("ATA", false)]
    [InlineData(null, false)]
    public void IsRemovableBusType_IdentifiesPortableBuses(string? busType, bool expected)
    {
        StorageBusProbe.IsRemovableBusType(busType).Should().Be(expected);
    }
}
