<#
.SYNOPSIS
    End-to-End-Test einer WinImager-ISO in Hyper-V (Generation 2, Secure Boot, vTPM). PFLICHT vor dem Einsatz auf echten Geraeten.
.DESCRIPTION
    Erzeugt eine VM, bootet die ISO, beantwortet die Wrapper-Abfragen per Tastatur-Injektion (Msvm_Keyboard),
    wartet auf die fertige Installation und prueft sie per PowerShell Direct gegen die Anforderungen.
    Voraussetzung: ISO wurde mit einer TEST-Konfiguration gebaut:
        safety.confirmationMode = "type-word"   (Wort LOESCHEN statt Seriennummer)
        account.passwordSource  = "prompt-at-install" (bekanntes Testpasswort, wird von diesem Skript erzeugt)
    Mit -Manual startet nur die VM; Eingaben macht der Tester selbst (dann ist das Passwort bekannt zu geben).
    Das Testpasswort wird zufaellig erzeugt, nirgends gespeichert und nicht protokolliert.
.EXAMPLE
    .\Test-HyperV.ps1 -IsoPath ..\output\WinImager_Win11Pro_20261101-0900.iso -ExpectedBuild 26200
#>
[CmdletBinding()]
[Diagnostics.CodeAnalysis.SuppressMessage('PSAvoidUsingConvertToSecureStringWithPlainText', '', Justification = 'Zufaelliges Einmal-Testpasswort nur im Speicher.')]
param(
    [Parameter(Mandatory)][string]$IsoPath,
    [string]$VMName = ('WinImagerTest-' + (Get-Date -Format 'MMdd-HHmm')),
    [int]$MemoryGB = 8,
    [int]$DiskGB = 100,
    [int]$CpuCount = 4,
    [string]$SwitchName,
    [int]$ExpectedBuild = 0,
    [string]$ExpectedEdition = '',   # EditionID (z. B. Professional, Enterprise); leer = aus dem Manifest (image.editionId), sonst Professional
    [int]$BootWaitSec = 150,
    [int]$InstallTimeoutMin = 120,
    [string]$ResultPath = '',   # JSON-Ergebnis fuer die Build-Kopplung (Smoke-Test im Build)
    [switch]$SkipSoftwareChecks,
    [switch]$Manual,
    [switch]$KeepVm
)
$ErrorActionPreference = 'Stop'
if (-not (Get-Command New-VM -ErrorAction SilentlyContinue)) { throw 'Hyper-V-PowerShell-Modul nicht verfuegbar (Hyper-V-Rolle installieren).' }
$IsoPath = (Resolve-Path -LiteralPath $IsoPath).Path
# Auswertefunktionen (aus der frueheren PowerShell-Bibliothek uebernommen, damit das Skript eigenstaendig laeuft)
function Get-SmokeTestVerdict {
    # Pruefungsergebnisse (Objekte mit Result = PASS/FAIL) -> Gesamturteil (rein)
    param([AllowEmptyCollection()][object[]]$Checks = @())
    $c = @($Checks | Where-Object { $null -ne $_ })
    if ($c.Count -eq 0) { return 'Nicht ausgefuehrt' }
    if (@($c | Where-Object { $_.Result -ne 'PASS' }).Count -gt 0) { return 'Durchgefallen' }
    'Bestanden'
}

function Get-SettingsChecks {
    # Vergleicht Soll (Manifest settings) mit Ist (aus der VM) und liefert Pruefungsobjekte (rein).
    # -Actual: Registry = Liste (key, name, exists, value), ActiveSchemeGuid, StartMenuFiles, WinReEnabled
    param([Parameter(Mandatory)]$Expected, [Parameter(Mandatory)]$Actual)
    $out = New-Object System.Collections.Generic.List[object]
    $add = { param($n, $ok, $d) $out.Add([pscustomobject]@{ Check = $n; Result = $(if ($ok) { 'PASS' } else { 'FAIL' }); Detail = $d }) }
    foreach ($e in @($Expected.registry)) {
        $a = @($Actual.Registry | Where-Object { $_.key -eq $e.key -and $_.name -eq $e.name } | Select-Object -First 1)
        $label = ('Einstellung {0}: {1}\{2}' -f $e.source, ($e.key -replace '^HKLM:\\SOFTWARE\\', ''), $e.name)
        if ($a.Count -eq 0 -or -not $a[0].exists) { & $add $label $false 'Wert fehlt'; continue }
        $same = ([string]$a[0].value -eq [string]$e.value)
        & $add $label $same $(if ($same) { '' } else { "erwartet '$($e.value)', ist '$($a[0].value)'" })
    }
    if ($Expected.powerSchemeGuid) {
        $g = [string]$Actual.ActiveSchemeGuid
        & $add 'Energieschema aktiv' ($g -ieq [string]$Expected.powerSchemeGuid) $g
    }
    foreach ($f in @($Expected.startMenuFiles)) { & $add "Startmenue-Layout $f im Default-Profil" (@($Actual.StartMenuFiles) -contains $f) '' }
    if ($Expected.bitlockerPrepare) { & $add 'WinRE aktiv (Voraussetzung fuer BitLocker)' ([bool]$Actual.WinReEnabled) '' }
    $out.ToArray()
}

