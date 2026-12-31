using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DesktopOps.Infrastructure.Debloat;
using DesktopOps.Infrastructure.Manifests.Debloat;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Debloat;

public sealed class DebloatScriptBuilderTests
{
    private static readonly string EncodedPrefix =
        "powershell.exe -NoProfile -ExecutionPolicy Bypass -EncodedCommand ";

    [Fact]
    public void EncodeCommand_RoundTrips()
    {
        const string script = "$x = 'ASCII payload'; Write-Output $x";

        var commandLine = DebloatScriptBuilder.EncodeCommand(script);

        commandLine.Should().StartWith(EncodedPrefix);
        var decoded = Encoding.Unicode.GetString(
            Convert.FromBase64String(commandLine[EncodedPrefix.Length..]));
        decoded.Should().Be(script);
    }

    [Fact]
    public void BuildFirstLogonCommands_RepositoryManifests_AllFit()
    {
        var commands = DebloatScriptBuilder.BuildFirstLogonCommands(LoadSet());

        commands.Should().NotBeEmpty();
        commands.Should().OnlyContain(command =>
            command.CommandLine.StartsWith(EncodedPrefix, StringComparison.Ordinal)
            && command.CommandLine.Length <= DebloatScriptBuilder.MaxCommandLineLength);
        commands.Should().Contain(command => command.Description == "DesktopOps debloat debloat-optimize");
        commands.Should().Contain(command =>
            command.Description.Contains("debloat-defender-stage-", StringComparison.Ordinal));
        commands.Should().Contain(command => command.Description == "DesktopOps debloat debloat-defender-run");
    }

    [Fact]
    public void FirstLogonCommands_Appx_And_Optimize_Use_Staged_SystemTasks()
    {
        var commands = DebloatScriptBuilder.BuildFirstLogonCommands(LoadSet());
        var appx = commands.Where(command => command.Description.Contains("debloat-appx-01", StringComparison.Ordinal)).ToList();
        var optimize = commands.Where(command => command.Description.Contains("debloat-optimize", StringComparison.Ordinal)).ToList();

        commands.Should().OnlyContain(command =>
            command.CommandLine.Length <= DebloatScriptBuilder.MaxCommandLineLength);
        appx.Should().NotBeEmpty();
        appx.Should().Contain(command => command.Description.EndsWith("debloat-appx-01", StringComparison.Ordinal));
        appx.Should().Contain(command => command.Description.Contains("-stage-", StringComparison.Ordinal));
        optimize.Should().Contain(command => command.Description == "DesktopOps debloat debloat-optimize");
        optimize.Should().Contain(command => command.Description.Contains("-stage-", StringComparison.Ordinal));

        var appxRun = DecodeCommandLine(appx.Single(command =>
            command.Description.EndsWith("debloat-appx-01", StringComparison.Ordinal)).CommandLine);
        appxRun.Should().Contain("Invoke-SystemTaskPhase $null 'debloat-appx-01'");
        appxRun.Should().Contain("system-task");
        appxRun.Should().Contain("debloat-appx-01-phase.ps1");
        appxRun.Should().Contain("/RU SYSTEM");
        ReadPayload(appxRun).GetProperty("summaryPath").GetString()
            .Should().Be(@"C:\ProgramData\DesktopOps\debloat\appx-summary.json");
        appxRun.Should().Contain("remainingProvisioned");
        foreach (var stage in appx.Where(command => command.Description.Contains("-stage-", StringComparison.Ordinal)))
        {
            var script = DecodeCommandLine(stage.CommandLine);
            script.Should().Contain("debloat-appx-01-phase.ps1");
            script.Should().Contain("FromBase64String");
        }

        var optimizeRun = DecodeCommandLine(optimize.Single(command =>
            command.Description == "DesktopOps debloat debloat-optimize").CommandLine);
        optimizeRun.Should().Contain("Invoke-SystemTaskPhase $null 'debloat-optimize'");
        optimizeRun.Should().Contain("debloat-optimize-phase.ps1");
        optimizeRun.Should().Contain("/RU SYSTEM");
        ReadPayload(optimizeRun).GetProperty("summaryPath").GetString()
            .Should().Be(@"C:\ProgramData\DesktopOps\debloat\optimize-summary.json");
    }

