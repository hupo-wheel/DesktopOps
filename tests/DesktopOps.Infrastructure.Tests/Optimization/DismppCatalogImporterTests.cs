using DesktopOps.Infrastructure.Optimization;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Optimization;

public sealed class DismppCatalogImporterTests
{
    [Fact]
    public void CheckBox_Merges_System_And_Current_And_Deduplicates()
    {
        const string xml = """
            <SystemOptimization>
              <Group Name="#测试组">
                <Item Type="CheckBox" Name="#隐藏测试项">
                  <System>
                    <True>
                      <Activate>
                        <RegWrite Key="HKEY_CLASSES_ROOT\Test\Shell" Value="A" Type="REG_DWORD" Data="1"/>
                      </Activate>
                    </True>
                  </System>
                  <Current>
                    <True>
                      <Activate>
                        <RegWrite Key="HKEY_CLASSES_ROOT\Test\Shell" Value="A" Type="REG_DWORD" Data="1"/>
                        <RegWrite Key="HKEY_CURRENT_USER\Software\Test" Value="B" Type="REG_SZ" Data="hello"/>
                      </Activate>
                    </True>
                  </Current>
                </Item>
              </Group>
            </SystemOptimization>
            """;

        var result = DismppCatalogImporter.Import(xml, "test.xml");

        var item = result.Catalog.Groups.Single().Items.Single();
        item.Name.Should().Be("隐藏测试项");
        item.Operations.Should().HaveCount(2, "System/Current 完全相同的写入应去重");
        item.Operations.Select(operation => operation.Name)
            .Should().BeEquivalentTo(["A", "B"]);
        result.SkippedOperations.Should().BeEmpty();
    }

    [Fact]
    public void MaskOperator_Is_Parsed_And_Unknown_Operator_Throws()
    {
        var xml = CheckBoxXml(
            """<RegWrite Key="HKEY_CLASSES_ROOT\CLSID\{031E4825-7B94-4dc3-B131-E946B44C8DD5}\ShellFolder" Value="Attributes" Type="REG_DWORD" Operator="|" Data="100000"/>""");

        var operation = DismppCatalogImporter.Import(xml, "test.xml")
            .Catalog.Groups[0].Items[0].Operations.Single();
        operation.Operator.Should().Be("|");
        operation.Data.Should().Be("100000");

        var bad = CheckBoxXml(
            """<RegWrite Key="HKEY_CLASSES_ROOT\Test" Value="A" Type="REG_DWORD" Operator="~" Data="1"/>""");
        ImportFails(bad, "Operator");
    }

    [Fact]
    public void RegExist_Compare_Parses_Mask_And_Prefix_And_Rejects_Unknown()
    {
        var masked = CheckBoxXml(
            """<RegWrite Key="HKEY_CURRENT_USER\Software\Test" Value="A" Type="REG_DWORD" Data="1"/>""",
            """<RegExist Key="HKEY_CLASSES_ROOT\CLSID\{031E4825-7B94-4dc3-B131-E946B44C8DD5}\ShellFolder" Value="Attributes" Type="REG_DWORD" Compare="&amp;" Data="100000"/>""");
        var condition = DismppCatalogImporter.Import(masked, "test.xml")
            .Catalog.Groups[0].Items[0].Condition!;
        condition.Compare.Should().Be("&");
        condition.Data.Should().Be("100000");

        var prefix = CheckBoxXml(
            """<RegWrite Key="HKEY_CURRENT_USER\Software\Test" Value="A" Type="REG_DWORD" Data="1"/>""",
            """<RegExist Key="HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Internet Explorer" Value="svcVersion" Type="REG_SZ" Data="9." Compare="N=="/>""");
        DismppCatalogImporter.Import(prefix, "test.xml")
            .Catalog.Groups[0].Items[0].Condition!.Compare.Should().Be("N==");

        var bad = CheckBoxXml(
            """<RegWrite Key="HKEY_CURRENT_USER\Software\Test" Value="A" Type="REG_DWORD" Data="1"/>""",
            """<RegExist Key="HKEY_LOCAL_MACHINE\SOFTWARE\Test" Value="V" Type="REG_SZ" Data="x" Compare="="/>""");
        ImportFails(bad, "Compare");
    }

