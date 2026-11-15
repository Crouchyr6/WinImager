@echo off
rem Startet die WinImager-ISO-Builder-Oberflaeche mit Administratorrechten (DISM/Mount benoetigen sie) und Diagnose.
rem Bei Fehlern bleibt das Fenster offen; Details in logs\gui-start.log
net session >nul 2>&1
if %errorlevel% neq 0 (
    powershell.exe -NoProfile -Command "$a='-NoProfile -ExecutionPolicy Bypass -STA -File \"%~dp0Start-Gui.ps1\"'; Start-Process powershell.exe -Verb RunAs -ArgumentList $a"
    exit /b
)
powershell.exe -NoProfile -ExecutionPolicy Bypass -STA -File "%~dp0Start-Gui.ps1"
if %errorlevel% neq 0 pause
