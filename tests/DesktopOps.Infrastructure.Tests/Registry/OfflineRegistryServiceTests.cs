using DesktopOps.Core.Registry;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Registry;
using FluentAssertions;
using Moq;

namespace DesktopOps.Infrastructure.Tests.Registry;

public sealed class OfflineRegistryServiceTests
{
    private static RegistryValueSpec CreateSpec(
        string id = "item",
        string hive = RegistryHives.Software,
        string keyPath = @"Microsoft\Windows\CurrentVersion\OOBE",
        string valueName = "BypassNRO",
        string valueType = RegistryValueTypes.Dword,
        string valueData = "1",
        bool enabled = true)
        => new(id, enabled, "description", "Low", hive, keyPath, valueName, valueType, valueData);

    [Fact]
    public async Task Apply_DryRun_Default_Blocks_Without_Running_Processes()
    {
        using var workspace = new TestWorkspace();
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var service = new OfflineRegistryService(runner.Object);

        var result = await service.ApplyAsync(
            Path.Combine(workspace.Root, "offline"),
            [CreateSpec()],
            new OfflineRegistryOptions());

        result.Executed.Should().BeFalse();
        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be("Blocked: dry-run");
        result.Values.Should().BeEmpty();
        result.BackupDirectory.Should().BeNull();
        result.ScriptText.Should().Contain("reg.exe load");
        result.ScriptText.Should().Contain("reg.exe add");
        result.ScriptText.Should().Contain("reg.exe unload");
    }

    [Fact]
    public async Task Apply_Mutation_Without_AllowMutating_Is_Blocked()
    {
        using var workspace = new TestWorkspace();
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var service = new OfflineRegistryService(runner.Object);

        var result = await service.ApplyAsync(
            Path.Combine(workspace.Root, "offline"),
            [CreateSpec()],
            new OfflineRegistryOptions(DryRun: false, AllowMutating: false));

        result.Executed.Should().BeFalse();
        result.Message.Should().Be("Blocked: mutating operations not allowed");
    }

    [Fact]
    public async Task Apply_Excludes_Disabled_Items_From_Script()
    {
        using var workspace = new TestWorkspace();
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var service = new OfflineRegistryService(runner.Object);
        RegistryValueSpec enabledItem = CreateSpec(valueName: "EnabledValue");
        RegistryValueSpec disabledItem = CreateSpec(id: "off", valueName: "DisabledValue", enabled: false);

        var result = await service.ApplyAsync(
            Path.Combine(workspace.Root, "offline"),
            [enabledItem, disabledItem],
            new OfflineRegistryOptions());

        result.ScriptText.Should().Contain("EnabledValue");
        result.ScriptText.Should().NotContain("DisabledValue");
    }

    [Fact]
    public async Task Apply_Rejects_Invalid_Enabled_Item()
    {
        using var workspace = new TestWorkspace();
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var service = new OfflineRegistryService(runner.Object);

        var act = () => service.ApplyAsync(
            Path.Combine(workspace.Root, "offline"),
            [CreateSpec(hive: "HKLM")],
            new OfflineRegistryOptions());

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task Apply_Allowed_Without_Config_Directory_Throws()
    {
        using var workspace = new TestWorkspace();
        var offline = workspace.CreateDirectory("offline");
        var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
        var service = new OfflineRegistryService(runner.Object);

        var act = () => service.ApplyAsync(
            offline,
            [CreateSpec()],
            new OfflineRegistryOptions(DryRun: false, AllowMutating: true));

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*System32*config*");
    }

    [Fact]
    public async Task Apply_Reports_Item_Results_When_Load_Fails()
    {
        using var workspace = new TestWorkspace();
        var offline = workspace.CreateDirectory("offline");
        var config = workspace.CreateDirectory(Path.Combine("offline", "System32", "config"));
        File.WriteAllText(Path.Combine(config, "SOFTWARE"), "fake hive");
        var runner = new Mock<IProcessRunner>();
        runner.Setup(item => item.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProcessResult(5, string.Empty, "load failed", TimeSpan.FromMilliseconds(1)));
        var service = new OfflineRegistryService(runner.Object);

        var result = await service.ApplyAsync(
            offline,
            [CreateSpec()],
            new OfflineRegistryOptions(DryRun: false, AllowMutating: true));

        result.Executed.Should().BeTrue();
        result.Succeeded.Should().BeFalse();
        result.Values.Should().ContainSingle();
        result.Values[0].ExitCode.Should().Be(5);
        result.BackupDirectory.Should().NotBeNull();
        Directory.Exists(result.BackupDirectory).Should().BeTrue();
    }
}
