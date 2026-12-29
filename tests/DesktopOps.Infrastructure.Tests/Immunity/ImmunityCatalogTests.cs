using DesktopOps.Infrastructure.Immunity;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Immunity;

public sealed class ImmunityCatalogTests
{
    private const string Fixture = """
        schemaVersion: 1
        kind: 'immunity.catalog'
        metadata: { id: 'imm-test', displayName: '免疫测试', description: '单元测试', attribution: '单元测试归属说明' }
        entries:
          - id: 'imm-01'
            name: '测试软件A'
            paths: ['%APPDATA%\FooBar', '%LOCALAPPDATA%\Baz']
          - id: 'imm-02'
            name: '测试软件B'
            paths: ['C:\ProgramData\Quux']
        """;

    [Fact]
    public void Minimal_Manifest_Loads()
    {
        var catalog = ImmunityCatalogLoader.Parse(Fixture, "immunity.yaml");

        catalog.Entries.Should().HaveCount(2);
        catalog.PathCount.Should().Be(3);
        catalog.Entries[0].Paths.Should().Equal(@"%APPDATA%\FooBar", @"%LOCALAPPDATA%\Baz");
        catalog.Entries[1].Paths.Should().ContainSingle().Which.Should().Be(@"C:\ProgramData\Quux");
    }

    [Fact]
    public void Load_Reads_File_And_Rejects_Missing()
    {
        var dir = Directory.CreateTempSubdirectory("imm-test-");
        try
        {
            var path = Path.Combine(dir.FullName, "immunity.yaml");
            File.WriteAllText(path, Fixture);
            ImmunityCatalogLoader.Load(path).Entries.Should().HaveCount(2);

            FluentActions.Invoking(() => ImmunityCatalogLoader.Load(Path.Combine(dir.FullName, "nope.yaml")))
                .Should().Throw<ImmunityCatalogException>()
                .WithMessage("*不存在*");
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void Invalid_Manifests_Are_Rejected()
    {
        ParseFails(Fixture.Replace("kind: 'immunity.catalog'", "kind: 'other'", StringComparison.Ordinal), "kind");
        ParseFails(Fixture.Replace("schemaVersion: 1", "schemaVersion: 2", StringComparison.Ordinal), "schemaVersion");
        ParseFails(Fixture.Replace("id: 'imm-01'", "id: 'IMM-01'", StringComparison.Ordinal), "条目 id 非法");
        ParseFails(Fixture.Replace("id: 'imm-02'", "id: 'imm-01'", StringComparison.Ordinal), "条目 id 重复");
        ParseFails(Fixture.Replace("name: '测试软件A'", "name: ''", StringComparison.Ordinal), "name 不能为空");
        ParseFails(Fixture.Replace(@"paths: ['C:\ProgramData\Quux']", "paths: []", StringComparison.Ordinal), "paths 不能为空");
        ParseFails(Fixture.Replace(@"'%APPDATA%\FooBar'", "'FooBar'", StringComparison.Ordinal), "必须以 %变量% 或盘符开头");
        ParseFails(Fixture.Replace(@"'%APPDATA%\FooBar'", @"'%APPDATA%\..\..\Evil'", StringComparison.Ordinal), "不允许包含 ..");
        ParseFails(Fixture.Replace(@"'%APPDATA%\FooBar'", "'%APPDATA%\\Foo*'", StringComparison.Ordinal), "含非法字符");
        ParseFails(Fixture.Replace(@"'C:\ProgramData\Quux'", @"'%LOCALAPPDATA%\Baz'", StringComparison.Ordinal), "path 重复");
        ParseFails(
            Fixture.Replace(
                @"paths: ['%APPDATA%\FooBar', '%LOCALAPPDATA%\Baz']",
                "paths: [\"%APPDATA%\\aFooBar\"]",
                StringComparison.Ordinal),
            "含控制字符");
    }

    private static void ParseFails(string text, string messagePart)
        => FluentActions.Invoking(() => ImmunityCatalogLoader.Parse(text, "immunity.yaml"))
            .Should().Throw<ImmunityCatalogException>()
            .WithMessage("*" + messagePart + "*");
}
