using System.Text;
using DesktopOps.Infrastructure.Drivers;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>
/// 首登脚本生成器：新系统首次登录时由 SYSTEM onlogon 计划任务运行一次，
/// 负责写“已到桌面”证据（可选）、执行自清理动作、落盘清理报告，随后自删任务与脚本。
/// </summary>
public static class FirstLogonScriptBuilder
{
    /// <summary>计划任务名。</summary>
    public const string TaskName = "DesktopOpsFirstLogon";

    /// <summary>首登脚本文件名（PE 内写入部署盘 W:\Windows\Temp\，新系统内位于 C:\Windows\Temp\）。</summary>
    public const string ScriptFileName = "desktopops-firstlogon.ps1";

    /// <summary>首登脚本在新系统内的固定路径。</summary>
    public const string InOsScriptPath = @"C:\Windows\Temp\" + ScriptFileName;

    /// <summary>证据文件（新系统本地）文件名。</summary>
    public const string EvidenceFileName = "firstboot-ok.txt";

    /// <summary>证据文件（共享）文件名。</summary>
    public const string ShareEvidenceFileName = "desktopops-firstboot-ok.txt";

    /// <summary>清理报告（新系统本地）默认文件名。</summary>
    public const string CleanupReportFileName = "cleanup-report.json";

    /// <summary>清理报告（共享）文件名。</summary>
    public const string ShareCleanupReportFileName = "desktopops-cleanup-report.json";

    /// <summary>是否需要生成首登脚本（有证据标记或清理动作即需要）。</summary>
    /// <param name="emitFirstBootEvidence">是否写证据标记。</param>
    /// <param name="cleanup">清理清单。</param>
    /// <returns>是否需要首登任务。</returns>
    public static bool NeedsScript(bool emitFirstBootEvidence, DeploymentCleanup? cleanup)
        => emitFirstBootEvidence
            || cleanup is { FirstLogon.Count: > 0 }
            || cleanup is { RunWindowsUpdateDrivers: true };

    /// <summary>构造注册 SYSTEM onlogon 计划任务的命令行（specialize RunSynchronousCommand 的 Path）。</summary>
    /// <returns>命令行文本。</returns>
    public static string BuildTaskRegisterCommand()
        => "cmd /c schtasks /create /f /tn " + TaskName + " /sc onlogon /ru SYSTEM /rl highest /tr \""
           + "powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File " + InOsScriptPath + "\"";