    [Fact]
    public void FirstLogonCommands_ExplicitEmptySelection_ProducesNoCommands()
    {
        var empty = DebloatCatalog.Apply(
            LoadSet(),
            new DebloatSelection(false, [], false, [], false, []));

        var commands = DebloatScriptBuilder.BuildFirstLogonCommands(empty);

        commands.Should().BeEmpty();
    }

    [Fact]
    public void AppxPhases_Cover_Every_Remove_Target()
    {
        var set = LoadSet();
        var phases = DebloatScriptBuilder.BuildPhases(set, dryRun: true)
            .Where(phase => phase.StepId.StartsWith("debloat-appx-", StringComparison.Ordinal))
            .ToList();

        phases.Should().NotBeEmpty();
        phases.Select(phase => phase.StepId).Should().BeInAscendingOrder();
        var targets = phases
            .SelectMany(phase => ReadPayload(phase.Script).GetProperty("targets")
                .EnumerateArray()
                .Select(item => item.GetString())
                .ToList())
            .ToList();
        targets.Should().BeEquivalentTo(
            set.AppxSelection.Packages
                .Where(package => package.Remove == true)
                .Select(package => package.Name));
        phases.Should().OnlyContain(phase =>
            DebloatScriptBuilder.EncodeCommand(phase.Script).Length <= DebloatScriptBuilder.MaxCommandLineLength);
    }

    [Fact]
    public void AppxPayload_Contains_Protected_Names()
    {
        var set = LoadSet();
        var phase = DebloatScriptBuilder.BuildPhases(set, dryRun: true)
            .First(candidate => candidate.StepId.StartsWith("debloat-appx-", StringComparison.Ordinal));

        var protectedNames = ReadPayload(phase.Script).GetProperty("protectedNames")
            .EnumerateArray()
            .Select(item => item.GetString())
            .ToList();

        protectedNames.Should().BeEquivalentTo(set.AppxSelection.Protected);
    }

    [Fact]
    public void AppxWingetHardProtection_OverridesTamperedRemoveFlagAndEmptyProtected()
    {
        var set = LoadSet();
        set.AppxSelection.Protected = [];
        set.AppxSelection.Packages =
        [
            new AppxPackageSelection { Name = "Microsoft.DesktopAppInstaller", Remove = true },
            new AppxPackageSelection { Name = "Microsoft.BingWeather", Remove = true }
        ];

        var phases = DebloatScriptBuilder.BuildPhases(set, dryRun: true)
            .Where(phase => phase.StepId.StartsWith("debloat-appx-", StringComparison.Ordinal))
            .ToList();

        phases.Should().NotBeEmpty();
        foreach (var phase in phases)
        {
            var payload = ReadPayload(phase.Script);
            payload.GetProperty("protectedNames").EnumerateArray()
                .Select(item => item.GetString()).Should().Contain("Microsoft.DesktopAppInstaller");
            payload.GetProperty("targets").EnumerateArray()
                .Select(item => item.GetString()).Should().NotContain("Microsoft.DesktopAppInstaller")
                .And.Contain("Microsoft.BingWeather");
            payload.GetProperty("allTargets").EnumerateArray()
                .Select(item => item.GetString()).Should().NotContain("Microsoft.DesktopAppInstaller");
            phase.Script.Should().Contain("protected-inner-guard");
        }
    }

    [Fact]
    public void AppxWingetHardProtection_OnlyProtectedTargetProducesNoAppxRemovalPhases()
    {
        var set = LoadSet();
        set.AppxSelection.Protected = [];
        set.AppxSelection.Packages =
        [
            new AppxPackageSelection { Name = "Microsoft.DesktopAppInstaller", Remove = true }
        ];

        DebloatScriptBuilder.BuildPhases(set, dryRun: false)
            .Where(phase => phase.StepId.StartsWith("debloat-appx-", StringComparison.Ordinal))
            .Should().BeEmpty();

        DebloatScriptBuilder.BuildFirstLogonCommands(set)
            .Where(command => command.Description.Contains("debloat-appx", StringComparison.Ordinal))
            .Should().BeEmpty();
    }

