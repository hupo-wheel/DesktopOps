$ErrorActionPreference = 'SilentlyContinue'
$o = [ordered]@{}
$cv = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
$o.os = [string]$cv.ProductName
$o.build = [string]$cv.CurrentBuild + '.' + [string]$cv.UBR
$o.displayVersion = [string]$cv.DisplayVersion
$o.user = $env:USERNAME
$o.computer = $env:COMPUTERNAME
$o.firmware = [string]$env:firmware_type
$firmware = 'Unknown'
try { if (bcdedit /enum '{current}' 2>$null | Select-String -Pattern 'winload\.efi' -Quiet) { $firmware = 'Uefi' } else { $firmware = 'Bios' } } catch { }
$o.firmwareByBcd = $firmware
$o.disks = @(Get-Disk | ForEach-Object { @{ number = $_.Number; sizeGb = [math]::Round($_.Size / 1GB, 1); style = [string]$_.PartitionStyle; bus = [string]$_.BusType } })
$parts = @()
foreach ($d in Get-Disk) {
  foreach ($p in Get-Partition -DiskNumber $d.Number) {
    $parts += @{ disk = $d.Number; partition = $p.PartitionNumber; letter = [string]$p.DriveLetter; sizeGb = [math]::Round($p.Size / 1GB, 1); type = [string]$p.Type; gptType = [string]$p.GptType }
  }
}
$o.partitions = $parts
$o.volumes = @(Get-Volume | Where-Object { $_.DriveLetter } | ForEach-Object { @{ letter = [string]$_.DriveLetter; label = $_.FileSystemLabel; fs = [string]$_.FileSystem; sizeGb = [math]::Round($_.Size / 1GB, 1); freeGb = [math]::Round($_.SizeRemaining / 1GB, 1) } })
$o.dopsDir = Test-Path 'C:\dops'
$o.cli = Test-Path 'C:\DesktopOpsCLI\DesktopOps.Cli.exe'
$o.app = Test-Path 'C:\dops\app\DesktopOps.App.exe'
$o.bcdPeEntries = @(bcdedit /enum all 2>$null | Select-String -Pattern 'DesktopOps|pe-guided|ramdisk' | ForEach-Object { $_.Line.Trim() })
$o | ConvertTo-Json -Depth 6 -Compress
