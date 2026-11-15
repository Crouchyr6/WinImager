@echo off
rem Prueft den Dell-Katalog auf diesem Rechner (kein Dell-Geraet noetig). Bericht: logs\dell-katalog-test.log
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Test-DellKatalog.ps1"
