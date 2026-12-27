using System.Globalization;
using System.Text;
using DesktopOps.Core.Unattend;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>登录后首登重任务打包结果。</summary>
/// <param name="Scripts">需要随部署落盘的协调脚本与步骤脚本。</param>
/// <param name="RegisterCommand">写入 FirstLogonCommands 的轻量注册命令；无步骤时为 null。</param>
/// <param name="Steps">按原顺序排列的步骤。</param>
public sealed record PostLogonBuildResult(
    IReadOnlyList<FirstLogonScriptFile> Scripts,
    FirstLogonCommandSpec? RegisterCommand,
    IReadOnlyList<PostLogonStep> Steps);

/// <summary>登录后首登重任务步骤描述。</summary>
/// <param name="Index">序号（从 1 开始）。</param>
/// <param name="Description">步骤描述。</param>
/// <param name="FileName">步骤脚本文件名。</param>
public sealed record PostLogonStep(int Index, string Description, string FileName);

/// <summary>
/// 把 OEM / 免疫 / 系统优化 / 系统精简的重命令外置为步骤脚本，
/// 并生成只负责注册任务与后台续跑的协调脚本，避免阻塞首次登录进入桌面。
/// </summary>
public static class PostLogonScriptBuilder
{
    private const string EncodedCommandPrefix =
        "powershell.exe -NoProfile -ExecutionPolicy Bypass -EncodedCommand ";

    /// <summary>把重命令列表转换为外置脚本与立即返回的注册命令。</summary>
    public static PostLogonBuildResult Build(IReadOnlyList<FirstLogonCommandSpec>? commands)
    {
        if (commands is null || commands.Count == 0)
        {
            return new PostLogonBuildResult([], null, []);
        }

        var scripts = new List<FirstLogonScriptFile>();
        var steps = new List<PostLogonStep>(commands.Count);
        for (var i = 0; i < commands.Count; i++)
        {
            var command = commands[i];
            var index = i + 1;
            var fileName = string.Create(
                CultureInfo.InvariantCulture,
                $"desktopops-postlogon-step-{index:000}.ps1");
            var description = string.IsNullOrWhiteSpace(command.Description)
                ? string.Create(CultureInfo.InvariantCulture, $"step-{index:000}")
                : command.Description;
            scripts.Add(new FirstLogonScriptFile(fileName, DecodeStepScript(command.CommandLine)));
            steps.Add(new PostLogonStep(index, description, fileName));
        }

        scripts.Insert(0, new FirstLogonScriptFile(
            PostLogonConstants.CoordinatorFileName,
            BuildCoordinatorScript(steps)));
        return new PostLogonBuildResult(scripts, BuildRegisterCommand(), steps);
    }

    /// <summary>生成立即返回的轻量注册命令（只注册任务，不在 oobeSystem 首登同步阶段执行重任务）。</summary>
    public static FirstLogonCommandSpec BuildRegisterCommand()
        => new(
            "DesktopOps post-logon register",
            "powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \""
            + PostLogonConstants.InOsCoordinatorPath + "\" -Register");

