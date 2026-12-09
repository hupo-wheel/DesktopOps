using System.Globalization;
using System.Text.Json;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Core.Remote;
using DesktopOps.Infrastructure.Remote;
using FluentAssertions;

namespace DesktopOps.Integration.Tests;

/// <summary>L2 可逆写入用例：文件/注册表/hive 幂等与断点续跑。</summary>
[Collection("Vm")]
public sealed class L2RemoteTests
{
    private readonly VmFixture _fixture;

    public L2RemoteTests(VmFixture fixture) => _fixture = fixture;

    private static string NewRunId() => "t" + Guid.NewGuid().ToString("N")[..20];

    [VmFact]
    [Trait("Tier", "L2")]
    public async Task L2_01_File_Write_Is_Idempotent()
    {
        var runId = NewRunId();
        using var testCase = _fixture.BeginCase("L2-01", "临时文件写入与幂等复跑");
        await testCase.RunAsync(async () =>
        {
            try
            {
                using var first = JsonDocument.Parse(
                    await RunScriptAsync("file-selftest-1", RemoteProbeScripts.BuildFileSelfTest(runId)));
                first.RootElement.GetProperty("existedBefore").GetBoolean().Should().BeFalse();
                first.RootElement.GetProperty("skipped").GetBoolean().Should().BeFalse();
                first.RootElement.GetProperty("verified").GetBoolean().Should().BeTrue();

                using var second = JsonDocument.Parse(
                    await RunScriptAsync("file-selftest-2", RemoteProbeScripts.BuildFileSelfTest(runId)));
                second.RootElement.GetProperty("existedBefore").GetBoolean().Should().BeTrue();
                second.RootElement.GetProperty("skipped").GetBoolean().Should().BeTrue();
                second.RootElement.GetProperty("verified").GetBoolean().Should().BeTrue();
            }
            finally
            {
                await CleanupSilentlyAsync(runId);
            }
        });
    }

    [VmFact]
    [Trait("Tier", "L2")]
    public async Task L2_02_Registry_Write_Is_Idempotent()
    {
        var runId = NewRunId();
        using var testCase = _fixture.BeginCase("L2-02", "HKCU/HKLM 测试键写入与幂等复跑");
        await testCase.RunAsync(async () =>
        {
            try
            {
                using var first = JsonDocument.Parse(
                    await RunScriptAsync("registry-selftest-1", RemoteProbeScripts.BuildRegistrySelfTest(runId)));
                var firstResults = first.RootElement.GetProperty("results").EnumerateArray().ToArray();
                firstResults.Should().HaveCount(2);
                foreach (var item in firstResults)
                {
                    item.GetProperty("verified").GetBoolean().Should().BeTrue();
                    item.GetProperty("skipped").GetBoolean().Should().BeFalse();
                }

                using var second = JsonDocument.Parse(
                    await RunScriptAsync("registry-selftest-2", RemoteProbeScripts.BuildRegistrySelfTest(runId)));
                var secondResults = second.RootElement.GetProperty("results").EnumerateArray().ToArray();
                secondResults.Should().HaveCount(2);
                foreach (var item in secondResults)
                {
                    item.GetProperty("verified").GetBoolean().Should().BeTrue();
                    item.GetProperty("skipped").GetBoolean().Should().BeTrue();
                }
            }
            finally
            {
                await CleanupSilentlyAsync(runId);
            }
        });
    }

    [VmFact]
    [Trait("Tier", "L2")]
    public async Task L2_03_Temp_Hive_Inject_Is_Idempotent()
    {
        var runId = NewRunId();
        using var testCase = _fixture.BeginCase("L2-03", "临时 hive 注入（reg load/add/query/unload）与幂等复跑");
        await testCase.RunAsync(async () =>
        {
            try
            {
                using var first = JsonDocument.Parse(
                    await RunScriptAsync("hive-selftest-1", RemoteProbeScripts.BuildHiveSelfTest(runId)));
                first.RootElement.GetProperty("hiveExisted").GetBoolean().Should().BeFalse();
                first.RootElement.GetProperty("skipped").GetBoolean().Should().BeFalse();
                first.RootElement.GetProperty("verified").GetBoolean().Should().BeTrue();

                using var second = JsonDocument.Parse(
                    await RunScriptAsync("hive-selftest-2", RemoteProbeScripts.BuildHiveSelfTest(runId)));
                second.RootElement.GetProperty("hiveExisted").GetBoolean().Should().BeTrue();
                second.RootElement.GetProperty("skipped").GetBoolean().Should().BeTrue();
                second.RootElement.GetProperty("verified").GetBoolean().Should().BeTrue();
            }
            finally
            {
                await CleanupSilentlyAsync(runId);
            }
        });
    }

