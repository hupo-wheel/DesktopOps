using System.Text.RegularExpressions;

namespace DesktopOps.Infrastructure.Remote;

/// <summary>远程验证脚本库：预检、指纹、快照、可逆自检、计划步骤与清理。</summary>
public static partial class RemoteProbeScripts
{
    /// <summary>连通性自检：WinRM 元信息、OS、管理员、磁盘、运行时。</summary>
    /// <returns>目标机 PowerShell 脚本。</returns>
    public const string Preflight = """
$os = Get-CimInstance -ClassName Win32_OperatingSystem
$isAdmin = ([System.Security.Principal.WindowsPrincipal][System.Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)
$disk = Get-CimInstance -ClassName Win32_LogicalDisk -Filter ("DeviceID='" + $env:SystemDrive + "'")
$freeSpaceGB = 0
if ($null -ne $disk) {
    $freeSpaceGB = [math]::Round(($disk.FreeSpace / 1GB), 2)
}
$appSdkRegistry = Test-Path -Path 'HKLM:\SOFTWARE\Microsoft\WindowsAppRuntime'
$appSdkPackages = @()
$appSdkError = $null
try {
    $appSdkPackages = @(Get-AppxPackage -AllUsers -ErrorAction Stop | Where-Object { $_.Name -like '*WindowsAppRuntime*' } | ForEach-Object { $_.Name })
} catch {
    $appSdkError = $_.Exception.Message
}
$dotnetKey = 'HKLM:\SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.NETCore.App'
$dotnetRuntimes = @()
if (Test-Path -Path $dotnetKey) {
    $dotnetRuntimes = @(Get-ChildItem -Path $dotnetKey | ForEach-Object { $_.PSChildName })
}
[pscustomobject]@{
    computerName = $env:COMPUTERNAME
    userName = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
    osCaption = $os.Caption
    osVersion = $os.Version
    osBuild = $os.BuildNumber
    isAdministrator = $isAdmin
    systemDrive = $env:SystemDrive
    freeSpaceGB = $freeSpaceGB
    hasWindowsAppSdk = ($appSdkRegistry -or ($appSdkPackages.Count -gt 0))
    appSdkPackageCount = $appSdkPackages.Count
    appSdkError = $appSdkError
    dotnetRuntimes = $dotnetRuntimes
    psVersion = $PSVersionTable.PSVersion.ToString()
}
""";

    /// <summary>指纹采集：OS、卷、驱动、软件、服务。</summary>
    /// <returns>目标机 PowerShell 脚本。</returns>
    public const string Fingerprint = """
$os = Get-CimInstance -ClassName Win32_OperatingSystem
$drivers = @(Get-CimInstance -ClassName Win32_PnPSignedDriver)
$driverSample = @($drivers | Select-Object -First 50 -Property DeviceName, DriverVersion, Manufacturer)
$uninstallPaths = @(
    'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*',
    'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*'
)
$software = @(Get-ItemProperty -Path $uninstallPaths -ErrorAction SilentlyContinue |
    Where-Object { $_.DisplayName } |
    Select-Object -ExpandProperty DisplayName |
    Sort-Object -Unique)
$services = @(Get-Service | ForEach-Object { $_.Name + '|' + $_.Status })
$volumes = @(Get-CimInstance -ClassName Win32_LogicalDisk -Filter 'DriveType=3' |
    ForEach-Object { [pscustomobject]@{ drive = $_.DeviceID; freeGB = [math]::Round($_.FreeSpace / 1GB, 2); totalGB = [math]::Round($_.Size / 1GB, 2) } })
[pscustomobject]@{
    computerName = $env:COMPUTERNAME
    osCaption = $os.Caption
    osVersion = $os.Version
    osBuild = $os.BuildNumber
    driverCount = $drivers.Count
    driverSample = $driverSample
    softwareCount = $software.Count
    softwareTop = @($software | Select-Object -First 100)
    serviceCount = $services.Count
    serviceSample = @($services | Select-Object -First 50)
    volumes = $volumes
}
""";

