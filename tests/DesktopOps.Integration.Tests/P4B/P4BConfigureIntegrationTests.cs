using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using DesktopOps.Infrastructure.Processes;
using FluentAssertions;

namespace DesktopOps.Integration.Tests.P4B;

/// <summary>P4-B 配置编排 VM 集成用例：L1 演练全链路、红线门控、L2 实跑/续跑/幂等/回滚。</summary>
[Collection("Vm")]
public sealed class P4BConfigureIntegrationTests
{
    private const string BaselineProfile = "baseline";

    private readonly VmFixture _fixture;

    public P4BConfigureIntegrationTests(VmFixture fixture) => _fixture = fixture;

    [VmFact]
    [Trait("Tier", "L1")]
    public async Task P4B_L1_01_Baseline_DryRun_Full_Pipeline()
    {
        using var testCase = _fixture.BeginCase("P4B-L1-01", "baseline 全流程 dry-run：18 步骤零写入 + 报告");
        await testCase.RunAsync(async () =>
        {
            var workDir = NewWorkDir("l1-01");
            var evidenceDir = NewEvidenceDir("l1-01");
            var (result, summary) = await RunCliAsync(BuildConfigureArgs(workDir, evidenceDir, dryRun: true));

            result.Succeeded.Should().BeTrue(result.StandardError + result.StandardOutput);
            summary.GetProperty("succeeded").GetBoolean().Should().BeTrue();
            summary.GetProperty("executedSteps").GetInt32().Should().Be(18, "baseline 共 18 个步骤");
            summary.GetProperty("failedStepId").ValueKind.Should().Be(JsonValueKind.Null);

            var journalPath = JournalPath(workDir, summary.GetProperty("planId").GetString()!);
            journalPath.Should().EndWith("-dryrun.json", "dry-run 使用独立日志通道，避免污染实跑断点");
            using var journal = JsonDocument.Parse(await File.ReadAllTextAsync(journalPath));
            var steps = journal.RootElement.GetProperty("steps");
            var stepStatuses = steps.EnumerateObject()
                .ToDictionary(property => property.Name, property => property.Value.GetProperty("status").GetString());
            stepStatuses.Should().HaveCount(18);
            stepStatuses.Values.Should().OnlyContain(status => status == "Succeeded", "dry-run 步骤应全部成功");

            var reportPath = Path.Combine(evidenceDir, "report.json");
            File.Exists(reportPath).Should().BeTrue("B92 应生成 report.json");
            File.Exists(Path.Combine(evidenceDir, "report.html")).Should().BeTrue("B92 应生成 report.html");
            using var report = JsonDocument.Parse(await File.ReadAllTextAsync(reportPath));
            report.RootElement.GetProperty("dryRun").GetBoolean().Should().BeTrue();
            report.RootElement.GetProperty("profileId").GetString().Should().Be(BaselineProfile);
            report.RootElement.GetProperty("summary").GetProperty("calls").GetInt32()
                .Should().BeGreaterThanOrEqualTo(18, "证据 calls 应覆盖全部步骤");
            report.RootElement.GetProperty("diff").GetArrayLength()
                .Should().Be(0, "dry-run 不得产生任何真实变更（前后快照一致）");

            var callRecords = ReadCallRecords(evidenceDir);
            callRecords.Should().NotBeEmpty();
            string[] readOnlySteps = ["B00-audit-pre", "B88-oem-inventory", "B91-audit-post"];
            foreach (var record in callRecords)
            {
                if (readOnlySteps.Any(prefix => record.Name.StartsWith(prefix, StringComparison.Ordinal)))
                {
                    continue;
                }

                record.Payload.GetProperty("dryRun").GetBoolean().Should().BeTrue(
                    "所有变更型远程脚本都必须携带 dryRun=true，禁止写入目标机");
            }
        });
    }

