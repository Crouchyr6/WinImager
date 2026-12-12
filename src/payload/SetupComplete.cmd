@echo off
rem WinImager SetupComplete.cmd - laeuft als SYSTEM nach Abschluss der Windows-Installation.
rem Startet Agent-Installation, Konto-Aufraeumaufgabe und Bereinigung ueber Invoke-WinImagerPostSetup.ps1.
rem Bei OEM-Produktschluesseln ueberspringt Windows diese Datei; dann startet die Unattend das Skript bei der ersten Anmeldung (FirstLogonCommands).
set "TLOG=%ProgramData%\WinImager\Logs"
if not exist "%TLOG%" mkdir "%TLOG%"
echo %date% %time% SetupComplete gestartet >> "%TLOG%\setupcomplete.log"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Invoke-WinImagerPostSetup.ps1" -Trigger SetupComplete >> "%TLOG%\setupcomplete.log" 2>&1
echo %date% %time% SetupComplete beendet (Exit %ERRORLEVEL%) >> "%TLOG%\setupcomplete.log"
exit /b 0