    /// <summary>前后状态快照：服务、软件、测试根目录文件清单。</summary>
    /// <returns>目标机 PowerShell 脚本。</returns>
    public const string Snapshot = """
$testRoot = Join-Path $env:TEMP 'DesktopOpsSelfTest'
$testFiles = @()
if (Test-Path -LiteralPath $testRoot) {
    $testFiles = @(Get-ChildItem -LiteralPath $testRoot -Recurse -File -ErrorAction SilentlyContinue |
        Select-Object -First 200 -Property FullName, Length, LastWriteTimeUtc)
}
$uninstallPaths = @(
    'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*',
    'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*'
)
$software = @(Get-ItemProperty -Path $uninstallPaths -ErrorAction SilentlyContinue |
    Where-Object { $_.DisplayName } |
    Select-Object -ExpandProperty DisplayName |
    Sort-Object -Unique)
$services = @(Get-Service | ForEach-Object { $_.Name + '|' + $_.Status })
[pscustomobject]@{
    capturedAtUtc = (Get-Date).ToUniversalTime().ToString('o')
    computerName = $env:COMPUTERNAME
    services = $services
    software = $software
    testRoot = $testRoot
    testFiles = $testFiles
}
""";

    /// <summary>只读清点：当前用户已安装与在线预置（新用户自动安装）的 AppX 包。</summary>
    /// <returns>目标机 PowerShell 脚本。</returns>
    public const string AppxInventory = """
$installed = @()
$installedError = $null
try {
    $installed = @(Get-AppxPackage -AllUsers -ErrorAction Stop | Sort-Object Name | ForEach-Object {
        [pscustomobject]@{
            name = $_.Name
            packageFullName = $_.PackageFullName
            packageFamilyName = $_.PackageFamilyName
            version = [string]$_.Version
            publisherId = $_.PublisherId
            isFramework = [bool]$_.IsFramework
            isResourcePackage = [bool]$_.IsResourcePackage
            nonRemovable = [bool]$_.NonRemovable
            signatureKind = [string]$_.SignatureKind
        }
    })
} catch {
    $installedError = $_.Exception.Message
}
$provisioned = @()
$provisionedError = $null
try {
    $provisioned = @(Get-AppxProvisionedPackage -Online -ErrorAction Stop | Sort-Object DisplayName | ForEach-Object {
        [pscustomobject]@{
            displayName = $_.DisplayName
            packageName = $_.PackageName
            version = [string]$_.Version
        }
    })
} catch {
    $provisionedError = $_.Exception.Message
}
[pscustomobject]@{
    capturedAtUtc = (Get-Date).ToUniversalTime().ToString('o')
    computerName = $env:COMPUTERNAME
    userName = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
    installedCount = $installed.Count
    installedError = $installedError
    installed = $installed
    provisionedCount = $provisioned.Count
    provisionedError = $provisionedError
    provisioned = $provisioned
}
""";

    /// <summary>L2 文件自检：写入/读取/删除探测文件，支持幂等复跑。</summary>
    /// <param name="runId">运行标识（字母数字，≤32 字符）。</param>
    /// <returns>目标机 PowerShell 脚本。</returns>
    public static string BuildFileSelfTest(string runId)
    {
        ValidateRunId(runId);
        return $$"""
$runId = '{{runId}}'
$root = Join-Path $env:TEMP ('DesktopOpsSelfTest\' + $runId)
$file = Join-Path $root 'probe.txt'
$existed = Test-Path -LiteralPath $file
if (-not $existed) {
    New-Item -ItemType Directory -Path $root -Force | Out-Null
    [IO.File]::WriteAllText($file, 'DesktopOpsSelfTest', [Text.Encoding]::ASCII)
}
$content = [IO.File]::ReadAllText($file, [Text.Encoding]::ASCII).Trim()
[pscustomobject]@{
    runId = $runId
    file = $file
    existedBefore = $existed
    skipped = $existed
    verified = ($content -eq 'DesktopOpsSelfTest')
}
""";
    }