    [VmFact]
    [Trait("Tier", "L1")]
    public async Task P4B_L1_02_Redline_Gate_Skips_Without_Approval()
    {
        using var testCase = _fixture.BeginCase("P4B-L1-02", "红线门控：full profile 未批准时全部 Skip 且零远程调用");
        await testCase.RunAsync(async () =>
        {
            var workDir = NewWorkDir("l1-02");
            var evidenceDir = NewEvidenceDir("l1-02");
            var args = BuildConfigureArgs(workDir, evidenceDir, dryRun: false);
            args = [.. args, "--profile", "full", "--only",
                "B71-wu-scan-install,B72-optional-features,B89-oem-uninstall"];

            var (result, summary) = await RunCliAsync(args);
            result.Succeeded.Should().BeTrue(result.StandardError + result.StandardOutput);
            summary.GetProperty("succeeded").GetBoolean().Should().BeTrue();
            summary.GetProperty("executedSteps").GetInt32().Should().Be(3);

            using var journal = JsonDocument.Parse(
                await File.ReadAllTextAsync(JournalPath(workDir, summary.GetProperty("planId").GetString()!)));
            var statuses = journal.RootElement.GetProperty("steps").EnumerateObject()
                .Select(property => property.Value.GetProperty("status").GetString())
                .ToArray();
            statuses.Should().HaveCount(3);
            statuses.Should().OnlyContain(status => status == "Skipped", "未批准红线步骤必须 Skip");

            Directory.GetFiles(Path.Combine(evidenceDir, "calls")).Should().BeEmpty(
                "红线步骤 Skip 时不得向目标机发送任何脚本");
        });
    }

    [VmFact]
    [Trait("Tier", "L2")]
    public async Task P4B_L2_01_Apply_Resume_Idempotent_Rollback()
    {
        var workDir = NewWorkDir("l2-01");
        var evidenceDir = NewEvidenceDir("l2-01");
        var applyArgs = BuildConfigureArgs(workDir, evidenceDir, dryRun: false);
        applyArgs = [.. applyArgs, "--approve", "B11-secedit-apply"];

        using var applyCase = _fixture.BeginCase("P4B-L2-01", "baseline 实跑：强杀续跑 + 幂等二跑");
        await applyCase.RunAsync(async () =>
        {
            using (var first = StartCli(applyArgs))
            {
                var observed = await WaitForAnyStepSucceededAsync(
                    Path.Combine(workDir, "journal"), TimeSpan.FromMinutes(3));
                observed.Should().BeTrue("首个步骤应在被杀前完成并写入 journal");
                first.Kill(entireProcessTree: true);
                await first.WaitForExitAsync();
            }

            await Task.Delay(TimeSpan.FromSeconds(2));

            var (resume, resumeSummary) = await RunCliAsync(applyArgs);
            resume.Succeeded.Should().BeTrue(resume.StandardError + resume.StandardOutput);
            resumeSummary.GetProperty("succeeded").GetBoolean().Should().BeTrue();

            var planId = resumeSummary.GetProperty("planId").GetString()!;
            using var journal = JsonDocument.Parse(
                await File.ReadAllTextAsync(JournalPath(workDir, planId)));
            var steps = journal.RootElement.GetProperty("steps");
            steps.EnumerateObject().Should().HaveCount(18);
            foreach (var step in steps.EnumerateObject())
            {
                step.Value.GetProperty("status").GetString().Should().Be("Succeeded", "步骤 " + step.Name);
            }

            var b00Attempts = steps.GetProperty("B00-audit-pre").GetProperty("attempts").GetInt32();
            b00Attempts.Should().Be(1, "续跑不得重复执行已完成步骤");

            var (rerun, rerunSummary) = await RunCliAsync(applyArgs);
            rerun.Succeeded.Should().BeTrue(rerun.StandardError + rerun.StandardOutput);
            rerunSummary.GetProperty("executedSteps").GetInt32().Should().Be(0, "幂等二跑应全部由 journal 跳过");
            rerunSummary.GetProperty("skippedByJournal").GetArrayLength().Should().Be(18);
        });

        using var rollbackCase = _fixture.BeginCase("P4B-L2-02", "rollback 恢复 B01 备份并回读校验");
        await rollbackCase.RunAsync(async () =>
        {
            var rollbackWorkDir = NewWorkDir("l2-02");
            var rollbackEvidenceDir = NewEvidenceDir("l2-02");
            var rollbackArgs = BuildRollbackArgs(rollbackWorkDir, rollbackEvidenceDir);

            var (rollback, rollbackSummary) = await RunCliAsync(rollbackArgs);
            rollback.Succeeded.Should().BeTrue(rollback.StandardError + rollback.StandardOutput);
            rollbackSummary.GetProperty("succeeded").GetBoolean().Should().BeTrue();

            using var journal = JsonDocument.Parse(
                await File.ReadAllTextAsync(JournalPath(rollbackWorkDir, rollbackSummary.GetProperty("planId").GetString()!)));
            var statuses = journal.RootElement.GetProperty("steps").EnumerateObject()
                .Select(property => property.Value.GetProperty("status").GetString())
                .ToArray();
            statuses.Should().HaveCount(9, "rollback profile 共 9 个步骤");
            statuses.Should().OnlyContain(status => status == "Succeeded", "回滚步骤应全部成功");

            var verifyWorkDir = NewWorkDir("l2-02-verify");
            var verifyEvidenceDir = NewEvidenceDir("l2-02-verify");
            var verifyArgs = BuildConfigureArgs(verifyWorkDir, verifyEvidenceDir, dryRun: true);
            verifyArgs = [.. verifyArgs, "--only", "B00-audit-pre"];
            var (verify, verifySummary) = await RunCliAsync(verifyArgs);
            verify.Succeeded.Should().BeTrue(verify.StandardError + verify.StandardOutput);
            verifySummary.GetProperty("succeeded").GetBoolean().Should().BeTrue();

            var before = ExtractSnapshot(FindSnapshot(evidenceDir, "B00-audit-pre"));
            var after = ExtractSnapshot(FindSnapshot(verifyEvidenceDir, "B00-audit-pre"));
            after.Should().BeEquivalentTo(before, "回滚后目标状态应还原到 B00 快照（apply 之前）");
        });
    }

