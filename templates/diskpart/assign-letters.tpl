REM DesktopOps P4-C Gate 3 - assign drive letters only (no partition changes)
REM Scope: disk {{DISK_NUMBER}}, Windows partition {{WINDOWS_PARTITION_INDEX}} -> {{WINDOWS_LETTER}}, ESP partition {{ESP_PARTITION_INDEX}} -> {{ESP_LETTER}}
select disk {{DISK_NUMBER}}
select partition {{WINDOWS_PARTITION_INDEX}}
assign letter={{WINDOWS_LETTER}}
select partition {{ESP_PARTITION_INDEX}}
assign letter={{ESP_LETTER}}
