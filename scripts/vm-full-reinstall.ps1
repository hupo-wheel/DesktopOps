param(
  [Parameter(Mandatory=$true)][ValidateSet('preflight','wizard','collect','restore','all')][string]$Action,
  [Parameter(Mandatory=$true)][string]$Vmx,
  [string]$Snapshot = '',
  [string]$ComputerName = '172.16.20.10',
  [string]$CredName = 'vm10',
  [string]$EvidenceDir = '',
  [string]$AppZip = '',
  [string]$SourcePath = '',
  [string]$FirpeSource = '',
  [string]$UserName = 'Administrator',
  [switch]$StartDeploy,
  [switch]$RestoreOnExit,
  [switch]$NoStart,
  [int]$WizardTimeoutSec = 900,
  [int]$RebootTimeoutSec = 600
)
$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$guestDir = Join-Path $scriptDir 'vm-full-reinstall'
$vmwareDir = 'C:\Program Files\VMware\VMware Workstation'
$vmrun = Join-Path $vmwareDir 'vmrun.exe'
$vmcli = Join-Path $vmwareDir 'vmcli.exe'
$script:LogFile = $null
$script:GuestScripts = @('guest-preflight.ps1','guest-launch-app.ps1','guest-run-uia.ps1','guest-uia.ps1','guest-collect.ps1')

if (-not $EvidenceDir) {
  $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
  $EvidenceDir = Join-Path $scriptDir 'artifacts\vm-full-reinstall'
  $EvidenceDir = Join-Path $EvidenceDir $stamp
}
New-Item -ItemType Directory -Path $EvidenceDir -Force | Out-Null
$script:LogFile = Join-Path $EvidenceDir 'run.log'

