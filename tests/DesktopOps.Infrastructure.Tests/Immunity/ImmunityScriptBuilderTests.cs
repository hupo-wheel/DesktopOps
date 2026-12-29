using System.Globalization;
using System.Text;
using DesktopOps.Core.Unattend;
using DesktopOps.Infrastructure.Immunity;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Immunity;

public sealed class ImmunityScriptBuilderTests
{
    private const string EncodedCommandPrefix =
        "powershell.exe -NoProfile -ExecutionPolicy Bypass -EncodedCommand ";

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
    public void Builds_Encoded_Commands_Covering_All_Paths()
    {
        var catalog = ImmunityCatalogLoader.Parse(Fixture, "immunity.yaml");

        var commands = ImmunityScriptBuilder.BuildFirstLogonCommands(catalog, "imm");

        commands.Should().ContainSingle();
        var command = commands[0];
        command.Description.Should().Be("DesktopOps immunity imm 1/1");
        command.CommandLine.Should().StartWith(EncodedCommandPrefix);
        command.CommandLine.Length.Should().BeLessThanOrEqualTo(ImmunityScriptBuilder.MaxCommandLineLength);

        var script = Decode(command);
        script.Should().Contain("ExpandEnvironmentVariables");
        script.Should().Contain("[System.IO.FileAttributes]::ReadOnly");
        script.Should().Contain("[System.IO.FileAttributes]::Hidden");
        script.Should().Contain("[System.IO.FileAttributes]::System");
        script.Should().Contain("Test-Path -LiteralPath $p");
        script.Should().NotContain("Remove-Item");
        foreach (var path in new[] { @"%APPDATA%\FooBar", @"%LOCALAPPDATA%\Baz", @"C:\ProgramData\Quux" })
        {
            script.Should().Contain("Imm-Place '" + path + "'");
        }
    }

    [Fact]
    public void Escapes_Single_Quotes_In_Paths()
    {
        var catalog = ImmunityCatalogLoader.Parse(
            Fixture.Replace(@"'C:\ProgramData\Quux'", @"'C:\ProgramData\Qu''ux'", StringComparison.Ordinal),
            "immunity.yaml");

        var script = Decode(ImmunityScriptBuilder.BuildFirstLogonCommands(catalog, "imm").Single());

        script.Should().Contain("Imm-Place 'C:\\ProgramData\\Qu''ux'");
    }

    [Fact]
    public void Chunks_Long_Catalogs_And_Keeps_Command_Length_Limit()
    {
        var yaml = new StringBuilder();
        yaml.AppendLine("schemaVersion: 1");
        yaml.AppendLine("kind: 'immunity.catalog'");
        yaml.AppendLine("metadata: { id: 'imm-test', displayName: '免疫测试', description: '单元测试', attribution: '单元测试归属说明' }");
        yaml.AppendLine("entries:");
        for (var i = 0; i < 200; i++)
        {
            yaml.AppendLine(string.Create(CultureInfo.InvariantCulture, $"  - id: 'imm-{i:D3}'"));
            yaml.AppendLine(string.Create(CultureInfo.InvariantCulture, $"    name: '批量软件{i}'"));
            yaml.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"    paths: ['%APPDATA%\\Vendor{i:D3}\\ProductSubdirectory{i:D3}\\BundleName{i:D3}']"));
        }

        var catalog = ImmunityCatalogLoader.Parse(yaml.ToString(), "immunity.yaml");

        var commands = ImmunityScriptBuilder.BuildFirstLogonCommands(catalog, "imm");

        commands.Should().HaveCountGreaterThan(1);
        commands.Should().OnlyContain(command =>
            command.CommandLine.Length <= ImmunityScriptBuilder.MaxCommandLineLength);
        commands.Select(command => command.Description)
            .Should().Equal(Enumerable.Range(1, commands.Count)
                .Select(index => $"DesktopOps immunity imm {index}/{commands.Count}"));

        var scripts = commands.Select(Decode).ToList();
        foreach (var script in scripts)
        {
            script.Should().Contain("function Imm-Place");
            script.Should().Contain("Imm-Log 'batch complete'");
        }

        for (var i = 0; i < 200; i++)
        {
            var expected = $@"%APPDATA%\Vendor{i:D3}\ProductSubdirectory{i:D3}\BundleName{i:D3}";
            scripts.Sum(script => CountOccurrences(script, "Imm-Place '" + expected + "'"))
                .Should().Be(1, "路径 {0} 应恰好出现一次", expected);
        }
    }

    [Fact]
    public void Real_Immunity_Manifest_Builds_Within_Length_Limit()
    {
        var path = FindManifest();

        var catalog = ImmunityCatalogLoader.Load(path);
        var commands = ImmunityScriptBuilder.BuildFirstLogonCommands(catalog, "immunity");

        commands.Should().NotBeEmpty();
        catalog.PathCount.Should().BeGreaterThan(70);
        commands.Should().OnlyContain(command =>
            command.CommandLine.Length <= ImmunityScriptBuilder.MaxCommandLineLength);

        var scripts = string.Concat(commands.Select(Decode));
        var expectedOccurrences = catalog.Entries.Sum(entry => entry.Paths.Count);
        CountOccurrences(scripts, "Imm-Place '").Should().Be(expectedOccurrences);
    }

    private static string Decode(FirstLogonCommandSpec command)
    {
        command.CommandLine.Should().StartWith(EncodedCommandPrefix);
        var payload = command.CommandLine[EncodedCommandPrefix.Length..];
        return Encoding.Unicode.GetString(Convert.FromBase64String(payload));
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    private static string FindManifest()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(
                directory.FullName, "manifests", "immunity", "rogue-immunity.yaml");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("未找到 manifests/immunity/rogue-immunity.yaml。");
    }
}
