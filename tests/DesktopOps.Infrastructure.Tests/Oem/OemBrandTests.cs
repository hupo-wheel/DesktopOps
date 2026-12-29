using System.Globalization;
using System.Text;
using DesktopOps.Core.Unattend;
using DesktopOps.Infrastructure.Oem;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Oem;

public sealed class OemBrandTests
{
    private const string EncodedPrefix =
        "powershell.exe -NoProfile -ExecutionPolicy Bypass -EncodedCommand ";

    private const string Fixture = """
        schemaVersion: 1
        kind: 'oem.brands'
        metadata: { id: 'oem-test', displayName: '测试品牌', description: '单元测试', attribution: '单元测试归属说明' }
        brands:
          - id: 'lenovo'
            match: ['LENOVO']
            manufacturer: '联想（Lenovo）'
            supportUrl: 'https://www.lenovo.com.cn'
          - id: 'dell'
            match: ['Dell']
            manufacturer: '戴尔（Dell）'
            logo: 'dell/logo.bmp'
        """;

    [Fact]
    public void Minimal_Manifest_Loads()
    {
        var manifest = OemBrandLoader.Parse(Fixture, "oem.yaml");

        manifest.Brands.Should().HaveCount(2);
        manifest.Brands[0].Match.Should().ContainSingle().Which.Should().Be("LENOVO");
        manifest.Brands[1].Logo.Should().Be("dell/logo.bmp");
    }

    [Fact]
    public void Invalid_Manifests_Are_Rejected()
    {
        ParseFails(Fixture.Replace("kind: 'oem.brands'", "kind: 'other'", StringComparison.Ordinal), "kind");
        ParseFails(Fixture.Replace("id: 'lenovo'", "id: 'DELL!'", StringComparison.Ordinal), "品牌 id 非法");
        ParseFails(Fixture.Replace("id: 'dell'", "id: 'lenovo'", StringComparison.Ordinal), "品牌 id 重复");
        ParseFails(Fixture.Replace("match: ['Dell']", "match: []", StringComparison.Ordinal), "品牌 match 不能为空");
        ParseFails(Fixture.Replace("manufacturer: '戴尔（Dell）'", "manufacturer: ''", StringComparison.Ordinal), "manufacturer 不能为空");
        ParseFails(Fixture.Replace("supportUrl: 'https://www.lenovo.com.cn'", "supportUrl: 'ftp://x'", StringComparison.Ordinal), "supportUrl 必须");
        ParseFails(Fixture.Replace("logo: 'dell/logo.bmp'", "logo: 'dell/logo.png'", StringComparison.Ordinal), "logo 必须为");
        ParseFails(Fixture.Replace("logo: 'dell/logo.bmp'", "logo: '../logo.bmp'", StringComparison.Ordinal), "logo 必须为");
    }

    [Fact]
    public void Detect_Commands_Render_Data_Chunks_And_Apply_Script()
    {
        var manifest = OemBrandLoader.Parse(Fixture, "oem.yaml");
        var commands = OemScriptBuilder.BuildFirstLogonCommands(manifest, null, "oem");

        commands.Should().HaveCount(3, "规则数据 + 信息数据 + 探测应用脚本");
        commands.Should().OnlyContain(command =>
            command.CommandLine.StartsWith(EncodedPrefix, StringComparison.Ordinal)
            && command.CommandLine.Length <= OemScriptBuilder.MaxCommandLineLength);

        var scripts = commands.Select(Decode).ToList();
        scripts[0].Should().Contain("rules.json");
        scripts[0].Should().Contain("Set-Content");
        scripts[0].Should().Contain("[[\"lenovo\",\"LENOVO\"],[\"dell\",\"Dell\"]]");
        scripts[1].Should().Contain("info.json");
        scripts[1].Should().Contain(
            "{\"lenovo\":[\"联想（Lenovo）\",\"https://www.lenovo.com.cn\",\"\",\"\"],\"dell\":[\"戴尔（Dell）\",\"\",\"\",\"\"]}");

        var all = string.Concat(scripts);
        all.Should().Contain("ConvertFrom-Json");
        all.Should().Contain("Get-CimInstance Win32_ComputerSystem");
        all.Should().Contain("Get-CimInstance Win32_BaseBoard");
        all.Should().Contain("$probe.IndexOf([string]$r[$i], [System.StringComparison]::OrdinalIgnoreCase) -ge 0");
        all.Should().Contain("brand.txt");
        all.Should().Contain("Set-ItemProperty -Path $k -Name 'Manufacturer'");
        all.Should().Contain("Set-ItemProperty -Path $k -Name 'SupportURL'");
        all.Should().Contain("if ($prod.Length -gt 0) { Set-ItemProperty -Path $k -Name 'Model'");
        all.Should().NotContain("logo-dell.b64");
    }

