namespace DesktopOps.Infrastructure.Deployment;

/// <summary>只读远程磁盘/ESP 探测脚本（全部 Get-* 查询，零写操作）。</summary>
public static class EspProbeScripts
{
    /// <summary>磁盘布局探测：磁盘、分区、卷与 ESP 候选。</summary>
    /// <returns>目标机 PowerShell 脚本。</returns>
    public const string Layout = """
$ErrorActionPreference = 'Stop'
$disks = @(Get-Disk | Select-Object Number, FriendlyName, PartitionStyle, BusType, IsBoot, IsSystem, Size, IsReadOnly)
$partitions = @(Get-Partition | Select-Object DiskNumber, PartitionNumber, Size, Offset, Type, GptType, AccessPaths)
$volumes = @(Get-Volume | Select-Object DriveLetter, FileSystemType, FileSystemLabel, Size, SizeRemaining, Path)
$espCandidates = @()
foreach ($partition in @(Get-Partition | Where-Object { $_.GptType -match 'c12a7328-f81f-11d2-ba4b-00a0c93ec93b' })) {
    $accessPath = $null
    if ($partition.AccessPaths) { $accessPath = [string]($partition.AccessPaths | Select-Object -First 1) }
    $volume = $null
    if ($null -ne $accessPath) {
        $volume = @(Get-Volume | Where-Object { $_.Path -eq $accessPath } | Select-Object -First 1)
        if ($volume.Count -eq 0) { $volume = $null } else { $volume = $volume[0] }
    }
    $letter = $null
    $label = $null
    $fileSystem = $null
    if ($null -ne $volume) {
        if ($volume.DriveLetter) { $letter = [string]$volume.DriveLetter }
        $label = [string]$volume.FileSystemLabel
        $fileSystem = [string]$volume.FileSystemType
    }
    $hasBootDirectory = $false
    if ($letter) {
        try { $hasBootDirectory = Test-Path -LiteralPath ($letter + ':\EFI\Microsoft\Boot') } catch { $hasBootDirectory = $false }
    }
    $espCandidates += [pscustomobject]@{
        diskNumber = [int]$partition.DiskNumber
        partitionNumber = [int]$partition.PartitionNumber
        sizeBytes = [long]$partition.Size
        fileSystem = $fileSystem
        driveLetter = $letter
        volumeLabel = $label
        hasBootDirectory = [bool]$hasBootDirectory
    }
}
[pscustomobject]@{
    computerName = $env:COMPUTERNAME
    systemDrive = $env:SystemDrive
    firmwareType = $env:firmware_type
    collectedAtUtc = (Get-Date).ToUniversalTime().ToString('o')
    disks = $disks
    partitions = $partitions
    volumes = $volumes
    espCandidates = $espCandidates
}
""";
}
