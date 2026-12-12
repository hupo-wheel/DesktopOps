using DesktopOps.Infrastructure.Images;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Images;

public sealed class TencentOsIsoDetectorTests : IDisposable
{
    // 取自 U:\ISO\TencentOS-Server-3.3-20260525.1-5.4.241-x86_64-everything.iso 的真实 .treeinfo（节选）。
    private const string TencentTreeInfo = """
        [checksums]
        images/install.img = sha256:5e2f438493237e82b7919c6861d0233c9415d850ad4d587dd8ef89ec89576c8d

        [general]
        ; WARNING.0 = This section provides compatibility with pre-productmd treeinfos.
        arch = x86_64
        family = TencentOS Server
        name = TencentOS Server 3.3
        packagedir = AppStream/Packages
        variant = AppStream
        variants = AppStream,BaseOS
        version = 3.3

        [header]
        type = productmd.treeinfo
        version = 1.2

        [release]
        name = TencentOS Server
        short = TencentOS-Server
        """;

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "desktopops-tencentos-" + Guid.NewGuid().ToString("N"));

    public TencentOsIsoDetectorTests()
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
    public void TreeInfo_TencentOs_Returns_Version_And_Arch()
    {
        File.WriteAllText(Path.Combine(_root, ".treeinfo"), TencentTreeInfo);

        var info = TencentOsIsoDetector.TryDetect(_root);

        info.Should().NotBeNull();
        info!.Family.Should().Be("TencentOS Server");
        info.Version.Should().Be("3.3");
        info.Architecture.Should().Be("x86_64");
        info.DisplayText.Should().Be("TencentOS Server 3.3（x86_64）");
        TencentOsIsoDetector.TryDescribe(_root).Should().Be(info.DisplayText);
    }

    [Fact]
    public void TreeInfo_Without_Version_Still_Detects()
    {
        File.WriteAllText(
            Path.Combine(_root, ".treeinfo"),
            "[general]\nfamily = TencentOS\narch = x86_64\n");

        var info = TencentOsIsoDetector.TryDetect(_root);

        info.Should().NotBeNull();
        info!.Version.Should().BeNull();
        info.DisplayText.Should().Be("TencentOS（x86_64）");
    }

    [Fact]
    public void NonGeneral_Section_Version_Is_Ignored()
    {
        File.WriteAllText(
            Path.Combine(_root, ".treeinfo"),
            "[general]\nfamily = TencentOS Server\n\n[header]\nversion = 1.2\n");

        TencentOsIsoDetector.TryDetect(_root)!.Version.Should().BeNull();
    }

    [Fact]
    public void OpenEuler_TreeInfo_Is_Not_Detected()
    {
        File.WriteAllText(
            Path.Combine(_root, ".treeinfo"),
            "[general]\nfamily = openEuler\nversion = 24.03-LTS-SP4\narch = x86_64\n");

        TencentOsIsoDetector.TryDetect(_root).Should().BeNull();
    }

    [Fact]
    public void Windows_Layout_Is_Not_Detected()
    {
        var sources = Path.Combine(_root, "sources");
        Directory.CreateDirectory(sources);
        File.WriteAllText(Path.Combine(sources, "install.wim"), "stub");

        TencentOsIsoDetector.TryDetect(_root).Should().BeNull();
    }

    [Fact]
    public void Empty_Root_Is_Not_Detected()
        => TencentOsIsoDetector.TryDetect(_root).Should().BeNull();
}
