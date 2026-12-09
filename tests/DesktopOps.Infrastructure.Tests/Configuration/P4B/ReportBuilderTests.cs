using System.Text.Json;
using DesktopOps.Infrastructure.Configuration.P4B;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Configuration.P4B;

public sealed class ReportBuilderTests
{
    private static readonly JsonSerializerOptions CallWriteOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    [Fact]
    public void Build_Computes_Summary_And_Diff()
    {
        using var workspace = new TestWorkspace();
        var calls = workspace.CreateDirectory("calls");
        WriteCall(calls, "B00-audit-pre-001.json", "B00-audit-pre", Succeeded: true, JsonSerializer.Serialize(new
        {
            stepId = "B00-audit-pre",
            dryRun = false,
            changes = Array.Empty<object>(),
            skipped = Array.Empty<object>(),
            verified = true,
            wouldChange = false,
            rebootRequired = false,
            details = new
            {
                snapshot = new
                {
                    locale = new { timezone = "UTC", systemLocale = "en-US" },
                    power = new { scheme = "平衡" },
                    services = new[] { new { name = "DiagTrack", start = "auto" } },
                    features = Array.Empty<object>(),
                    registryValues = new[] { new { id = "allow-telemetry", value = (string?)null } }
                }
            }
        }));
        WriteCall(calls, "B21-timezone-002.json", "B21-timezone", Succeeded: true, JsonSerializer.Serialize(new
        {
            stepId = "B21-timezone",
            dryRun = false,
            changes = new[] { new { target = "timezone", current = "UTC", desired = "China Standard Time", action = "set" } },
            skipped = Array.Empty<object>(),
            verified = true,
            wouldChange = true,
            rebootRequired = false,
            details = (object?)null
        }));
        WriteCall(calls, "B91-audit-post-003.json", "B91-audit-post", Succeeded: true, JsonSerializer.Serialize(new
        {
            stepId = "B91-audit-post",
            dryRun = false,
            changes = Array.Empty<object>(),
            skipped = Array.Empty<object>(),
            verified = true,
            wouldChange = false,
            rebootRequired = false,
            details = new
            {
                snapshot = new
                {
                    locale = new { timezone = "China Standard Time", systemLocale = "en-US" },
                    power = new { scheme = "平衡" },
                    services = new[] { new { name = "DiagTrack", start = "disabled" } },
                    features = Array.Empty<object>(),
                    registryValues = new[] { new { id = "allow-telemetry", value = "1" } }
                }
            }
        }));

        var journal = workspace.CreateFile("journal.json", """
        {"planId":"p","steps":{"B21-timezone":{"stepId":"B21-timezone","status":"Succeeded","startedAt":"2026-01-01T00:00:00+00:00","completedAt":"2026-01-01T00:00:01+00:00","attempts":1,"message":"ok"}}}
        """);

        var (jsonPath, htmlPath, model) = P4BReportBuilder.Build(
            workspace.Root,
            "p4b-baseline",
            "baseline",
            "172.16.20.10",
            dryRun: false,
            journal);

        File.Exists(jsonPath).Should().BeTrue();
        File.Exists(htmlPath).Should().BeTrue();
        model.Summary.Calls.Should().Be(3);
        model.Summary.Changes.Should().Be(1);
        model.Diff.Should().Contain(diff => diff.Item == "locale.timezone" && diff.Before == "UTC" && diff.After == "China Standard Time");
        model.Diff.Should().Contain(diff => diff.Area == "服务" && diff.Item == "DiagTrack" && diff.Before == "auto" && diff.After == "disabled");
        model.Diff.Should().Contain(diff => diff.Area == "注册表" && diff.Item == "allow-telemetry");
        model.Journal.Succeeded.Should().Be(1);
        File.ReadAllText(htmlPath).Should().Contain("P4-B 配置报告");
    }

    [Fact]
    public void Build_Escapes_Html_And_Handles_Empty_Evidence()
    {
        using var workspace = new TestWorkspace();

        var (_, htmlPath, model) = P4BReportBuilder.Build(
            workspace.Root,
            "<script>alert(1)</script>",
            "baseline",
            "host",
            dryRun: true,
            journalPath: null);

        model.Summary.Calls.Should().Be(0);
        var html = File.ReadAllText(htmlPath);
        html.Should().NotContain("<script>alert(1)</script>");
        html.Should().Contain("&lt;script&gt;");
    }

    private static void WriteCall(string directory, string fileName, string name, bool Succeeded, string json)
    {
        var record = new P4BCallRecord
        {
            Name = name,
            Target = "172.16.20.10:5985",
            ScriptSha256 = new string('0', 64),
            ScriptLength = 100,
            StartedAtUtc = DateTimeOffset.UtcNow,
            DurationMs = 120,
            ExitCode = Succeeded ? 0 : 1,
            Attempts = 1,
            Succeeded = Succeeded,
            Json = json
        };
        File.WriteAllText(
            Path.Combine(directory, fileName),
            JsonSerializer.Serialize(record, CallWriteOptions));
    }
}
