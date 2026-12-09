REM DesktopOps P4-C Plan R - reuse ESP, format Windows partition only
REM Scope: disk {{DISK_NUMBER}}, partition {{WINDOWS_PARTITION_INDEX}}. ESP/MSR/Recovery partitions are not modified.
select disk {{DISK_NUMBER}}
select partition {{WINDOWS_PARTITION_INDEX}}
detail partition
format fs=ntfs quick label="{{WINDOWS_LABEL}}"
assign letter={{WINDOWS_LETTER}}
