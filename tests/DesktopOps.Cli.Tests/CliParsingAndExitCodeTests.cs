using DesktopOps.Cli;
using DesktopOps.Cli.Commands;
using DesktopOps.Infrastructure.Pe.Guided;
using FluentAssertions;
using Xunit;

namespace DesktopOps.Cli.Tests;

[CollectionDefinition("Console", DisableParallelization = true)]
public sealed class ConsoleCollectionDefinition
{
}

[Collection("Console")]
public sealed class CliParsingAndExitCodeTests
{
    private static readonly string[] SampleArgs = ["--target", "192.0.2.10", "--dry-run", "--Count", "12"];
    private static readonly string[] BareArgs = ["positional"];

    [Fact]
    public void CommandOptions_Parses_Flags_Values_And_Rejects_Bare_Arguments()
    {
        var parsed = CommandOptions.Parse(SampleArgs);
        parsed.Get("target").Should().Be("192.0.2.10");
        parsed.Get("DRY-RUN").Should().Be("true");
        parsed.GetInt("count", 5).Should().Be(12);

        var bare = () => CommandOptions.Parse(BareArgs);
        bare.Should().Throw<UsageException>().WithMessage("*未知参数*");
        var require = () => parsed.Require("missing");
        require.Should().Throw<UsageException>().WithMessage("*missing*");
        var badInt = () => parsed.GetInt("target", 0);
        badInt.Should().Throw<UsageException>();
    }

    [Theory]
    [InlineData(new string[0], 2)]
    [InlineData(new[] { "help" }, 0)]
    [InlineData(new[] { "unknown-command" }, 2)]
    [InlineData(new[] { "cleanup", "bogus" }, 2)]
    [InlineData(new[] { "cleanup", "scan", "positional" }, 2)]
    [InlineData(new[] { "deploy", "bcd-authorize" }, 2)]
    public async Task RunAsync_Returns_Expected_Exit_Codes(string[] args, int expected)
    {
        var (exitCode, _) = await RunCapturedAsync(args);
        exitCode.Should().Be(expected);
    }

    [Fact]
    public async Task Help_Lists_BcdAuthorize_Command()
    {
        var (exitCode, output) = await RunCapturedAsync(["help"]);

        exitCode.Should().Be(0);
        output.Should().Contain("deploy bcd-authorize");
        output.Should().Contain("BCDSIG-v1");
    }

    [Fact]
    public async Task BcdAuthorize_Rejects_Missing_Plan_File()
    {
        var missing = Path.Combine(Path.GetTempPath(), "DesktopOps.Tests", Guid.NewGuid().ToString("N"), "deploy-plan.json");

        var (exitCode, output) = await RunCapturedAsync(["deploy", "bcd-authorize", "--plan", missing]);

        exitCode.Should().Be(2);
        output.Should().Contain("计划文件不存在");
    }

    [Fact]
    public async Task BcdAuthorize_Rejects_Probe_Plan_Without_CNG()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "DesktopOps.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            var plan = new PeGuidedPlan
            {
                Mode = PeGuidedMode.Probe,
                DiskNumber = 0,
                WindowsPartitionNumber = 3,
                EspPartitionNumber = 1,
                WindowsCapacityGb = 63,
                Discriminator = "WINDOWS",
                InstallIndex = 2
            };
            var planPath = PeGuidedPlanStore.Save(plan, workspace);

            var (exitCode, output) = await RunCapturedAsync(["deploy", "bcd-authorize", "--plan", planPath]);

            exitCode.Should().Be(2);
            output.Should().Contain("不需要 BCD 授权信封");
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, false, true, 1, true)]
    [InlineData(false, false, true, 0, false)]
    [InlineData(true, false, true, 1, false)]
    [InlineData(false, true, true, 1, false)]
    [InlineData(false, false, false, 1, false)]
    public void BcdAuthorize_Interactive_Requires_Visible_Desktop(
        bool inputRedirected,
        bool outputRedirected,
        bool userInteractive,
        int sessionId,
        bool expected)
    {
        BcdApprovalCli.IsInteractiveConsole(inputRedirected, outputRedirected, userInteractive, sessionId)
            .Should().Be(expected);
    }

    private static async Task<(int ExitCode, string Output)> RunCapturedAsync(string[] args)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        try
        {
            using var writer = new StringWriter();
            Console.SetOut(writer);
            Console.SetError(writer);
            var exitCode = await Program.RunAsync(args);
            return (exitCode, writer.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }
}
