REM DesktopOps P4-C Gate 3 - read-only layout verification (select/detail only; no changes)
REM Expected: disk {{DISK_NUMBER}}, Windows partition {{WINDOWS_PARTITION_INDEX}}, ESP partition {{ESP_PARTITION_INDEX}}; fail-closed if any echo is missing.
select disk {{DISK_NUMBER}}
list disk
select partition {{WINDOWS_PARTITION_INDEX}}
detail partition
select partition {{ESP_PARTITION_INDEX}}
detail partition
