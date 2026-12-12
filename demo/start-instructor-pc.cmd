@echo off
rem Double-click to start. Arguments are passed on to start-instructor-pc.ps1.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0start-instructor-pc.ps1" %*
if errorlevel 1 pause
