using DesktopOps.Infrastructure.Tools;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Tools;

public sealed class ToolCatalogLoaderTests
{
    private const string MinimalYaml = """
        schemaVersion: 1
        kind: 'tool.catalog'
        metadata:
          id: 'test-tools'
          displayName: '测试小工具'
          description: '测试清单'
        tools:
          - id: 'sample-tool'
            name: '示例工具'
            description: '示例说明'
            kind: 'command'
            group: '示例分组'
            riskLevel: 'low'
            requiresConfirmation: false
            recovery: '示例恢复说明'
        """;

    [Fact]
    public void Parse_Valid_Catalog_With_Tool()
    {
        var catalog = ToolCatalogLoader.Parse(MinimalYaml, "test.yaml");

        catalog.SchemaVersion.Should().Be(1);
        catalog.Metadata!.Id.Should().Be("test-tools");
        var tool = catalog.Tools.Should().ContainSingle().Subject;
        tool.Id.Should().Be("sample-tool");
        tool.Kind.Should().Be("command");
        tool.Group.Should().Be("示例分组");
        tool.RiskLevel.Should().Be("low");
        tool.SupportsDryRun.Should().BeTrue();
        tool.RequiresConfirmation.Should().BeFalse();
    }

    [Fact]
    public void Parse_Allows_Empty_Tools_For_Reserved_Module()
    {
        var yaml = """
            schemaVersion: 1
            kind: 'tool.catalog'
            metadata:
              id: 'post-deploy-tools'
              displayName: '小工具'
              description: '接口预留'
            tools: []
            """;

        var catalog = ToolCatalogLoader.Parse(yaml, "empty.yaml");

        catalog.Tools.Should().BeEmpty();
        catalog.Metadata!.DisplayName.Should().Be("小工具");
    }

    [Theory]
    [InlineData("kind: 'tool.catalog'", "kind: 'other.catalog'", "kind 必须为 tool.catalog")]
    [InlineData("schemaVersion: 1", "schemaVersion: 2", "schemaVersion 必须为 1")]
    public void Parse_Rejects_Wrong_Header(string original, string replacement, string expected)
    {
        var yaml = MinimalYaml.Replace(original, replacement, StringComparison.Ordinal);

        var act = () => ToolCatalogLoader.Parse(yaml, "test.yaml");
        act.Should().Throw<ToolCatalogException>().WithMessage("*" + expected + "*");
    }

    [Fact]
    public void Parse_Rejects_High_Risk_Without_Confirmation()
    {
        var yaml = MinimalYaml.Replace("riskLevel: 'low'", "riskLevel: 'high'", StringComparison.Ordinal);

        var act = () => ToolCatalogLoader.Parse(yaml, "test.yaml");
        act.Should().Throw<ToolCatalogException>().WithMessage("*requiresConfirmation*");
    }

    [Fact]
    public void Parse_Rejects_Tool_Without_DryRun_Support()
    {
        var yaml = MinimalYaml.Replace(
            "requiresConfirmation: false",
            "requiresConfirmation: false\n    supportsDryRun: false",
            StringComparison.Ordinal);

        var act = () => ToolCatalogLoader.Parse(yaml, "test.yaml");
        act.Should().Throw<ToolCatalogException>().WithMessage("*dry-run*");
    }

    [Theory]
    [InlineData("recovery: '示例恢复说明'", "recovery: ''")]
    [InlineData("kind: 'command'", "kind: 'Bad Kind'")]
    [InlineData("riskLevel: 'low'", "riskLevel: 'extreme'")]
    [InlineData("name: '示例工具'", "name: ''")]
    public void Parse_Rejects_Invalid_Tool_Entry(string original, string replacement)
    {
        var yaml = MinimalYaml.Replace(original, replacement, StringComparison.Ordinal);

        var act = () => ToolCatalogLoader.Parse(yaml, "test.yaml");
        act.Should().Throw<ToolCatalogException>();
    }

