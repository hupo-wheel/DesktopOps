REM DesktopOps P4-C Legacy - assign drive letter only (no partition changes; MBR has no ESP)
REM Scope: disk {{DISK_NUMBER}}, Windows partition {{WINDOWS_PARTITION_INDEX}} -> {{WINDOWS_LETTER}}
select disk {{DISK_NUMBER}}
select partition {{WINDOWS_PARTITION_INDEX}}
assign letter={{WINDOWS_LETTER}}
