using DesktopOps.Core.Registry;
using FluentAssertions;

namespace DesktopOps.Core.Tests.Registry;

public sealed class RegistrySpecTests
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
    public void IsValid_Accepts_Dword_Entry()
    {
        CreateSpec().IsValid(out var error).Should().BeTrue();
        error.Should().BeNull();
    }

    [Fact]
    public void IsValid_Accepts_Lowercase_Hive()
    {
        CreateSpec(hive: "software").IsValid(out _).Should().BeTrue();
    }

    [Fact]
    public void IsValid_Rejects_Unsupported_Hive()
    {
        CreateSpec(hive: "HKLM").IsValid(out var error).Should().BeFalse();
        error.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public void IsValid_Rejects_Key_With_Leading_Backslash()
    {
        CreateSpec(keyPath: @"\Microsoft\Windows").IsValid(out _).Should().BeFalse();
    }

    [Fact]
    public void IsValid_Rejects_Key_With_Parent_Segment()
    {
        CreateSpec(keyPath: @"Microsoft\..\Windows").IsValid(out _).Should().BeFalse();
    }

    [Fact]
    public void IsValid_Rejects_Empty_Value_Name()
    {
        CreateSpec(valueName: " ").IsValid(out _).Should().BeFalse();
    }

    [Fact]
    public void IsValid_Rejects_Unsupported_Value_Type()
    {
        CreateSpec(valueType: "REG_BINARY").IsValid(out _).Should().BeFalse();
    }

    [Fact]
    public void IsValid_Rejects_Non_Numeric_Dword()
    {
        CreateSpec(valueData: "1x").IsValid(out _).Should().BeFalse();
    }

    [Fact]
    public void IsValid_Accepts_Maximum_Qword()
    {
        var spec = CreateSpec(valueType: RegistryValueTypes.Qword, valueData: "18446744073709551615");

        spec.IsValid(out _).Should().BeTrue();
    }

    [Fact]
    public void IsValid_Rejects_Negative_Qword()
    {
        CreateSpec(valueType: RegistryValueTypes.Qword, valueData: "-1").IsValid(out _).Should().BeFalse();
    }

    [Fact]
    public void IsValid_Accepts_Free_Text_For_RegSz()
    {
        var spec = CreateSpec(valueType: RegistryValueTypes.RegSz, valueData: "any text");

        spec.IsValid(out _).Should().BeTrue();
    }

    [Fact]
    public void IsValid_Rejects_Empty_Id()
    {
        CreateSpec(id: string.Empty).IsValid(out _).Should().BeFalse();
    }
}
