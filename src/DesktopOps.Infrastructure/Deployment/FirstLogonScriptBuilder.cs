using System.Text;
using System.Xml.Linq;
using DesktopOps.Core.Drivers;
using DesktopOps.Infrastructure.Drivers;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>
/// 首登脚本生成器：新系统首次登录时由 SYSTEM onlogon 计划任务运行一次，
/// 串行执行清理、Phase 1 延后音频功能驱动、设备就绪前置门、Phase 2 音效伴侣、G1/G2 显卡保护、Phase 3 WU 驱动更新，
/// 所有驱动/隐藏调用逐条写结构化 JSON 与日志，完成后自删任务与脚本。
/// </summary>
public static class FirstLogonScriptBuilder
{
    public const string TaskName = "DesktopOpsFirstLogon";
    public const string ScriptFileName = "desktopops-firstlogon.ps1";
    public const string InOsScriptPath = @"C:\Windows\Temp\" + ScriptFileName;
    public const string TaskXmlFileName = "desktopops-firstlogon.xml";
    public const string InOsTaskXmlPath = @"C:\Windows\Setup\Scripts\DesktopOps\" + TaskXmlFileName;
    public const string LogonDelay = "PT2M";
    public const string EvidenceFileName = "firstboot-ok.txt";
    public const string ShareEvidenceFileName = "desktopops-firstboot-ok.txt";
    public const string CleanupReportFileName = "cleanup-report.json";
    public const string ShareCleanupReportFileName = "desktopops-cleanup-report.json";
    public const string DriverResultFileName = "first-logon-drivers-result.json";
    public const string DriverLogFileName = "first-logon-drivers.log";
    public const string GpuProtectionResultFileName = "gpu-protection-result.json";

    /// <summary>是否需要生成首登脚本。</summary>
    public static bool NeedsScript(
        bool emitFirstBootEvidence,
        DeploymentCleanup? cleanup,
        DeploymentDriverFirstLogon? drivers = null)
        => emitFirstBootEvidence
            || cleanup is { FirstLogon.Count: > 0 }
            || cleanup is { RunWindowsUpdateDrivers: true }
            || drivers is { DriverDirsFirstLogon.Count: > 0 }
            || drivers is { GpuProtection: { Vendor: not GpuVendor.None } };

    public static string BuildTaskRegisterCommand()
        => "cmd /c schtasks /create /f /tn " + TaskName + " /xml \"" + InOsTaskXmlPath + "\"";