    [Fact]
    public void AppxWingetHardProtection_MatchesCaseInsensitiveNames()
    {
        var set = LoadSet();
        set.AppxSelection.Protected = [];
        set.AppxSelection.Packages =
        [
            new AppxPackageSelection { Name = "microsoft.desktopappinstaller", Remove = true }
        ];

        DebloatScriptBuilder.BuildPhases(set, dryRun: false)
            .Where(phase => phase.StepId.StartsWith("debloat-appx-", StringComparison.Ordinal))
            .Should().BeEmpty();
    }

    [Fact]
    public void DryRun_Flips_Embedded_Payload()
    {
        var set = LoadSet();
        var dryRun = DebloatScriptBuilder.BuildPhases(set, dryRun: true)
            .First(phase => phase.StepId == "debloat-optimize");
        var real = DebloatScriptBuilder.BuildPhases(set, dryRun: false)
            .First(phase => phase.StepId == "debloat-optimize");

        ReadPayload(dryRun.Script).GetProperty("dryRun").GetBoolean().Should().BeTrue();
        ReadPayload(real.Script).GetProperty("dryRun").GetBoolean().Should().BeFalse();
        dryRun.DryRun.Should().BeTrue();
        real.DryRun.Should().BeFalse();
    }

    [Fact]
    public void OptimizePhase_Carries_Registry_And_Tasks_But_Not_Defender_Services()
    {
        var set = LoadSet();
        var phase = DebloatScriptBuilder.BuildPhases(set, dryRun: true)
            .Single(candidate => candidate.StepId == "debloat-optimize");

        var payload = ReadPayload(phase.Script);
        payload.GetProperty("registryValues").GetArrayLength()
            .Should().Be(set.Optimizations.RegistryValues.Count);
        payload.GetProperty("scheduledTasks").GetArrayLength()
            .Should().Be(set.Optimizations.ScheduledTasks.Count);
        payload.TryGetProperty("services", out _).Should().BeFalse();
        phase.Script.Should().NotContain("WinDefend");
    }

    [Fact]
    public void DefenderPhase_Embeds_SystemTask_With_Admin_Fallback()
    {
        var set = LoadSet();
        var phase = DebloatScriptBuilder.BuildPhases(set, dryRun: false)
            .Single(candidate => candidate.StepId == "debloat-defender");

        phase.Script.Should().Contain("Invoke-DefenderSystemTask");
        phase.Script.Should().Contain("schtasks.exe /Create");
        phase.Script.Should().Contain("/RU SYSTEM");
        phase.Script.Should().Contain("-phase.ps1");
        phase.Script.Should().Contain("admin-fallback");
        phase.RebootRequired.Should().BeTrue();
    }

    [Fact]
    public void AllScripts_Are_Ascii_And_Log_To_FirstLogon_File()
    {
        var set = LoadSet();
        var phases = DebloatScriptBuilder.BuildPhases(set, dryRun: false);
        var firstLogon = DebloatScriptBuilder.BuildFirstLogonCommands(set);

        foreach (var phase in phases)
        {
            phase.Script.Should().Match(value => value.All(character => character < 128), "脚本必须为纯 ASCII");
            phase.Script.Should().Contain("first-logon.log");
        }

        foreach (var command in firstLogon)
        {
            var script = DecodeCommandLine(command.CommandLine);
            script.Should().Match(value => value.All(character => character < 128), "脚本必须为纯 ASCII");
            if (!command.Description.Contains("defender-stage", StringComparison.Ordinal)
                && !command.Description.Contains("-stage-", StringComparison.Ordinal))
            {
                script.Should().Contain("first-logon.log");
            }
        }
    }

