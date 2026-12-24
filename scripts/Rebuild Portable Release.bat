@echo off
setlocal
set "HERE=%~dp0"
set "SCRIPT=%HERE%Build-Release.ps1"
if not exist "%SCRIPT%" set "SCRIPT=%HERE%scripts\Build-Release.ps1"

if not exist "%SCRIPT%" (
    echo Could not find Build-Release.ps1 next to this script or in scripts\.
    pause
    exit /b 1
)

powershell -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT%" %*
set "EXITCODE=%ERRORLEVEL%"

REM Pause if launched by double-clicking in File Explorer (cmd /c)
echo %cmdcmdline% | find /i "/c" >nul
if not errorlevel 1 (
    echo.
    pause
)

endlocal & exit /b %EXITCODE%