    /// <summary>生成首登系统任务 XML（SYSTEM、登录延迟 2 分钟、忽略新实例、无执行时限）。</summary>
    public static string BuildTaskXml()
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var document = new XDocument(
            new XDeclaration("1.0", "UTF-16", null),
            new XElement(
                ns + "Task",
                new XAttribute("version", "1.2"),
                new XElement(
                    ns + "RegistrationInfo",
                    new XElement(ns + "Author", "DesktopOps"),
                    new XElement(ns + "Description", "DesktopOps 首次登录系统任务：清理、驱动与 Windows Update 驱动更新。")),
                new XElement(
                    ns + "Triggers",
                    new XElement(
                        ns + "LogonTrigger",
                        new XElement(ns + "Enabled", "true"),
                        new XElement(ns + "Delay", LogonDelay))),
                new XElement(
                    ns + "Principals",
                    new XElement(
                        ns + "Principal",
                        new XAttribute("id", "Author"),
                        new XElement(ns + "UserId", "S-1-5-18"),
                        new XElement(ns + "RunLevel", "HighestAvailable"))),
                new XElement(
                    ns + "Settings",
                    new XElement(ns + "MultipleInstancesPolicy", "IgnoreNew"),
                    new XElement(ns + "DisallowStartIfOnBatteries", "false"),
                    new XElement(ns + "StopIfGoingOnBatteries", "false"),
                    new XElement(ns + "AllowHardTerminate", "true"),
                    new XElement(ns + "StartWhenAvailable", "true"),
                    new XElement(ns + "AllowStartOnDemand", "true"),
                    new XElement(ns + "Enabled", "true"),
                    new XElement(ns + "Hidden", "false"),
                    new XElement(ns + "RunOnlyIfIdle", "false"),
                    new XElement(ns + "WakeToRun", "false"),
                    new XElement(ns + "ExecutionTimeLimit", "PT0S")),
                new XElement(
                    ns + "Actions",
                    new XAttribute("Context", "Author"),
                    new XElement(
                        ns + "Exec",
                        new XElement(ns + "Command", "powershell.exe"),
                        new XElement(
                            ns + "Arguments",
                            "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + InOsScriptPath + "\"")))));
        return document.ToString();
    }

    public static string BuildScript(
        bool emitFirstBootEvidence,
        string? evidenceShareUnc,
        DeploymentCleanup? cleanup,
        string? jobId = null,
        DeploymentDriverFirstLogon? drivers = null)
    {
        var actions = cleanup?.FirstLogon ?? [];
        var share = string.IsNullOrWhiteSpace(evidenceShareUnc) ? null : evidenceShareUnc.Trim();
        var reportName = string.IsNullOrWhiteSpace(cleanup?.ReportRelativePath)
            ? CleanupReportFileName
            : cleanup!.ReportRelativePath!.Trim();

        var deferred = drivers?.DriverDirsFirstLogon ?? [];
        var gpuPlan = drivers?.GpuProtection;
        var runWu = cleanup is { RunWindowsUpdateDrivers: true };
        var hasDeferred = deferred.Count > 0;
        var hasGpuPhase = gpuPlan is { Vendor: not GpuVendor.None };
        var needsDriverPipeline = hasDeferred || runWu || hasGpuPhase || gpuPlan is not null;

        var builder = new StringBuilder();
        builder.AppendLine("# DesktopOps first-logon script (generated; runs once as SYSTEM at first logon, then removes itself)");
        builder.AppendLine("$ErrorActionPreference = 'SilentlyContinue'");
        builder.AppendLine("$resultDir = Join-Path $env:ProgramData 'DesktopOps'");
        builder.AppendLine("New-Item -ItemType Directory -Path $resultDir -Force | Out-Null");
        builder.AppendLine("$actions = New-Object System.Collections.ArrayList");
        builder.AppendLine("$driverResults = New-Object System.Collections.ArrayList");
        builder.AppendLine("$driverLogPath = Join-Path $resultDir '" + DriverLogFileName + "'");
        builder.AppendLine("function Add-DriverResult {");
        builder.AppendLine("    param([string]$phase, [string]$item, [string]$status, $exitCode, $hresult, $exceptionType, [string]$message)");
        builder.AppendLine("    $ts = [DateTime]::UtcNow.ToString('o')");
        builder.AppendLine("    $entry = [ordered]@{ phase = $phase; item = $item; status = $status; exitCode = $exitCode; hresult = $hresult; exceptionType = $exceptionType; message = $message; timestampUtc = $ts }");
        builder.AppendLine("    [void]$driverResults.Add($entry)");
        builder.AppendLine("    try { Add-Content -LiteralPath $driverLogPath -Value ($ts + ' [' + $phase + '] ' + $status + ' ' + $item + ' exit=' + $exitCode + ' hr=' + $hresult + ' ' + $message) -Encoding UTF8 -ErrorAction Stop } catch { $script:driverLogLastError = $_.Exception.Message }");
        builder.AppendLine("}");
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

        if (needsDriverPipeline)
        {
            AppendDriverPipeline(builder, deferred, runWu, gpuPlan, drivers?.DecisionReportLocator);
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
            builder.AppendLine(
                "foreach ($extra in @('" + DriverResultFileName + "', '" + DriverLogFileName + "', 'wu-drivers-result.json', '" + GpuProtectionResultFileName + "')) { $p = Join-Path $resultDir $extra; if (Test-Path -LiteralPath $p) { Copy-Item -LiteralPath $p -Destination ('Z:\\' + $extra) -Force -ErrorAction SilentlyContinue } }");
            builder.AppendLine();
        }

        builder.AppendLine("schtasks.exe /delete /f /tn '" + Literal(TaskName) + "' 2>$null | Out-Null");
        builder.AppendLine("Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue");
        return builder.ToString();
    }

    private static void AppendDriverPipeline(
        StringBuilder builder,
        IReadOnlyList<DeferredDriverDirectory> deferred,
        bool runWu,
        GpuProtectionPlan? gpuPlan,
        PathLocator? reportLocator)
    {
        var functionDirs = deferred.Where(d => d.Kind == DriverFirstLogonKind.AudioFunction).ToList();
        var companionDirs = deferred.Where(d => d.Kind != DriverFirstLogonKind.AudioFunction).ToList();
        var gpuVendor = gpuPlan?.Vendor switch
        {
            GpuVendor.Amd => "amd",
            GpuVendor.Nvidia => "nvidia",
            _ => "none"
        };
        var gpuSkipped = gpuPlan?.SkippedReason ?? string.Empty;
        var expectedGpu = gpuPlan?.ExpectedDriverVersion ?? string.Empty;

        // 路径解析器：字面路径优先，其次按卷序列号在新系统盘符上重建，最后按卷内相对路径扫描兜底（防 PE/新系统盘符漂移）。
        builder.AppendLine();
        builder.AppendLine("# ================= volume-aware path resolution (drive-letter drift) =================");
        builder.AppendLine("function Resolve-DesktopOpsPath {");
        builder.AppendLine("    param([string]$Literal, [string]$Serial, [string]$Relative)");
        builder.AppendLine("    if (-not [string]::IsNullOrWhiteSpace($Literal) -and (Test-Path -LiteralPath $Literal)) { return $Literal }");
        builder.AppendLine("    if ([string]::IsNullOrWhiteSpace($Relative)) { return $null }");
        builder.AppendLine("    $rel = $Relative.TrimStart('\\')");
        builder.AppendLine("    if ($rel.Length -eq 0 -or ($rel.Split('\\') -contains '..')) { return $null }");
        builder.AppendLine("    $drives = @(Get-CimInstance Win32_LogicalDisk -ErrorAction SilentlyContinue | Where-Object { @(2, 3) -contains [int]$_.DriveType -and $_.DeviceID })");
        builder.AppendLine("    if (-not [string]::IsNullOrWhiteSpace($Serial)) {");
        builder.AppendLine("        foreach ($d in $drives) {");
        builder.AppendLine("            $s = [string]$d.VolumeSerialNumber");
        builder.AppendLine("            if ($s -and ($s.PadLeft(8, '0') -ieq $Serial.PadLeft(8, '0'))) {");
        builder.AppendLine("                $cand = Join-Path ($d.DeviceID + '\\') $rel");
        builder.AppendLine("                if (Test-Path -LiteralPath $cand) { return $cand }");
        builder.AppendLine("            }");
        builder.AppendLine("        }");
        builder.AppendLine("    }");
        builder.AppendLine("    foreach ($d in $drives) {");
        builder.AppendLine("        $cand = Join-Path ($d.DeviceID + '\\') $rel");
        builder.AppendLine("        if (Test-Path -LiteralPath $cand) { return $cand }");
        builder.AppendLine("    }");
        builder.AppendLine("    return $null");
        builder.AppendLine("}");
        builder.AppendLine();

        builder.AppendLine("# ================= serial driver phases (shared single lock) =================");
        builder.AppendLine("$driverLockStream = $null");
        builder.AppendLine("$gpuVendor = '" + gpuVendor + "'");
        builder.AppendLine("$gpuToken = ''");
        builder.AppendLine("if ($gpuVendor -eq 'amd') { $gpuToken = 'VEN_1002' }");
        builder.AppendLine("elseif ($gpuVendor -eq 'nvidia') { $gpuToken = 'VEN_10DE' }");
        builder.AppendLine("$gpuExpectedVersion = '" + Literal(expectedGpu) + "'");
        builder.AppendLine("$gpuSkippedByPlan = '" + Literal(gpuSkipped) + "'");
        builder.AppendLine("$gpuSkippedReasonEffective = '" + Literal(gpuSkipped) + "'");
        builder.AppendLine("$gpuVerified = $false");
        builder.AppendLine("$gpuDeviceOk = $false");
        builder.AppendLine("$gpuInstalledVersion = ''");
        builder.AppendLine("$optimizationSwitchOff = " + BoolLiteral(gpuPlan?.OptimizationSwitchOff ?? true));
        builder.AppendLine("$allowGlobalFallback = " + BoolLiteral(gpuPlan?.AllowGlobalFallback ?? false));
        builder.AppendLine("try {");
        builder.AppendLine("    $lockFile = Join-Path $resultDir 'first-logon-drivers.lock'");
        builder.AppendLine("    $lockDeadline = [DateTime]::UtcNow.AddMinutes(10)");
        builder.AppendLine("    while ($null -eq $driverLockStream -and [DateTime]::UtcNow -lt $lockDeadline) {");
        builder.AppendLine("        try { $driverLockStream = [System.IO.File]::Open($lockFile, [System.IO.FileMode]::OpenOrCreate, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None) }");
        builder.AppendLine("        catch [System.IO.IOException] { Start-Sleep -Seconds 3 }");
        builder.AppendLine("    }");
        builder.AppendLine("    if ($null -eq $driverLockStream) { throw '无法获取首登驱动互斥锁 first-logon-drivers.lock' }");

        // Phase 1：延后的音频功能驱动
        builder.AppendLine("    # Phase 1: deferred audio function drivers");
        foreach (var item in functionDirs)
        {
            AppendPnputilItem(builder, item, "Phase1", "AudioFunction");
        }

        if (functionDirs.Count == 0)
        {
            builder.AppendLine("    Add-DriverResult 'Phase1' 'deferred-audio-function' 'none-queued' $null $null $null '无 Phase 1 延后功能驱动'");
        }

        // 前置门：等待音频设备枚举稳定
        if (companionDirs.Count > 0)
        {
            builder.AppendLine("    # Precondition gate: audio device status OK and no problem code");
            builder.AppendLine("    $audioGateOk = $false");
            builder.AppendLine("    for ($i = 0; $i -lt 24 -and -not $audioGateOk; $i++) {");
            builder.AppendLine("        try {");
            builder.AppendLine("            $media = @(Get-PnpDevice -Class MEDIA -PresentOnly -ErrorAction Stop)");
            builder.AppendLine("            $bad = @($media | Where-Object { $_.Status -ne 'OK' -or ([int]($_.Problem) -gt 0) })");
            builder.AppendLine("            if ($media.Count -gt 0 -and $bad.Count -eq 0) { $audioGateOk = $true } else { Start-Sleep -Seconds 5 }");
            builder.AppendLine("        } catch { Start-Sleep -Seconds 5 }");
            builder.AppendLine("    }");
            builder.AppendLine("    if (-not $audioGateOk) { Add-DriverResult 'AwaitDevice' 'audio-device-gate' 'AwaitDevice' $null $null $null '音频设备未就绪，跳过 Phase 2 伴侣组件安装' }");

            builder.AppendLine("    # Phase 2: audio companion components (serial, only after gate)");
            builder.AppendLine("    if ($audioGateOk) {");
            foreach (var item in companionDirs)
            {
                AppendPnputilItem(builder, item, "Phase2", "AudioCompanion", indent: "        ");
            }

            builder.AppendLine("        try { $svcNames = @(Get-Service -ErrorAction Stop | Where-Object { $_.Name -match 'Audiosrv|Nahimic|DTS|Realtek' -and $_.Status -eq 'Running' } | ForEach-Object { $_.Name }); Add-DriverResult 'Phase2' 'companion-services' 'running-check' $null $null $null ('running services: ' + ($svcNames -join ',')) } catch { Add-DriverResult 'Phase2' 'companion-services' 'service-check-failed' $null $_.Exception.HResult $_.Exception.GetType().FullName $_.Exception.Message }");
            builder.AppendLine("    }");
        }

        // Phase G1：显卡驱动安装确认
        if (gpuPlan is not null)
        {
            builder.AppendLine("    # Phase G1: GPU install verification (Display Status OK + expected driver version)");
            builder.AppendLine("    if ($gpuVendor -ne 'none' -and [string]::IsNullOrEmpty($gpuSkippedByPlan)) {");
            builder.AppendLine("        try {");
            builder.AppendLine("            # 只认定厂商硬件 ID 对应的显示设备，排除 Oray/Parsec 等虚拟显示器（ROOT\\DISPLAY）");
            builder.AppendLine("            $disp = @(Get-PnpDevice -Class Display -PresentOnly -ErrorAction Stop | Where-Object { $gpuToken -and ($_.InstanceId -like ('*' + $gpuToken + '*')) })");
            builder.AppendLine("            $matched = @($disp | Where-Object { $_.Status -eq 'OK' -and ($null -eq $_.Problem -or [int]$_.Problem -eq 0) })");
            builder.AppendLine("            $vc = @(Get-CimInstance Win32_VideoController -ErrorAction Stop | Where-Object { $gpuToken -and ($_.PNPDeviceID -like ('*' + $gpuToken + '*')) -and $_.DriverVersion })");
            builder.AppendLine("            if ($vc.Count -gt 0) { $gpuInstalledVersion = [string]$vc[0].DriverVersion }");
            builder.AppendLine("            $versionOk = $true");
            builder.AppendLine("            if ($gpuExpectedVersion -and $gpuInstalledVersion) {");
            builder.AppendLine("                $pa = ($gpuExpectedVersion -split '\\.') | ForEach-Object { [int]$_ }; $pb = ($gpuInstalledVersion -split '\\.') | ForEach-Object { [int]$_ };");
            builder.AppendLine("                for ($k=0; $k -lt 4; $k++) { $x = if ($k -lt $pa.Count) { $pa[$k] } else { 0 }; $y = if ($k -lt $pb.Count) { $pb[$k] } else { 0 }; if ($x -ne $y) { $versionOk = $false } }");
            builder.AppendLine("            }");
            builder.AppendLine("            $gpuDeviceOk = ($disp.Count -gt 0 -and $matched.Count -eq $disp.Count)");
            builder.AppendLine("            $gpuVerified = ($gpuDeviceOk -and $versionOk)");
            builder.AppendLine("        } catch {");
            builder.AppendLine("            $gpuVerified = $false");
            builder.AppendLine("            Add-DriverResult 'G1' 'display-gate' 'GpuInstallUnverified' $null $_.Exception.HResult $_.Exception.GetType().FullName $_.Exception.Message");
            builder.AppendLine("        }");
            builder.AppendLine("        if ($gpuVerified) { Add-DriverResult 'G1' 'display-gate' 'install-verified' $null $null $null ('version=' + $gpuInstalledVersion) }");
            builder.AppendLine("        else { $gpuSkippedReasonEffective = 'install-unverified'; Add-DriverResult 'G1' 'display-gate' 'GpuInstallUnverified' $null $null $null '显卡状态非 OK 或版本不一致，禁止进入 Phase G2 隐藏' }");
            builder.AppendLine("    } elseif ($gpuVendor -ne 'none') {");
            builder.AppendLine("        Add-DriverResult 'G1' 'display-gate' ('skipped:' + $gpuSkippedByPlan) $null $null $null '9.1 触发条件未满足，跳过显卡保护隐藏'; $gpuSkippedReasonEffective = $gpuSkippedByPlan");
            builder.AppendLine("    }");
        }

        if (runWu || gpuPlan is not null)
        {
            builder.AppendLine("    # Phase 3 / G2 unified WU driver update & GPU hide (single Microsoft.Update.Session search)");
            builder.AppendLine("    try {");
            builder.AppendLine("        $wuOut = & {");
            var merged = BuildMergedWindowsUpdateScript(runWu);
            foreach (var line in merged.Split('\n'))
            {
                builder.AppendLine("            " + line.TrimEnd('\r'));
            }

            builder.AppendLine("        }");
            builder.AppendLine("        if ($wuOut) {");
            builder.AppendLine("            $wuJson = $wuOut -join [Environment]::NewLine");
            builder.AppendLine("            Set-Content -LiteralPath (Join-Path $resultDir 'wu-drivers-result.json') -Value $wuJson -Encoding UTF8 -Force");
            builder.AppendLine("            try { $wuParsed = $wuJson | ConvertFrom-Json; if ($wuParsed.gpuProtection) { $wuParsed.gpuProtection | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $resultDir '" + GpuProtectionResultFileName + "') -Encoding UTF8 -Force } } catch { Add-DriverResult 'Phase3' 'report-parse' 'failed' $null $_.Exception.HResult $_.Exception.GetType().FullName $_.Exception.Message }");
            builder.AppendLine("        }");
            builder.AppendLine("    } catch { Add-DriverResult 'Phase3' 'WU driver stage' 'failed' $null $_.Exception.HResult $_.Exception.GetType().FullName $_.Exception.Message }");
        }

        if (reportLocator is not null)
        {
            AppendDecisionReportRuntimeMerge(builder, reportLocator);
        }

        builder.AppendLine("} catch {");
        builder.AppendLine("    Add-DriverResult 'Pipeline' 'first-logon-driver-pipeline' 'failed' $null $_.Exception.HResult $_.Exception.GetType().FullName $_.Exception.Message");
        builder.AppendLine("} finally {");
        builder.AppendLine("    if ($null -ne $driverLockStream) { try { $driverLockStream.Dispose() } catch { Add-DriverResult 'Pipeline' 'lock-release' 'failed' $null $_.Exception.HResult $_.Exception.GetType().FullName $_.Exception.Message } }");
        builder.AppendLine("    $driverResultFile = Join-Path $resultDir '" + DriverResultFileName + "'");
        builder.AppendLine("    ([ordered]@{ task = '" + Literal(TaskName) + "'; completedAtUtc = [DateTime]::UtcNow.ToString('o'); results = @($driverResults.ToArray()) } | ConvertTo-Json -Depth 6) | Set-Content -LiteralPath $driverResultFile -Encoding UTF8 -Force");
        builder.AppendLine("}");
        builder.AppendLine();
    }

    private static void AppendPnputilItem(
        StringBuilder builder,
        DeferredDriverDirectory item,
        string phase,
        string label,
        string indent = "    ")
    {
        var directory = item.Directory;
        var displayName = Path.GetFileName(directory.TrimEnd('\\', '/'));
        if (string.IsNullOrEmpty(displayName))
        {
            displayName = directory;
        }

        var locator = item.Locator;
        builder.AppendLine(indent + "try {");
        builder.AppendLine(
            indent + "    $srcDir = Resolve-DesktopOpsPath -Literal '" + Literal(directory)
            + "' -Serial '" + Literal(locator?.VolumeSerial ?? string.Empty)
            + "' -Relative '" + Literal(locator?.RelativePath ?? string.Empty) + "'");
        builder.AppendLine(indent + "    if ($srcDir) {");
        builder.AppendLine(indent + "        $out = & pnputil.exe /add-driver $srcDir /install /subdirs 2>&1");
        builder.AppendLine(indent + "        $rc = $LASTEXITCODE");
        builder.AppendLine(indent + "        Add-DriverResult '" + phase + "' '" + Literal(label) + ": " + Literal(displayName) + "' $(if ($rc -eq 0) { 'ok' } else { 'failed' }) $rc $null $null (('dir=' + $srcDir + '; ') + ($out -join ' | '))");
        builder.AppendLine(indent + "    } else {");
        builder.AppendLine(indent + "        Add-DriverResult '" + phase + "' '" + Literal(label) + ": " + Literal(displayName) + "' 'DirectoryNotFound' $null $null $null '字面路径与卷序列号/相对路径解析均未命中，跳过安装'");
        builder.AppendLine(indent + "    }");
        builder.AppendLine(indent + "} catch { Add-DriverResult '" + phase + "' '" + Literal(label) + ": " + Literal(displayName) + "' 'exception' $null $_.Exception.HResult $_.Exception.GetType().FullName $_.Exception.Message }");
    }

    private static void AppendDecisionReportRuntimeMerge(StringBuilder builder, PathLocator locator)
    {
        builder.AppendLine("    # Merge runtime gpuProtection result into driver-decision-report.json (same file, volume-resolved)");
        builder.AppendLine("    try {");
        builder.AppendLine(
            "        $decisionReport = Resolve-DesktopOpsPath -Literal '" + Literal(locator.LiteralPath)
            + "' -Serial '" + Literal(locator.VolumeSerial ?? string.Empty)
            + "' -Relative '" + Literal(locator.RelativePath ?? string.Empty) + "'");
        builder.AppendLine("        $gpuRuntimeFile = Join-Path $resultDir '" + GpuProtectionResultFileName + "'");
        builder.AppendLine("        if (-not $decisionReport) {");
        builder.AppendLine("            Add-DriverResult 'Report' 'driver-decision-report' 'not-found' $null $null $null '未解析到 driver-decision-report.json（卷序列号/相对路径未命中），运行时结果仅保留在 gpu-protection-result.json'");
        builder.AppendLine("        } elseif (-not (Test-Path -LiteralPath $gpuRuntimeFile)) {");
        builder.AppendLine("            Add-DriverResult 'Report' 'driver-decision-report' 'no-runtime-result' $null $null $null '无 gpu-protection-result.json，决策报告保持静态计划'");
        builder.AppendLine("        } else {");
        builder.AppendLine("            $reportObj = Get-Content -LiteralPath $decisionReport -Raw -Encoding UTF8 | ConvertFrom-Json");
        builder.AppendLine("            $runtimeObj = Get-Content -LiteralPath $gpuRuntimeFile -Raw -Encoding UTF8 | ConvertFrom-Json");
        builder.AppendLine("            $runtimeBlock = [ordered]@{");
        builder.AppendLine("                installVerified = [bool]$runtimeObj.installVerified");
        builder.AppendLine("                installedVersion = [string]$runtimeObj.installedVersion");
        builder.AppendLine("                hiddenUpdateCount = [int]$runtimeObj.hiddenUpdateCount");
        builder.AppendLine("                hiddenUpdateIds = @($runtimeObj.hiddenUpdateIds)");
        builder.AppendLine("                fallbackUsed = [string]$runtimeObj.fallbackUsed");
        builder.AppendLine("                companionApp = [string]$runtimeObj.companionApp");
        builder.AppendLine("                skippedReason = [string]$runtimeObj.skippedReason");
        builder.AppendLine("                appliedAtUtc = [DateTime]::UtcNow.ToString('o')");
        builder.AppendLine("                source = '" + GpuProtectionResultFileName + "'");
        builder.AppendLine("            }");
        builder.AppendLine("            if ($reportObj.PSObject.Properties.Name -contains 'gpuProtectionRuntime') { $reportObj.gpuProtectionRuntime = [pscustomobject]$runtimeBlock } else { $reportObj | Add-Member -NotePropertyName 'gpuProtectionRuntime' -NotePropertyValue ([pscustomobject]$runtimeBlock) -Force }");
        builder.AppendLine("            $reportObj | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $decisionReport -Encoding UTF8 -Force");
        builder.AppendLine("            Copy-Item -LiteralPath $decisionReport -Destination (Join-Path $resultDir 'driver-decision-report.json') -Force");
        builder.AppendLine("            Add-DriverResult 'Report' 'driver-decision-report' 'gpu-runtime-merged' $null $null $null ('report=' + $decisionReport)");
        builder.AppendLine("        }");
        builder.AppendLine("    } catch { Add-DriverResult 'Report' 'driver-decision-report' 'merge-failed' $null $_.Exception.HResult $_.Exception.GetType().FullName $_.Exception.Message }");
    }

    private static string BuildMergedWindowsUpdateScript(bool runWu)
    {
        var rules = DriverManifestLoader.LoadWindowsUpdateBlockRules(
            Path.Combine(AppContext.BaseDirectory, "manifests", "drivers"));
        return WindowsUpdateDriverService.BuildFirstLogonMergedScript(rules, runWu);
    }

    private static string BoolLiteral(bool value) => value ? "$true" : "$false";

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
