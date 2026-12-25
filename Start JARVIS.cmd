@echo off
rem Opens JARVIS. If it is already open, this brings its cockpit back.
cd /d "%~dp0"
if not exist "dist\v2\JarvisSpatial.exe" (echo JARVIS is not built yet. Run setup.ps1 first. & pause & exit /b 1)
tasklist /fi "imagename eq Jarvis.exe" | find /i "Jarvis.exe" >nul && "dist\app\jarvis-cli.exe" quit >nul
start "" "dist\v2\JarvisSpatial.exe"