    [Fact]
    public void AppxScript_Guards_Protected_And_NonRemovable_Packages()
    {
        var phase = DebloatScriptBuilder.BuildPhases(LoadSet(), dryRun: true)
            .First(candidate => candidate.StepId.StartsWith("debloat-appx-", StringComparison.Ordinal));

        phase.Script.Should().Contain("protected-package-kind");
        phase.Script.Should().Contain("NonRemovable");
        phase.Script.Should().Contain("Remove-AppxProvisionedPackage");
        phase.Script.Should().Contain("remainingProvisioned");
    }

    [Fact]
    public void NativeCommands_Run_Under_Invoke_Native_Wrapper()
    {
        var set = LoadSet();
        var phases = DebloatScriptBuilder.BuildPhases(set, dryRun: true)
            .Concat(DebloatScriptBuilder.BuildPhases(set, dryRun: false));
        var firstLogonScripts = DebloatScriptBuilder.BuildFirstLogonCommands(set)
            .Where(command => !command.Description.Contains("-stage-", StringComparison.Ordinal))
            .Select(command => DecodeCommandLine(command.CommandLine));

        foreach (var script in phases.Select(phase => phase.Script).Concat(firstLogonScripts))
        {
            script.Should().NotMatchRegex(
                @"(?m)^\s*& (reg|sc|schtasks)\.exe",
                "EAP=Stop 下原生 stderr 重定向会抛 NativeCommandError，必须经 Invoke-Native 包装");
            if (!script.Contains("defender-stage", StringComparison.Ordinal))
            {
                script.Should().Contain("function Invoke-Native");
            }
        }
    }

    [Fact]
    public void RealRemoteAppxPhase_Uses_SystemTask_While_DryRun_Does_Not()
    {
        var set = LoadSet();
        var real = DebloatScriptBuilder.BuildPhases(set, dryRun: false)
            .First(phase => phase.StepId.StartsWith("debloat-appx-", StringComparison.Ordinal));
        var dry = DebloatScriptBuilder.BuildPhases(set, dryRun: true)
            .First(phase => phase.StepId.StartsWith("debloat-appx-", StringComparison.Ordinal));

        real.Script.Should().Contain("Invoke-SystemTaskPhase $innerScript 'debloat-appx-");
        real.Script.Should().Contain("/RU SYSTEM");
        dry.Script.Should().NotContain("Invoke-SystemTaskPhase $innerScript");
        dry.Script.Should().NotContain("system-task");

        var realOptimize = DebloatScriptBuilder.BuildPhases(set, dryRun: false)
            .Single(phase => phase.StepId == "debloat-optimize");
        var dryOptimize = DebloatScriptBuilder.BuildPhases(set, dryRun: true)
            .Single(phase => phase.StepId == "debloat-optimize");
        realOptimize.Script.Should().Contain("Invoke-SystemTaskPhase $innerScript 'debloat-optimize'");
        dryOptimize.Script.Should().NotContain("Invoke-SystemTaskPhase $innerScript");
    }

    [Fact]
    public void AppxPayload_Contains_All_Targets_For_Dependency_Pruning()
    {
        var set = LoadSet();
        var expectedAll = set.AppxSelection.Packages
            .Where(package => package.Remove == true)
            .Select(package => package.Name)
            .ToList();
        var phase = DebloatScriptBuilder.BuildPhases(set, dryRun: true)
            .First(candidate => candidate.StepId.StartsWith("debloat-appx-", StringComparison.Ordinal));

        var allTargets = ReadPayload(phase.Script).GetProperty("allTargets")
            .EnumerateArray()
            .Select(item => item.GetString())
            .ToList();

        allTargets.Should().BeEquivalentTo(expectedAll);
    }

