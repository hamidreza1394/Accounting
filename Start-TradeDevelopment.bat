@echo off
rem Farano - one-click Development launcher for Foreign Trade (Trade) testing.
rem Starts scripts\Start-TradeDevelopment.ps1 (see docs\DEVELOPMENT.md). Extra arguments are passed on, e.g.:
rem     Start-TradeDevelopment.bat -CheckOnly      (only check prerequisites, SQL Server and the database)
rem     Start-TradeDevelopment.bat -NoRun          (prepare everything, do not start the server)
rem Windows PowerShell 5.1 is preferred because it always contains the SQL client library the launcher needs.
rem ExecutionPolicy Bypass applies to this one process only; no machine or user policy is changed.
setlocal
set "PS1=%~dp0scripts\Start-TradeDevelopment.ps1"
if not exist "%PS1%" (
  echo Start-TradeDevelopment.ps1 was not found next to this file: "%PS1%"
  set "CODE=20"
  goto :done
)
set "PSHOST="
where powershell.exe >nul 2>nul && set "PSHOST=powershell.exe"
if not defined PSHOST (
  where pwsh.exe >nul 2>nul && set "PSHOST=pwsh.exe"
)
if not defined PSHOST (
  echo PowerShell was not found. Install Windows PowerShell 5.1 or PowerShell 7.
  set "CODE=10"
  goto :done
)
"%PSHOST%" -NoProfile -ExecutionPolicy Bypass -File "%PS1%" %*
set "CODE=%ERRORLEVEL%"
if not "%CODE%"=="0" (
  echo.
  echo The launcher stopped with exit code %CODE%. Read the messages above; the log is in artifacts\dev-logs.
)
:done
echo %cmdcmdline% | find /i "/c" >nul && pause
exit /b %CODE%
