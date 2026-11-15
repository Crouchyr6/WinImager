# Automatischer Smoke-Test nach dem Build: Test-ISO in Hyper-V (Gen 2) booten, Installation abwarten, postsetup.status.json und die
# Image-Einstellungen auswerten. Ergebnis: Bestanden / Durchgefallen / Nicht ausgefuehrt.
# Die Produktiv-ISO erzeugt das Passwort zufaellig; fuer die automatische Anmeldung per PowerShell Direct braucht der Test ein bekanntes
# Passwort. Deshalb wird (falls noetig) eine TEST-ISO abgeleitet, die sich NUR in zwei Wrapper-Einstellungen unterscheidet
# (Bestaetigung per Wort, Passwort-Eingabe); install.wim, Treiber, Updates und Programme sind dieselben Dateien.

function Get-SmokeTestVerdict {
    # Pruefungsergebnisse (Objekte mit Result = PASS/FAIL) -> Gesamturteil (rein)
    param([AllowEmptyCollection()][object[]]$Checks = @())
    $c = @($Checks | Where-Object { $null -ne $_ })
    if ($c.Count -eq 0) { return 'Nicht ausgefuehrt' }
    if (@($c | Where-Object { $_.Result -ne 'PASS' }).Count -gt 0) { return 'Durchgefallen' }
    'Bestanden'
}

function Test-SmokeTestHost {
    # Kann auf diesem Rechner ein Hyper-V-Test laufen? Liefert Available und die Gruende (Klartext).
    $why = New-Object System.Collections.Generic.List[string]
    if ([System.Environment]::OSVersion.Platform -ne 'Win32NT') { $why.Add('kein Windows-Host') }
    else {
        if (-not (Get-Command New-VM -ErrorAction SilentlyContinue)) { $why.Add('Hyper-V-PowerShell-Modul nicht verfuegbar (Hyper-V-Rolle und Verwaltungstools installieren)') }
        else {
            $svc = Get-Service -Name vmms -ErrorAction SilentlyContinue
            if (-not $svc -or $svc.Status -ne 'Running') { $why.Add('Hyper-V-Dienst (vmms) laeuft nicht') }
        }
        if (-not (Test-IsAdministrator)) { $why.Add('keine Administratorrechte') }
    }
    [pscustomobject]@{ Available = ($why.Count -eq 0); Reasons = $why.ToArray() }
}

function Test-SmokeIsoEligible {
    # Ist die Produktiv-ISO direkt testbar (bekanntes Testpasswort moeglich)?
    param([Parameter(Mandatory)]$Config)
    [bool]($Config.safety.confirmationMode -eq 'type-word' -and $Config.account.passwordSource -eq 'prompt-at-install' -and -not (Get-DomainJoinRuntime -Config $Config).enabled)
}

function ConvertTo-SmokeRuntimeJson {
    # runtime.json der boot.wim fuer die Test-ISO: nur Bestaetigung, Passwortquelle und Domaenen-Join (aus: der Test hat keine Domaene
    # und der Wrapper wuerde auf Eingaben warten) werden geaendert (rein)
    param([Parameter(Mandatory)][string]$Json)
    $o = ConvertFrom-Json -InputObject $Json
    $o.safety.confirmationMode = 'type-word'
    $o.account.passwordSource = 'prompt-at-install'
    if ($o.PSObject.Properties['domainJoin']) { $o.domainJoin.enabled = $false }
    ConvertTo-Json -InputObject $o -Depth 8
}

function ConvertTo-SmokeManifest {
    # Manifest der Test-ISO: wie das Produktiv-Manifest, aber mit den Test-Einstellungen und Hinweis (rein)
    param([Parameter(Mandatory)][string]$Json)
    $o = ConvertFrom-Json -InputObject $Json
    $o.wrapper.confirmationMode = 'type-word'
    $o.wrapper.passwordSource = 'prompt-at-install'
    if ($o.wrapper.PSObject.Properties['domainJoin']) { $o.wrapper.domainJoin = $false }
    $o | Add-Member -NotePropertyName smokeTestIso -NotePropertyValue $true -Force
    ConvertTo-Json -InputObject $o -Depth 8
}