    /// <summary>L2 注册表自检：HKCU 与 HKLM 测试键（reg.exe 路径），支持幂等复跑。</summary>
    /// <param name="runId">运行标识（字母数字，≤32 字符）。</param>
    /// <returns>目标机 PowerShell 脚本。</returns>
    public static string BuildRegistrySelfTest(string runId)
    {
        ValidateRunId(runId);
        return $$"""
$runId = '{{runId}}'
$targets = @(
    @{ Hive = 'HKCU'; RegPath = ('HKCU\Software\DesktopOpsSelfTest\' + $runId); PsPath = ('HKCU:\Software\DesktopOpsSelfTest\' + $runId) },
    @{ Hive = 'HKLM'; RegPath = ('HKLM\Software\DesktopOpsSelfTest\' + $runId); PsPath = ('HKLM:\Software\DesktopOpsSelfTest\' + $runId) }
)
$results = @()
foreach ($target in $targets) {
    & reg.exe query $target.RegPath /v Probe 2>$null | Out-Null
    $valueExists = ($LASTEXITCODE -eq 0)
    if (-not $valueExists) {
        & reg.exe add $target.RegPath /v Probe /t REG_SZ /d ok /f | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw ('reg add 失败（' + $target.Hive + '），退出码 ' + $LASTEXITCODE)
        }
    }
    $readBack = ((& reg.exe query $target.RegPath /v Probe) -join ' ').Trim()
    $results += [pscustomobject]@{
        hive = $target.Hive
        path = $target.PsPath
        existedBefore = $valueExists
        skipped = $valueExists
        verified = ($readBack -match 'ok')
    }
}
[pscustomobject]@{ runId = $runId; results = $results }
""";
    }

    /// <summary>L2 临时 hive 注入自检：reg save 生成临时 hive → reg load/add/query/unload。</summary>
    /// <param name="runId">运行标识（字母数字，≤32 字符）。</param>
    /// <returns>目标机 PowerShell 脚本。</returns>
    public static string BuildHiveSelfTest(string runId)
    {
        ValidateRunId(runId);
        return $$"""
$runId = '{{runId}}'
$short = $runId.Substring(0, [Math]::Min(8, $runId.Length))
$root = Join-Path $env:TEMP ('DesktopOpsSelfTest\' + $runId + '\hive')
New-Item -ItemType Directory -Path $root -Force | Out-Null
$hiveFile = Join-Path $root 'probe.hive'
$hiveExisted = Test-Path -LiteralPath $hiveFile
$mount = 'HKLM\DesktopOpsHiveTest_' + $short
$loaded = $false
try {
    if (-not $hiveExisted) {
        & reg.exe save 'HKLM\SYSTEM\CurrentControlSet\Control\Nls\CodePage' $hiveFile /y | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw ('reg save 失败，退出码 ' + $LASTEXITCODE)
        }
    }
    & reg.exe load $mount $hiveFile | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw ('reg load 失败，退出码 ' + $LASTEXITCODE)
    }
    $loaded = $true
    $existing = (& reg.exe query $mount /v Probe 2>$null) -join ' '
    $skipped = ($existing -match 'ok')
    if (-not $skipped) {
        & reg.exe add $mount /v Probe /t REG_SZ /d ok /f | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw ('reg add 失败，退出码 ' + $LASTEXITCODE)
        }
    }
    $readBack = ((& reg.exe query $mount /v Probe) -join ' ').Trim()
    [pscustomobject]@{
        runId = $runId
        mount = $mount
        hiveExisted = $hiveExisted
        skipped = $skipped
        verified = ($readBack -match 'ok')
        query = $readBack
    }
}
finally {
    if ($loaded) {
        & reg.exe unload $mount | Out-Null
        if ($LASTEXITCODE -ne 0) {
            Start-Sleep -Milliseconds 300
            & reg.exe unload $mount 2>$null | Out-Null
        }
    }
}
""";
    }

