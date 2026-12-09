<#
.SYNOPSIS
  Registers WinRM credentials for the DesktopOps VM integration tests.
.DESCRIPTION
  Prompts for the VM user name and password, encrypts them with DPAPI
  (CurrentUser scope) and writes them to
  %ProgramData%\DesktopOps\credentials\<Name>.bin.
  The plaintext password is never written to disk or logs.
.PARAMETER Name
  Credential entry name used by --credential / DESKTOPOPS_VM_CREDENTIAL.
#>
[CmdletBinding()]
param(
    [string]$Name = 'vm'
)

$ErrorActionPreference = 'Stop'

# Windows PowerShell 5.1 requires loading System.Security for ProtectedData.
Add-Type -AssemblyName System.Security

if ($Name -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$') {
    throw "Invalid credential name '$Name'. Use letters, digits, dot, underscore or hyphen (1-64 chars)."
}

$user = Read-Host -Prompt 'VM user name (e.g. Administrator)'
if ([string]::IsNullOrWhiteSpace($user)) {
    throw 'User name must not be empty.'
}

$secure = Read-Host -Prompt 'VM password' -AsSecureString
if ($secure.Length -eq 0) {
    throw 'Password must not be empty.'
}

$directory = Join-Path $env:ProgramData 'DesktopOps\credentials'
New-Item -ItemType Directory -Path $directory -Force | Out-Null
$path = Join-Path $directory ($Name + '.bin')

$bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
try {
    $plain = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
    $payload = @{ user = $user; password = $plain } | ConvertTo-Json -Compress
    $bytes = [Text.Encoding]::UTF8.GetBytes($payload)
    $encrypted = [System.Security.Cryptography.ProtectedData]::Protect($bytes, $null, [System.Security.Cryptography.DataProtectionScope]::CurrentUser)
    [IO.File]::WriteAllBytes($path, $encrypted)
}
finally {
    $plain = $null
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
}

$account = "$env:USERDOMAIN\$env:USERNAME"
& icacls.exe $path /inheritance:r /grant:r "$($account):(F)" | Out-Null
if ($LASTEXITCODE -ne 0) {
    Write-Warning "icacls failed with exit code $LASTEXITCODE; please verify file permissions manually."
}

Write-Host "Credential '$Name' stored (DPAPI CurrentUser): $path"
Write-Host "Use: set DESKTOPOPS_VM_CREDENTIAL=$Name"
