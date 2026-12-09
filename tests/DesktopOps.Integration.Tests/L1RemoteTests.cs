using System.Globalization;
using System.Text.Json;
using DesktopOps.Core.Remote;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Remote;
using FluentAssertions;

namespace DesktopOps.Integration.Tests;

/// <summary>L1 只读用例：预检、指纹、驱动、软件、服务、运行时、CLI dry-run。</summary>
[Collection("Vm")]
public sealed class L1RemoteTests
{
    private readonly VmFixture _fixture;

    public L1RemoteTests(VmFixture fixture) => _fixture = fixture;

    [VmFact]
    [Trait("Tier", "L1")]
    public async Task L1_01_Connectivity_Preflight()
    {
        using var testCase = _fixture.BeginCase("L1-01", "连通性自检（只读预检）");
        await testCase.RunAsync(async () =>
        {
            var result = await _fixture.Executor.RunAsync(
                new RemoteRequest("preflight", RemoteProbeScripts.Preflight));
            result.Succeeded.Should().BeTrue(result.Message ?? result.StandardError);

            using var document = JsonDocument.Parse(result.Json!);
            var root = document.RootElement;
            root.GetProperty("computerName").GetString().Should().NotBeNullOrWhiteSpace();
            root.GetProperty("userName").GetString().Should().NotBeNullOrWhiteSpace();
            root.GetProperty("osCaption").GetString().Should().Contain("Windows");
            root.GetProperty("osBuild").GetString().Should().NotBeNullOrWhiteSpace();
            root.GetProperty("isAdministrator").GetBoolean().Should().BeTrue("远程测试要求管理员凭据");
            root.GetProperty("freeSpaceGB").GetDouble().Should().BeGreaterThan(0);
            root.GetProperty("psVersion").GetString().Should().NotBeNullOrWhiteSpace();
        });
    }

    [VmFact]
    [Trait("Tier", "L1")]
    public async Task L1_02_Fingerprint_Basics()
    {
        using var testCase = _fixture.BeginCase("L1-02", "系统指纹（驱动/软件/服务/卷）");
        await testCase.RunAsync(async () =>
        {
            var result = await _fixture.Executor.RunAsync(
                new RemoteRequest("fingerprint", RemoteProbeScripts.Fingerprint));
            result.Succeeded.Should().BeTrue(result.Message ?? result.StandardError);

            using var document = JsonDocument.Parse(result.Json!);
            var root = document.RootElement;
            root.GetProperty("driverCount").GetInt32().Should().BeGreaterThan(0);
            root.GetProperty("softwareCount").GetInt32().Should().BeGreaterThan(0);
            root.GetProperty("serviceCount").GetInt32().Should().BeGreaterThan(10);
            root.GetProperty("volumes").GetArrayLength().Should().BeGreaterThan(0);
            root.GetProperty("driverSample").GetArrayLength().Should().BeGreaterThan(0);
            root.GetProperty("softwareTop").GetArrayLength().Should().BeGreaterThan(0);
            root.GetProperty("serviceSample").GetArrayLength().Should().BeGreaterThan(0);
        });
    }

    [VmFact]
    [Trait("Tier", "L1")]
    public async Task L1_03_Driver_Inventory_Readable()
    {
        using var testCase = _fixture.BeginCase("L1-03", "驱动清单只读采集");
        await testCase.RunAsync(async () =>
        {
            var result = await _fixture.Executor.RunAsync(
                new RemoteRequest("fingerprint-drivers", RemoteProbeScripts.Fingerprint));
            result.Succeeded.Should().BeTrue(result.Message ?? result.StandardError);

            using var document = JsonDocument.Parse(result.Json!);
            var sample = document.RootElement.GetProperty("driverSample");
            sample.GetArrayLength().Should().BeGreaterThan(0);
            foreach (var item in sample.EnumerateArray())
            {
                item.TryGetProperty("DeviceName", out _).Should().BeTrue("驱动条目应包含 DeviceName 字段");
            }
        });
    }