    /// <summary>清理：删除临时目录、HKCU/HKLM 测试键并卸载遗留临时 hive。</summary>
    /// <param name="runId">运行标识（字母数字，≤32 字符）。</param>
    /// <returns>目标机 PowerShell 脚本。</returns>
    public static string BuildCleanup(string runId)
    {
        ValidateRunId(runId);
        return $$"""
$runId = '{{runId}}'
$root = Join-Path $env:TEMP ('DesktopOpsSelfTest\' + $runId)
if (Test-Path -LiteralPath $root) {
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}
& reg.exe delete ('HKCU\Software\DesktopOpsSelfTest\' + $runId) /f 2>$null | Out-Null
& reg.exe delete ('HKLM\Software\DesktopOpsSelfTest\' + $runId) /f 2>$null | Out-Null
$short = $runId.Substring(0, [Math]::Min(8, $runId.Length))
$mount = 'HKLM\DesktopOpsHiveTest_' + $short
& reg.exe query $mount 2>$null | Out-Null
if ($LASTEXITCODE -eq 0) {
    & reg.exe unload $mount | Out-Null
}
[pscustomobject]@{ runId = $runId; cleaned = $true }
""";
    }

    /// <summary>计划步骤：向标记文件追加一行。</summary>
    /// <param name="planId">计划标识（字母数字，≤32 字符）。</param>
    /// <param name="text">追加文本（≤200 字符，禁止换行）。</param>
    /// <returns>目标机 PowerShell 脚本。</returns>
    public static string BuildAppendMarker(string planId, string text)
    {
        ValidateRunId(planId);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (text.Length > 200 || text.Contains('\r', StringComparison.Ordinal) || text.Contains('\n', StringComparison.Ordinal))
        {
            throw new ArgumentException("标记文本必须为单行且不超过 200 字符。", nameof(text));
        }

        var escaped = text.Replace("'", "''", StringComparison.Ordinal);
        return $$"""
$planId = '{{planId}}'
$root = Join-Path $env:TEMP ('DesktopOpsSelfTest\' + $planId)
New-Item -ItemType Directory -Path $root -Force | Out-Null
$file = Join-Path $root 'markers.txt'
[IO.File]::AppendAllText($file, '{{escaped}}' + "`r`n", [Text.Encoding]::ASCII)
$lines = @([IO.File]::ReadAllLines($file, [Text.Encoding]::ASCII))
[pscustomobject]@{ planId = $planId; file = $file; lines = $lines }
""";
    }

    /// <summary>计划步骤：休眠指定秒数。</summary>
    /// <param name="seconds">休眠秒数（1-300）。</param>
    /// <returns>目标机 PowerShell 脚本。</returns>
    public static string BuildSleep(int seconds)
    {
        if (seconds is < 1 or > 300)
        {
            throw new ArgumentOutOfRangeException(nameof(seconds), "休眠秒数必须在 1-300 之间。");
        }

        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $$"""
Start-Sleep -Seconds {{seconds}}
[pscustomobject]@{ sleptSeconds = {{seconds}} }
""");
    }

    /// <summary>读取计划标记文件当前内容。</summary>
    /// <param name="planId">计划标识（字母数字，≤32 字符）。</param>
    /// <returns>目标机 PowerShell 脚本。</returns>
    public static string BuildReadPlanMarkers(string planId)
    {
        ValidateRunId(planId);
        return $$"""
$planId = '{{planId}}'
$file = Join-Path $env:TEMP ('DesktopOpsSelfTest\' + $planId + '\markers.txt')
$lines = @()
if (Test-Path -LiteralPath $file) {
    $lines = @([IO.File]::ReadAllLines($file, [Text.Encoding]::ASCII))
}
[pscustomobject]@{ planId = $planId; file = $file; lines = @($lines) }
""";
    }

    private static void ValidateRunId(string runId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        if (!RunIdRegex().IsMatch(runId))
        {
            throw new ArgumentException("运行标识只能包含 1-32 位字母或数字。", nameof(runId));
        }
    }

    [GeneratedRegex("^[A-Za-z0-9]{1,32}$")]
    private static partial Regex RunIdRegex();
}