    [Fact]
    public void Large_Brand_Tables_Are_Chunked_Within_Length_Limit()
    {
        var yaml = new StringBuilder();
        yaml.AppendLine("schemaVersion: 1");
        yaml.AppendLine("kind: 'oem.brands'");
        yaml.AppendLine("metadata: { id: 'oem-test', displayName: '测试品牌', description: '单元测试', attribution: '单元测试归属说明' }");
        yaml.AppendLine("brands:");
        for (var i = 0; i < 300; i++)
        {
            yaml.AppendLine(string.Create(CultureInfo.InvariantCulture, $"  - id: 'brand-{i:D3}'"));
            yaml.AppendLine(string.Create(CultureInfo.InvariantCulture, $"    match: ['KEYWORD{i:D3}']"));
            yaml.AppendLine(string.Create(
                CultureInfo.InvariantCulture, $"    manufacturer: '厂商名称（Brand {i:D3}）有限公司'"));
        }

        var manifest = OemBrandLoader.Parse(yaml.ToString(), "oem.yaml");
        var commands = OemScriptBuilder.BuildFirstLogonCommands(manifest, null, "oem");

        commands.Should().HaveCountGreaterThan(3, "信息数据超过单段预算后必须分段");
        commands.Should().OnlyContain(command =>
            command.CommandLine.Length <= OemScriptBuilder.MaxCommandLineLength);
        var scripts = commands.Select(Decode).ToList();
        string.Concat(scripts).Should().Contain("brand-299");
    }

    [Fact]
    public void Real_Oem_Manifest_Commands_Fit_Length_Limit()
    {
        var manifest = OemBrandLoader.Load(FindManifest());

        var commands = OemScriptBuilder.BuildFirstLogonCommands(manifest, null, "oem");

        commands.Should().NotBeEmpty();
        manifest.Brands.Should().HaveCountGreaterThan(40);
        commands.Should().OnlyContain(command =>
            command.CommandLine.Length <= OemScriptBuilder.MaxCommandLineLength,
            "真实品牌表曾使单条检测脚本超过 unattend 32000 字符上限");
    }

    [Fact]
    public void Logo_File_Is_Chunked_And_Finalized()
    {
        var manifest = OemBrandLoader.Parse(Fixture, "oem.yaml");
        var dir = Directory.CreateTempSubdirectory("oem-assets-");
        try
        {
            var brandDir = Directory.CreateDirectory(Path.Combine(dir.FullName, "dell"));
            var payload = new byte[40000];
            new Random(7).NextBytes(payload);
            File.WriteAllBytes(Path.Combine(brandDir.FullName, "logo.bmp"), payload);

            var commands = OemScriptBuilder.BuildFirstLogonCommands(manifest, dir.FullName, "oem");
            commands.Should().HaveCountGreaterThan(2, "4 万字节位图须分段内联");
            commands.Should().OnlyContain(command =>
                command.CommandLine.Length <= OemScriptBuilder.MaxCommandLineLength);

            var scripts = commands.Select(command => Encoding.Unicode.GetString(
                Convert.FromBase64String(command.CommandLine[EncodedPrefix.Length..]))).ToList();
            var chunks = scripts.Where(script =>
                script.Contains("Add-Content", StringComparison.Ordinal)
                && script.Contains("logo-dell.b64", StringComparison.Ordinal)).ToList();
            chunks.Should().HaveCountGreaterThan(1);
            chunks.Should().OnlyContain(script => script.Contains("logo-dell.b64", StringComparison.Ordinal));
            scripts[^1].Should().Contain("FromBase64String");
            scripts[^1].Should().Contain("Backupoemlogo.bmp");
            scripts[^1].Should().Contain("Set-ItemProperty -Path $k -Name 'Logo'");

            var base64 = string.Concat(chunks.Select(script =>
                System.Text.RegularExpressions.Regex.Match(script, "-Value '([A-Za-z0-9+/=]+)'").Groups[1].Value));
            base64.Should().Be(Convert.ToBase64String(payload));
        }
        finally
        {
            dir.Delete(true);
        }
    }

    private static void ParseFails(string text, string messagePart)
        => FluentActions.Invoking(() => OemBrandLoader.Parse(text, "oem.yaml"))
            .Should().Throw<OemBrandException>()
            .WithMessage("*" + messagePart + "*");

    private static string Decode(FirstLogonCommandSpec command)
    {
        command.CommandLine.Should().StartWith(EncodedPrefix);
        return Encoding.Unicode.GetString(
            Convert.FromBase64String(command.CommandLine[EncodedPrefix.Length..]));
    }

    private static string FindManifest()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(
                directory.FullName, "manifests", "oem", "oem-brands.yaml");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("未找到 manifests/oem/oem-brands.yaml。");
    }
}
