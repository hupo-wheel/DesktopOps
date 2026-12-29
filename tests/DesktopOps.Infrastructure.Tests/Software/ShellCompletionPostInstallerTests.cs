using System.ComponentModel;
using DesktopOps.Infrastructure.Processes;
using DesktopOps.Infrastructure.Software;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Software;

public sealed class ShellCompletionPostInstallerTests
{
    private static readonly string[] PipCompletionArgs = ["-m", "pip", "completion", "--powershell"];
    private static readonly string[] UvCompletionArgs = ["generate-shell-completion", "powershell"];
    private static readonly string[] WwCompletionArgs = ["--show-completion", "powershell"];

    [Fact]
    public async Task Apply_Writes_ZshStyle_Profile_And_Generates_Tool_Scripts_Idempotently()
    {
        using var workspace = new TestWorkspace();
        var profileDirectory = workspace.CreateDirectory("PowerShell");
        var profilePath = Path.Combine(profileDirectory, "Profile.ps1");
        File.WriteAllText(profilePath, "Set-Alias ll Get-ChildItem\r\n");
        var runner = new FakeProcessRunner(request =>
        {
            if (request.Arguments.Contains("Get-ExecutionPolicy"))
            {
                return new ProcessResult(0, "RemoteSigned", string.Empty, TimeSpan.Zero);
            }

            if (request.Arguments.SequenceEqual(PipCompletionArgs))
            {
                return new ProcessResult(0, "# pip powershell completion start", string.Empty, TimeSpan.Zero);
            }

            if (request.Arguments.SequenceEqual(UvCompletionArgs))
            {
                return new ProcessResult(0, "Register-ArgumentCompleter -Native -CommandName 'uv' { }", string.Empty, TimeSpan.Zero);
            }

            if (request.Arguments.SequenceEqual(WwCompletionArgs))
            {
                return new ProcessResult(0, "Register-ArgumentCompleter -Native -CommandName 'ww' { }", string.Empty, TimeSpan.Zero);
            }

            return new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero);
        });
        var installer = new ShellCompletionPostInstaller(runner, profileDirectory);
        var definition = new PwshCompletionDefinition
        {
            ZshStyle = true,
            Tools = ["uv", "pip", "ww"]
        };

        var first = await installer.ApplyAsync(definition);
        var second = await installer.ApplyAsync(definition);

        var profile = File.ReadAllText(profilePath);
        profile.Should().Contain("Set-Alias ll Get-ChildItem");
        CountOccurrences(profile, ShellCompletionPostInstaller.ManagedBlockStart).Should().Be(1);
        CountOccurrences(profile, ShellCompletionPostInstaller.ManagedBlockEnd).Should().Be(1);
        profile.Should().Contain("Set-PSReadLineKeyHandler -Key Tab -Function MenuComplete");
        profile.Should().Contain("Set-PSReadLineKeyHandler -Key UpArrow -Function HistorySearchBackward");
        profile.Should().Contain("Set-PSReadLineOption -PredictionSource History -PredictionViewStyle ListView");
        profile.Should().Contain("completions");

        var completionsDirectory = Path.Combine(profileDirectory, "completions");
        File.Exists(Path.Combine(completionsDirectory, "uv.ps1")).Should().BeTrue();
        File.Exists(Path.Combine(completionsDirectory, "pip.ps1")).Should().BeTrue();
        File.Exists(Path.Combine(completionsDirectory, "ww.ps1")).Should().BeTrue();
        File.ReadAllText(Path.Combine(completionsDirectory, "uv.ps1")).Should().Contain("CommandName 'uv'");

