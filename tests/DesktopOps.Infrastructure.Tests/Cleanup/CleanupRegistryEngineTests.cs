using DesktopOps.Infrastructure.Cleanup;
using FluentAssertions;
using Microsoft.Win32;

namespace DesktopOps.Infrastructure.Tests.Cleanup;

public sealed class CleanupRegistryEngineTests : IDisposable
{
    private readonly string _rootKey = "Software\\DesktopOps.CleanupTests\\" + Guid.NewGuid().ToString("N");

    public void Dispose()
    {
        try
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(_rootKey, throwOnMissingSubKey: false);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException)
        {
        }
    }

    [Fact]
    public void Probe_And_Delete_Only_Removes_Orphan_ShellNew_Subkeys()
    {
        using (var root = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(_rootKey))
        {
            using (var orphan = root.CreateSubKey(".orphan"))
            {
                orphan.CreateSubKey("ShellNew").SetValue("NullFile", string.Empty);
            }

            using (var linked = root.CreateSubKey(".linked"))
            {
                linked.SetValue(null, "txtfile");
                linked.CreateSubKey("ShellNew").SetValue("NullFile", string.Empty);
            }

            using (var openWith = root.CreateSubKey(".openwith"))
            {
                openWith.CreateSubKey("ShellNew").SetValue("NullFile", string.Empty);
                openWith.CreateSubKey("OpenWithProgids").SetValue("Some.ProgId", Array.Empty<byte>(), RegistryValueKind.Binary);
            }

            using (var normal = root.CreateSubKey(".normal"))
            {
                normal.CreateSubKey("SomeSubKey").SetValue("x", "y");
            }
        }

        var probe = CleanupRegistryEngine.ProbeShellNewOrphans(RegistryHive.CurrentUser, _rootKey);
        probe.Succeeded.Should().BeTrue();
        probe.OrphanCount.Should().Be(1);

        var deletion = CleanupRegistryEngine.DeleteShellNewOrphans(RegistryHive.CurrentUser, _rootKey);
        deletion.Succeeded.Should().BeTrue();
        deletion.DeletedCount.Should().Be(1);

        using var after = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(_rootKey)!;
        using var orphanAfter = after.OpenSubKey(".orphan")!;
        orphanAfter.Should().NotBeNull("扩展名键本身必须保留");
        orphanAfter.OpenSubKey("ShellNew").Should().BeNull("仅删除 ShellNew 子键");
        after.OpenSubKey(".linked\\ShellNew").Should().NotBeNull();
        after.OpenSubKey(".openwith\\ShellNew").Should().NotBeNull();

        CleanupRegistryEngine.DeleteShellNewOrphans(RegistryHive.CurrentUser, _rootKey).DeletedCount.Should().Be(0);
        CleanupRegistryEngine.ProbeShellNewOrphans(RegistryHive.CurrentUser, _rootKey).OrphanCount.Should().Be(0);
    }

    [Fact]
    public void ThisPcNamespace_Classification_Keeps_Builtin_And_Flags_ThirdParty()
    {
        CleanupRegistryEngine.IsThirdPartyThisPcNamespaceEntry("{B4BFCC3A-DB2C-424C-B029-7FE99A87C641}").Should().BeFalse();
        CleanupRegistryEngine.IsThirdPartyThisPcNamespaceEntry("{374DE290-123F-4565-9164-39C4925E467B}").Should().BeFalse();
        CleanupRegistryEngine.IsThirdPartyThisPcNamespaceEntry("DelegateFolders").Should().BeFalse();
        CleanupRegistryEngine.IsThirdPartyThisPcNamespaceEntry("{11111111-2222-3333-4444-555555555555}").Should().BeTrue();
    }

    [Fact]
    public void Missing_RootKey_Is_Treated_As_Empty_Success()
    {
        var missing = _rootKey + "\\missing";
        CleanupRegistryEngine.ProbeShellNewOrphans(RegistryHive.CurrentUser, missing)
            .Should().Be(new CleanupRegistryProbeResult(true, 0, null));
        CleanupRegistryEngine.DeleteShellNewOrphans(RegistryHive.CurrentUser, missing)
            .Should().Be(new CleanupRegistryDeleteResult(true, 0, null));
    }
}
