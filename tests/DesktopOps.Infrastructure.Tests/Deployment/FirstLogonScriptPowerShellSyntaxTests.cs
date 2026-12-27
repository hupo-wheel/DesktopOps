using System.Diagnostics;
using System.Text;
using DesktopOps.Core.Drivers;
using DesktopOps.Infrastructure.Deployment;
using FluentAssertions;

namespace DesktopOps.Infrastructure.Tests.Deployment;

public sealed class FirstLogonScriptPowerShellSyntaxTests
{
    [Fact]
    public void Generated_FirstLogon_Scripts_Parse_With_Windows_PowerShell_51_Parser()
    {
        var audioScript = FirstLogonScriptBuilder.BuildScript(
            true,
            @"\\172.16.20.1\share",
            new DeploymentCleanup([new DeploymentCleanupAction("a", DeploymentCleanupActionKind.DeleteFile, @"C:\x.txt", true)], null)
            {
                RunWindowsUpdateDrivers = true
            },
            "job-syntax",
            new DeploymentDriverFirstLogon(
                [
                    new DeferredDriverDirectory(@"D:\DesktopOpsDrivers\oem1", DriverFirstLogonKind.AudioFunction, ["hdxrt.inf"], "func")
                    {
                        Locator = new PathLocator(@"D:\DesktopOpsDrivers\oem1", "1A2B3C4D", @"DesktopOpsDrivers\oem1")
                    },
                    new DeferredDriverDirectory(@"D:\DesktopOpsDrivers\oem2", DriverFirstLogonKind.AudioCompanion, ["dtsapo.inf"], "apo")
                    {
                        Locator = new PathLocator(@"D:\DesktopOpsDrivers\oem2", "1A2B3C4D", @"DesktopOpsDrivers\oem2")
                    }
                ],
                new GpuProtectionPlan(GpuVendor.Amd, "31.0.1.1", true, true, ["amd-graphics"], null))
            {
                DecisionReportLocator = new PathLocator(
                    @"D:\DesktopOpsDrivers\driver-decision-report.json",
                    "1A2B3C4D",
                    @"DesktopOpsDrivers\driver-decision-report.json")
            });

        var switchOnScript = FirstLogonScriptBuilder.BuildScript(
            false, null, new DeploymentCleanup([], null),
            null,
            new DeploymentDriverFirstLogon([], new GpuProtectionPlan(GpuVendor.Nvidia, "32.0.15.1", false, false, [], "switch-on"))
            {
                DecisionReportLocator = new PathLocator(
                    @"E:\DesktopOpsDrivers\driver-decision-report.json",
                    "DEADBEEF",
                    @"DesktopOpsDrivers\driver-decision-report.json")
            });

        var postLogon = PostLogonScriptBuilder.Build(
        [
            new Core.Unattend.FirstLogonCommandSpec(
                "step 1",
                "powershell.exe -NoProfile -ExecutionPolicy Bypass -EncodedCommand "
                    + Convert.ToBase64String(Encoding.Unicode.GetBytes("Write-Output 'ok'")))
        ]);

        AssertParses(audioScript);
        AssertParses(switchOnScript);
        AssertParses(postLogon.Scripts[0].Content);
        AssertParses(postLogon.Scripts[1].Content);
    }

    private static void AssertParses(string script)
    {
        var tempPath = Path.Combine(Path.GetTempPath(), "dops-pscheck-" + Guid.NewGuid().ToString("N")[..8] + ".ps1");
        File.WriteAllText(tempPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        try
        {
            var checker = "$p = '" + tempPath.Replace("'", "''", StringComparison.Ordinal) + "'; "
                + "$tokens = $null; $errors = $null; "
                + "[void][System.Management.Automation.Language.Parser]::ParseFile($p, [ref]$tokens, [ref]$errors); "
                + "foreach ($e in $errors) { [Console]::WriteLine($e.Message) }; "
                + "exit $errors.Count";
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(checker));

            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            })!;
            process.StandardInput.Close();
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            process.WaitForExit(20000).Should().BeTrue("PowerShell 解析器应在 20 秒内退出");
            Task.WaitAll([stdout, stderr], 5000);
            process.ExitCode.Should().Be(0, "PowerShell 语法错误：" + stdout.Result + stderr.Result);
        }
        finally
        {
            File.Delete(tempPath);
        }
    }
}
