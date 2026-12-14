@echo off
powershell.exe -NoProfile -File "%~dp0Build.ps1" -Verify
if errorlevel 1 (
  echo Build or test failed.
  pause
  exit /b 1
)
pause