    [Fact]
    public void RegExist_TypeOnly_Becomes_TypeCheck_Condition()
    {
        var xml = CheckBoxXml(
            """<RegWrite Key="HKEY_CURRENT_USER\Software\Test" Value="A" Type="REG_DWORD" Data="1"/>""",
            """<RegExist Key="HKEY_CLASSES_ROOT\CLSID\{031E4825-7B94-4dc3-B131-E946B44C8DD5}\ShellFolder" Value="Attributes" Type="REG_DWORD"/>""");

        var condition = DismppCatalogImporter.Import(xml, "test.xml")
            .Catalog.Groups[0].Items[0].Condition!;
        condition.Kind.Should().Be("reg");
        condition.Type.Should().Be("REG_DWORD");
        condition.Data.Should().BeNull();
    }

    [Fact]
    public void Warning_Is_Captured_From_True_Section()
    {
        const string xml = """
            <SystemOptimization>
              <Group Name="组">
                <Item Type="CheckBox" Name="条目">
                  <System>
                    <True>
                      <Warning>#操作有风险</Warning>
                      <Activate>
                        <RegWrite Key="HKEY_CURRENT_USER\Software\Test" Value="A" Type="REG_DWORD" Data="1"/>
                      </Activate>
                    </True>
                  </System>
                </Item>
              </Group>
            </SystemOptimization>
            """;

        var item = DismppCatalogImporter.Import(xml, "test.xml").Catalog.Groups[0].Items[0];
        item.Warning.Should().Be("操作有风险");
    }

    [Fact]
    public void Combo_Merges_Dropdowns_ByName_Across_Sections()
    {
        const string xml = """
            <SystemOptimization>
              <Group Name="组">
                <Item Type="Combo" Name="组合">
                  <Current>
                    <Dropdown Name="选项一">
                      <Activate>
                        <RegWrite Key="HKEY_CURRENT_USER\Software\Test" Value="A" Type="REG_DWORD" Data="1"/>
                      </Activate>
                    </Dropdown>
                  </Current>
                  <System>
                    <Dropdown Name="选项一">
                      <Activate>
                        <RegWrite Key="HKEY_CURRENT_USER\Software\Test" Value="A" Type="REG_DWORD" Data="1"/>
                      </Activate>
                    </Dropdown>
                    <Dropdown Name="选项二">
                      <Activate>
                        <RegWrite Key="HKEY_CURRENT_USER\Software\Test" Value="A" Type="REG_DWORD" Data="2"/>
                      </Activate>
                    </Dropdown>
                  </System>
                </Item>
              </Group>
            </SystemOptimization>
            """;

        var item = DismppCatalogImporter.Import(xml, "test.xml").Catalog.Groups[0].Items[0];
        item.Kind.Should().Be("combo");
        item.Options.Should().HaveCount(2);
        item.Options[0].Name.Should().Be("选项一");
        item.Options[0].Operations.Should().ContainSingle("同名选项跨段合并并去重");
    }

    [Fact]
    public void Interactive_RegWrite_Is_Dropped_And_Item_Skipped_When_Nothing_Remains()
    {
        const string xml = """
            <SystemOptimization>
              <Group Name="组">
                <Item Type="CheckBox" Name="颜色">
                  <System>
                    <True>
                      <Activate>
                        <RegWrite Key="HKEY_CURRENT_USER\Software\Test" Value="AccentColorInactive" Type="REG_DWORD" Data="?ColorDialog()" Fun="True"/>
                      </Activate>
                    </True>
                  </System>
                </Item>
                <Item Type="CheckBox" Name="正常项">
                  <System>
                    <True>
                      <Activate>
                        <RegWrite Key="HKEY_CURRENT_USER\Software\Test" Value="B" Type="REG_DWORD" Data="2"/>
                      </Activate>
                    </True>
                  </System>
                </Item>
              </Group>
            </SystemOptimization>
            """;

        var result = DismppCatalogImporter.Import(xml, "test.xml");
        var items = result.Catalog.Groups[0].Items;
        items.Should().ContainSingle();
        items[0].Name.Should().Be("正常项");
        items[0].Id.Should().Be("g01-i02", "跳过的条目仍占用稳定编号");
        result.SkippedOperations.Should().Contain(entry => entry.Contains("交互式", StringComparison.Ordinal));
    }

