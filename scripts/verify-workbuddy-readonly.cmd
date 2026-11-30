@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0verify-workbuddy-readonly.ps1" %*
exit /b %ERRORLEVEL%
