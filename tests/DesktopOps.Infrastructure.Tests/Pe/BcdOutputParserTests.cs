using DesktopOps.Infrastructure.Pe.Bcd;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Pe;

public sealed class BcdOutputParserTests
{
    private const string GuidLoader = "{aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee}";
    private const string GuidCurrent = "{d0a1b2c3-1111-2222-3333-444455556666}";
    private const string GuidBootMgr = "{9dea862c-5cdd-4e70-acc1-f32b344d4795}";

    private const string ChineseEnumAll = """
        Windows 启动管理器
        --------------------
        标识符                  {9dea862c-5cdd-4e70-acc1-f32b344d4795}
        device                  partition=\Device\HarddiskVolume2
        description             Windows Boot Manager
        locale                  zh-CN
        default                 {d0a1b2c3-1111-2222-3333-444455556666}
        displayorder            {d0a1b2c3-1111-2222-3333-444455556666}
        timeout                 30

        Windows 启动加载器
        --------------------
        标识符                  {d0a1b2c3-1111-2222-3333-444455556666}
        device                  partition=C:
        path                    \windows\system32\winload.efi
        description             Windows 10
        locale                  zh-CN
        osdevice                partition=C:
        systemroot              \windows

        Windows 启动加载器
        --------------------
        标识符                  {aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee}
        device                  ramdisk=[C:]\DesktopOpsPE\DesktopOps-PE-11PEX64.WIM,{ramdiskoptions}
        path                    \windows\system32\boot\winload.efi
        description             DesktopOps PE
        osdevice                ramdisk=[C:]\DesktopOpsPE\DesktopOps-PE-11PEX64.WIM,{ramdiskoptions}
        systemroot              \windows
        winpe                   Yes
        detecthal               Yes
        """;

    [Fact]
    public void TryExtractFirstGuid_Reads_Copy_Output()
    {
        var text = "已将条目复制到 {f00df00d-1234-5678-9abc-def012345678}。";

        BcdOutputParser.TryExtractFirstGuid(text).Should().Be("{f00df00d-1234-5678-9abc-def012345678}");
        BcdOutputParser.TryExtractFirstGuid("没有匹配的对象或存储为空。").Should().BeNull();
        BcdOutputParser.TryExtractFirstGuid(null).Should().BeNull();
    }

    [Fact]
    public void IndicatesObjectPresent_Uses_Brace_Token()
    {
        BcdOutputParser.IndicatesObjectPresent(ChineseEnumAll).Should().BeTrue();
        BcdOutputParser.IndicatesObjectPresent("没有匹配的对象或存储为空。").Should().BeFalse();
        BcdOutputParser.IndicatesObjectPresent(string.Empty).Should().BeFalse();
        BcdOutputParser.IndicatesObjectPresent(null).Should().BeFalse();
    }

    [Fact]
    public void ParseElements_Extracts_Loader_Values()
    {
        var elements = BcdOutputParser.ParseElements(ChineseEnumAll);

        elements["path"].Should().Be(@"\windows\system32\boot\winload.efi");
        elements["winpe"].Should().Be("Yes");
        elements["detecthal"].Should().Be("Yes");
        elements["systemroot"].Should().Be(@"\windows");
        elements.Should().NotContainKey("标识符");
        elements.Should().NotContainKey("Windows");
    }

    [Fact]
    public void GetElementValue_Reads_Ramdisk_Device()
    {
        const string loaderEnum = """
            Windows 启动加载器
            --------------------
            标识符                  {aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee}
            device                  ramdisk=[C:]\DesktopOpsPE\DesktopOps-PE-11PEX64.WIM,{ramdiskoptions}
            osdevice                ramdisk=[C:]\DesktopOpsPE\DesktopOps-PE-11PEX64.WIM,{ramdiskoptions}
            path                    \windows\system32\boot\winload.efi
            winpe                   Yes
            """;

        BcdOutputParser.GetElementValue(loaderEnum, "device")
            .Should().Be(@"ramdisk=[C:]\DesktopOpsPE\DesktopOps-PE-11PEX64.WIM,{ramdiskoptions}");
        BcdOutputParser.GetElementValue(loaderEnum, "missing").Should().BeNull();
    }

    [Fact]
    public void TryExtractGuidByDescription_Finds_Loader_And_BootManager()
    {
        BcdOutputParser.TryExtractGuidByDescription(ChineseEnumAll, "DesktopOps PE").Should().Be(GuidLoader);
        BcdOutputParser.TryExtractGuidByDescription(ChineseEnumAll, "Windows Boot Manager").Should().Be(GuidBootMgr);
        BcdOutputParser.TryExtractGuidByDescription(ChineseEnumAll, "Windows 10").Should().Be(GuidCurrent);
        BcdOutputParser.TryExtractGuidByDescription(ChineseEnumAll, "不存在").Should().BeNull();
        BcdOutputParser.TryExtractGuidByDescription(null, "DesktopOps PE").Should().BeNull();
    }

    [Fact]
    public void TryExtractGuidByDescription_Matches_English_Identifier_Line()
    {
        const string english = """
            Windows Boot Loader
            -------------------
            identifier              {aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee}
            device                  ramdisk=[C:]\DesktopOpsPE\BOOT.WIM,{ramdiskoptions}
            description             DesktopOps PE
            """;

        BcdOutputParser.TryExtractGuidByDescription(english, "DesktopOps PE").Should().Be(GuidLoader);
    }

    [Fact]
    public void IsEfiLoaderPath_Distinguishes_Efi_And_Bios()
    {
        BcdOutputParser.IsEfiLoaderPath(@"\windows\system32\boot\winload.efi").Should().BeTrue();
        BcdOutputParser.IsEfiLoaderPath(@"\windows\system32\winload.efi").Should().BeTrue();
        BcdOutputParser.IsEfiLoaderPath(@"\windows\system32\winload.exe").Should().BeFalse();
        BcdOutputParser.IsEfiLoaderPath(null).Should().BeFalse();
    }
}