function Get-PostSetupStatusChecks {
    # Wertet postsetup.status.json aus (rein): Programme, Energie-Befehle, Konto-Aufgabe
    param($Status, [object[]]$ManifestSoftware = @(), $ExpectedSettings = $null)
    $out = New-Object System.Collections.Generic.List[object]
    $add = { param($n, $ok, $d) $out.Add([pscustomobject]@{ Check = $n; Result = $(if ($ok) { 'PASS' } else { 'FAIL' }); Detail = $d }) }
    if (-not $Status) { & $add 'postsetup.status.json vorhanden' $false 'Datei fehlt oder nicht lesbar'; return $out.ToArray() }
    & $add 'postsetup.status.json vorhanden (SetupComplete lief)' $true ([string]$Status.finished)
    foreach ($sw in @($ManifestSoftware | Where-Object { $null -ne $_ })) {   # $(@()) liefert $null: kein Scheincheck mit leerem Namen
        $st = @($Status.software | Where-Object { $_.name -eq $sw.name } | Select-Object -First 1)
        & $add "Programm '$($sw.name)' installiert" ($st.Count -gt 0 -and $st[0].status -eq 'installed') $(if ($st.Count) { "$($st[0].status), Exit $($st[0].exitCode)" } else { 'kein Statuseintrag' })
    }
    if ($ExpectedSettings -and [int]$ExpectedSettings.powerCommands -gt 0) {
        $p = $Status.power
        & $add "Energieeinstellungen angewendet ($($ExpectedSettings.powerCommands) Befehl(e))" ($p -and [int]$p.planned -eq [int]$ExpectedSettings.powerCommands -and [int]$p.failed -eq 0) $(if ($p) { "ok=$($p.ok), fehlgeschlagen=$($p.failed)" } else { 'kein Eintrag im Status' })
    }
    $out.ToArray()
}
$manifestPath = [System.IO.Path]::ChangeExtension($IsoPath, '.manifest.json')
$mf = if (Test-Path -LiteralPath $manifestPath) { Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json } else { $null }
if (-not $mf) { Write-Warning 'Kein Manifest neben der ISO - Erwartungswerte kommen aus den Parametern/Standardwerten.' }
$w = if ($mf) { $mf.wrapper } else { $null }
$acct = if ($w) { $w.accountName } else { 'WinImagerSetup' }

if (-not $Manual) {
    if ($w) {
        if ($w.confirmationMode -ne 'type-word') { throw "ISO wurde mit confirmationMode '$($w.confirmationMode)' gebaut. Fuer den automatischen Test 'type-word' verwenden oder -Manual nutzen." }
        if ($w.passwordSource -ne 'prompt-at-install') { throw "ISO wurde mit passwordSource '$($w.passwordSource)' gebaut. Fuer den automatischen Test 'prompt-at-install' verwenden oder -Manual nutzen." }
    }
    else { Write-Warning 'Ohne Manifest kann die Test-Eignung der ISO nicht geprueft werden.' }
}

# ---- Testpasswort (nur im Speicher) ----
# ohne y/z/Y/Z (vertauscht auf deutscher Tastatur) und ohne Sonderzeichen mit Layout-Unterschieden
function New-TestPassword { $c = 'ABCDEFGHJKLMNPQRSTUVWXabcdefghijkmnopqrstuvwx23456789'; -join (1..16 | ForEach-Object { $c[(Get-Random -Maximum $c.Length)] }) + 'a1' }
$plainPw = $null
$cred = $null

