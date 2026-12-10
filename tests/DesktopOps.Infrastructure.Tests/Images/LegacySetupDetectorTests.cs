using DesktopOps.Infrastructure.Images;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Images;

public sealed class LegacySetupDetectorTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "desktopops-legacy-" + Guid.NewGuid().ToString("N"));

    public LegacySetupDetectorTests()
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
    public void I386_Txtsetup_Marks_Legacy_Media()
    {
        var i386 = Path.Combine(_root, "I386");
        Directory.CreateDirectory(i386);
        File.WriteAllText(Path.Combine(i386, "TXTSETUP.SIF"), "stub");

        LegacySetupDetector.TryDescribe(_root).Should().Contain("XP");
    }

    [Fact]
    public void Xp_X64_Amd64_Txtsetup_Marks_Legacy_Media()
    {
        // XP Professional x64 的安装源在 AMD64；根目录 I386 只是附带组件、没有 TXTSETUP.SIF。
        var amd64 = Path.Combine(_root, "AMD64");
        Directory.CreateDirectory(amd64);
        File.WriteAllText(Path.Combine(amd64, "TXTSETUP.SIF"), "stub");
        var i386 = Path.Combine(_root, "I386");
        Directory.CreateDirectory(i386);
        File.WriteAllText(Path.Combine(i386, "NETMEET.HT_"), "stub");

        var description = LegacySetupDetector.TryDescribe(_root);

        description.Should().Contain("XP").And.Contain("AMD64");
    }

    [Fact]
    public void Ia64_Txtsetup_Marks_Legacy_Media()
    {
        var ia64 = Path.Combine(_root, "IA64");
        Directory.CreateDirectory(ia64);
        File.WriteAllText(Path.Combine(ia64, "TXTSETUP.SIF"), "stub");

        LegacySetupDetector.TryDescribe(_root).Should().Contain("IA64");
    }

    [Fact]
    public void Win51_Marker_Without_Txtsetup_Marks_Legacy_Media()
    {
        File.WriteAllText(Path.Combine(_root, "WIN51"), "stub");
        File.WriteAllText(Path.Combine(_root, "WIN51AP"), "stub");
        File.WriteAllText(Path.Combine(_root, "WIN51AP.SP2"), "stub");

        LegacySetupDetector.TryDescribe(_root).Should().Contain("WIN51");
    }

    [Fact]
    public void Empty_Root_Is_Not_Legacy()
        => LegacySetupDetector.TryDescribe(_root).Should().BeNull();

    [Fact]
    public void Sources_Layout_Is_Not_Legacy()
    {
        var sources = Path.Combine(_root, "sources");
        Directory.CreateDirectory(sources);
        File.WriteAllText(Path.Combine(sources, "install.wim"), "stub");

        LegacySetupDetector.TryDescribe(_root).Should().BeNull();
    }
}
