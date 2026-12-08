@echo off
setlocal
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0Fix & Open ForestRoute.ps1"
if errorlevel 1 (
  echo.
  echo ForestRoute could not be opened. See the error above and Read Me First.txt.
  pause
  exit /b 1
)
exit /b 0
