using DesktopOps.Infrastructure.Images;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Images;

public sealed class EulerIsoDetectorTests : IDisposable
{
    private const string OpenEulerTreeInfo = """
        [general]
        timestamp = 1782670886.2725878
        family = openEuler
        version = 24.03-LTS-SP4
        name = openEuler-24.03-LTS-SP4
        variant = Server
        arch = x86_64
        packagedir = 

        [stage2]
        mainimage = images/install.img

        [images-x86_64]
        kernel = images/pxeboot/vmlinuz
        initrd = images/pxeboot/initrd.img
        """;

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "desktopops-euler-" + Guid.NewGuid().ToString("N"));

    public EulerIsoDetectorTests()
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
    public void TreeInfo_OpenEuler_Returns_Version_Variant_And_Arch()
    {
        File.WriteAllText(Path.Combine(_root, ".treeinfo"), OpenEulerTreeInfo);

        var info = EulerIsoDetector.TryDetect(_root);

        info.Should().NotBeNull();
        info!.Family.Should().Be("openEuler");
        info.Version.Should().Be("24.03-LTS-SP4");
        info.Variant.Should().Be("Server");
        info.Architecture.Should().Be("x86_64");
        info.DisplayText.Should().Be("openEuler 24.03-LTS-SP4（Server，x86_64）");
        EulerIsoDetector.TryDescribe(_root).Should().Be(info.DisplayText);
    }

    [Fact]
    public void TreeInfo_EulerOs_Family_Is_Detected()
    {
        File.WriteAllText(
            Path.Combine(_root, ".treeinfo"),
            "[general]\nfamily = EulerOS\nversion = 2.0\narch = x86_64\n");

        var info = EulerIsoDetector.TryDetect(_root);

        info.Should().NotBeNull();
        info!.Family.Should().Be("EulerOS");
        info.Version.Should().Be("2.0");
        info.DisplayText.Should().Be("EulerOS 2.0（x86_64）");
    }

    [Fact]
    public void TreeInfo_Without_Section_Header_Is_Parsed()
    {
        File.WriteAllText(
            Path.Combine(_root, ".treeinfo"),
            "family = openEuler\nversion = 22.03-LTS\n");

        EulerIsoDetector.TryDetect(_root)!.Version.Should().Be("22.03-LTS");
    }

    [Fact]
    public void NonEuler_TreeInfo_Is_Not_Detected()
    {
        File.WriteAllText(
            Path.Combine(_root, ".treeinfo"),
            "[general]\nfamily = Fedora\nversion = 41\narch = x86_64\n");

        EulerIsoDetector.TryDetect(_root).Should().BeNull();
    }

    [Fact]
    public void Gpg_Key_Marker_Detected_Without_TreeInfo()
    {
        File.WriteAllText(Path.Combine(_root, "RPM-GPG-KEY-openEuler"), "stub");

        var info = EulerIsoDetector.TryDetect(_root);

        info.Should().NotBeNull();
        info!.Family.Should().Be("openEuler");
        info.Version.Should().BeNull();
        info.DisplayText.Should().Be("openEuler");
    }

    [Fact]
    public void TreeInfo_Takes_Priority_Over_Gpg_Marker()
    {
        File.WriteAllText(Path.Combine(_root, ".treeinfo"), OpenEulerTreeInfo);
        File.WriteAllText(Path.Combine(_root, "RPM-GPG-KEY-openEuler"), "stub");

        EulerIsoDetector.TryDetect(_root)!.Version.Should().Be("24.03-LTS-SP4");
    }

    [Fact]
    public void Windows_Layout_Is_Not_Detected()
    {
        var sources = Path.Combine(_root, "sources");
        Directory.CreateDirectory(sources);
        File.WriteAllText(Path.Combine(sources, "install.wim"), "stub");

        EulerIsoDetector.TryDetect(_root).Should().BeNull();
    }

    [Fact]
    public void Empty_Root_Is_Not_Detected()
        => EulerIsoDetector.TryDetect(_root).Should().BeNull();
}
