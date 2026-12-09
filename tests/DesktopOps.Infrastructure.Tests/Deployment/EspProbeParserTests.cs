using DesktopOps.Infrastructure.Deployment;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class EspProbeParserTests
{
    private const string SampleJson = """
{
  "computerName": "VM-TEST",
  "systemDrive": "C:",
  "firmwareType": "UEFI",
  "collectedAtUtc": "2026-12-09T02:11:22.0000000Z",
  "disks": [
    {
      "Number": 0,
      "FriendlyName": "VMware Virtual disk",
      "PartitionStyle": "GPT",
      "BusType": "SCSI",
      "IsBoot": true,
      "IsSystem": true,
      "Size": 53687091200,
      "IsReadOnly": false
    }
  ],
  "partitions": [
    {
      "DiskNumber": 0,
      "PartitionNumber": 1,
      "Size": 314572800,
      "Offset": 1048576,
      "Type": "System",
      "GptType": "{c12a7328-f81f-11d2-ba4b-00a0c93ec93b}",
      "AccessPaths": ["\\\\?\\Volume{11111111-1111-1111-1111-111111111111}\\ "]
    }
  ],
  "volumes": [
    {
      "DriveLetter": null,
      "FileSystemType": "FAT32",
      "FileSystemLabel": "SYSTEM",
      "Size": 314572800,
      "SizeRemaining": 100000000,
      "Path": "\\\\?\\Volume{11111111-1111-1111-1111-111111111111}\\"
    }
  ],
  "espCandidates": [
    {
      "diskNumber": 0,
      "partitionNumber": 1,
      "sizeBytes": 314572800,
      "fileSystem": "FAT32",
      "driveLetter": null,
      "volumeLabel": "SYSTEM",
      "hasBootDirectory": false
    }
  ]
}
""";

    [Fact]
    public void Parses_Full_Snapshot()
    {
        var snapshot = EspProbeParser.Parse(SampleJson);

        snapshot.ComputerName.Should().Be("VM-TEST");
        snapshot.SystemDrive.Should().Be("C:");
        snapshot.FirmwareType.Should().Be("UEFI");
        snapshot.CollectedAtUtc.Should().NotBeNull();
        snapshot.Disks.Should().ContainSingle();
        snapshot.Disks[0].Number.Should().Be(0);
        snapshot.Disks[0].PartitionStyle.Should().Be("GPT");
        snapshot.Disks[0].IsSystem.Should().BeTrue();
        snapshot.Partitions.Should().ContainSingle();
        snapshot.Partitions[0].GptType.Should().Contain(GptPartitionTypes.Esp);
        snapshot.Partitions[0].AccessPaths.Should().ContainSingle();
        snapshot.EspCandidates.Should().ContainSingle();
        snapshot.EspCandidates[0].DiskNumber.Should().Be(0);
        snapshot.EspCandidates[0].PartitionNumber.Should().Be(1);
        snapshot.EspCandidates[0].SizeBytes.Should().Be(314572800);
        snapshot.EspCandidates[0].FileSystem.Should().Be("FAT32");
        snapshot.EspCandidates[0].VolumeLabel.Should().Be("SYSTEM");
        snapshot.EspCandidates[0].HasBootDirectory.Should().BeFalse();
    }

    [Fact]
    public void Missing_Arrays_Yield_Empty_Collections()
    {
        var snapshot = EspProbeParser.Parse("""{"computerName":"X"}""");

        snapshot.ComputerName.Should().Be("X");
        snapshot.Disks.Should().BeEmpty();
        snapshot.Partitions.Should().BeEmpty();
        snapshot.Volumes.Should().BeEmpty();
        snapshot.EspCandidates.Should().BeEmpty();
    }

    [Fact]
    public void Invalid_Json_Throws_EspProbeException()
    {
        var act = () => EspProbeParser.Parse("{");

        act.Should().Throw<EspProbeException>().WithMessage("*解析失败*");
    }

    [Fact]
    public void Missing_Disk_Number_Throws_EspProbeException()
    {
        var act = () => EspProbeParser.Parse("""{"disks":[{"FriendlyName":"x"}]}""");

        act.Should().Throw<EspProbeException>().WithMessage("*disks.Number*");
    }

    [Fact]
    public void Missing_Esp_Size_Throws_EspProbeException()
    {
        var act = () => EspProbeParser.Parse("""{"espCandidates":[{"diskNumber":0,"partitionNumber":1}]}""");

        act.Should().Throw<EspProbeException>().WithMessage("*espCandidates.sizeBytes*");
    }
}