function Copy-MediaTreeLinked {
    # Spiegelt den Medienbaum mit Hardlinks (schnell, kein zusaetzlicher Platz); die Dateien in -CopyFiles werden echt kopiert.
    # Faellt ein Hardlink aus (z. B. anderes Laufwerk), wird die Datei kopiert.
    param([Parameter(Mandatory)][string]$Source, [Parameter(Mandatory)][string]$Destination, [string[]]$CopyFiles = @())
    $src = (Resolve-Path -LiteralPath $Source).Path.TrimEnd('\')
    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
    $copy = @($CopyFiles | ForEach-Object { $_.Replace('/', '\').ToLowerInvariant() })
    foreach ($d in @(Get-ChildItem -LiteralPath $src -Recurse -Directory -Force)) {
        New-Item -ItemType Directory -Path (Join-Path $Destination $d.FullName.Substring($src.Length).TrimStart('\', '/')) -Force | Out-Null
    }
    foreach ($f in @(Get-ChildItem -LiteralPath $src -Recurse -File -Force)) {
        $rel = $f.FullName.Substring($src.Length).TrimStart('\', '/')
        $dst = Join-Path $Destination $rel
        if ($copy -contains $rel.Replace('/', '\').ToLowerInvariant()) { Copy-Item -LiteralPath $f.FullName -Destination $dst -Force; continue }
        try { New-Item -ItemType HardLink -Path $dst -Value $f.FullName -ErrorAction Stop | Out-Null }
        catch { Copy-Item -LiteralPath $f.FullName -Destination $dst -Force }
    }
}

function New-SmokeTestIso {
    # Leitet aus dem fertigen Medienbaum eine Test-ISO ab (boot.wim wird KOPIERT und nur dort runtime.json geaendert)
    param([Parameter(Mandatory)]$Tools, [Parameter(Mandatory)][string]$MediaDir, [Parameter(Mandatory)][string]$WorkDir, [Parameter(Mandatory)][string]$IsoPath, [Parameter(Mandatory)][string]$Label)
    $smoke = Join-Path $WorkDir 'smoke'
    if (Test-Path -LiteralPath $smoke) { Remove-Item -LiteralPath $smoke -Recurse -Force }
    $media = Join-Path $smoke 'media'
    $mount = Join-Path $smoke 'mount_boot'
    Copy-MediaTreeLinked -Source $MediaDir -Destination $media -CopyFiles @('sources\boot.wim')
    $boot = Join-Path $media 'sources\boot.wim'
    # Sicherheitsnetz: boot.wim muss eine echte Kopie sein - ein Hardlink wuerde beim Mounten die Produktiv-Datei veraendern
    if ((Get-Item -LiteralPath $boot).LinkType -eq 'HardLink') { throw 'boot.wim der Test-ISO ist ein Hardlink auf die Produktiv-Datei - Abbruch, um die Produktiv-ISO nicht zu veraendern.' }
    (Get-Item -LiteralPath $boot).IsReadOnly = $false
    Mount-WinImagerWim -WimPath $boot -Index 2 -MountDir $mount
    $commit = $false
    try {
        $rt = Join-Path $mount 'WinImager\runtime.json'
        if (-not (Test-Path -LiteralPath $rt)) { throw 'runtime.json fehlt in der boot.wim - Test-ISO kann nicht abgeleitet werden.' }
        Set-Content -LiteralPath $rt -Value (ConvertTo-SmokeRuntimeJson -Json (Get-Content -LiteralPath $rt -Raw -Encoding UTF8)) -Encoding UTF8
        $commit = $true
    }
    finally { if ($commit) { Dismount-WinImagerWim -MountDir $mount -Commit } else { Dismount-WinImagerWim -MountDir $mount } }
    $null = New-WinImagerIso -Tools $Tools -MediaDir $media -IsoPath $IsoPath -Label $Label
    Remove-Item -LiteralPath $media -Recurse -Force -ErrorAction SilentlyContinue
    $IsoPath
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

function Invoke-SmokeTest {
    # Orchestriert den Smoke-Test. Wirft nie: Probleme werden zum Urteil 'Nicht ausgefuehrt' bzw. 'Durchgefallen'.
    param(
        [Parameter(Mandatory)]$Config, [Parameter(Mandatory)][string]$IsoPath, [Parameter(Mandatory)][string]$MediaDir, $Tools = $null,
        [Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][string]$WorkDir, [int]$ExpectedBuild = 0
    )
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $res = [ordered]@{ verdict = 'Nicht ausgefuehrt'; reason = ''; testIsoDerived = $false; checks = @(); seconds = 0 }
    $cfgT = $Config.smokeTest
    $smokeDir = Join-Path $WorkDir 'smoke'
    try {
        $h = Test-SmokeTestHost
        if (-not $h.Available) { $res.reason = 'Hyper-V-Test nicht moeglich: ' + ($h.Reasons -join '; '); return $res }
        $testIso = $IsoPath
        if (-not (Test-SmokeIsoEligible -Config $Config)) {
            if (-not (Test-Path -LiteralPath $MediaDir)) { $res.reason = 'Medienbaum nicht mehr vorhanden (Test-ISO kann nicht abgeleitet werden; Build mit -KeepWork oder erneut bauen).'; return $res }
            Write-WinImagerLog 'Smoke-Test: leite Test-ISO ab (nur Wrapper-Einstellungen: Bestaetigung per Wort, Passwort-Eingabe, Domaenen-Join aus).'
            New-Item -ItemType Directory -Path $smokeDir -Force | Out-Null
            $testIso = New-SmokeTestIso -Tools $Tools -MediaDir $MediaDir -WorkDir $WorkDir -IsoPath (Join-Path $smokeDir 'WinImager_SMOKETEST.iso') -Label 'WINIMAGER_SMOKE'
            $mfSrc = [System.IO.Path]::ChangeExtension($IsoPath, '.manifest.json')
            Set-Content -LiteralPath ([System.IO.Path]::ChangeExtension($testIso, '.manifest.json')) -Value (ConvertTo-SmokeManifest -Json (Get-Content -LiteralPath $mfSrc -Raw -Encoding UTF8)) -Encoding UTF8
            $res.testIsoDerived = $true
        }
        $resultPath = Join-Path $WorkDir 'smoketest.result.json'
        Remove-Item -LiteralPath $resultPath -Force -ErrorAction SilentlyContinue
        $a = @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', (Format-NativeArg (Join-Path $Root 'tests\Test-HyperV.ps1')), '-IsoPath', (Format-NativeArg $testIso), '-ResultPath', (Format-NativeArg $resultPath),
            '-MemoryGB', [string][int]$cfgT.memoryGB, '-DiskGB', [string][int]$cfgT.diskGB, '-CpuCount', [string][int]$cfgT.cpuCount, '-InstallTimeoutMin', [string][int]$cfgT.installTimeoutMin)
        if ($cfgT.switchName) { $a += @('-SwitchName', (Format-NativeArg ([string]$cfgT.switchName))) }
        if ($ExpectedBuild -gt 0) { $a += @('-ExpectedBuild', [string]$ExpectedBuild) }
        if ($cfgT.keepVm) { $a += '-KeepVm' }
        Write-WinImagerLog 'Smoke-Test: starte Hyper-V-Test (Dauer typisch 20-60 min) ...'
        $r = Invoke-Native -FilePath 'powershell.exe' -Arguments $a -AllowedExitCodes @(0, 1) -Activity 'Hyper-V-Smoke-Test'
        if (-not (Test-Path -LiteralPath $resultPath)) {
            $res.reason = 'Der Hyper-V-Test lieferte kein Ergebnis (Exit ' + $r.ExitCode + '): ' + ((@($r.Output | Where-Object { $_.Trim() } | Select-Object -Last 3)) -join ' / ')
            return $res
        }
        $checks = @(ConvertFrom-Json -InputObject (Get-Content -LiteralPath $resultPath -Raw -Encoding UTF8) | Where-Object { $null -ne $_ })
        $res.checks = @($checks | ForEach-Object { [ordered]@{ check = $_.Check; result = $_.Result; detail = $_.Detail } })
        $res.verdict = Get-SmokeTestVerdict -Checks $checks
        if ($checks.Count -eq 0) { $res.reason = 'Der Hyper-V-Test hat keine Pruefungen geliefert (vor dem ersten Check abgebrochen): ' + ((@($r.Output | Where-Object { $_.Trim() } | Select-Object -Last 3)) -join ' / ') }
        elseif ($r.ExitCode -ne 0 -and $res.verdict -eq 'Bestanden') {
            # Exit 1 ohne ein einziges FAIL = Skript ist abgebrochen, bevor es urteilen konnte -> nie "Bestanden"
            $res.verdict = 'Durchgefallen'; $res.reason = 'Der Hyper-V-Test endete mit Fehler (Exit ' + $r.ExitCode + ') ohne fehlgeschlagene Pruefung - Lauf unvollstaendig.'
        }
    }
    catch { $res.verdict = 'Nicht ausgefuehrt'; $res.reason = 'Fehler im Smoke-Test: ' + $_.Exception.Message }
    finally {
        if (Test-Path -LiteralPath $smokeDir) {
            Remove-Item -LiteralPath $smokeDir -Recurse -Force -ErrorAction SilentlyContinue
            if (Test-Path -LiteralPath $smokeDir) { Write-WinImagerLog "Test-ISO konnte nicht geloescht werden (Test-VM noch aktiv?): $smokeDir - bitte manuell entfernen; sie ist KEIN Produktiv-Medium." -Level Warn }
        }
        $res.seconds = [int]$sw.Elapsed.TotalSeconds
    }
    $res
}

function Get-SmokeExitCode {
    # Exitcode des Builds (rein): 0 = ok, 3 = Smoke-Test durchgefallen oder (bei required) nicht ausgefuehrt
    param([string]$Verdict, [bool]$Required)
    if ($Verdict -eq 'Durchgefallen') { return 3 }
    if ($Verdict -in @('', 'Nicht ausgefuehrt') -and $Required) { return 3 }
    0
}
