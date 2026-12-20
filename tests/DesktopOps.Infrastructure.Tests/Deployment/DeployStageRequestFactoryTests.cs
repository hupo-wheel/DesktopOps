using DesktopOps.Core.Deployment;
using DesktopOps.Infrastructure.Deployment;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class DeployStageRequestFactoryTests
{
    private const long Gib = 1024L * 1024 * 1024;

    [Fact]
    public void Create_Maps_Input_And_Sanitizes_Discriminator()
    {
        var request = DeployStageRequestFactory.Create(CreateInput(
            (63 * Gib) + (512L * 1024 * 1024),
            "Win 11-C:"));

        request.DiskNumber.Should().Be(0);
        request.WindowsPartitionNumber.Should().Be(3);
        request.EspPartitionNumber.Should().Be(1);
        request.WindowsCapacityGb.Should().Be(63);
        request.Discriminator.Should().Be("Win11C");
        request.InstallIndex.Should().Be(6);
        request.MediaRoot.Should().BeEmpty();
        request.ShareUnc.Should().Be(@"\\host\share");
        request.ShareLetter.Should().Be("Z:");
        request.WindowsLetter.Should().Be("W:");
        request.EspLetter.Should().Be("S:");
        request.WindowsLabel.Should().Be("WINDOWS");
        request.BootMode.Should().Be(DeployBootMode.Auto);
        request.ConfirmToken.Should().BeNull();
        request.BcdToken.Should().BeNull();
        request.DriverDirs.Should().Equal(@"D:\drivers");
        request.DriverPackages.Should().Equal(@"D:\packages\KB.msu");
    }

    [Fact]
    public void Create_Falls_Back_To_WINDOWS_Discriminator()
    {
        var request = DeployStageRequestFactory.Create(CreateInput(63 * Gib, label: null));

        request.Discriminator.Should().Be("WINDOWS");
    }

    [Fact]
    public void Create_Maps_EmitFirstBootEvidence()
    {
        var request = DeployStageRequestFactory.Create(CreateInput(63 * Gib, label: null) with
        {
            EmitFirstBootEvidence = true
        });

        request.EmitFirstBootEvidence.Should().BeTrue();
    }

    [Fact]
    public void Rejects_Partition_Below_One_Gigabyte()
    {
        var act = () => DeployStageRequestFactory.Create(CreateInput(Gib - 1, label: null));

        act.Should().Throw<ArgumentException>().WithMessage("*1 GB*");
    }

    [Fact]
    public void Rejects_Invalid_Index()
    {
        var input = CreateInput(63 * Gib, label: null) with { InstallIndex = 0 };

        var act = () => DeployStageRequestFactory.Create(input);

        act.Should().Throw<ArgumentException>().WithMessage("*索引*");
    }

    private static DeployStagePlanInput CreateInput(long sizeBytes, string? label) => new()
    {
        DiskNumber = 0,
        WindowsPartitionNumber = 3,
        EspPartitionNumber = 1,
        WindowsPartitionSizeBytes = sizeBytes,
        WindowsVolumeLabel = label,
        InstallIndex = 6,
        MediaRoot = "  ",
        TemplatesRoot = @"C:\app\templates\diskpart",
        DriverDirs = [@"D:\drivers"],
        DriverPackages = [@"D:\packages\KB.msu"],
        ShareUnc = @"\\host\share",
        ShareLetter = "Z:",
        WindowsLetter = "W:",
        EspLetter = "S:",
        WindowsLabel = "WINDOWS"
    };
}
