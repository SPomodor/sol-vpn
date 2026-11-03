@echo off
if not exist "%~dp0artifacts\Sol.Visual\Sol.Visual.exe" (
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Build.ps1"
  if errorlevel 1 exit /b 1
)
start "" "%~dp0artifacts\Sol.Visual\Sol.Visual.exe" %*