# ---- VM-Pfade (die VM selbst wird im try angelegt, damit das finally sie auch bei Teilfehlern entfernt) ----
$vmDir = Join-Path (Get-VMHost).VirtualMachinePath $VMName
$vhd = Join-Path $vmDir "$VMName.vhdx"
$results = New-Object System.Collections.Generic.List[object]
function Add-Check { param([string]$Name, [bool]$Ok, [string]$Detail = '') $results.Add([pscustomobject]@{ Check = $Name; Result = $(if ($Ok) { 'PASS' } else { 'FAIL' }); Detail = $Detail }) }

function Send-VmKey {
    param([string]$Text, [switch]$NoEnter)
    $cs = Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_ComputerSystem -Filter "ElementName='$VMName'"
    $kb = Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_Keyboard -Filter "SystemName='$($cs.Name)'"
    if ($Text) { [void](Invoke-CimMethod -InputObject $kb -MethodName TypeText -Arguments @{ asciiText = $Text }) }
    if (-not $NoEnter) { [void](Invoke-CimMethod -InputObject $kb -MethodName TypeKey -Arguments @{ keyCode = 13 }) }
}

try {
    # ---- VM anlegen (innerhalb try: eine halb angelegte VM wird im finally entfernt) ----
    Write-Host "Erzeuge VM '$VMName' (Gen 2, ${MemoryGB} GB RAM, ${DiskGB} GB Platte) ..."
    $vmArgs = @{ Name = $VMName; Generation = 2; MemoryStartupBytes = ([int64]$MemoryGB * 1GB); NewVHDPath = $vhd; NewVHDSizeBytes = ([int64]$DiskGB * 1GB) }
    if ($SwitchName) { $vmArgs.SwitchName = $SwitchName }
    [void](New-VM @vmArgs)
    Set-VM -VMName $VMName -AutomaticCheckpointsEnabled $false
    Set-VMProcessor -VMName $VMName -Count $CpuCount
    Set-VMFirmware -VMName $VMName -EnableSecureBoot On -SecureBootTemplate 'MicrosoftWindows'
    Set-VMKeyProtector -VMName $VMName -NewLocalKeyProtector
    Enable-VMTPM -VMName $VMName
    $dvd = Add-VMDvdDrive -VMName $VMName -Path $IsoPath -Passthru
    Set-VMFirmware -VMName $VMName -FirstBootDevice $dvd

    Start-VM -VMName $VMName
    Write-Host "VM gestartet. Warte $BootWaitSec s auf den Wrapper ..."
    if ($Manual) {
        Write-Host ("MANUELLER MODUS: Bitte im VM-Fenster die Abfragen des Wrappers beantworten (Konsole: vmconnect localhost {0})." -f $VMName)
        $sec = Read-Host -Prompt "Temporaeres Passwort fuer Konto '$acct' (fuer die automatischen Pruefungen)" -AsSecureString
        $cred = New-Object System.Management.Automation.PSCredential($acct, $sec)
    }
    else {
        Start-Sleep -Seconds $BootWaitSec
        $plainPw = New-TestPassword
        if ($w -and $w.onNoMatch -eq 'prompt') { Send-VmKey '0'; Start-Sleep -Seconds 3 }   # ohne Treiberpaket fortfahren (VM hat kein Dell-Modell)
        Send-VmKey 'LOESCHEN'; Start-Sleep -Seconds 4   # Sicherheitsabfrage (immer aktiv)
        Send-VmKey $plainPw; Start-Sleep -Seconds 2
        Send-VmKey $plainPw
        # Testpasswort ist zufaellig, existiert nur in diesem Prozess und wird nicht gespeichert
        $cred = New-Object System.Management.Automation.PSCredential($acct, (ConvertTo-SecureString $plainPw -AsPlainText -Force))
        $plainPw = $null
        Write-Host 'Eingaben gesendet. Installation laeuft ...'
    }

    # ---- Warten auf fertige Installation (PowerShell Direct) ----
    $deadline = (Get-Date).AddMinutes($InstallTimeoutMin)
    $ready = $false
    while ((Get-Date) -lt $deadline -and -not $ready) {
        Start-Sleep -Seconds 30
        try { $ready = [bool](Invoke-Command -VMName $VMName -Credential $cred -ScriptBlock { $true } -ErrorAction Stop) } catch { Write-Host '.' -NoNewline }
    }
    Write-Host ''
    Add-Check 'Installation abgeschlossen und automatische Anmeldung/OOBE uebersprungen' $ready $(if ($ready) { '' } else { "Timeout nach $InstallTimeoutMin min" })
    if ($ready) {
        Start-Sleep -Seconds 120   # SetupComplete/Agent Zeit geben
        $regChecks = @(if ($mf -and $mf.settings) { @($mf.settings.registry) | ForEach-Object { @{ key = [string]$_.key; name = [string]$_.name } } })
        $g = Invoke-Command -VMName $VMName -Credential $cred -ScriptBlock {
            $cv = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
            $status = $null
            $sp = Join-Path $env:ProgramData 'WinImager\postsetup.status.json'
            if (Test-Path $sp) { $status = Get-Content $sp -Raw | ConvertFrom-Json }
            $parts = @(Get-Partition -DiskNumber 0 -ErrorAction SilentlyContinue | Select-Object PartitionNumber, Type, Size, DriveLetter)
            [pscustomobject]@{
                Edition   = $cv.EditionID; Build = [int]$cv.CurrentBuildNumber; Ubr = [int]$cv.UBR
                Languages = @(try { Get-InstalledLanguage | ForEach-Object { $_.LanguageId } } catch { @() })
                UiLang    = (Get-UICulture).Name; SysLoc = (Get-WinSystemLocale).Name
                Tips      = @((Get-WinUserLanguageList)[0].InputMethodTips)
                TimeZone  = (Get-TimeZone).Id
                Account   = [bool](Get-LocalUser -Name $using:acct -ErrorAction SilentlyContinue | Where-Object Enabled)
                Task      = [bool](Get-ScheduledTask -TaskName 'WinImager-TempAccountCleanup' -ErrorAction SilentlyContinue)
                Services  = @(Get-Service | ForEach-Object { $_.Name })
                Status    = $status
                PantherUnattend = (Test-Path "$env:SystemRoot\Panther\unattend.xml")
                DiskStyle = (Get-Disk -Number 0).PartitionStyle
                Parts     = $parts
                Registry  = @(foreach ($r in $using:regChecks) {
                        $v = $null; $ex = $false
                        try { $it = Get-ItemProperty -LiteralPath $r.key -Name $r.name -ErrorAction Stop; $v = $it.PSObject.Properties[$r.name].Value; $ex = $true } catch { $ex = $false }
                        [pscustomobject]@{ key = $r.key; name = $r.name; exists = $ex; value = $v }
                    })
                ActiveSchemeGuid = $(if (((powercfg /getactivescheme) -join ' ') -match '([0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12})') { $Matches[1] } else { '' })
                StartMenuFiles = @('LayoutModification.json', 'LayoutModification.xml' | Where-Object { Test-Path (Join-Path 'C:\Users\Default\AppData\Local\Microsoft\Windows\Shell' $_) })
                WinReEnabled = [bool](((reagentc /info) -join ' ') -match '(?i)(:\s*Enabled|:\s*Aktiviert)')
                SetupErr  = @(if (Test-Path "$env:SystemRoot\Panther\setuperr.log") { Get-Content "$env:SystemRoot\Panther\setuperr.log" | Select-Object -First 20 })
            }
        }
        $cuText = if ($mf) { [string]$mf.image.cumulativeUpdate } else { '' }
        $expText = if ($mf) { [string]$mf.image.expectedCumulativeUpdate } else { '' }
        $expEdition = if ($ExpectedEdition) { $ExpectedEdition } elseif ($mf -and $mf.image.editionId) { [string]$mf.image.editionId } else { 'Professional' }
        Add-Check "Edition = $expEdition" ($g.Edition -eq $expEdition) $g.Edition
        if ($ExpectedBuild -gt 0) { Add-Check "Build = $ExpectedBuild" ($g.Build -eq $ExpectedBuild) "$($g.Build)" }
        # Kein Update im Manifest = FAIL (die ISO waere unaktualisiert)
        Add-Check 'Manifest weist ein kumulatives Update im Image aus' ([bool]$cuText) "cumulativeUpdate='$cuText'"
        if ($expText -match '^\d+\.(\d+)') { $expUbr = [int]$Matches[1]; Add-Check "Update-Stand >= erwartet (UBR $expUbr)" ($g.Ubr -ge $expUbr) "UBR $($g.Ubr)" }
        elseif ($cuText -match '^\d+\.(\d+)') { Add-Check "Update-Stand >= Manifest (UBR $($Matches[1]))" ($g.Ubr -ge [int]$Matches[1]) "UBR $($g.Ubr)" }
        if ($w) {
            Add-Check "Basissprache $($w.baseLanguage) installiert" ($g.Languages -contains $w.baseLanguage) ($g.Languages -join ',')
            foreach ($l in @($w.additionalLanguages)) { Add-Check "Zusatzsprache $l installiert" ($g.Languages -contains $l) '' }
            Add-Check 'Systemgebietsschema' ($g.SysLoc -eq $w.baseLanguage) $g.SysLoc
            Add-Check "Tastatur $($w.inputLocale)" ($g.Tips -contains $w.inputLocale) ($g.Tips -join ',')
            Add-Check "Zeitzone $($w.timeZone)" ($g.TimeZone -eq $w.timeZone) $g.TimeZone
            if ($w.cleanupMode -eq 'task-on-join') { Add-Check 'Aufraeumaufgabe fuer temporaeres Konto registriert' $g.Task '' }
        }
        Add-Check 'Temporaeres Konto vorhanden und aktiv (noch nicht beigetreten)' $g.Account $acct
        # postsetup.status.json: SetupComplete, Programme, Energie-Befehle (Auswertung im Modul, einzeln getestet)
        foreach ($c in @(Get-PostSetupStatusChecks -Status $g.Status -ManifestSoftware $(if ($SkipSoftwareChecks -or -not $mf) { @() } else { @($mf.software) }) -ExpectedSettings $(if ($mf) { $mf.settings } else { $null }))) { Add-Check $c.Check ($c.Result -eq 'PASS') $c.Detail }
        # Image-Einstellungen (Registry/Richtlinien, Energieschema, Startmenue-Layout, WinRE) - Soll aus dem Manifest, Ist aus der VM
        if ($mf -and $mf.settings) { foreach ($c in @(Get-SettingsChecks -Expected $mf.settings -Actual $g)) { Add-Check $c.Check ($c.Result -eq 'PASS') $c.Detail } }
        if ($g.Status) { Add-Check 'Unattend-Reste entfernt' ($g.Status.unattendRemnants -eq 'cleaned' -and -not $g.PantherUnattend) '' }
        if (-not $SkipSoftwareChecks -and $mf -and $mf.software) {
            foreach ($sw in @($mf.software)) { if ($sw.detectService) { Add-Check "Dienst '$($sw.detectService)' vorhanden" ($g.Services -contains $sw.detectService) '' } }
        }
        Add-Check 'GPT mit 4 Partitionen (EFI, MSR, Windows, Recovery)' ($g.DiskStyle -eq 'GPT' -and @($g.Parts).Count -ge 4) "Partitionen: $(@($g.Parts).Count)"
        Add-Check 'setuperr.log ohne Eintraege' (@($g.SetupErr).Count -eq 0) "$(@($g.SetupErr).Count) Zeilen"
    }
}
catch {
    # Abbruch mitten im Lauf (VM-Fehler, PowerShell Direct ...) darf NIE als bestanden enden: FAIL-Eintrag mit Meldung (enthaelt keine Passwoerter)
    Add-Check 'Testlauf abgebrochen' $false ($_.Exception.Message -replace '\s+', ' ')
}
finally {
    $report = Join-Path (Split-Path -Parent $PSScriptRoot) ("output\hyperv-test-{0}.json" -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
    try { ConvertTo-Json -InputObject @($results) | Set-Content -LiteralPath $report -Encoding UTF8 } catch { Write-Verbose "Bericht nicht schreibbar: $_" }
    if ($ResultPath) { try { ConvertTo-Json -InputObject @($results) -Depth 4 | Set-Content -LiteralPath $ResultPath -Encoding UTF8 } catch { Write-Warning "Ergebnisdatei nicht schreibbar: $_" } }
    if (-not $KeepVm) {
        Stop-VM -VMName $VMName -TurnOff -Force -ErrorAction SilentlyContinue
        Remove-VM -VMName $VMName -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $vmDir -Recurse -Force -ErrorAction SilentlyContinue
    }
    else { Write-Host "VM '$VMName' bleibt zur Analyse bestehen." }
}
$results | Format-Table -AutoSize
$fail = @($results | Where-Object Result -eq 'FAIL').Count
Write-Host ("Ergebnis: {0} Pruefungen, {1} fehlgeschlagen -> {2}. Bericht: {3}" -f $results.Count, $fail, $(Get-SmokeTestVerdict -Checks @($results)), $report)
if ($fail -gt 0 -or $results.Count -eq 0) { exit 1 }
exit 0
