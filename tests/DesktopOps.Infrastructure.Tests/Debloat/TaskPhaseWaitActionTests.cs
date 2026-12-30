using System.Diagnostics;
using System.Text;
using DesktopOps.Infrastructure.Debloat;
using DesktopOps.Infrastructure.Manifests.Debloat;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Debloat;

public sealed class TaskPhaseWaitActionTests
{
    [Fact]
    public void GetPhaseWaitAction_Table_Driven_Transitions_Are_Correct()
    {
        var script = DebloatScriptBuilder.BuildPhases(LoadSet(), dryRun: false)
            .Single(phase => phase.StepId == "debloat-optimize")
            .Script;
        var start = script.IndexOf("function Get-PhaseWaitAction", StringComparison.Ordinal);
        var next = start < 0 ? -1 : script.IndexOf("function Get-TaskStateInfo", start, StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0, "脚本必须包含 Get-PhaseWaitAction 纯函数");
        next.Should().BeGreaterThan(start);
        var segment = script[start..next];
        var close = segment.LastIndexOf('}');
        close.Should().BeGreaterThan(0);
        var functionText = segment[..(close + 1)];

        var scriptText = functionText + "\n" + """
            $cases = @(
              @{ h = $true;  s = $false; st = -1; d = $false; e = 'Complete' },
              @{ h = $false; s = $true;  st = 3;  d = $false; e = 'Fallback' },
              @{ h = $false; s = $true;  st = 1;  d = $false; e = 'Fallback' },
              @{ h = $false; s = $true;  st = 4;  d = $false; e = 'Wait' },
              @{ h = $false; s = $true;  st = 2;  d = $false; e = 'Wait' },
              @{ h = $false; s = $false; st = 3;  d = $false; e = 'Wait' },
              @{ h = $false; s = $true;  st = 4;  d = $true;  e = 'StopAndFallback' },
              @{ h = $false; s = $false; st = -1; d = $true;  e = 'StopAndFallback' },
              @{ h = $false; s = $true;  st = -1; d = $false; e = 'Wait' }
            )
            foreach ($c in $cases) {
              $actual = Get-PhaseWaitAction $c.h $c.s $c.st $c.d
              if ($actual -ne $c.e) {
                [Console]::Error.WriteLine(('expected ' + $c.e + ' got ' + $actual))
                exit 1
              }
            }
            exit 0
            """;

        var (exitCode, stderr) = RunPowerShell(scriptText);

        exitCode.Should().Be(0, stderr);
    }

    [Fact]
    public void ProtectLog_Masks_Url_Xml_Json_KeyValue_And_Bare_Secrets()
    {
        var script = DebloatScriptBuilder.BuildPhases(LoadSet(), dryRun: false)
            .Single(phase => phase.StepId == "debloat-optimize")
            .Script;
        var start = script.IndexOf("function Protect-Log", StringComparison.Ordinal);
        var next = start < 0 ? -1 : script.IndexOf("function Invoke-Native", start, StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0);
        next.Should().BeGreaterThan(start);
        var segment = script[start..next];
        var close = segment.LastIndexOf('}');
        var functionText = segment[..(close + 1)];

        var scriptText = functionText + "\n" + """
            $samples = @(
              'https://alice:url-pass@example.test/x',
              '<Password>xml-secret</Password>',
              '{"token":"json-secret","url":"https://u:p@h"}',
              '--password bare-secret token=kv-secret'
            )
            $outputs = @()
            foreach ($sample in $samples) { $outputs += (Protect-Log $sample) }
            $outputs | ConvertTo-Json -Compress
            """;

        var (exitCode, stderr, stdout) = RunPowerShellCore(scriptText);

        exitCode.Should().Be(0, stderr);
        using var document = System.Text.Json.JsonDocument.Parse(stdout);
        var joined = string.Join(
            "\n",
            document.RootElement.EnumerateArray().Select(item => item.GetString()));
        joined.Should().NotContain("alice").And.NotContain("url-pass")
            .And.NotContain("xml-secret").And.NotContain("json-secret")
            .And.NotContain("bare-secret").And.NotContain("kv-secret")
            .And.NotContain("u:p");
        joined.Should().Contain("<redacted>@").And.Contain("<redacted>");
    }

    private static (int ExitCode, string StandardError) RunPowerShell(string script)
    {
        var (exitCode, stderr, _) = RunPowerShellCore(script);
        return (exitCode, stderr);
    }

    private static (int ExitCode, string StandardError, string StandardOutput) RunPowerShellCore(string script)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var startInfo = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded,
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        using var process = Process.Start(startInfo)!;
        var stderrTask = process.StandardError.ReadToEndAsync();
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(20000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("PowerShell 脚本测试超时。");
        }

        var stdout = stdoutTask.GetAwaiter().GetResult();
        return (process.ExitCode, stderrTask.GetAwaiter().GetResult(), stdout);
    }

    private static DebloatManifestSet LoadSet()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "manifests", "debloat");
            if (File.Exists(Path.Combine(candidate, "appx-selection.yaml")))
            {
                return DebloatManifestLoader.Load(candidate);
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("未找到 manifests/debloat。");
    }
}
