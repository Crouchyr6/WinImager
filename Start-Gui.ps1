<#
.SYNOPSIS
    Startet die WinImager-ISO-Builder-Oberflaeche mit Diagnose. Fehler bleiben sichtbar und werden nach logs\gui-start.log geschrieben.
.DESCRIPTION
    Prueft vorab: Windows PowerShell 5.1/7, Language Mode (Constrained = WPF/Add-Type nicht moeglich), Ausfuehrungsrichtlinien
    (GPO kann -ExecutionPolicy Bypass uebersteuern), Download-Sperre (Mark of the Web, wird aufgehoben) und Adminrechte.
    Danach wird die GUI im selben Prozess gestartet; jeder Fehler erscheint im Fenster UND im Log.
#>
param([switch]$NoPause)
$ErrorActionPreference = 'Continue'
$root = $PSScriptRoot
$logDir = Join-Path $root 'logs'
New-Item -ItemType Directory -Path $logDir -Force -ErrorAction SilentlyContinue | Out-Null
$log = Join-Path $logDir 'gui-start.log'

function Write-StartLog { param([string]$Text) $line = '{0} {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Text; Add-Content -LiteralPath $log -Value $line -Encoding UTF8 -ErrorAction SilentlyContinue; Write-Host $line }

Write-StartLog "=== Start-Gui: PowerShell $($PSVersionTable.PSVersion) ($($PSVersionTable.PSEdition)), Language Mode: $($ExecutionContext.SessionState.LanguageMode)"
Write-StartLog "Ordner: $root"

# 1) Download-Sperre (Mark of the Web) aufheben - sonst blockiert RemoteSigned/AllSigned die Skripte
try { Get-ChildItem -LiteralPath $root -Recurse -File -ErrorAction SilentlyContinue | Unblock-File -ErrorAction SilentlyContinue; Write-StartLog 'Dateien entsperrt (Unblock-File).' } catch { Write-StartLog "Unblock-File: $($_.Exception.Message)" }

# 2) Voraussetzungen
$problems = @()
if ($ExecutionContext.SessionState.LanguageMode -ne 'FullLanguage') {
    $problems += "PowerShell laeuft im Modus '$($ExecutionContext.SessionState.LanguageMode)' (z. B. durch AppLocker/WDAC). Die Oberflaeche braucht FullLanguage (Add-Type/WPF). Bitte mit der IT klaeren oder den Build ohne GUI nutzen: Build-WinImagerIso.ps1 -ConfigPath config\build.config.json"
}
if ($PSVersionTable.PSVersion -lt [version]'5.1') { $problems += "PowerShell $($PSVersionTable.PSVersion) ist zu alt (benoetigt 5.1 oder neuer)." }
if ($PSVersionTable.PSEdition -eq 'Core' -and $PSVersionTable.PSVersion.Major -lt 7) { $problems += 'PowerShell Core vor Version 7 wird nicht unterstuetzt.' }
try {
    $pol = Get-ExecutionPolicy -List | ForEach-Object { '{0}={1}' -f $_.Scope, $_.ExecutionPolicy }
    Write-StartLog ('Ausfuehrungsrichtlinien: ' + ($pol -join ', '))
    $gpo = Get-ExecutionPolicy -List | Where-Object { $_.Scope -in 'MachinePolicy', 'UserPolicy' -and $_.ExecutionPolicy -ne 'Undefined' }
    if ($gpo -and ($gpo | Where-Object { $_.ExecutionPolicy -in 'AllSigned', 'Restricted' })) {
        $problems += "Eine Gruppenrichtlinie erzwingt '$(($gpo | ForEach-Object ExecutionPolicy) -join ',')' - unsignierte Skripte laufen nicht, auch nicht mit -ExecutionPolicy Bypass. Die Skripte muessen signiert oder per IT freigegeben werden."
    }
}
catch { Write-StartLog "Ausfuehrungsrichtlinie nicht lesbar: $($_.Exception.Message)" }
$isAdmin = $false
try { $isAdmin = (New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) } catch { Write-Verbose "Admin-Pruefung: $_" }
Write-StartLog "Administrator: $isAdmin"
if ([System.Threading.Thread]::CurrentThread.GetApartmentState() -ne 'STA') { Write-StartLog 'Hinweis: Thread ist nicht STA - WPF braucht STA (Start ueber Start-Gui.cmd startet mit -STA).' }

foreach ($p in $problems) { Write-StartLog "PROBLEM: $p" }

# 3) GUI starten (nur wenn FullLanguage; sonst ist ein Start sinnlos)
$ok = $false
if ($ExecutionContext.SessionState.LanguageMode -eq 'FullLanguage') {
    try {
        try {
            & (Join-Path $root 'src\gui\Gui.ps1')
        }
        catch {
            # Rueckfall: Fehler im modernen Design (XAML/Template) -> einmal mit Standarddesign erneut versuchen
            Write-StartLog ("Start mit modernem Design fehlgeschlagen: " + $_.Exception.Message)
            Write-StartLog 'Neuer Versuch mit Standarddesign (-NoTheme).'
            & (Join-Path $root 'src\gui\Gui.ps1') -NoTheme
        }
        $ok = $true
        Write-StartLog 'Oberflaeche normal beendet.'
    }
    catch {
        Write-StartLog ("FEHLER beim Start der Oberflaeche: " + $_.Exception.Message)
        Write-StartLog ("Stelle: " + $_.InvocationInfo.PositionMessage)
        Write-StartLog ("Stack: " + $_.ScriptStackTrace)
        try {
            Add-Type -AssemblyName PresentationFramework -ErrorAction Stop
            [void][System.Windows.MessageBox]::Show("Die Oberflaeche konnte nicht gestartet werden:`n`n$($_.Exception.Message)`n`nDetails: $log", 'WinImager ISO Builder', 'OK', 'Error')
        }
        catch { Write-Verbose "MessageBox: $_" }
    }
}
if (-not $ok) {
    Write-Host ''
    Write-Host "Die Oberflaeche konnte nicht gestartet werden. Bitte die Datei senden/pruefen: $log" -ForegroundColor Yellow
    Write-Host 'Der Build funktioniert auch ohne GUI: .\Build-WinImagerIso.ps1 -ConfigPath .\config\build.config.json (-CheckOnly zum Pruefen)' -ForegroundColor Yellow
    if (-not $NoPause) { Read-Host 'Mit Enter beenden' | Out-Null }
    exit 1
}