    private static string NewWorkDir(string label)
    {
        var directory = Path.Combine(
            Path.GetTempPath(), "DesktopOpsP4B", label + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(directory);
        return directory;
    }

    private string NewEvidenceDir(string label)
    {
        var directory = Path.Combine(_fixture.EvidenceDirectory, "p4b", label);
        Directory.CreateDirectory(directory);
        return directory;
    }

    private string[] BuildConfigureArgs(string workDir, string evidenceDir, bool dryRun)
    {
        var args = new List<string>
        {
            "remote", "configure",
            "--target", _fixture.Settings.Host,
            "--port", _fixture.Settings.Port.ToString(CultureInfo.InvariantCulture),
            "--credential", _fixture.Settings.CredentialName,
            "--profile", BaselineProfile,
            "--journal-dir", Path.Combine(workDir, "journal"),
            "--evidence", evidenceDir
        };
        args.Add(dryRun ? "--dry-run" : "--allow-mutations");
        return [.. args];
    }

    private string[] BuildRollbackArgs(string workDir, string evidenceDir)
        =>
        [
            "remote", "rollback",
            "--target", _fixture.Settings.Host,
            "--port", _fixture.Settings.Port.ToString(CultureInfo.InvariantCulture),
            "--credential", _fixture.Settings.CredentialName,
            "--journal-dir", Path.Combine(workDir, "journal"),
            "--evidence", evidenceDir,
            "--allow-mutations"
        ];

    private static string JournalPath(string workDir, string planId)
        => Path.Combine(workDir, "journal", planId + ".json");

    private async Task<(ProcessResult Result, JsonElement Summary)> RunCliAsync(string[] args)
    {
        var result = await new ProcessRunner().RunAsync(new ProcessRequest
        {
            FileName = _fixture.CliExecutablePath,
            Arguments = args,
            Timeout = TimeSpan.FromMinutes(20)
        });
        JsonElement summary = default;
        if (result.Succeeded)
        {
            using var document = JsonDocument.Parse(result.StandardOutput);
            summary = document.RootElement.Clone();
        }

        return (result, summary);
    }

    private Process StartCli(string[] args)
    {
        var startInfo = new ProcessStartInfo(_fixture.CliExecutablePath)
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

        var process = new Process { StartInfo = startInfo };
        process.Start().Should().BeTrue("CLI 子进程应能启动");
        return process;
    }

    /// <summary>等待 journal 目录中出现任意一个 Succeeded 步骤（含 planId 尚未可知的首次运行）。</summary>
    private static async Task<bool> WaitForAnyStepSucceededAsync(string journalDirectory, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (Directory.Exists(journalDirectory))
            {
                foreach (var file in Directory.GetFiles(journalDirectory, "*.json"))
                {
                    try
                    {
                        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(file));
                        if (document.RootElement.TryGetProperty("steps", out var steps)
                            && steps.EnumerateObject().Any(
                                property => property.Value.TryGetProperty("status", out var status)
                                    && status.GetString() == "Succeeded"))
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
            }

            await Task.Delay(400);
        }

        return false;
    }

    /// <summary>读取证据目录 calls/*.json，解析每个成功远程调用的名称与结构化输出（payload）。</summary>
    private static List<(string Name, JsonElement Payload)> ReadCallRecords(string evidenceDir)
    {
        var payloads = new List<(string Name, JsonElement Payload)>();
        foreach (var file in Directory.GetFiles(Path.Combine(evidenceDir, "calls"), "*.json"))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            var root = document.RootElement;
            if (root.TryGetProperty("succeeded", out var succeeded)
                && succeeded.GetBoolean()
                && root.TryGetProperty("json", out var json)
                && json.ValueKind == JsonValueKind.String)
            {
                using var payload = JsonDocument.Parse(json.GetString()!);
                if (payload.RootElement.TryGetProperty("dryRun", out _))
                {
                    var name = root.TryGetProperty("name", out var nameProperty)
                        ? nameProperty.GetString() ?? string.Empty
                        : string.Empty;
                    payloads.Add((name, payload.RootElement.Clone()));
                }
            }
        }

        return payloads;
    }