    /// <summary>生成首登 PowerShell 脚本全文。</summary>
    /// <param name="emitFirstBootEvidence">是否写证据标记。</param>
    /// <param name="evidenceShareUnc">证据共享 UNC（可选；空则只写本地）。</param>
    /// <param name="cleanup">清理清单（可选）。</param>
    /// <param name="jobId">作业标识（写入清理报告，可选）。</param>
    /// <returns>脚本全文。</returns>
    public static string BuildScript(
        bool emitFirstBootEvidence,
        string? evidenceShareUnc,
        DeploymentCleanup? cleanup,
        string? jobId = null)
    {
        var actions = cleanup?.FirstLogon ?? [];
        var share = string.IsNullOrWhiteSpace(evidenceShareUnc) ? null : evidenceShareUnc.Trim();
        var reportName = string.IsNullOrWhiteSpace(cleanup?.ReportRelativePath)
            ? CleanupReportFileName
            : cleanup!.ReportRelativePath!.Trim();

        var builder = new StringBuilder();
        builder.AppendLine("# DesktopOps first-logon script (generated; runs once as SYSTEM at first logon, then removes itself)");
        builder.AppendLine("$ErrorActionPreference = 'SilentlyContinue'");
        builder.AppendLine("$resultDir = Join-Path $env:ProgramData 'DesktopOps'");
        builder.AppendLine("New-Item -ItemType Directory -Path $resultDir -Force | Out-Null");
        builder.AppendLine("$actions = New-Object System.Collections.ArrayList");
        builder.AppendLine();

        if (emitFirstBootEvidence)
        {
            builder.AppendLine("$evidenceFile = Join-Path $resultDir '" + Literal(EvidenceFileName) + "'");
            builder.AppendLine("Set-Content -LiteralPath $evidenceFile -Value 'desktopops-firstboot-ok' -Encoding ASCII -Force");
            builder.AppendLine("$evidenceStatus = 'ok'");
        }
        else
        {
            builder.AppendLine("$evidenceStatus = 'off'");
        }

        builder.AppendLine();
        foreach (var action in actions)
        {
            var target = action.Kind == DeploymentCleanupActionKind.DeleteReg
                ? ToPowerShellRegistryPath(action.Target)
                : action.Target;
            var recurse = action.Kind is DeploymentCleanupActionKind.DeleteDir or DeploymentCleanupActionKind.DeleteReg
                ? " -Recurse"
                : string.Empty;

            builder.AppendLine("# cleanup: " + action.Id);
            builder.AppendLine("try {");
            builder.AppendLine("    $target = '" + Literal(target) + "'");
            builder.AppendLine("    if (Test-Path -LiteralPath $target) {");
            builder.AppendLine("        Remove-Item -LiteralPath $target" + recurse + " -Force -ErrorAction Stop");
            builder.AppendLine("        $status = 'removed'");
            builder.AppendLine("    } else { $status = 'absent' }");
            builder.AppendLine("} catch { $status = 'failed' }");
            builder.AppendLine(
                "[void]$actions.Add([ordered]@{ id = '" + Literal(action.Id)
                + "'; kind = '" + KindName(action.Kind)
                + "'; target = '" + Literal(target)
                + "'; status = $status })");
            builder.AppendLine();
        }

        if (cleanup is { RunWindowsUpdateDrivers: true })
        {
            builder.AppendLine();
            builder.AppendLine("# windows update driver updates (filter/hide blocked AMD display drivers)");
            builder.AppendLine("try {");
            builder.AppendLine("    $wuOut = & {");
            foreach (var line in BuildWindowsUpdateDriverScript().Split('\n'))
            {
                builder.AppendLine("        " + line.TrimEnd('\r'));
            }

            builder.AppendLine("    }");
            builder.AppendLine("    if ($wuOut) {");
            builder.AppendLine("        Set-Content -LiteralPath (Join-Path $resultDir 'wu-drivers-result.json') -Value ($wuOut -join [Environment]::NewLine) -Encoding UTF8 -Force");
            builder.AppendLine("    }");
            builder.AppendLine("} catch { }");
            builder.AppendLine();
        }

        builder.AppendLine("$report = [ordered]@{");
        builder.AppendLine("    task = '" + Literal(TaskName) + "'");
        builder.AppendLine("    jobId = '" + Literal(jobId ?? string.Empty) + "'");
        builder.AppendLine("    completedAtUtc = [DateTime]::UtcNow.ToString('o')");
        builder.AppendLine("    evidence = $evidenceStatus");
        builder.AppendLine("    actions = @($actions.ToArray())");
        builder.AppendLine("}");
        builder.AppendLine("$reportFile = Join-Path $resultDir '" + Literal(reportName) + "'");
        builder.AppendLine("$report | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $reportFile -Encoding UTF8 -Force");
        builder.AppendLine();

        if (share is not null)
        {
            builder.AppendLine("net use Z: '" + Literal(share) + "' /persistent:no 2>$null | Out-Null");
            if (emitFirstBootEvidence)
            {
                builder.AppendLine(
                    "Copy-Item -LiteralPath $evidenceFile -Destination 'Z:\\" + ShareEvidenceFileName + "' -Force");
            }

            builder.AppendLine(
                "Copy-Item -LiteralPath $reportFile -Destination 'Z:\\" + ShareCleanupReportFileName + "' -Force");
            builder.AppendLine();
        }

        builder.AppendLine("schtasks.exe /delete /f /tn '" + Literal(TaskName) + "' 2>$null | Out-Null");
        builder.AppendLine("Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue");
        return builder.ToString();
    }

    private static string BuildWindowsUpdateDriverScript()
    {
        var rules = DriverManifestLoader.LoadWindowsUpdateBlockRules(
            Path.Combine(AppContext.BaseDirectory, "manifests", "drivers"));
        var install = WindowsUpdateDriverService.BuildInstallScript(rules);
        var hide = WindowsUpdateDriverService.BuildHideBlockedScript(rules);
        return install + Environment.NewLine + "& {" + Environment.NewLine + hide + Environment.NewLine + "} | Out-Null";
    }

    private static string KindName(DeploymentCleanupActionKind kind) => kind switch
    {
        DeploymentCleanupActionKind.DeleteDir => "deleteDir",
        DeploymentCleanupActionKind.DeleteReg => "deleteReg",
        _ => "deleteFile"
    };

    private static string ToPowerShellRegistryPath(string target)
    {
        var trimmed = target.Trim();
        if (trimmed.Contains(':'))
        {
            return trimmed;
        }

        var index = trimmed.IndexOf('\\');
        return index < 0 ? trimmed : trimmed.Insert(index, ":");
    }

    private static string Literal(string value) => value.Replace("'", "''", StringComparison.Ordinal);
}
