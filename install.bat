@echo off
setlocal
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" %*
if errorlevel 1 (
    echo Installation failed. Details are shown above.
    pause
    exit /b 1
)
exit /b 0
