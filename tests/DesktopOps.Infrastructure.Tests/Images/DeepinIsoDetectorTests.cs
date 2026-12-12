using DesktopOps.Infrastructure.Images;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Images;

public sealed class DeepinIsoDetectorTests : IDisposable
{
    // 以下元数据行取自 U:\ISO 真实介质（deepin-desktop-community-23.1 / 20.9 / 25.2.0）。
    private const string Deepin23Info = "Deepin Livecd \"Beige\" - Snapshot amd64 (20250414)";
    private const string Deepin20Info = "Deepin Livecd \"Apricot\" - Snapshot amd64 (20240620)";
    private const string UnionTechInfo = "UnionTech OS Server 20  Livecd \"Fou\" - Snapshot amd64 (20220223)";
    private const string UbuntuInfo = "Ubuntu 24.04.4 LTS \"Noble Numbat\" - Release amd64 (20250217)";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "desktopops-deepin-" + Guid.NewGuid().ToString("N"));

    public DeepinIsoDetectorTests()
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

    private void WriteDiskInfo(string directory, string line)
    {
        var path = Path.Combine(_root, directory);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "info"), line + "\n");
    }

    [Fact]
    public void DiskInfo_Deepin_Returns_CodeName_Arch_And_BuildDate()
    {
        WriteDiskInfo(".disk", Deepin23Info);

        var info = DeepinIsoDetector.TryDetect(_root);

        info.Should().NotBeNull();
        info!.Family.Should().Be("Deepin");
        info.CodeName.Should().Be("Beige");
        info.Architecture.Should().Be("amd64");
        info.BuildDate.Should().Be("2025-04-14");
        info.DisplayText.Should().Be("Deepin \"Beige\"（amd64，2025-04-14 快照）");
        DeepinIsoDetector.TryDescribe(_root).Should().Be(info.DisplayText);
    }

    [Fact]
    public void Underscore_DiskInfo_Is_Detected()
    {
        // deepin 20.9 的主卷目录记作 _disk（ISO9660 主记录不允许点开头）。
        WriteDiskInfo("_disk", Deepin20Info);

        var info = DeepinIsoDetector.TryDetect(_root);

        info.Should().NotBeNull();
        info!.CodeName.Should().Be("Apricot");
        info.BuildDate.Should().Be("2024-06-20");
    }

    [Fact]
    public void Info_Without_CodeName_Still_Detects_Deepin()
    {
        WriteDiskInfo(".disk", "deepin 25.2.0 amd64");

        var info = DeepinIsoDetector.TryDetect(_root);

        info.Should().NotBeNull();
        info!.CodeName.Should().BeNull();
        info.Architecture.Should().Be("amd64");
        info.DisplayText.Should().Be("Deepin（amd64）");
    }

    [Fact]
    public void Boot_Marker_Detected_Without_DiskInfo()
    {
        // deepin 20.9 根目录的 DEEPIN_B 启动器文件；无 .disk 元数据时依然可识别。
        File.WriteAllText(Path.Combine(_root, "DEEPIN_B.EXE"), "stub");

        var info = DeepinIsoDetector.TryDetect(_root);

        info.Should().NotBeNull();
        info!.Family.Should().Be("Deepin");
        info.CodeName.Should().BeNull();
        info.DisplayText.Should().Be("Deepin");
    }

    [Fact]
    public void UnionTech_DiskInfo_Is_Not_Detected()
    {
        WriteDiskInfo("_disk", UnionTechInfo);

        DeepinIsoDetector.TryDetect(_root).Should().BeNull();
    }

    [Fact]
    public void Ubuntu_DiskInfo_Is_Not_Detected()
    {
        WriteDiskInfo(".disk", UbuntuInfo);

        DeepinIsoDetector.TryDetect(_root).Should().BeNull();
    }

    [Fact]
    public void Windows_Layout_Is_Not_Detected()
    {
        var sources = Path.Combine(_root, "sources");
        Directory.CreateDirectory(sources);
        File.WriteAllText(Path.Combine(sources, "install.wim"), "stub");

        DeepinIsoDetector.TryDetect(_root).Should().BeNull();
    }

    [Fact]
    public void Empty_Root_Is_Not_Detected()
        => DeepinIsoDetector.TryDetect(_root).Should().BeNull();
}