    [VmFact]
    [Trait("Tier", "L2")]
    public async Task L2_04_Plan_Run_Resumes_After_Kill()
    {
        var planId = "resume" + Guid.NewGuid().ToString("N")[..16];
        using var testCase = _fixture.BeginCase("L2-04", "断点续跑（强杀 CLI 后从 journal 继续）");
        await testCase.RunAsync(async () =>
        {
            try
            {
                File.Exists(_fixture.CliExecutablePath).Should()
                    .BeTrue($"CLI 需先构建：{_fixture.CliExecutablePath}");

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
                            new { id = "m1", kind = "appendMarker", text = "one", seconds = 0 },
                            new { id = "s2", kind = "sleep", text = (string?)null, seconds = 8 },
                            new { id = "m3", kind = "appendMarker", text = "three", seconds = 0 }
                        }
                    }));

                string[] args =
                [
                    "remote", "run-plan",
                    "--target", _fixture.Settings.Host,
                    "--port", _fixture.Settings.Port.ToString(CultureInfo.InvariantCulture),
                    "--credential", _fixture.Settings.CredentialName,
                    "--plan", planPath,
                    "--journal", journalPath
                ];

                using (var first = StartCli(args))
                {
                    var observed = await WaitForStepAsync(journalPath, "m1", TimeSpan.FromSeconds(60));
                    observed.Should().BeTrue("步骤 m1 应在被杀前完成并写入 journal");
                    first.Kill(entireProcessTree: true);
                    await first.WaitForExitAsync();
                }

                var second = await new ProcessRunner().RunAsync(new ProcessRequest
                {
                    FileName = _fixture.CliExecutablePath,
                    Arguments = args,
                    Timeout = TimeSpan.FromMinutes(3)
                });
                second.Succeeded.Should().BeTrue(second.StandardError + second.StandardOutput);

                using var journal = JsonDocument.Parse(await File.ReadAllTextAsync(journalPath));
                var steps = journal.RootElement.GetProperty("steps");
                steps.GetProperty("m1").GetProperty("status").GetString().Should().Be("Succeeded");
                steps.GetProperty("m1").GetProperty("attempts").GetInt32().Should().Be(1, "续跑不得重复执行已完成步骤");
                steps.GetProperty("m3").GetProperty("status").GetString().Should().Be("Succeeded");

                using var markers = JsonDocument.Parse(
                    await RunScriptAsync("read-plan-markers", RemoteProbeScripts.BuildReadPlanMarkers(planId)));
                var lines = markers.RootElement.GetProperty("lines")
                    .EnumerateArray()
                    .Select(item => item.GetString() ?? string.Empty)
                    .ToArray();
                lines.Should().Equal("one", "three");
            }
            finally
            {
                await CleanupSilentlyAsync(planId);
            }
        });
    }

    private async Task<string> RunScriptAsync(string name, string script)
    {
        var result = await _fixture.Executor.RunAsync(new RemoteRequest(name, script));
        result.Succeeded.Should().BeTrue(result.Message ?? result.StandardError);
        return result.Json!;
    }

    private async Task CleanupSilentlyAsync(string runId)
    {
        try
        {
            await _fixture.Executor.RunAsync(
                new RemoteRequest("cleanup:" + runId, RemoteProbeScripts.BuildCleanup(runId)));
        }
#pragma warning disable CA1031 // 清理失败不得覆盖用例本身的断言结果（调用已记录进证据）
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    private System.Diagnostics.Process StartCli(string[] args)
    {
        var startInfo = new System.Diagnostics.ProcessStartInfo(_fixture.CliExecutablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        var process = new System.Diagnostics.Process { StartInfo = startInfo };
        process.Start().Should().BeTrue("CLI 子进程应能启动");
        return process;
    }

    private static async Task<bool> WaitForStepAsync(string journalPath, string stepId, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(journalPath))
            {
                try
                {
                    using var document = JsonDocument.Parse(await File.ReadAllTextAsync(journalPath));
                    if (document.RootElement.TryGetProperty("steps", out var steps)
                        && steps.TryGetProperty(stepId, out var step)
                        && step.TryGetProperty("status", out var status)
                        && status.GetString() == "Succeeded")
                    {
                        return true;
                    }
                }
                catch (JsonException)
                {
                }
                catch (IOException)
                {
                }
            }

            await Task.Delay(500);
        }

        return false;
    }
}