    [VmFact]
    [Trait("Tier", "L1")]
    public async Task L1_04_Installed_Software_Readable()
    {
        using var testCase = _fixture.BeginCase("L1-04", "已安装软件只读采集");
        await testCase.RunAsync(async () =>
        {
            var result = await _fixture.Executor.RunAsync(
                new RemoteRequest("fingerprint-software", RemoteProbeScripts.Fingerprint));
            result.Succeeded.Should().BeTrue(result.Message ?? result.StandardError);

            using var document = JsonDocument.Parse(result.Json!);
            var top = document.RootElement.GetProperty("softwareTop");
            top.GetArrayLength().Should().BeGreaterThan(0);
            foreach (var item in top.EnumerateArray())
            {
                item.ValueKind.Should().Be(JsonValueKind.String);
                item.GetString().Should().NotBeNullOrWhiteSpace("softwareTop 为已安装软件名称列表");
            }
        });
    }

    [VmFact]
    [Trait("Tier", "L1")]
    public async Task L1_05_Services_Readable()
    {
        using var testCase = _fixture.BeginCase("L1-05", "服务清单只读采集");
        await testCase.RunAsync(async () =>
        {
            var result = await _fixture.Executor.RunAsync(
                new RemoteRequest("fingerprint-services", RemoteProbeScripts.Fingerprint));
            result.Succeeded.Should().BeTrue(result.Message ?? result.StandardError);

            using var document = JsonDocument.Parse(result.Json!);
            document.RootElement.GetProperty("serviceSample").GetArrayLength().Should().BeGreaterThan(0);
        });
    }

    [VmFact]
    [Trait("Tier", "L1")]
    public async Task L1_06_Runtimes_Readable()
    {
        using var testCase = _fixture.BeginCase("L1-06", "运行时与 App SDK 检测");
        await testCase.RunAsync(async () =>
        {
            var result = await _fixture.Executor.RunAsync(
                new RemoteRequest("preflight-runtimes", RemoteProbeScripts.Preflight));
            result.Succeeded.Should().BeTrue(result.Message ?? result.StandardError);

            using var document = JsonDocument.Parse(result.Json!);
            var root = document.RootElement;
            root.TryGetProperty("dotnetRuntimes", out var runtimes).Should().BeTrue();
            runtimes.ValueKind.Should().Be(JsonValueKind.Array);
            root.TryGetProperty("hasWindowsAppSdk", out var appSdk).Should().BeTrue();
            appSdk.ValueKind.Should().BeOneOf(JsonValueKind.True, JsonValueKind.False);
            root.TryGetProperty("appSdkPackageCount", out var count).Should().BeTrue();
            count.GetInt32().Should().BeGreaterThanOrEqualTo(0);
        });
    }

    [VmFact]
    [Trait("Tier", "L1")]
    public async Task L1_07_Cli_DryRun_Does_Not_Connect()
    {
        using var testCase = _fixture.BeginCase("L1-07", "CLI run-plan --dry-run 零连接");
        await testCase.RunAsync(async () =>
        {
            File.Exists(_fixture.CliExecutablePath).Should()
                .BeTrue($"CLI 需先构建：{_fixture.CliExecutablePath}");

            var planId = "dry" + Guid.NewGuid().ToString("N")[..20];
            var workDir = Path.Combine(Path.GetTempPath(), "DesktopOpsP4A", planId);
            Directory.CreateDirectory(workDir);
            var planPath = Path.Combine(workDir, "plan.json");
            var journalPath = Path.Combine(workDir, "journal.json");
            await File.WriteAllTextAsync(
                planPath,
                JsonSerializer.Serialize(new
                {
                    planId,
                    steps = new object[]
                    {
                        new { id = "m1", kind = "appendMarker", text = "dry", seconds = 0 },
                        new { id = "m2", kind = "sleep", text = (string?)null, seconds = 1 }
                    }
                }));

            var cliResult = await new ProcessRunner().RunAsync(new ProcessRequest
            {
                FileName = _fixture.CliExecutablePath,
                Arguments =
                [
                    "remote", "run-plan",
                    "--target", _fixture.Settings.Host,
                    "--port", _fixture.Settings.Port.ToString(CultureInfo.InvariantCulture),
                    "--plan", planPath,
                    "--journal", journalPath,
                    "--dry-run"
                ],
                Timeout = TimeSpan.FromMinutes(1)
            });

            cliResult.Succeeded.Should().BeTrue(cliResult.StandardError + cliResult.StandardOutput);
            cliResult.StandardOutput.Should().Contain(planId);
            cliResult.StandardOutput.Should().Contain("dryRun");
            File.Exists(journalPath).Should().BeFalse("dry-run 不得写 journal");
        });
    }
}
