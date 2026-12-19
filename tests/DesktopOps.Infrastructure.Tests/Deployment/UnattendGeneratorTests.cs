using DesktopOps.Infrastructure.Deployment;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class UnattendGeneratorTests
{
    private static readonly StageExecutionOptions Mutating = new() { DryRun = false, AllowMutatingOperations = true };

    private static readonly StageExecutionOptions DryRun = new() { DryRun = true };

    [Fact]
    public async Task RunAsync_WithoutSource_WritesDefaultXml()
    {
        using var workspace = new TestWorkspace();
        var target = Path.Combine(workspace.Root, "Panther", "unattend.xml");

        var result = await UnattendGenerator.RunAsync(target, Mutating);

        result.Outcome.Should().Be(StageStepOutcome.Executed);
        var content = File.ReadAllText(target);
        content.Should().Contain("WORKGROUP");
        content.Should().Contain("China Standard Time");
    }

    [Fact]
    public async Task RunAsync_WithSource_CopiesContent()
    {
        using var workspace = new TestWorkspace();
        var source = workspace.CreateFile("src/unattend.xml", "<unattend>custom</unattend>");
        var target = Path.Combine(workspace.Root, "Panther", "unattend.xml");

        var result = await UnattendGenerator.RunAsync(target, Mutating, source);

        result.Outcome.Should().Be(StageStepOutcome.Executed);
        File.ReadAllText(target).Should().Be("<unattend>custom</unattend>");
    }

    [Fact]
    public async Task RunAsync_MissingSource_Fails()
    {
        using var workspace = new TestWorkspace();
        var target = Path.Combine(workspace.Root, "Panther", "unattend.xml");

        var result = await UnattendGenerator.RunAsync(
            target, Mutating, Path.Combine(workspace.Root, "absent.xml"));

        result.Outcome.Should().Be(StageStepOutcome.Failed);
        File.Exists(target).Should().BeFalse();
    }

    [Fact]
    public async Task RunAsync_DryRun_DoesNotWrite()
    {
        using var workspace = new TestWorkspace();
        var target = Path.Combine(workspace.Root, "Panther", "unattend.xml");

        var result = await UnattendGenerator.RunAsync(target, DryRun);

        result.Outcome.Should().Be(StageStepOutcome.Planned);
        File.Exists(target).Should().BeFalse();
    }
}
