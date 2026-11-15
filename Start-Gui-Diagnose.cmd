@echo off
rem Diagnose-Start OHNE Administratorrechte: zeigt alle Meldungen in diesem Fenster (Details: logs\gui-start.log).
powershell.exe -NoProfile -ExecutionPolicy Bypass -STA -File "%~dp0Start-Gui.ps1"
pause
