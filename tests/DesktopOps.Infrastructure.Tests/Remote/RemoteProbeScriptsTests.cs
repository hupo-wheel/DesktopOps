using DesktopOps.Infrastructure.Remote;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Remote;

public sealed class RemoteProbeScriptsTests
{
    [Fact]
    public void Preflight_Contains_Required_Probes()
    {
        RemoteProbeScripts.Preflight.Should().Contain("isAdministrator");
        RemoteProbeScripts.Preflight.Should().Contain("freeSpaceGB");
        RemoteProbeScripts.Preflight.Should().Contain("dotnetRuntimes");
        RemoteProbeScripts.Preflight.Should().Contain("$freeSpaceGB = 0");
    }

    [Fact]
    public void Fingerprint_Contains_Samples_And_Counts()
    {
        RemoteProbeScripts.Fingerprint.Should().Contain("driverCount");
        RemoteProbeScripts.Fingerprint.Should().Contain("driverSample");
        RemoteProbeScripts.Fingerprint.Should().Contain("softwareTop");
        RemoteProbeScripts.Fingerprint.Should().Contain("serviceSample");
        RemoteProbeScripts.Fingerprint.Should().Contain("volumes");
    }

    [Theory]
    [InlineData("")]
    [InlineData("bad-id")]
    [InlineData("toolongtoolongtoolongtoolongtoolong1")]
    public void BuildFileSelfTest_Rejects_Invalid_RunId(string runId)
    {
        var act = () => RemoteProbeScripts.BuildFileSelfTest(runId);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void BuildAppendMarker_Escapes_Single_Quotes()
    {
        var script = RemoteProbeScripts.BuildAppendMarker("run1", "O'Brien");
        script.Should().Contain("O''Brien");
    }

    [Theory]
    [InlineData("a\nb")]
    [InlineData("a\rb")]
    public void BuildAppendMarker_Rejects_Multiline_Text(string text)
    {
        var act = () => RemoteProbeScripts.BuildAppendMarker("run1", text);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void BuildAppendMarker_Rejects_Too_Long_Text()
    {
        var act = () => RemoteProbeScripts.BuildAppendMarker("run1", new string('a', 201));
        act.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(301)]
    public void BuildSleep_Rejects_Out_Of_Range(int seconds)
    {
        var act = () => RemoteProbeScripts.BuildSleep(seconds);
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void BuildHiveSelfTest_Uses_Reg_Load_And_Unload()
    {
        var script = RemoteProbeScripts.BuildHiveSelfTest("run1");
        script.Should().Contain("reg.exe save");
        script.Should().Contain("reg.exe load");
        script.Should().Contain("reg.exe unload");
        script.Should().Contain("DesktopOpsHiveTest_");
        script.Should().Contain("probe.hive");
    }

    [Fact]
    public void BuildCleanup_Covers_All_Test_Artifacts()
    {
        var script = RemoteProbeScripts.BuildCleanup("run1");
        script.Should().Contain("DesktopOpsSelfTest");
        script.Should().Contain(@"HKCU\Software\DesktopOpsSelfTest");
        script.Should().Contain(@"HKLM\Software\DesktopOpsSelfTest");
        script.Should().Contain("reg.exe delete");
        script.Should().Contain("reg.exe unload");
    }

    [Fact]
    public void BuildReadPlanMarkers_Uses_Markers_File()
    {
        var script = RemoteProbeScripts.BuildReadPlanMarkers("run1");
        script.Should().Contain("markers.txt");
        script.Should().Contain("ReadAllLines");
    }
}