    [Fact]
    public void FileCreateByZIP_OtherFile_Is_Skipped_With_Note()
    {
        var xml = CheckBoxXml(
            """<RegWrite Key="HKEY_CURRENT_USER\Software\Test" Value="A" Type="REG_DWORD" Data="1"/><FileCreateByZIP Path="%systemroot%\Other.ico"/>""");

        var item = DismppCatalogImporter.Import(xml, "test.xml").Catalog.Groups[0].Items[0];
        item.Note.Should().NotBeNull();
        item.Note!.Should().Contain("资源包");
    }

    [Fact]
    public void FileCreateByZIP_BlankIcon_Becomes_AssetWrite_Before_RegWrite()
    {
        var xml = CheckBoxXml(
            """<RegWrite Key="HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Shell Icons" Value="29" Type="REG_SZ" Data="%systemroot%\Blank.ico"/><FileCreateByZIP Path="%systemroot%\Blank.ico"/>""");

        var item = DismppCatalogImporter.Import(xml, "test.xml").Catalog.Groups[0].Items[0];
        item.Operations.Should().HaveCount(2);
        item.Operations[0].Kind.Should().Be("assetWrite");
        item.Operations[0].Asset.Should().Be("blank.ico");
        item.Operations[0].Path.Should().Be(@"%systemroot%\BlankOverlay.ico");
        item.Operations[1].Kind.Should().Be("regWrite");
        item.Note.Should().BeNull();
    }

    [Fact]
    public void Unknown_Activate_Element_Throws()
    {
        ImportFails(CheckBoxXml("""<Frobnicate/>"""), "未支持的操作元素");
    }

    [Fact]
    public void ImageFlags_Becomes_Never_And_NotMultiple_Children_Become_And()
    {
        var xml = CheckBoxXml(
            """<RegWrite Key="HKEY_CURRENT_USER\Software\Test" Value="A" Type="REG_DWORD" Data="1"/>""",
            """<Not><ImageFlags>40</ImageFlags><ImageFlags>10</ImageFlags></Not>""");

        var condition = DismppCatalogImporter.Import(xml, "test.xml")
            .Catalog.Groups[0].Items[0].Condition!;
        condition.Kind.Should().Be("not");
        condition.Children.Should().ContainSingle();
        condition.Children[0].Kind.Should().Be("and");
        condition.Children[0].Children.Should().HaveCount(2)
            .And.OnlyContain(child => child.Kind == "never");
    }

    [Fact]
    public void Cmd_ExplorerNotify_Whitelist_And_Unknown_Command_Throws()
    {
        var xml = CheckBoxXml(
            """<RegWrite Key="HKEY_CURRENT_USER\Software\Test" Value="A" Type="REG_DWORD" Data="1"/><ExplorerNotify Type="Cmd" Cmd="POWERCFG -HIBERNATE OFF"/>""");
        var operation = DismppCatalogImporter.Import(xml, "test.xml")
            .Catalog.Groups[0].Items[0].Operations.Single(candidate => candidate.Kind == "hibernate");
        operation.Enabled.Should().BeFalse();

        var bad = CheckBoxXml(
            """<RegWrite Key="HKEY_CURRENT_USER\Software\Test" Value="A" Type="REG_DWORD" Data="1"/><ExplorerNotify Type="Cmd" Cmd="format C:"/>""");
        ImportFails(bad, "ExplorerNotify 命令");
    }

    private static string CheckBoxXml(string activateContent, string applicableContent = "")
    {
        var applicable = applicableContent.Length == 0 ? string.Empty : $"<Applicable>{applicableContent}</Applicable>";
        return $"""
            <SystemOptimization>
              <Group Name="组">
                <Item Type="CheckBox" Name="条目">
                  {applicable}
                  <System>
                    <True>
                      <Activate>{activateContent}</Activate>
                    </True>
                  </System>
                </Item>
              </Group>
            </SystemOptimization>
            """;
    }

    private static void ImportFails(string xml, string messagePart)
        => FluentActions.Invoking(() => DismppCatalogImporter.Import(xml, "test.xml"))
            .Should().Throw<OptimizeCatalogException>()
            .WithMessage("*" + messagePart + "*");
}
