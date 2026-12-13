@echo off
rem DesktopOps PE hook: FirPE onBootFinished stage (last stage of pecmd.ini,
rem runs after the default share password is applied).
rem 1) Disable the default SMB share channel, keep the network stack.
rem 2) Launch the DesktopOps payload when injected, otherwise probe only.
setlocal
set "LOG=X:\DesktopOps\hook.log"
if not exist X:\DesktopOps mkdir X:\DesktopOps
echo [%date% %time%] onBootFinished hook start>>"%LOG%"

net stop LanmanServer >nul 2>&1
echo [%date% %time%] share service stopped>>"%LOG%"

if exist "%ProgramFiles%\DesktopOps\DesktopOps.Cli.exe" (
  echo [%date% %time%] launching DesktopOps.Cli pe-guided>>"%LOG%"
  start "" "%ProgramFiles%\DesktopOps\DesktopOps.Cli.exe" pe-guided
) else (
  echo [%date% %time%] payload missing, probe only>>"%LOG%"
  PECMD.exe MESS "DesktopOps PE hook OK (probe mode, payload not injected)."@DesktopOps #OK *8000
)
endlocal