    [Fact]
    public void AppxScript_Prunes_Dependencies_Not_Needed_By_Kept_Apps()
    {
        var phase = DebloatScriptBuilder.BuildPhases(LoadSet(), dryRun: true)
            .First(candidate => candidate.StepId.StartsWith("debloat-appx-", StringComparison.Ordinal));

        phase.Script.Should().Contain("allTargets");
        phase.Script.Should().Contain("Dep-Names");
        phase.Script.Should().Contain("$kept");
        phase.Script.Should().Contain("$deps");
        phase.Script.Should().Contain("remove-appx-dependency");
        phase.Script.Should().Contain("remove-provisioned-dependency");
        phase.Script.Should().Contain("remainingDependencies");
        phase.Script.Should().Contain("dependency-protected-package-kind");
        phase.Script.Should().Contain("Invoke-AppxRemoval");
    }

    [Fact]
    public void ResultFile_Failures_Are_Reported_And_Log_Failures_Are_Warnings()
    {
        var phases = DebloatScriptBuilder.BuildPhases(LoadSet(), dryRun: false);
        var scripts = phases.Select(phase => phase.Script).ToList();
        scripts.AddRange(DebloatScriptBuilder.BuildFirstLogonCommands(LoadSet())
            .Select(command => DecodeCommandLine(command.CommandLine)));

        foreach (var script in scripts.ToArray())
        {
            foreach (Match match in Regex.Matches(script, @"FromBase64String\('([^']+)'\)"))
            {
                try
                {
                    scripts.Add(Encoding.UTF8.GetString(Convert.FromBase64String(match.Groups[1].Value)));
                }
                catch (FormatException)
                {
                    // 非脚本文本负载忽略。
                }
            }
        }

        var withResultPath = scripts.Where(script => script.Contains("result-write-failed", StringComparison.Ordinal)).ToList();
        withResultPath.Should().NotBeEmpty();
        foreach (var script in withResultPath)
        {
            script.Should().Contain("$result.verified = $false")
                .And.Contain("$result.errors = @($result.errors) + @('result-write-failed: ' + $_.Exception.Message)")
                .And.NotContain("catch { }");
        }

        phases.Single(phase => phase.StepId == "debloat-defender").Script
            .Should().Contain("log-write-failed").And.Contain("$result.warnings = @($warnings)");
        scripts.Where(script => script.Contains("summary-write-failed", StringComparison.Ordinal))
            .Should().OnlyContain(script => script.Contains("[void]$warnings.Add('summary-write-failed:"));
    }

    [Fact]
    public void SystemTaskPhase_Monitors_Task_State_And_Preserves_Inner_Errors()
    {
        var phases = DebloatScriptBuilder.BuildPhases(LoadSet(), dryRun: false);
        var optimize = phases.Single(phase => phase.StepId == "debloat-optimize").Script;

        optimize.Should().Contain("function Protect-Log")
            .And.Contain("function Get-PhaseWaitAction")
            .And.Contain("New-Object -ComObject Schedule.Service")
            .And.Contain("LastRunTime")
            .And.Contain("task.Stop(0)")
            .And.Contain("$innerResult.errors")
            .And.Contain("$innerResult.warnings")
            .And.Contain("inner-result-missing")
            .And.NotContain("while (-not [IO.File]::Exists($resultPath)");
        optimize.Should().Contain("$errors = New-Object System.Collections.ArrayList");
    }

    private static JsonElement ReadPayload(string script)
    {
        var match = Regex.Match(script, @"FromBase64String\('([^']+)'\)");
        match.Success.Should().BeTrue("脚本必须内嵌 Base64 负载");
        var json = Encoding.UTF8.GetString(Convert.FromBase64String(match.Groups[1].Value));
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static string DecodeCommandLine(string commandLine)
    {
        commandLine.Should().StartWith(EncodedPrefix);
        return Encoding.Unicode.GetString(Convert.FromBase64String(commandLine[EncodedPrefix.Length..]));
    }

    private static DebloatManifestSet LoadSet()
        => DebloatManifestLoader.Load(FindManifestRoot());

    private static string FindManifestRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "manifests", "debloat");
            if (File.Exists(Path.Combine(candidate, "appx-selection.yaml")))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("未找到 manifests/debloat 目录。");
    }
}
