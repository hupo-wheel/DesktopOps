REM DesktopOps P4-C Legacy - read-only layout verification (select/detail only; no changes)
REM Expected: disk {{DISK_NUMBER}}, Windows partition {{WINDOWS_PARTITION_INDEX}}; fail-closed if any echo is missing.
REM Legacy/BIOS boots from the active MBR partition itself; there is no ESP to verify.
select disk {{DISK_NUMBER}}
list disk
select partition {{WINDOWS_PARTITION_INDEX}}
detail partition