function Log([string]$m) {
  $line = '[' + (Get-Date -Format 'HH:mm:ss') + '] ' + $m
  Write-Output $line
  Add-Content -LiteralPath $script:LogFile -Value $line -Encoding UTF8
}
function Quote-Arg([string]$a) {
  if ($a -match '[\s"]') { return '"' + ($a -replace '"','\"') + '"' }
  return $a
}
function Invoke-Tool([string]$exe, [string[]]$arguments, [int]$timeoutMs = 600000) {
  $psi = New-Object System.Diagnostics.ProcessStartInfo($exe, (($arguments | ForEach-Object { Quote-Arg $_ }) -join ' '))
  $psi.UseShellExecute = $false
  $psi.CreateNoWindow = $true
  $psi.RedirectStandardOutput = $true
  $psi.RedirectStandardError = $true
  $p = [System.Diagnostics.Process]::Start($psi)
  if (-not $p.WaitForExit($timeoutMs)) { try { $p.Kill() } catch { }; throw ($exe + ' timed out') }
  return @{ exit = $p.ExitCode; out = $p.StandardOutput.ReadToEnd(); err = $p.StandardError.ReadToEnd() }
}
function Test-VmRunning {
  $r = Invoke-Tool $vmrun @('list') 30000
  $leaf = Split-Path -Leaf $Vmx
  return ($r.out -match [regex]::Escape($leaf))
}
function Wait-Tcp([string]$ip, [int]$port, [int]$timeoutSec) {
  $deadline = (Get-Date).AddSeconds($timeoutSec)
  do {
    try {
      $c = New-Object System.Net.Sockets.TcpClient
      $ar = $c.BeginConnect($ip, $port, $null, $null)
      if ($ar.AsyncWaitHandle.WaitOne(800)) { try { $c.EndConnect($ar); $c.Close(); return $true } catch { } }
      $c.Close()
    } catch { }
    Start-Sleep -Seconds 2
  } while ((Get-Date) -lt $deadline)
  return $false
}
function Get-SnapshotUid([string]$name) {
  $r = Invoke-Tool $vmcli @($Vmx, 'Snapshot', 'query') 30000
  $text = $r.out
  $rx = [regex]::new('(?ms)-\s*displayName:\s*(?<n>[^\r\n]+)\r?\n\s*parentUID:[^\r\n]*\r?\n\s*uid:\s*(?<u>\d+)')
  foreach ($m in $rx.Matches($text)) {
    if ($m.Groups['n'].Value.Trim() -eq $name) { return $m.Groups['u'].Value }
  }
  return $null
}
function New-GuestCredential([string]$name) {
  Add-Type -AssemblyName System.Security
  $path = Join-Path $env:ProgramData ('DesktopOps\credentials\' + $name + '.bin')
  if (-not (Test-Path -LiteralPath $path)) { throw ('missing DPAPI credential: ' + $path) }
  $raw = [IO.File]::ReadAllBytes($path)
  $json = [Text.Encoding]::UTF8.GetString([Security.Cryptography.ProtectedData]::Unprotect($raw, $null, [Security.Cryptography.DataProtectionScope]::CurrentUser))
  $obj = $json | ConvertFrom-Json
  New-Object System.Management.Automation.PSCredential($obj.user, (ConvertTo-SecureString $obj.password -AsPlainText -Force))
}
function New-GuestSession {
  $cred = New-GuestCredential $CredName
  $opt = New-PSSessionOption -OpenTimeout 10000
  return (New-PSSession -ComputerName $ComputerName -Credential $cred -SessionOption $opt -ErrorAction Stop)
}
function Push-GuestFile($session, [string]$local, [string]$remote) {
  Copy-Item -LiteralPath $local -Destination $remote -ToSession $session -Force
}
function Push-GuestText($session, [string]$text, [string]$remote, [bool]$bom = $false) {
  $tmp = Join-Path $EvidenceDir ('push-' + [Guid]::NewGuid().ToString('N') + '.tmp')
  $enc = New-Object System.Text.UTF8Encoding($bom)
  [IO.File]::WriteAllText($tmp, $text, $enc)
  try { Push-GuestFile $session $tmp $remote } finally { Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue }
}
function Invoke-GuestFile($session, [string]$file, [string[]]$arguments = @()) {
  return (Invoke-Command -Session $session -FilePath $file -ArgumentList $arguments -ErrorAction Stop | Out-String).Trim()
}
function Get-GuestText($session, [string]$remote) {
  $b64 = (Invoke-Command -Session $session -ScriptBlock {
    param($p)
    if (Test-Path -LiteralPath $p) { [Convert]::ToBase64String([IO.File]::ReadAllBytes($p)) } else { 'MISSING' }
  } -ArgumentList $remote | Out-String).Trim()
  if ($b64 -eq 'MISSING' -or -not $b64) { return $null }
  return [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($b64))
}
function Save-GuestFile($session, [string]$remote, [string]$localName) {
  $text = Get-GuestText $session $remote
  if ($null -ne $text) {
    [IO.File]::WriteAllText((Join-Path $EvidenceDir $localName), $text, (New-Object System.Text.UTF8Encoding($false)))
    Log ('saved ' + $localName + ' bytes=' + $text.Length)
  } else { Log ('missing guest file ' + $remote) }
}
function Install-GuestScripts($session) {
  Invoke-Command -Session $session -ScriptBlock { New-Item -ItemType Directory -Path 'C:\dops' -Force | Out-Null } | Out-Null
  foreach ($g in $script:GuestScripts) {
    $src = Join-Path $guestDir $g
    if (-not (Test-Path -LiteralPath $src)) { throw ('missing guest script: ' + $src) }
    Push-GuestFile $session $src ('C:\dops\' + $g)
  }
}
function Save-Screenshot([string]$name) {
  $path = Join-Path $EvidenceDir $name
  try {
    $r = Invoke-Tool $vmcli @($Vmx, 'MKS', 'captureScreenshot', $path) 30000
    if ((Test-Path -LiteralPath $path) -and ((Get-Item $path).Length -gt 0)) { Log ('screenshot ' + $name); return $true }
    Log ('screenshot failed ' + $name + ' err=' + ($r.err -replace '\s+',' '))
  } catch { Log ('screenshot exception ' + $name + ' ' + $_.Exception.Message) }
  return $false
}
function Send-Uia($session, [string]$cmd, [int]$waitSec = 5) {
  Push-GuestText $session $cmd 'C:\dops\uia-cmd.txt' $true
  Invoke-Command -Session $session -ScriptBlock { Remove-Item 'C:\dops\uia.txt' -Force -ErrorAction SilentlyContinue } | Out-Null
  $null = Invoke-GuestFile $session (Join-Path $guestDir 'guest-run-uia.ps1') @()
  Start-Sleep -Seconds $waitSec
  $tree = Get-GuestText $session 'C:\dops\uia.txt'
  if ($null -eq $tree) { $tree = '' }
  [IO.File]::WriteAllText((Join-Path $EvidenceDir 'last-ui-tree.txt'), $tree, (New-Object System.Text.UTF8Encoding($false)))
  return $tree
}
function Wait-UiaText($session, [string]$needle, [int]$timeoutSec) {
  $deadline = (Get-Date).AddSeconds($timeoutSec)
  $tree = ''
  do {
    $tree = Send-Uia $session 'tree' 4
    if ($tree -match [regex]::Escape($needle)) { return $tree }
    Start-Sleep -Seconds 2
  } while ((Get-Date) -lt $deadline)
  throw ('UI wait timeout for: ' + $needle)
}
function Do-StartVm {
  if (Test-VmRunning) { Log 'vm already running'; return }
  $r = Invoke-Tool $vmrun @('start', $Vmx, 'nogui') 120000
  Log ('vmrun start exit=' + $r.exit + ' ' + ($r.err -replace '\s+',' '))
}
function Do-Restore {
  $uid = $null
  if ($Snapshot) { $uid = Get-SnapshotUid $Snapshot }
  if (-not $uid) { throw ('snapshot not found or not specified: ' + $Snapshot) }
  Log ('stopping vm and reverting to ' + $Snapshot + ' uid=' + $uid)
  try { $null = Invoke-Tool $vmcli @($Vmx, 'Power', 'Stop', '-o', 'hard') 60000 } catch { Log ('power stop warning ' + $_.Exception.Message) }
  Start-Sleep -Seconds 3
  $r = Invoke-Tool $vmcli @($Vmx, 'Snapshot', 'Revert', $uid) 120000
  Log ('snapshot revert exit=' + $r.exit + ' ' + (($r.out + ' ' + $r.err) -replace '\s+',' '))
  if ($r.exit -ne 0) { throw ('snapshot revert failed: ' + $r.err) }
}
function Do-Dispatch([string]$name) {
  switch ($name) {
    'preflight' {
      if (-not (Test-Path -LiteralPath $Vmx)) { throw ('vmx not found: ' + $Vmx) }
      if ($Snapshot) {
        $uid = Get-SnapshotUid $Snapshot
        Log ('snapshot ' + $Snapshot + ' uid=' + $uid)
        if (-not $uid) { throw ('snapshot not found: ' + $Snapshot) }
      }
      if (-not $NoStart) { Do-StartVm }
      if (-not (Wait-Tcp $ComputerName 5985 180)) { throw 'WinRM 5985 not reachable' }
      $s = New-GuestSession
      try {
        Install-GuestScripts $s
        $envJson = Invoke-GuestFile $s (Join-Path $guestDir 'guest-preflight.ps1')
        [IO.File]::WriteAllText((Join-Path $EvidenceDir 'env.json'), $envJson, (New-Object System.Text.UTF8Encoding($false)))
        Log ('preflight ' + $envJson)
        $null = Save-Screenshot '00-preflight.png'
      } finally { Remove-PSSession $s }
    }
    'wizard' {
      if (-not $AppZip -or -not (Test-Path -LiteralPath $AppZip)) { throw 'AppZip required for wizard action' }
      if (-not $SourcePath) { throw 'SourcePath required for wizard action' }
      if (-not (Wait-Tcp $ComputerName 5985 30)) { throw 'WinRM 5985 not reachable' }
      $s = New-GuestSession
      try {
        Install-GuestScripts $s
        Push-GuestFile $s $AppZip 'C:\dops\app.zip'
        $launch = Invoke-GuestFile $s (Join-Path $guestDir 'guest-launch-app.ps1') @('C:\dops\app.zip','C:\dops\app',$UserName)
        Log ('launch ' + $launch)
        Start-Sleep -Seconds 6
        $tree = Send-Uia $s 'tree' 4
        if ($tree -notmatch 'StartDeployButton') { throw 'DesktopOps App main page not visible' }
        $null = Send-Uia $s "invoke`nStartDeployButton" 5
        $null = Save-Screenshot '10-wizard-source.png'
        $null = Send-Uia $s ("setvalue`nEdit#0`n" + $SourcePath) 4
        $null = Send-Uia $s ("invoke`n" + [char]0x83B7 + [char]0x53D6 + [char]0x5E76 + [char]0x6821 + [char]0x9A8C) 6
        $null = Wait-UiaText $s ([string]([char]0x7B2C) + ' 1 ' + [char]0x6B65) $WizardTimeoutSec
        $null = Save-Screenshot '11-wizard-version.png'
        $null = Send-Uia $s ("invoke`n" + [char]0x4E0B + [char]0x4E00 + [char]0x6B65 + [char]0xFF1A + [char]0x5B89 + [char]0x88C5 + [char]0x4F4D + [char]0x7F6E) 8
        $tree = Wait-UiaText $s ([string]([char]0x7B2C) + ' 2 ' + [char]0x6B65) 180
        $null = Save-Screenshot '12-wizard-location.png'
        $null = Send-Uia $s "invoke`nNextButton" 5
        $null = Wait-UiaText $s ([string]([char]0x7B2C) + ' 3 ' + [char]0x6B65) 120
        $null = Save-Screenshot '13-wizard-username.png'
        $null = Send-Uia $s ("invoke`n" + [char]0x4E0B + [char]0x4E00 + [char]0x6B65 + [char]0xFF1A + [char]0x786E + [char]0x8BA4 + [char]0x5F00 + [char]0x59CB) 8
        $null = Wait-UiaText $s ([string]([char]0x8F6F) + [char]0x4EF6 + [char]0x5B89 + [char]0x88C5) 120
        $null = Send-Uia $s ("invoke`n" + [char]0x4E0B + [char]0x4E00 + [char]0x6B65) 6
        $null = Wait-UiaText $s ([string]([char]0x786E) + [char]0x8BA4 + [char]0x4E0E + [char]0x5F00 + [char]0x59CB) 120
        if ($FirpeSource) {
          $null = Send-Uia $s ("expand`n" + [char]0x5B89 + [char]0x88C5 + [char]0x73AF + [char]0x5883 + [char]0x6765 + [char]0x6E90) 3
          if ($FirpeSource.ToLowerInvariant().EndsWith('.iso')) {
            $null = Send-Uia $s ("select`nISO " + [char]0x6587 + [char]0x4EF6) 3
          } else {
            $null = Send-Uia $s ("select`n" + [char]0x672C + [char]0x5730 + [char]0x76EE + [char]0x5F55) 3
          }
          $null = Send-Uia $s ("setvalue`nEdit#0`n" + $FirpeSource) 3
          $null = Send-Uia $s ("invoke`n" + [char]0x91CD + [char]0x65B0 + [char]0x68C0 + [char]0x67E5) 12
        }
        $tree = Send-Uia $s 'tree' 4
        $null = Save-Screenshot '14-wizard-confirm.png'
        if ($StartDeploy) {
          $null = Send-Uia $s ("invoke`n" + [char]0x5F00 + [char]0x59CB + [char]0x6267 + [char]0x884C) 5
          $deadline = (Get-Date).AddSeconds(60)
          while ((Get-Date) -lt $deadline) {
            $t = Send-Uia $s 'tree' 3
            if ($t -match 'PrimaryButton') { break }
            Start-Sleep -Seconds 1
          }
          Start-Sleep -Seconds 11
          $null = Send-Uia $s 'invoke PrimaryButton'.Replace(' ','`n') 6
          $null = Save-Screenshot '15-execution-center.png'
          Log 'waiting for WinRM drop (reboot to PE)'
          $dropDeadline = (Get-Date).AddSeconds($RebootTimeoutSec)
          $dropped = $false
          while ((Get-Date) -lt $dropDeadline) {
            $c = New-Object System.Net.Sockets.TcpClient
            $ar = $c.BeginConnect($ComputerName, 5985, $null, $null)
            $up = $false
            if ($ar.AsyncWaitHandle.WaitOne(800)) { try { $c.EndConnect($ar); $up = $true } catch { } }
            $c.Close()
            if (-not $up) { $dropped = $true; break }
            Start-Sleep -Seconds 5
          }
          Log ('winrm dropped=' + $dropped)
          if ($dropped) {
            for ($i = 1; $i -le 8; $i++) {
              Start-Sleep -Seconds 20
              $null = Save-Screenshot ('20-pe-' + $i.ToString('00') + '.png')
            }
          }
        }
        Log 'wizard action finished'
      } finally { Remove-PSSession $s }
    }
    'collect' {
      if (-not (Wait-Tcp $ComputerName 5985 30)) { throw 'WinRM 5985 not reachable' }
      $s = New-GuestSession
      try {
        Install-GuestScripts $s
        $txt = Invoke-GuestFile $s (Join-Path $guestDir 'guest-collect.ps1')
        [IO.File]::WriteAllText((Join-Path $EvidenceDir 'collect.txt'), $txt, (New-Object System.Text.UTF8Encoding($false)))
        Log ('collect ' + $txt)
        Save-GuestFile $s 'C:\ProgramData\DesktopOps\postlogon\state.json' 'postlogon-state.json'
        Save-GuestFile $s 'C:\ProgramData\DesktopOps\postlogon\postlogon.log' 'postlogon.log'
        $firstLog = (Invoke-Command -Session $s -ScriptBlock { (Get-ChildItem 'C:\ProgramData\DesktopOps' -Recurse -File -Filter 'first-logon.log' -ErrorAction SilentlyContinue | Select-Object -First 1).FullName } | Out-String).Trim()
        if ($firstLog) { Save-GuestFile $s $firstLog 'first-logon.log' }
        Save-GuestFile $s 'C:\ProgramData\DesktopOps\post-deploy.json' 'post-deploy.json'
        Save-GuestFile $s 'C:\ProgramData\DesktopOps\cleanup-report.json' 'cleanup-report.json'
        $null = Save-Screenshot '90-collect.png'
      } finally { Remove-PSSession $s }
    }
    'restore' { Do-Restore }
    'all' {
      Do-Dispatch 'preflight'
      try {
        Do-Dispatch 'wizard'
      } finally {
        if ($RestoreOnExit) { Do-Dispatch 'restore' }
      }
    }
  }
}

try {
  Log ('=== vm-full-reinstall action=' + $Action + ' vmx=' + $Vmx + ' evidence=' + $EvidenceDir)
  Do-Dispatch $Action
  Log '=== done'
} catch {
  Log ('FAILED: ' + $_.Exception.Message)
  if ($RestoreOnExit) { try { Do-Dispatch 'restore' } catch { Log ('restore-on-error failed: ' + $_.Exception.Message) } }
  exit 1
}
