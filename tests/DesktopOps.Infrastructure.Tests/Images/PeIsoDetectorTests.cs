using DesktopOps.Infrastructure.Images;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Images;

public sealed class PeIsoDetectorTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "desktopops-pe-" + Guid.NewGuid().ToString("N"));

    public PeIsoDetectorTests()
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

    private void Touch(string relativePath)
    {
        var fullPath = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, "stub");
    }

    private void MkDir(string relativePath)
        => Directory.CreateDirectory(Path.Combine(_root, relativePath));

    [Fact]
    public void EasyU_Layout_Is_Described()
    {
        // 按优启通 v3.7 真实 ISO 布局构造（pe-inspect.txt）。
        Touch("EASYU.FLG");
        Touch("AUTORUN.INF");
        Touch("GRLDR");
        Touch(@"BOOT\10PEx64.wim");
        MkDir("PETOOLS");
        MkDir("WXPE");

        PeIsoDetector.TryDescribe(_root).Should().Contain("EasyU");
    }

    [Fact]
    public void EasyU_Flg_Alone_Is_Enough()
    {
        Touch("EASYU.FLG");

        PeIsoDetector.TryDescribe(_root).Should().Contain("EasyU");
    }

    [Fact]
    public void FirPE_Layout_Is_Described()
    {
        // 按 FirPE v2.1.1 真实 ISO 布局构造（pe-inspect.txt）。
        Touch("VENTOY.DAT");
        Touch("GRLDR");
        Touch(@"BOOT\11PEX64.WIM");
        Touch(@"BOOT\03PE.WIM");
        Touch(@"BOOT\BCD");

        PeIsoDetector.TryDescribe(_root).Should().Contain("FirPE");
    }

    [Fact]
    public void Generic_Pe_With_Boot_Wim_Is_Described()
    {
        Touch(@"BOOT\custom.wim");

        PeIsoDetector.TryDescribe(_root).Should().Contain("WinPE");
    }

    [Fact]
    public void Sources_BootWim_Without_Install_Is_Described()
    {
        Touch(@"sources\boot.wim");

        PeIsoDetector.TryDescribe(_root).Should().Contain("WinPE");
    }

    [Fact]
    public void Empty_Root_Is_Not_Pe()
        => PeIsoDetector.TryDescribe(_root).Should().BeNull();

    [Fact]
    public void Windows_Install_Layout_Is_Not_Pe()
    {
        // 完整 Windows 安装盘：sources 下同时有 install.wim 与 boot.wim，不得误报。
        Touch(@"sources\install.wim");
        Touch(@"sources\boot.wim");
        Touch(@"boot\bcd");
        Touch(@"efi\boot\bootx64.efi");

        PeIsoDetector.TryDescribe(_root).Should().BeNull();
    }
}
