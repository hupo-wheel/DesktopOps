using System.Globalization;
using System.Text;
using DesktopOps.Core.Unattend;
using DesktopOps.Infrastructure.Deployment;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class PostLogonScriptBuilderTests
{
    private static string Encode(string script)
        => "powershell.exe -NoProfile -ExecutionPolicy Bypass -EncodedCommand "
            + Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

    [Fact]
    public void Build_Externalizes_Heavy_Commands_In_Order_And_Returns_Only_Register()
    {
        var first = "$ErrorActionPreference = 'Continue'\nWrite-Output 'oem-step'\n";
        var second = "$ErrorActionPreference = 'Continue'\nWrite-Output 'optimize-step'\n";
        var commands = new[]
        {
            new FirstLogonCommandSpec("oem", Encode(first)),
            new FirstLogonCommandSpec("optimize", Encode(second))
        };

        var result = PostLogonScriptBuilder.Build(commands);

        result.RegisterCommand.Should().NotBeNull();
        result.RegisterCommand!.CommandLine.Should()
            .Contain(PostLogonConstants.InOsCoordinatorPath)
            .And.Contain("-Register")
            .And.NotContain("oem-step")
            .And.NotContain("EncodedCommand");
        result.Steps.Select(step => step.Description).Should().Equal("oem", "optimize");
        result.Steps.Select(step => step.FileName).Should().Equal(
            "desktopops-postlogon-step-001.ps1",
            "desktopops-postlogon-step-002.ps1");
        result.Scripts.Should().HaveCount(3);
        result.Scripts[0].FileName.Should().Be(PostLogonConstants.CoordinatorFileName);
        result.Scripts.Single(script => script.FileName == "desktopops-postlogon-step-001.ps1").Content.Should().Be(first);
        result.Scripts.Single(script => script.FileName == "desktopops-postlogon-step-002.ps1").Content.Should().Be(second);
    }

    [Fact]
    public void Build_Raw_Command_Is_Preserved_As_Step_Script()
    {
        var result = PostLogonScriptBuilder.Build(
            [new FirstLogonCommandSpec("raw", "powershell.exe -NoProfile -Command \"Write-Output raw\"")]);

        var step = result.Scripts.Single(script => script.FileName == "desktopops-postlogon-step-001.ps1");
        step.Content.Should().Contain("Write-Output raw");
    }

    [Fact]
    public void Build_With_No_Commands_Returns_Empty_And_No_Register()
    {
        var result = PostLogonScriptBuilder.Build([]);

        result.RegisterCommand.Should().BeNull();
        result.Scripts.Should().BeEmpty();
    }

    [Fact]
    public void Coordinator_Contains_Register_Xml_Lock_Resume_Uac_State_Reboot_And_SelfDelete()
    {
        var result = PostLogonScriptBuilder.Build(
            [new FirstLogonCommandSpec("step one's", Encode("Write-Output 'one'"))]);
        var script = result.Scripts[0].Content;

        script.Should()
            .Contain("param([switch]$Register, [switch]$Run)")
            .And.Contain("MultipleInstancesPolicy>IgnoreNew")
            .And.Contain("TimeTrigger")
            .And.Contain("LogonTrigger")
            .And.Contain("<Delay>PT25S</Delay>")
            .And.Contain("InteractiveToken")
            .And.Contain("HighestAvailable")
            .And.Contain("Limited")
            .And.Contain("ExecutionTimeLimit>PT0S")
            .And.Contain("postlogon.lock")
            .And.Contain("FileShare]::None")
            .And.Contain("state.json")
            .And.Contain("completedAtUtc")
            .And.Contain("-Verb RunAs")
            .And.Contain("uac-attempts.txt")
            .And.Contain("DesktopOpsPostLogon")
            .And.Contain("shutdown.exe")
            .And.Contain("/delete /f /tn")
            .And.Contain("desktopops-postlogon-step-001.ps1")
            .And.Contain("step one''s");
    }

    [Fact]
    public void StateStore_Tolerates_Empty_CompletedAt_And_Detects_Reboot_States()
    {
        using var workspace = new TestWorkspace();
        var store = new PostLogonStateStore(Path.Combine(workspace.Root, "state.json"));
        var runningJson = """
            {
              "schemaVersion": 1,
              "status": "Running",
              "currentStep": "optimize",
              "currentIndex": 2,
              "completedSteps": ["desktopops-postlogon-step-001.ps1"],
              "steps": [
                {
                  "index": 1,
                  "description": "oem",
                  "fileName": "desktopops-postlogon-step-001.ps1",
                  "status": "Completed",
                  "exitCode": 0,
                  "durationMs": 1200,
                  "error": null
                }
              ],
              "error": "",
              "updatedAtUtc": "2026-12-27T10:00:00.0000000+00:00",
              "completedAtUtc": ""
            }
            """;
        File.WriteAllText(store.StatePath, runningJson);
        var running = store.TryRead(out var error);
        error.Should().BeNull();
        running.Should().NotBeNull();
        running!.Status.Should().Be(PostLogonConstants.StatusRunning);
        running.CompletedAtUtc.Should().BeNull();
        PostLogonStateStore.IsUnfinished(running).Should().BeTrue();
        PostLogonStateStore.IsCompletedAwaitingReboot(running).Should().BeFalse();

        var awaiting = new PostLogonState
        {
            Status = PostLogonConstants.StatusCompleted,
            CompletedAtUtc = DateTimeOffset.UtcNow.AddHours(1)
        };
        PostLogonStateStore.IsCompletedAwaitingReboot(awaiting).Should().BeTrue();
        PostLogonStateStore.IsCompletedAfterReboot(awaiting).Should().BeFalse();

        var afterReboot = new PostLogonState
        {
            Status = PostLogonConstants.StatusCompleted,
            CompletedAtUtc = DateTimeOffset.UtcNow.AddYears(-1)
        };
        PostLogonStateStore.IsCompletedAfterReboot(afterReboot).Should().BeTrue();
        store.TryWrite(afterReboot, out error).Should().BeTrue();
        error.Should().BeNull();
        var roundTrip = store.TryRead(out error);
        roundTrip!.Status.Should().Be(PostLogonConstants.StatusCompleted);
        roundTrip.CompletedAtUtc.Should().NotBeNull();
    }

    [Fact]
    public void StateStore_InvalidJson_Returns_Null_With_Error()
    {
        using var workspace = new TestWorkspace();
        var store = new PostLogonStateStore(Path.Combine(workspace.Root, "state.json"));
        File.WriteAllText(store.StatePath, "{not-json");

        var state = store.TryRead(out var error);

        state.Should().BeNull();
        error.Should().NotBeNullOrWhiteSpace();
    }
}
