@echo off
rem DesktopOps PE boot hook: launch installer from injected payload, or probe when payload absent.
if not exist X:\DesktopOps mkdir X:\DesktopOps
echo %DATE% %TIME% stage=onBootFinished WINDIR=%WinDir% >> X:\DesktopOps\hook.log
net stop LanmanServer >nul 2>&1
echo %DATE% %TIME% LanmanServer-stop-done >> X:\DesktopOps\hook.log
if exist "%ProgramFiles%\DesktopOps\DesktopOps.Cli.exe" goto payload
echo %DATE% %TIME% payload=absent probe-mode hook=done >> X:\DesktopOps\hook.log
for %%L in (A B C D E F G H I J K L M N O P Q R S T U V W X Y Z) do call :write %%L probe
start "DesktopOps PE probe" cmd /k "echo DesktopOps PE hook ran in PROBE mode: payload not injected. & echo. & pause"
goto end
:payload
echo %DATE% %TIME% payload=present launching=pe-guided >> X:\DesktopOps\hook.log
for %%L in (A B C D E F G H I J K L M N O P Q R S T U V W X Y Z) do call :write %%L payload
start "DesktopOps PE deploy" cmd /k ""%ProgramFiles%\DesktopOps\DesktopOps.Cli.exe" pe-guided --auto --force"
goto end
:write
if exist %1:\DesktopOpsPE\marker.txt echo %DATE% %TIME% stage=onBootFinished drive=%1 mode=%2 hook=done >> %1:\DesktopOpsPE\hook-result.log
goto :eof
:end
