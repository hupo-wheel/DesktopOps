using DesktopOps.Infrastructure.Images;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Images;

public sealed class LinuxIsoDetectorTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "desktopops-linux-" + Guid.NewGuid().ToString("N"));

    public LinuxIsoDetectorTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Casper_Directory_Reports_Ubuntu()
    {
        Directory.CreateDirectory(Path.Combine(_root, "casper"));

        LinuxIsoDetector.TryDetect(_root).Should().Contain("Ubuntu");
    }

    [Fact]
    public void LiveOs_Squashfs_Reports_Fedora()
    {
        var liveOs = Path.Combine(_root, "LiveOS");
        Directory.CreateDirectory(liveOs);
        File.WriteAllText(Path.Combine(liveOs, "squashfs.img"), "stub");

        LinuxIsoDetector.TryDetect(_root).Should().Contain("Fedora");
    }

    [Fact]
    public void Disk_Info_File_Provides_Distribution_Line()
    {
        var disk = Path.Combine(_root, ".disk");
        Directory.CreateDirectory(disk);
        File.WriteAllText(Path.Combine(disk, "info"), "Ubuntu 24.04.1 LTS \"Noble Numbat\" - Release amd64\n");

        LinuxIsoDetector.TryDetect(_root).Should().StartWith("Ubuntu 24.04.1 LTS");
    }

    [Fact]
    public void Windows_Layout_Is_Not_Linux()
    {
        var sources = Path.Combine(_root, "sources");
        Directory.CreateDirectory(sources);
        File.WriteAllText(Path.Combine(sources, "install.wim"), "stub");

        LinuxIsoDetector.TryDetect(_root).Should().BeNull();
    }

    [Fact]
    public void Empty_Root_Is_Not_Linux()
        => LinuxIsoDetector.TryDetect(_root).Should().BeNull();
}
