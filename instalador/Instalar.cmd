@echo off
rem REDES-VR - instalacion desde el ZIP
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0instalador\instalar-portable.ps1"
if errorlevel 1 pause
