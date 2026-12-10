REM DesktopOps P4-C Legacy - keep MBR layout, format Windows partition and mark it active for BIOS boot
REM Scope: disk {{DISK_NUMBER}}, partition {{WINDOWS_PARTITION_INDEX}}. ESP/MSR do not exist on MBR/BIOS targets.
select disk {{DISK_NUMBER}}
select partition {{WINDOWS_PARTITION_INDEX}}
detail partition
format fs=ntfs quick label="{{WINDOWS_LABEL}}"
active
assign letter={{WINDOWS_LETTER}}
