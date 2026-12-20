@echo off
rem DesktopOps PE boot hook: stage onBootFinished (probe mode unless payload injected).
if not exist X:\DesktopOps mkdir X:\DesktopOps
echo %DATE% %TIME% stage=onBootFinished WINDIR=%WinDir% >> X:\DesktopOps\hook.log
net stop LanmanServer >nul 2>&1
echo %DATE% %TIME% LanmanServer-stop-done >> X:\DesktopOps\hook.log
if exist "%ProgramFiles%\DesktopOps\DesktopOps.Cli.exe" goto payload
echo %DATE% %TIME% payload=absent probe-mode hook=done >> X:\DesktopOps\hook.log
call :write C
call :write D
call :write E
call :write F
PECMD.exe MESS "DesktopOps PE hook OK. Probe mode, payload not injected." @DesktopOps #OK *8000
goto end
:payload
echo %DATE% %TIME% payload=present hook=done >> X:\DesktopOps\hook.log
rem Foreground visible console: auto reboot on success; window stays open on failure to show errors.
start "DesktopOps PE deploy" cmd /k ""%ProgramFiles%\DesktopOps\DesktopOps.Cli.exe" pe-guided --auto"
goto end
:write
if exist %1:\DesktopOpsPE\marker.txt echo %DATE% %TIME% stage=onBootFinished drive=%1 probe-mode hook=done >> %1:\DesktopOpsPE\hook-result.log
goto :eof
:end
