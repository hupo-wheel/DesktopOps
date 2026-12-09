using DesktopOps.Infrastructure.Deployment;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class EspProbeScriptsTests
{
    [Fact]
    public void Layout_Script_Is_Read_Only_Probe()
    {
        var script = EspProbeScripts.Layout;

        script.Should()
            .Contain("Get-Disk")
            .And.Contain("Get-Partition")
            .And.Contain("Get-Volume")
            .And.Contain("espCandidates")
            .And.Contain("firmwareType")
            .And.Contain("systemDrive")
            .And.Contain("c12a7328-f81f-11d2-ba4b-00a0c93ec93b");
    }

    [Theory]
    [InlineData("Format-Volume")]
    [InlineData("Clear-Disk")]
    [InlineData("Initialize-Disk")]
    [InlineData("New-Partition")]
    [InlineData("Remove-Partition")]
    [InlineData("Resize-Partition")]
    [InlineData("Set-Disk")]
    [InlineData("Set-Partition")]
    [InlineData("diskpart")]
    public void Layout_Script_Contains_No_Write_Commands(string forbidden)
    {
        EspProbeScripts.Layout.Should().NotContain(forbidden);
    }
}