    private static string DecodeStepScript(string commandLine)
    {
        var trimmed = commandLine.Trim();
        if (trimmed.StartsWith(EncodedCommandPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var payload = trimmed[EncodedCommandPrefix.Length..].Trim();
            if (payload.Length > 0)
            {
                try
                {
                    var decoded = Encoding.Unicode.GetString(Convert.FromBase64String(payload));
                    if (!string.IsNullOrWhiteSpace(decoded))
                    {
                        return decoded;
                    }
                }
                catch (FormatException)
                {
                }
            }
        }

        return trimmed + "\r\n";
    }

    /// <summary>生成协调脚本全文：支持 -Register 与 -Run，含锁、状态续跑、UAC 回退、自删与自动重启。</summary>
    public static string BuildCoordinatorScript(IReadOnlyList<PostLogonStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        var fileList = string.Join(", ", steps.Select(step => "'" + Ps(step.FileName) + "'"));
        var nameList = string.Join(", ", steps.Select(step => "'" + Ps(step.Description) + "'"));
        var template = """
param([switch]$Register, [switch]$Run)
$ErrorActionPreference = 'Continue'
$taskName = 'DesktopOpsPostLogon'
$stateDir = Join-Path $env:ProgramData 'DesktopOps\postlogon'
New-Item -ItemType Directory -Force -Path $stateDir | Out-Null
$stateFile = Join-Path $stateDir 'state.json'
$logFile = Join-Path $stateDir 'postlogon.log'
function Log([string]$m) {
  try { Add-Content -LiteralPath $logFile -Value ((Get-Date).ToString('o') + ' ' + $m) -Encoding UTF8 } catch { }
}
$stepFiles = @(__STEP_FILES__)
$stepNames = @(__STEP_NAMES__)
$stepCount = __STEP_COUNT__

function Write-State([string]$status, [string]$current, [int]$currentIndex, [string]$errorText, [object[]]$steps, [string]$completedAt) {
  $now = (Get-Date).ToUniversalTime().ToString('o')
  $done = @()
  foreach ($s in $steps) { if ($s.status -eq 'Completed') { $done += $s.fileName } }
  $completedValue = if ([string]::IsNullOrWhiteSpace($completedAt)) { $null } else { $completedAt }
  $obj = [ordered]@{
    schemaVersion = 1
    status = $status
    currentStep = $current
    currentIndex = $currentIndex
    completedSteps = @($done)
    steps = @($steps)
    error = $errorText
    updatedAtUtc = $now
    completedAtUtc = $completedValue
  }
  try { [IO.File]::WriteAllText($stateFile, ($obj | ConvertTo-Json -Depth 8), (New-Object System.Text.UTF8Encoding($false))) }
  catch { Log ('state write failed: ' + $_.Exception.Message) }
}

function Test-IsAdmin {
  try {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    return ([Security.Principal.WindowsPrincipal]$id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
  } catch { return $false }
}

if ($Register) {
  try {
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $runLevel = if (Test-IsAdmin) { 'HighestAvailable' } else { 'Limited' }
    $startAt = (Get-Date).AddSeconds(25).ToString('yyyy-MM-ddTHH:mm:ss')
    $scriptPath = $PSCommandPath
    $escapedScript = [Security.SecurityElement]::Escape($scriptPath)
    $execArgs = '-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File &quot;' + $escapedScript + '&quot; -Run'
    $taskXml = @"
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Author>DesktopOps</Author>
    <Description>DesktopOps post-logon optimization coordinator.</Description>
  </RegistrationInfo>
  <Triggers>
    <TimeTrigger>
      <StartBoundary>$startAt</StartBoundary>
      <Enabled>true</Enabled>
    </TimeTrigger>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <Delay>PT25S</Delay>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>$sid</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>$runLevel</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>powershell.exe</Command>
      <Arguments>$execArgs</Arguments>
    </Exec>
  </Actions>
</Task>
"@
    $xmlPath = Join-Path $stateDir '__TASK_XML__'
    [IO.File]::WriteAllText($xmlPath, $taskXml, [Text.Encoding]::Unicode)
    & "$env:SystemRoot\System32\schtasks.exe" /create /f /tn $taskName /xml $xmlPath 2>&1 | Out-Null
    Log ('registered task exit=' + $LASTEXITCODE)
  } catch {
    Log ('register failed: ' + $_.Exception.Message)
  }
  exit 0
}

if (-not $Run) { exit 0 }

$lockStream = $null
try {
  $lockPath = Join-Path $stateDir 'postlogon.lock'
  $lockDeadline = (Get-Date).AddSeconds(5)
  while ($null -eq $lockStream -and (Get-Date) -lt $lockDeadline) {
    try {
      $lockStream = [IO.File]::Open($lockPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    } catch [IO.IOException] {
      Start-Sleep -Milliseconds 500
    }
  }
  if ($null -eq $lockStream) { Log 'another instance holds lock'; exit 0 }

  if (Test-Path -LiteralPath $stateFile) {
    try {
      $existing = Get-Content -LiteralPath $stateFile -Raw -Encoding UTF8 | ConvertFrom-Json
      if ($existing.status -eq 'Completed') { Log 'already completed'; exit 0 }
    } catch { }
  }

  $explorerDeadline = (Get-Date).AddSeconds(90)
  while ((Get-Date) -lt $explorerDeadline) {
    if ($null -ne (Get-Process -Name explorer -ErrorAction SilentlyContinue)) { break }
    Start-Sleep -Milliseconds 500
  }

  if (-not (Test-IsAdmin)) {
    $attemptFile = Join-Path $stateDir 'uac-attempts.txt'
    $attempt = 0
    if (Test-Path -LiteralPath $attemptFile) {
      try { $attempt = [int]((Get-Content -LiteralPath $attemptFile -ErrorAction SilentlyContinue | Select-Object -First 1)) } catch { $attempt = 0 }
    }
    if ($attempt -lt 2) {
      try { Set-Content -LiteralPath $attemptFile -Value ($attempt + 1) -Encoding ASCII -Force } catch { }
      Log ('requesting elevation attempt ' + ($attempt + 1))
      try { $lockStream.Close() } catch { }
      $lockStream = $null
      try {
        Start-Process -FilePath "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -Verb RunAs -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-WindowStyle', 'Hidden', '-File', $PSCommandPath, '-Run')
      } catch { Log ('elevation failed/canceled: ' + $_.Exception.Message) }
      exit 0
    }
    Log 'elevation retries exhausted; continuing limited'
  }

  $steps = @()
  $prevByName = @{}
  if (Test-Path -LiteralPath $stateFile) {
    try {
      $prev = Get-Content -LiteralPath $stateFile -Raw -Encoding UTF8 | ConvertFrom-Json
      foreach ($ps in @($prev.steps)) { if ($null -ne $ps.fileName) { $prevByName[[string]$ps.fileName] = $ps } }
    } catch { }
  }
  for ($i = 0; $i -lt $stepCount; $i++) {
    $fn = [string]$stepFiles[$i]
    $done = $false
    if ($prevByName.ContainsKey($fn)) {
      $old = $prevByName[$fn]
      if ($old.status -eq 'Completed') { $done = $true }
    }
    $steps += [ordered]@{
      index = $i + 1
      description = [string]$stepNames[$i]
      fileName = $fn
      status = $(if ($done) { 'Completed' } else { 'Pending' })
      exitCode = $(if ($done -and $prevByName.ContainsKey($fn)) { $prevByName[$fn].exitCode } else { $null })
      durationMs = $(if ($done -and $prevByName.ContainsKey($fn)) { $prevByName[$fn].durationMs } else { 0 })
      error = $null
    }
  }

  $firstPending = $null
  foreach ($s in $steps) { if ($s.status -ne 'Completed') { $firstPending = $s; break } }
  if ($null -eq $firstPending) {
    $doneAt = (Get-Date).ToUniversalTime().ToString('o')
    Write-State 'Completed' '' 0 '' $steps $doneAt
    & "$env:SystemRoot\System32\schtasks.exe" /delete /f /tn $taskName 2>&1 | Out-Null
    & "$env:SystemRoot\System32\shutdown.exe" /r /t 5 /c 'DesktopOps optimization complete' 2>&1 | Out-Null
    exit 0
  }

  Write-State 'Running' ([string]$firstPending.description) ([int]$firstPending.index) '' $steps ''

  foreach ($s in $steps) {
    if ($s.status -eq 'Completed') { continue }
    $s.status = 'Running'
    $s.error = $null
    Write-State 'Running' ([string]$s.description) ([int]$s.index) '' $steps ''
    Log ('step start ' + $s.index + ': ' + $s.fileName)
    $stepPath = Join-Path $PSScriptRoot ([string]$s.fileName)
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $code = 1
    try {
      & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File $stepPath *>> $logFile
      $code = $LASTEXITCODE
      if ($null -eq $code) { $code = 0 }
    } catch {
      $code = 1
      $s.error = $_.Exception.Message
    }
    $sw.Stop()
    $s.durationMs = [long]$sw.ElapsedMilliseconds
    $s.exitCode = [int]$code
    if ($code -eq 0) {
      $s.status = 'Completed'
      Write-State 'Running' ([string]$s.description) ([int]$s.index) '' $steps ''
      Log ('step done ' + $s.index + ' exit=0 ms=' + $s.durationMs)
    } else {
      $s.status = 'Failed'
      if ([string]::IsNullOrEmpty([string]$s.error)) { $s.error = 'step exit=' + $code }
      Write-State 'Failed' ([string]$s.description) ([int]$s.index) ([string]$s.error) $steps ''
      Log ('step failed ' + $s.index + ' exit=' + $code + ' ' + $s.error)
      exit 1
    }
  }

  $completedAt = (Get-Date).ToUniversalTime().ToString('o')
  Write-State 'Completed' '' 0 '' $steps $completedAt
  Log 'all steps completed; scheduling reboot'
  & "$env:SystemRoot\System32\schtasks.exe" /delete /f /tn $taskName 2>&1 | Out-Null
  try { Remove-Item -LiteralPath (Join-Path $stateDir 'uac-attempts.txt') -Force -ErrorAction SilentlyContinue } catch { }
  & "$env:SystemRoot\System32\shutdown.exe" /r /t 5 /c 'DesktopOps optimization complete' 2>&1 | Out-Null
  exit 0
} catch {
  Log ('coordinator failed: ' + $_.Exception.Message)
  exit 1
} finally {
  if ($null -ne $lockStream) { try { $lockStream.Close() } catch { } }
}
""";
        return template
            .Replace("__STEP_FILES__", fileList, StringComparison.Ordinal)
            .Replace("__STEP_NAMES__", nameList, StringComparison.Ordinal)
            .Replace("__STEP_COUNT__", steps.Count.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("__TASK_XML__", PostLogonConstants.TaskXmlFileName, StringComparison.Ordinal);
    }

    private static string Ps(string value) => value.Replace("'", "''", StringComparison.Ordinal);
}