        first.Message.Should().Contain("已写入 pwsh 的 PSReadLine zsh 风格配置");
        first.Message.Should().Contain("uv、pip、ww");
        first.RequiresExecutionPolicyHint.Should().BeFalse();
        second.WrittenFiles.Should().Contain(profilePath);
        second.WrittenFiles.Should().Contain(Path.Combine(completionsDirectory, "uv.ps1"));
        second.RequiresExecutionPolicyHint.Should().BeFalse();
    }

    [Fact]
    public async Task Apply_Degrades_Tool_Failures_And_Hints_Restricted_ExecutionPolicy()
    {
        using var workspace = new TestWorkspace();
        var profileDirectory = workspace.CreateDirectory("PowerShell");
        var runner = new FakeProcessRunner(request =>
        {
            if (request.Arguments.Contains("Get-ExecutionPolicy"))
            {
                return new ProcessResult(0, "Restricted", string.Empty, TimeSpan.Zero);
            }

            if (request.Arguments.SequenceEqual(WwCompletionArgs) || request.Environment?.ContainsKey("_WW_COMPLETE") == true)
            {
                throw new Win32Exception("The system cannot find the file specified");
            }

            if (request.Arguments.SequenceEqual(PipCompletionArgs))
            {
                return new ProcessResult(1, string.Empty, "unsupported", TimeSpan.Zero);
            }

            return new ProcessResult(0, "Register-ArgumentCompleter -Native -CommandName 'uv' { }", string.Empty, TimeSpan.Zero);
        });
        var installer = new ShellCompletionPostInstaller(runner, profileDirectory);

        var outcome = await installer.ApplyAsync(new PwshCompletionDefinition
        {
            ZshStyle = true,
            Tools = ["uv", "pip", "ww"]
        });

        outcome.RequiresExecutionPolicyHint.Should().BeTrue();
        outcome.Message.Should().Contain("Restricted");
        outcome.Message.Should().Contain("Set-ExecutionPolicy -Scope CurrentUser RemoteSigned");
        outcome.Message.Should().Contain("未完成");
        outcome.Message.Should().Contain("pip");
        outcome.Message.Should().Contain("ww");
        var completionsDirectory = Path.Combine(profileDirectory, "completions");
        File.Exists(Path.Combine(completionsDirectory, "uv.ps1")).Should().BeTrue();
        File.Exists(Path.Combine(completionsDirectory, "pip.ps1")).Should().BeFalse();
        File.Exists(Path.Combine(completionsDirectory, "ww.ps1")).Should().BeFalse();
        File.ReadAllText(Path.Combine(profileDirectory, "Profile.ps1")).Should().Contain("Set-PSReadLineOption");
    }

    [Fact]
    public async Task Apply_Falls_Back_To_Completion_Environment_For_Typer_Ww()
    {
        using var workspace = new TestWorkspace();
        var profileDirectory = workspace.CreateDirectory("PowerShell");
        var runner = new FakeProcessRunner(request =>
        {
            if (request.Arguments.Contains("--show-completion"))
            {
                return new ProcessResult(1, string.Empty, "Shell  not supported.", TimeSpan.Zero);
            }

            if (request.Environment?.GetValueOrDefault("_WW_COMPLETE") == "source_powershell")
            {
                return new ProcessResult(0, "Register-ArgumentCompleter -Native -CommandName 'ww' -ScriptBlock { }", string.Empty, TimeSpan.Zero);
            }

            return new ProcessResult(1, string.Empty, "unexpected", TimeSpan.Zero);
        });
        var installer = new ShellCompletionPostInstaller(runner, profileDirectory);

        var outcome = await installer.ApplyAsync(new PwshCompletionDefinition { Tools = ["ww"] });

        outcome.Message.Should().Contain("ww");
        outcome.Message.Should().NotContain("未完成");
        var scriptPath = Path.Combine(profileDirectory, "completions", "ww.ps1");
        File.Exists(scriptPath).Should().BeTrue();
        File.ReadAllText(scriptPath).Should().Contain("CommandName 'ww'");
        runner.Requests.Should().Contain(request => request.Environment != null && request.Environment.ContainsKey("_WW_COMPLETE"));
    }

    [Fact]
    public async Task Apply_Does_Not_Append_Duplicate_When_Managed_Marker_Is_Malformed()
    {
        using var workspace = new TestWorkspace();
        var profileDirectory = workspace.CreateDirectory("PowerShell");
        var profilePath = Path.Combine(profileDirectory, "Profile.ps1");
        var original = "Set-Alias ll Get-ChildItem\r\n" + ShellCompletionPostInstaller.ManagedBlockStart + "\r\n";
        File.WriteAllText(profilePath, original);
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        var installer = new ShellCompletionPostInstaller(runner, profileDirectory);

        var outcome = await installer.ApplyAsync(new PwshCompletionDefinition { ZshStyle = true });

        outcome.Message.Should().Contain("未完成");
        outcome.Message.Should().Contain("受管区块标记异常");
        File.ReadAllText(profilePath).Should().Be(original);
        CountOccurrences(File.ReadAllText(profilePath), ShellCompletionPostInstaller.ManagedBlockStart).Should().Be(1);
    }

    [Fact]
    public async Task Apply_Backs_Up_Existing_Profile_Before_Replacing()
    {
        using var workspace = new TestWorkspace();
        var profileDirectory = workspace.CreateDirectory("PowerShell");
        var profilePath = Path.Combine(profileDirectory, "Profile.ps1");
        File.WriteAllText(profilePath, "Set-Alias ll Get-ChildItem\r\n");
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero));
        var installer = new ShellCompletionPostInstaller(runner, profileDirectory);

        await installer.ApplyAsync(new PwshCompletionDefinition { ZshStyle = true });

        var backupPath = profilePath + ".desktopops.bak";
        File.Exists(backupPath).Should().BeTrue();
        File.ReadAllText(backupPath).Should().Contain("Set-Alias ll Get-ChildItem");
        File.ReadAllText(profilePath).Should().Contain(ShellCompletionPostInstaller.ManagedBlockStart);
    }

    [Fact]
    public async Task Apply_Without_ZshStyle_Does_Not_Write_PSReadLine_Block()
    {
        using var workspace = new TestWorkspace();
        var profileDirectory = workspace.CreateDirectory("PowerShell");
        var runner = new FakeProcessRunner(_ => new ProcessResult(0, "Register-ArgumentCompleter -Native -CommandName 'uv' { }", string.Empty, TimeSpan.Zero));
        var installer = new ShellCompletionPostInstaller(runner, profileDirectory);

        var outcome = await installer.ApplyAsync(new PwshCompletionDefinition { Tools = ["uv"] });

        outcome.RequiresExecutionPolicyHint.Should().BeFalse();
        var profile = File.ReadAllText(Path.Combine(profileDirectory, "Profile.ps1"));
        profile.Should().Contain(ShellCompletionPostInstaller.ManagedBlockStart);
        profile.Should().Contain("completions");
        profile.Should().NotContain("Set-PSReadLineOption");
        profile.Should().NotContain("PSReadLine");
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

    private sealed class FakeProcessRunner : IProcessRunner
    {
        private readonly Func<ProcessRequest, ProcessResult> _func;

        public FakeProcessRunner(Func<ProcessRequest, ProcessResult> func) => _func = func;

        public List<ProcessRequest> Requests { get; } = [];

        public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(_func(request));
        }
    }
}
