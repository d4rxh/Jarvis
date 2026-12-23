@echo off
rem Opens JARVIS. If it is already open, this brings its cockpit back.
cd /d "%~dp0"
if not exist "dist\v2\ItachiSpatial.exe" (echo JARVIS is not built yet. Run setup.ps1 first. & pause & exit /b 1)
tasklist /fi "imagename eq Itachi.exe" | find /i "Itachi.exe" >nul && "dist\app\itachi-cli.exe" quit >nul
start "" "dist\v2\ItachiSpatial.exe"
