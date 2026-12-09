[CmdletBinding()]
param(
    [string]$ArtifactsRoot,
    [string]$OutputPath
)

$ErrorActionPreference = 'Stop'
$scriptRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = Split-Path -Parent $scriptRoot

if (-not $ArtifactsRoot) {
    $artifactsBase = Join-Path $repoRoot 'docs\testing\artifacts'
    if (-not (Test-Path $artifactsBase)) {
        throw "No artifacts directory: $artifactsBase"
    }
    $ArtifactsRoot = Get-ChildItem -Path $artifactsBase -Directory |
        Sort-Object Name -Descending |
        Select-Object -First 1 -ExpandProperty FullName
    if (-not $ArtifactsRoot) {
        throw "No artifacts under $artifactsBase"
    }
}
if (-not $OutputPath) {
    $OutputPath = Join-Path $repoRoot 'docs\testing\P4-A-test-report.md'
}

$cases = @()
$casesPath = Join-Path $ArtifactsRoot 'cases.jsonl'
if (Test-Path $casesPath) {
    $cases = @(Get-Content $casesPath | Where-Object { $_.Trim() } | ForEach-Object { $_ | ConvertFrom-Json })
}
$commands = @()
$commandsPath = Join-Path $ArtifactsRoot 'commands.jsonl'
if (Test-Path $commandsPath) {
    $commands = @(Get-Content $commandsPath | Where-Object { $_.Trim() } | ForEach-Object { $_ | ConvertFrom-Json })
}

$envInfo = $null
$envPath = Join-Path $ArtifactsRoot 'env.json'
if (Test-Path $envPath) {
    $envInfo = Get-Content $envPath -Raw | ConvertFrom-Json
}

$passed = @($cases | Where-Object { $_.status -eq 'Passed' }).Count
$failed = @($cases | Where-Object { $_.status -eq 'Failed' }).Count
$aborted = @($cases | Where-Object { $_.status -eq 'Aborted' }).Count

$lines = New-Object System.Collections.Generic.List[string]
$lines.Add('# P4-A 远程执行测试报告（自动生成）')
$lines.Add('')
$lines.Add("- 生成时间：$((Get-Date).ToString('yyyy-MM-dd HH:mm:ss'))")
$lines.Add("- 证据目录：``$ArtifactsRoot``")
if ($null -ne $envInfo) {
    $lines.Add("- 目标主机：$($envInfo.settings.Host):$($envInfo.settings.Port)（凭据条目 $($envInfo.settings.CredentialName)）")
    $lines.Add("- 开发机：$($envInfo.machine) / $($envInfo.user)")
}
$lines.Add('')
$lines.Add('## 汇总')
$lines.Add('')
$lines.Add('| 通过 | 失败 | 中止 | 远程调用 |')
$lines.Add('| --- | --- | --- | --- |')
$lines.Add("| $passed | $failed | $aborted | $($commands.Count) |")
$lines.Add('')
$lines.Add('## 用例明细')
$lines.Add('')
$lines.Add('| 用例 | 标题 | 结果 | 耗时(s) | 远程调用 |')
$lines.Add('| --- | --- | --- | --- | --- |')
foreach ($case in $cases) {
    $callCount = @($commands | Where-Object { $_.caseId -eq $case.caseId }).Count
    $duration = [math]::Round(($case.durationMs / 1000), 1)
    $lines.Add("| $($case.caseId) | $($case.title) | $($case.status) | $duration | $callCount |")
}
$lines.Add('')
$failedCases = @($cases | Where-Object { $_.status -ne 'Passed' })
if ($failedCases.Count -gt 0) {
    $lines.Add('## 失败原因')
    $lines.Add('')
    foreach ($case in $failedCases) {
        $lines.Add("### $($case.caseId) $($case.title)")
        $lines.Add('')
        $lines.Add("- 状态：$($case.status)")
        $lines.Add("- 说明：$($case.message)")
        $caseCalls = @($commands | Where-Object { $_.caseId -eq $case.caseId })
        foreach ($call in $caseCalls) {
            $line = "- 调用 ``$($call.name)``：exit=$($call.exitCode)，succeeded=$($call.succeeded)，attempts=$($call.attempts)，durationMs=$([math]::Round($call.durationMs, 1))"
            if ($call.message) {
                $line = $line + "，message=$($call.message)"
            }
            $lines.Add($line)
        }
        $lines.Add('')
    }
}
$lines.Add('## 复现命令')
$lines.Add('')
$lines.Add('```powershell')
$lines.Add('dotnet test tests/DesktopOps.Integration.Tests --filter "Tier=L1"')
$lines.Add('dotnet test tests/DesktopOps.Integration.Tests --filter "Tier=L2"')
$lines.Add('powershell -File scripts/test-report.ps1')
$lines.Add('```')
$lines.Add('')
$lines.Add('## 证据文件')
$lines.Add('')
$lines.Add('- `env.json`：目标主机与开发机环境快照')
$lines.Add('- `cases.jsonl`：用例级结果记录')
$lines.Add('- `commands.jsonl`：每次远程调用摘要（目标、脚本名、退出码、耗时）')
$lines.Add('- `calls/`：逐次调用的脚本全文与结果')

$content = $lines -join "`r`n"
$encoding = New-Object System.Text.UTF8Encoding($false)
[IO.File]::WriteAllText($OutputPath, $content, $encoding)
Write-Host "Report written: $OutputPath"
