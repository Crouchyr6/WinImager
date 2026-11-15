@echo off
rem WinImager WinPE launcher (aufgerufen ueber winpeshl.ini). Startet den Wrapper; bei Abbruch/Fehler Shell.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File X:\WinImager\Start-WinImagerSetup.ps1
set RC=%ERRORLEVEL%
if "%RC%"=="0" goto :eof
echo.
echo Wrapper beendet mit Code %RC%. Optionen:
echo   R = Neustart   S = Shell   (Standard: Shell)
choice /C RS /D S /T 60 /N /M "Auswahl [R/S]: "
if errorlevel 2 goto shell
wpeutil reboot
:shell
cmd.exe
wpeutil reboot
