using DesktopOps.Core.Registry;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Registry;

public sealed class RegistryCommandsTests
{
    private static RegistryValueSpec CreateSpec(
        string id = "item",
        string hive = RegistryHives.Software,
        string keyPath = @"Microsoft\Windows\CurrentVersion\OOBE",
        string valueName = "BypassNRO",
        string valueType = RegistryValueTypes.Dword,
        string valueData = "1")
        => new(id, true, "description", "Low", hive, keyPath, valueName, valueType, valueData);

    [Fact]
    public void LoadedRoot_Prefixes_Hive_In_Uppercase()
    {
        RegistryCommands.LoadedRoot("software").Should().Be(@"HKLM\DesktopOpsOffline_SOFTWARE");
    }

    [Fact]
    public void HiveFilePath_Joins_Config_Directory()
    {
        RegistryCommands.HiveFilePath(@"C:\Offline", "system")
            .Should().Be(Path.Combine(@"C:\Offline", "System32", "config", "SYSTEM"));
    }

    [Fact]
    public void BuildAddArguments_Produces_Reg_Add_Command()
    {
        var spec = CreateSpec();

        var arguments = RegistryCommands.BuildAddArguments(RegistryCommands.LoadedRoot(spec.Hive), spec);

        arguments.Should().Equal(
            "add",
            @"HKLM\DesktopOpsOffline_SOFTWARE\Microsoft\Windows\CurrentVersion\OOBE",
            "/v",
            "BypassNRO",
            "/t",
            "REG_DWORD",
            "/d",
            "1",
            "/f");
    }

    [Fact]
    public void BuildScript_Groups_Loads_And_Unloads_Per_Hive()
    {
        var software = CreateSpec();
        var system = CreateSpec(
            id: "other",
            hive: RegistryHives.System,
            keyPath: @"Setup\Status",
            valueName: "Flag",
            valueType: RegistryValueTypes.RegSz,
            valueData: "yes");

        var lines = RegistryCommands.BuildScript(@"C:\Offline", [software, system])
            .Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        lines[0].Should().StartWith("reg.exe load");
        lines.Should().Contain(line => line.Contains(@"DesktopOpsOffline_SOFTWARE", StringComparison.Ordinal));
        lines.Should().Contain(line => line.Contains(@"DesktopOpsOffline_SYSTEM", StringComparison.Ordinal));
        lines.Should().Contain(line => line.Contains("/v BypassNRO", StringComparison.Ordinal));
        lines[^1].Should().Be(@"reg.exe unload HKLM\DesktopOpsOffline_SYSTEM");
    }

    [Fact]
    public void BuildScript_Quotes_Paths_With_Spaces()
    {
        var script = RegistryCommands.BuildScript(@"C:\Offline Windows", [CreateSpec()]);

        var expectedHivePath = Path.Combine(@"C:\Offline Windows", "System32", "config", "SOFTWARE");
        script.Should().Contain(
            "reg.exe load HKLM\\DesktopOpsOffline_SOFTWARE \"" + expectedHivePath + "\"");
    }
}