    [Fact]
    public void LoadDirectory_Rejects_Duplicate_Tool_Id_Across_Files()
    {
        var directory = Path.Combine(Path.GetTempPath(), "desktopops-tools-loader-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            const string header = """
                schemaVersion: 1
                kind: 'tool.catalog'
                metadata:
                  id: '{0}'
                  displayName: '测试'
                  description: '测试'
                tools:
                  - id: 'dup-tool'
                    name: '重复'
                    description: '重复'
                    kind: 'command'
                    riskLevel: 'low'
                    recovery: '恢复'
                """;
            File.WriteAllText(Path.Combine(directory, "a.yaml"), header.Replace("{0}", "catalog-a", StringComparison.Ordinal));
            File.WriteAllText(Path.Combine(directory, "b.yaml"), header.Replace("{0}", "catalog-b", StringComparison.Ordinal));

            var act = () => ToolCatalogLoader.LoadDirectory(directory);
            act.Should().Throw<ToolCatalogException>().WithMessage("*重复*");
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public void Real_Tools_Catalog_Loads_And_Keeps_Python_As_Reserved_Interface()
    {
        var catalogs = ToolCatalogLoader.LoadDirectory(FindCatalogDirectory());

        catalogs.Select(catalog => catalog.Metadata!.Id).Should().Contain("post-deploy-tools");
        var tools = catalogs.SelectMany(catalog => catalog.Tools).ToList();
        tools.Should().NotContain(tool => tool.Id == "python-env-check");
        tools.Should().NotContain(tool => tool.Kind == "python");
        tools.Should().OnlyContain(tool => tool.SupportsDryRun);
    }

    [Fact]
    public void Parse_Accepts_Python_Tool_With_Safe_Script_And_Args()
    {
        var yaml = """
            schemaVersion: 1
            kind: 'tool.catalog'
            metadata:
              id: 'python-tools'
              displayName: 'Python 工具'
              description: '测试'
            tools:
              - id: 'hello'
                name: 'Hello'
                description: '示例'
                kind: 'python'
                script: 'sub/hello.py'
                args: ['--name', 'world']
                timeoutMinutes: 30
                riskLevel: 'low'
                recovery: '只读'
            """;

        var catalog = ToolCatalogLoader.Parse(yaml, "python.yaml");

        var tool = catalog.Tools.Should().ContainSingle().Subject;
        tool.Script.Should().Be("sub/hello.py");
        tool.Args.Should().Equal("--name", "world");
        tool.TimeoutMinutes.Should().Be(30);
    }

    [Theory]
    [InlineData("'../evil.py'")]
    [InlineData("'C:\\evil.py'")]
    [InlineData("'hello.txt'")]
    [InlineData("''")]
    public void Parse_Rejects_Unsafe_Python_Script(string script)
    {
        var yaml = """
            schemaVersion: 1
            kind: 'tool.catalog'
            metadata:
              id: 'python-tools'
              displayName: 'Python 工具'
              description: '测试'
            tools:
              - id: 'hello'
                name: 'Hello'
                description: '示例'
                kind: 'python'
                script: {SCRIPT}
                riskLevel: 'low'
                recovery: '只读'
            """.Replace("{SCRIPT}", script, StringComparison.Ordinal);

        var act = () => ToolCatalogLoader.Parse(yaml, "python.yaml");
        act.Should().Throw<ToolCatalogException>().WithMessage("*script*");
    }

    [Fact]
    public void Parse_Rejects_Python_Tool_Without_Script()
    {
        var yaml = """
            schemaVersion: 1
            kind: 'tool.catalog'
            metadata:
              id: 'python-tools'
              displayName: 'Python 工具'
              description: '测试'
            tools:
              - id: 'hello'
                name: 'Hello'
                description: '示例'
                kind: 'python'
                riskLevel: 'low'
                recovery: '只读'
            """;

        var act = () => ToolCatalogLoader.Parse(yaml, "python.yaml");
        act.Should().Throw<ToolCatalogException>().WithMessage("*script*");
    }

    [Fact]
    public void Real_Tools_Catalog_Declares_All_Beautify_Tools_And_Route_Policy()
    {
        var catalogs = ToolCatalogLoader.LoadDirectory(FindCatalogDirectory());

        var tools = catalogs.SelectMany(catalog => catalog.Tools).ToList();
        tools.Select(tool => tool.Id).Should().BeEquivalentTo(
        [
            "profile-relocation",
            "theme-unlock",
            "mactype",
            "oldnewexplorer",
            "font-changer",
            "theme-download"
        ]);
        var mactype = tools.Single(tool => tool.Id == "mactype");
        mactype.Kind.Should().Be("download-install");
        mactype.DownloadUrl.Should().StartWith("https://github.com/snowie2000/mactype/");
        mactype.Sha256.Should().HaveLength(64);
        mactype.Homepage.Should().Be("https://github.com/snowie2000/mactype");
        var font = tools.Single(tool => tool.Id == "font-changer");
        font.ConflictsWith.Should().Contain("mactype");
        font.Source.Should().Contain("Tatsu-syo/noMeiryoUI");
        font.License.Should().Contain("MIT");
        var catalog = catalogs.Single(item => item.Metadata!.Id == "post-deploy-tools");
        catalog.RoutePolicy!.GithubMirrors.Select(mirror => mirror.Id).Should().Contain(["direct", "ghproxy", "ghfast", "ghproxy-net"]);
    }

    [Theory]
    [InlineData("http://example.com/page")]
    [InlineData("not-a-url")]
    [InlineData("")]
    public void Parse_Rejects_Link_With_Non_Https_Url(string url)
    {
        var yaml = ToolYaml("link", $"url: '{url}'");

        var act = () => ToolCatalogLoader.Parse(yaml, "link.yaml");
        act.Should().Throw<ToolCatalogException>().WithMessage("*url*");
    }

    [Theory]
    [InlineData("sha256: 'abc'", "*sha256*")]
    [InlineData("fileName: '../evil.exe'", "*fileName*")]
    [InlineData("fileName: 'installer.txt'", "*fileName*")]
    [InlineData("downloadUrl: 'http://example.com/a.exe'", "*downloadUrl*")]
    [InlineData("detect: ''", "*detect*")]
    public void Parse_Rejects_Invalid_Download_Install_Fields(string replacement, string expected)
    {
        var body = """
            kind: 'download-install'
            downloadUrl: 'https://example.com/a.exe'
            fileName: 'installer.exe'
            sha256: '0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef'
            detect: 'mactype'
            """.Replace("\r\n", "\n", StringComparison.Ordinal);
        var lines = body.Split('\n');
        var key = replacement.Split(':')[0];
        var mutated = string.Join('\n', lines.Select(line => line.StartsWith(key + ":", StringComparison.Ordinal) ? replacement : line));
        var yaml = """
            schemaVersion: 1
            kind: 'tool.catalog'
            metadata:
              id: 'beautify-tools'
              displayName: '美化'
              description: '测试'
            tools:
              - id: 'sample-tool'
                name: '示例'
                description: '示例'
                riskLevel: 'medium'
                requiresConfirmation: true
                recovery: '恢复'
            """.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n    " + mutated.Replace("\n", "\n    ", StringComparison.Ordinal);

        var act = () => ToolCatalogLoader.Parse(yaml, "beautify.yaml");
        act.Should().Throw<ToolCatalogException>().WithMessage(expected);
    }

    [Fact]
    public void Parse_Rejects_Invalid_Route_Policy_Mirror()
    {
        var yaml = """
            schemaVersion: 1
            kind: 'tool.catalog'
            metadata:
              id: 'beautify-tools'
              displayName: '美化'
              description: '测试'
            routePolicy:
              githubMirrors:
                - id: bad
                  prefix: 'http://insecure.example/'
            tools: []
            """;

        var act = () => ToolCatalogLoader.Parse(yaml, "route.yaml");
        act.Should().Throw<ToolCatalogException>().WithMessage("*prefix*");
    }

    private static string ToolYaml(string kind, string extraLines)
        => ("schemaVersion: 1\n"
            + "kind: 'tool.catalog'\n"
            + "metadata:\n"
            + "  id: 'beautify-tools'\n"
            + "  displayName: '美化'\n"
            + "  description: '测试'\n"
            + "tools:\n"
            + "  - id: 'sample-tool'\n"
            + "    name: '示例'\n"
            + "    description: '示例'\n"
            + "    kind: '" + kind + "'\n"
            + "    riskLevel: 'low'\n"
            + "    recovery: '恢复'\n"
            + "    source: 'test'\n"
            + "    license: 'MIT'\n"
            + extraLines + "\n").Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string FindCatalogDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "manifests", "tools");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("未找到 manifests/tools 目录。");
    }
}
