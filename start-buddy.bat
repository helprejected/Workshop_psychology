@echo off
setlocal
cd /d "%~dp0"

if not exist "MurmurBuddy.exe" (
  call build-buddy.bat
  if errorlevel 1 (
    echo MurmurBuddy.exe is not available; the dashboard still runs on its own with start.bat.
    exit /b 1
  )
)

start "" "%~dp0MurmurBuddy.exe"
exit /b 0