    /// <summary>在证据目录中查找指定步骤的 details.snapshot（取第一个匹配文件）。</summary>
    private static JsonElement FindSnapshot(string evidenceDir, string stepName)
    {
        foreach (var file in Directory.GetFiles(Path.Combine(evidenceDir, "calls"), "*.json")
                     .OrderBy(static path => path, StringComparer.Ordinal))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            var root = document.RootElement;
            if (root.TryGetProperty("name", out var name)
                && name.GetString() == stepName
                && root.TryGetProperty("json", out var json)
                && json.ValueKind == JsonValueKind.String)
            {
                using var payload = JsonDocument.Parse(json.GetString()!);
                if (payload.RootElement.TryGetProperty("details", out var details)
                    && details.ValueKind == JsonValueKind.Object
                    && details.TryGetProperty("snapshot", out var snapshot))
                {
                    return snapshot.Clone();
                }
            }
        }

        throw new InvalidOperationException("证据中未找到步骤快照：" + stepName);
    }

    /// <summary>将快照归一化为可比较的键值集合（数组按名称排序，屏蔽顺序差异）。</summary>
    private static Dictionary<string, string?> ExtractSnapshot(JsonElement snapshot)
    {
        var locale = snapshot.GetProperty("locale");
        var power = snapshot.GetProperty("power");
        var shell = snapshot.GetProperty("shell");
        // 审计脚本升级后 hkcuLayout 携带注册表类型信息（{Type,Data} 对象）；新旧形态都按原始值比较。
        var hkcuLayout = shell.GetProperty("hkcuLayout");
        var services = snapshot.GetProperty("services").EnumerateArray()
            .Select(item => item.GetProperty("name").GetString() + "=" + item.GetProperty("start").GetString())
            .OrderBy(static text => text, StringComparer.Ordinal);
        var registry = snapshot.GetProperty("registryValues").EnumerateArray()
            .Select(item =>
            {
                var value = item.GetProperty("value");
                return item.GetProperty("id").GetString() + "=" +
                    (value.ValueKind == JsonValueKind.Null ? "<absent>" : value.GetString());
            })
            .OrderBy(static text => text, StringComparer.Ordinal);

        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["locale.systemLocale"] = locale.GetProperty("systemLocale").GetString(),
            ["locale.uiOverride"] = locale.GetProperty("uiOverride").GetString(),
            ["locale.homeLocation"] = locale.GetProperty("homeLocation").GetRawText(),
            ["locale.timezone"] = locale.GetProperty("timezone").GetString(),
            ["power.scheme"] = power.GetProperty("scheme").GetString(),
            ["shell.machineLayoutExists"] = shell.GetProperty("machineLayoutExists").GetRawText(),
            ["shell.hkcuLayout"] = hkcuLayout.ValueKind == JsonValueKind.Object
                ? hkcuLayout.GetProperty("Data").GetRawText()
                : hkcuLayout.GetRawText(),
            ["services"] = string.Join(";", services),
            ["registryValues"] = string.Join(";", registry),
            ["drivers.count"] = snapshot.GetProperty("drivers").GetProperty("count").GetRawText(),
            ["software.uninstallEntries"] = snapshot.GetProperty("software").GetProperty("uninstallEntries").GetRawText()
        };
    }
}
