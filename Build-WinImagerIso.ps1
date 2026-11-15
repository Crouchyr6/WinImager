<#
.SYNOPSIS
    Baut die angepasste WinImager-Windows-11-Pro-ISO (CLI; die GUI ruft dieses Skript auf).
.DESCRIPTION
    Zuerst (bei source.autoDetect = true): ISO-Erkennung. Schritte: Voraussetzungen, Updates beschaffen, Quellmedium vorbereiten, Image mounten, Sprachen/FoD,
    Updates, Payload (Agent/SetupComplete), Commit, boot.wim (Wrapper), Treiber/Medium, ISO, Manifest.
    ISO und Logs nicht oeffentlich weitergeben (koennen Netzwerkangaben enthalten). Zugangsdaten werden nie gespeichert oder protokolliert.
.PARAMETER ConfigPath
    JSON-Konfiguration (Preset). Standard: config\build.config.json
.PARAMETER CheckOnly
    Nur Konfiguration und Voraussetzungen pruefen.
.PARAMETER SkipCatalog
    Katalog-Download ueberspringen (nur manuell abgelegte Updates).
.PARAMETER KeepWork
    Arbeitsverzeichnis (Medienkopie) nach dem Build behalten.
.PARAMETER SmokeTest
    Nach dem Build automatisch in Hyper-V testen (ueberschreibt smokeTest.enabled). Ergebnis: Bestanden / Durchgefallen / Nicht ausgefuehrt.
.PARAMETER NoSmokeTest
    Smoke-Test ueberspringen (ueberschreibt smokeTest.enabled).
.NOTES
    Exitcodes: 0 = ok, 1 = Build fehlgeschlagen, 2 = Konfiguration ungueltig, 3 = ISO erstellt, aber Smoke-Test durchgefallen
    (bzw. bei smokeTest.required nicht ausgefuehrt) - ISO dann nicht einsetzen.
#>
[CmdletBinding()]
param(
    [string]$ConfigPath = (Join-Path $PSScriptRoot 'config\build.config.json'),
    [switch]$CheckOnly,
    [switch]$SkipCatalog,
    [switch]$KeepWork,
    [switch]$SmokeTest,
    [switch]$NoSmokeTest
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'src\WinImager.psm1') -Force
$root = $PSScriptRoot

if (-not (Test-Path -LiteralPath $ConfigPath)) { Write-Host "Konfigurationsdatei nicht gefunden: $ConfigPath" -ForegroundColor Red; exit 2 }
$cfg = Read-WinImagerConfig -Path $ConfigPath
$errs = @(Test-WinImagerConfig -Config $cfg)
if ($errs.Count -gt 0) {
    Write-Host 'Konfiguration ungueltig:' -ForegroundColor Red
    $errs | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
    exit 2
}

$logRoot = Resolve-WinImagerPath $cfg.paths.logDir $root
$null = Initialize-WinImagerLog -LogRoot $logRoot -Level $cfg.logging.level
$workDir = Resolve-WinImagerPath $cfg.paths.workDir $root
$outDir = Resolve-WinImagerPath $cfg.paths.outputDir $root
New-Item -ItemType Directory -Path $workDir -Force | Out-Null
$abortFile = Join-Path $workDir 'abort.flag'
Remove-Item -LiteralPath $abortFile -Force -ErrorAction SilentlyContinue
Set-WinImagerAbortFile $abortFile
Write-WinImagerLog "WinImager ISO Builder gestartet. Konfiguration: $ConfigPath"
Write-WinImagerLog 'Hinweis: ISO und Logs koennen Angaben zu deinem Netzwerk enthalten - nicht oeffentlich weitergeben.'

# Erste Funktion: ISOs automatisch erkennen (nur mit source.autoDetect = true; sonst gelten die konfigurierten Pfade).
if ($cfg.source.autoDetect) {
    try {
        if (-not (Test-IsAdministrator)) { Write-WinImagerLog 'ISO-Erkennung uebersprungen: Administratorrechte fehlen (ISOs muessen eingehaengt werden). Es gelten die konfigurierten Pfade.' -Level Warn }
        else {
            Write-WinImagerLog 'ISO-Erkennung (source.autoDetect): suche Windows- und Sprach-/FoD-ISO ...'
            $det = Invoke-IsoAutoDetect -Config $cfg -Root $root
            foreach ($m in @(Set-DetectedIsoPaths -Config $cfg -Result $det -Root $root)) { Write-WinImagerLog $m }
            foreach ($w in @($det.Warnings)) { Write-WinImagerLog $w -Level Warn }
        }
    }
    catch { Write-WinImagerLog ("ISO-Erkennung fehlgeschlagen ({0}) - es gelten die konfigurierten Pfade." -f $_.Exception.Message) -Level Warn }
}

$mediaDir = Join-Path $workDir 'media'
$wimWork = Join-Path $workDir 'install.wim'
$mountDir = Join-Path $workDir 'mount'
$bootMount = Join-Path $workDir 'mount_boot'
$reMount = Join-Path $workDir 'mount_re'
$runBuild = -not $CheckOnly
$customize = (@($cfg.apps.remove).Count + @($cfg.features.enable).Count + @($cfg.features.disable).Count + @($cfg.capabilities.remove).Count + @($cfg.capabilities.add).Count) -gt 0
$dellAuto = [bool](@(@($cfg.drivers.models) | Where-Object { $_.dellSystemId }).Count -gt 0 -and $cfg.drivers.dell.autoUpdate) -or [bool]($cfg.drivers.dell.winpeAuto -and -not $cfg.drivers.winpeStoragePack)
$hasSettings = (@(Get-ImageRegistryPlan -Settings $cfg.settings).Count -gt 0) -or [bool]($cfg.settings.defaultApps.associationsFile -or @($cfg.settings.defaultApps.associations).Count -gt 0 -or $cfg.settings.startMenu.layoutFile -or $cfg.settings.startMenu.taskbarLayoutFile)
$smokeEnabled = ([bool]$cfg.smokeTest.enabled -or [bool]$SmokeTest) -and -not $NoSmokeTest
if ($NoSmokeTest -and $cfg.smokeTest.required) { Write-Host 'Konflikt: smokeTest.required ist aktiv, aber -NoSmokeTest wurde angegeben.' -ForegroundColor Red; exit 2 }
$ctx = @{ Smoke = $null; WinPEPack = ''; AppsRemoved = 0; Updates = @(); Lcu = $null; Image = $null; Hashes = @{}; Tools = $null; IsoFile = $null; Split = $false }
$stamp = Get-Date -Format 'yyyyMMdd-HHmm'
$isoPath = Join-Path $outDir ("WinImager_Win11Pro_{0}.iso" -f $stamp)
$success = $false

try {
    Start-WinImagerSteps -Total 17

    Invoke-WinImagerStep 'Voraussetzungen pruefen' {
        $res = @(Test-WinImagerPrerequisites -Config $cfg -Root $root -SmokeTestRequested:([bool]$SmokeTest))
        foreach ($x in $res) {
            $lvl = switch ($x.Status) { 'OK' { 'Info' } 'Warn' { 'Warn' } default { 'Error' } }
            Write-WinImagerLog ("[{0}] {1} {2}" -f $x.Status, $x.Name, $x.Detail) -Level $lvl
        }
        $ctx.Tools = Get-WinImagerTools
        if (@($res | Where-Object { $_.Status -eq 'Fail' }).Count -gt 0) { throw 'Voraussetzungen nicht erfuellt (siehe Log).' }
        Write-WinImagerLog 'Alle Voraussetzungen erfuellt.'
    }

    Invoke-WinImagerStep 'Updates beschaffen' {
        $uf = Resolve-WinImagerPath $cfg.updates.folder $root
        New-Item -ItemType Directory -Path $uf -Force | Out-Null
        $items = @()
        foreach ($it in @($cfg.updates.items)) {
            $p = if ([System.IO.Path]::IsPathRooted($it.file)) { $it.file } else { Join-Path $uf $it.file }
            $items += [pscustomobject]@{ Path = $p; Kind = $it.kind; Kb = $null; Title = [System.IO.Path]::GetFileName($p) }
        }
        if ($cfg.updates.catalog.enabled -and -not $SkipCatalog) {
            $items += @(Get-WinImagerCatalogUpdates -CatalogConfig $cfg.updates.catalog -Folder $uf)
        }
        $ctx.Updates = @($items | Sort-Object -Property Path -Unique)
        if (@($ctx.Updates | Where-Object { $_.Kind -eq 'LCU' }).Count -eq 0) {
            if ($cfg.updates.requireLcu) { throw 'Kein kumulatives Update (LCU) beschafft. Katalog pruefen, MSU manuell nach input\updates legen (updates.items) oder updates.requireLcu bewusst auf false setzen.' }
            Write-WinImagerLog 'Kein kumulatives Update (LCU) vorhanden - das Image wird ohne aktuelles Update gebaut (updates.requireLcu=false).' -Level Warn
        }
        foreach ($u in $ctx.Updates) { Write-WinImagerLog ("Update [{0}] {1}" -f $u.Kind, (Split-Path -Leaf $u.Path)) }
    } -Enabled $runBuild

    Invoke-WinImagerStep 'Dell-Treiberpakete aktualisieren (Katalog)' {
        # autoUpdate: Modelle mit dellSystemId auf den neuesten Stand; winpeAuto: WinPE-Speichertreiber automatisch.
        # Ohne autoUpdate werden nur fehlende WinPE-Treiber geholt, vorhandene Modellpakete bleiben unveraendert.
        $cfgDrv = $cfg
        if (-not $cfg.drivers.dell.autoUpdate) { $cfgDrv = ConvertTo-HashtableDeep $cfg; $cfgDrv.drivers.models = @() }
        $res = Update-DellDriverPacks -Config $cfgDrv -Root $root
        $ctx.WinPEPack = [string]$res.WinPEPath
        Write-WinImagerLog ("Dell-Pakete: {0} aktualisiert, {1} aktuell, {2} fehlgeschlagen." -f @($res.Updated).Count, @($res.Current).Count, @($res.Failed).Count)
    } -Enabled ($runBuild -and $dellAuto)

    Invoke-WinImagerStep 'Quellmedium vorbereiten' {
        # Erst verwaiste Mounts bereinigen, dann Verzeichnisse loeschen (sonst Gefahr bei haengenden Mounts)
        Invoke-Dism -Activity 'Cleanup-Wim' -Arguments @('/Cleanup-Wim') -AllowedExitCodes @(0, 1) | Out-Null
        foreach ($d in $mediaDir, $mountDir, $bootMount, $reMount) {
            if (Test-Path -LiteralPath $d) { Remove-Item -LiteralPath $d -Recurse -Force }
        }
        Remove-Item -LiteralPath $wimWork -Force -ErrorAction SilentlyContinue
        $iso = Resolve-WinImagerPath $cfg.source.isoPath $root
        $media = Mount-WinImagerIso -IsoPath $iso
        try {
            $src = Get-SourceWimFile -MediaRoot $media
            $ed = Get-WimImageDetail -WimPath $src -Index (Find-EditionIndex -Images (Get-WimImages -WimPath $src) -Edition $cfg.source.edition).Index
            $ctx.Image = $ed
            Write-WinImagerLog ("Quelle: {0} (Index {1}, Version {2})" -f $ed.Name, $ed.Index, $ed.Version)
            Copy-MediaTree -Source $media -Destination $mediaDir
            if (@($cfg.features.enable) -contains 'NetFx3') {
                $sxsSrc = Join-Path $media 'sources\sxs'
                if (Test-Path -LiteralPath $sxsSrc) { Copy-MediaTree -Source $sxsSrc -Destination (Join-Path $workDir 'sxs') }
                else { Write-WinImagerLog 'sources\sxs fehlt in der Windows-ISO - NetFx3 kann nicht offline aktiviert werden.' -Level Warn }
            }
            Export-EditionImage -SourceWim $src -Index $ed.Index -DestinationWim $wimWork
        }
        finally { Dismount-WinImagerIso -IsoPath $iso }
    } -Enabled $runBuild

    Invoke-WinImagerStep 'Windows-Image mounten' {
        Mount-WinImagerWim -WimPath $wimWork -Index 1 -MountDir $mountDir
    } -Enabled $runBuild

    Invoke-WinImagerStep 'Sprachen und Features on Demand' {
        $lpIso = Resolve-WinImagerPath $cfg.languages.lpFodIsoPath $root
        $lpm = Mount-WinImagerIso -IsoPath $lpIso
        try { Install-WinImagerLanguages -MountDir $mountDir -LpRoot $lpm -LanguageConfig $cfg.languages }
        finally { Dismount-WinImagerIso -IsoPath $lpIso }
    } -Enabled $runBuild

    Invoke-WinImagerStep 'Windows-Features, Capabilities und Apps' {
        $sxs = Join-Path $workDir 'sxs'
        Set-WinImagerFeatures -MountDir $mountDir -Enable @($cfg.features.enable) -Disable @($cfg.features.disable) `
            -Source $(if (Test-Path -LiteralPath $sxs) { $sxs } else { '' }) -RemovePayload ([bool]$cfg.features.removePayload) -FailOnUnknown ([bool]$cfg.features.failOnUnknown)
        $capSource = ''
        $lpIso2 = $null
        if (@($cfg.capabilities.add).Count -gt 0) { $lpIso2 = Resolve-WinImagerPath $cfg.languages.lpFodIsoPath $root; $capSource = Mount-WinImagerIso -IsoPath $lpIso2 }
        try { Update-WinImagerCapabilities -MountDir $mountDir -Remove @($cfg.capabilities.remove) -Add @($cfg.capabilities.add) -Source $capSource }
        finally { if ($lpIso2) { Dismount-WinImagerIso -IsoPath $lpIso2 } }
        $ctx.AppsRemoved = Remove-WinImagerApps -MountDir $mountDir -Patterns @($cfg.apps.remove)
    } -Enabled ($runBuild -and $customize)

    Invoke-WinImagerStep 'Updates integrieren' {
        $ctx.Lcu = Install-WinImagerUpdates -MountDir $mountDir -Items $ctx.Updates -ResetBase ([bool]$cfg.updates.resetBase) -OnlyKinds @('SSU', 'LCU', 'NET', 'Other')
        if ($cfg.updates.updateWinRe) {
            Update-WinRe -MountDir $mountDir -ReMountDir $reMount -SafeOsItems @($ctx.Updates | Where-Object { $_.Kind -eq 'SafeOS' })
        }
    } -Enabled $runBuild

    Invoke-WinImagerStep 'Image-Einstellungen (Registry, Standard-Apps, Startmenue)' {
        $ctx.Settings = Install-ImageSettings -MountDir $mountDir -Config $cfg -Root $root -WorkDir $workDir
    } -Enabled ($runBuild -and $hasSettings)

    Invoke-WinImagerStep 'Programme und SetupComplete ins Image' {
        $ctx.Hashes = Install-PayloadIntoImage -MountDir $mountDir -Config $cfg -Root $root
    } -Enabled $runBuild

    Invoke-WinImagerStep 'Image speichern (Commit)' {
        Dismount-WinImagerWim -MountDir $mountDir -Commit
        if ($cfg.iso.recompressWim) {
            # Nach dem Servicing neu komprimieren (verkleinert die WIM; ResetBase/Updates blaehen sie sonst auf)
            $tmpWim = $wimWork + '.new'
            Invoke-Dism -Activity 'Export-Image (Rekomprimieren)' -Arguments @('/Export-Image', (Format-NativeOption '/SourceImageFile' $wimWork), '/SourceIndex:1', (Format-NativeOption '/DestinationImageFile' $tmpWim), '/Compress:max') | Out-Null
            Move-Item -LiteralPath $tmpWim -Destination $wimWork -Force
        }
    } -Enabled $runBuild

    Invoke-WinImagerStep 'boot.wim (Wrapper, PowerShell, Speichertreiber)' {
        Update-BootWim -BootWim (Join-Path $mediaDir 'sources\boot.wim') -MountDir $bootMount -Config $cfg -Tools $ctx.Tools -Root $root `
            -LcuItems @($ctx.Updates | Where-Object { $_.Kind -eq 'LCU' }) -WinPEPackPath $ctx.WinPEPack
    } -Enabled $runBuild

    Invoke-WinImagerStep 'Treiber und Mediendateien' {
        Copy-DriverPacksToMedia -DriverConfig $cfg.drivers -Root $root -MediaDir $mediaDir
        Move-Item -LiteralPath $wimWork -Destination (Join-Path $mediaDir 'sources\install.wim') -Force
        Write-MediaFiles -MediaDir $mediaDir -Config $cfg
        $wimSize = (Get-Item -LiteralPath (Join-Path $mediaDir 'sources\install.wim')).Length
        if (Get-WimSplitDecision -WimSizeBytes $wimSize -Mode $cfg.iso.splitWim) {
            $n = Split-InstallWim -MediaDir $mediaDir -SizeMb ([int]$cfg.iso.splitSizeMb)
            $ctx.Split = $true
            Write-WinImagerLog "install.wim in $n SWM-Teile gesplittet."
        }
        foreach ($big in @(Find-OversizedFiles -MediaDir $mediaDir)) { Write-WinImagerLog ("Datei > 4 GiB (nicht FAT32-tauglich): {0}" -f $big.FullName.Substring($mediaDir.Length)) -Level Warn }
    } -Enabled $runBuild

    Invoke-WinImagerStep 'ISO erzeugen' {
        $ctx.IsoFile = New-WinImagerIso -Tools $ctx.Tools -MediaDir $mediaDir -IsoPath $isoPath -Label $cfg.iso.label
        Write-WinImagerLog ("ISO: {0} ({1:N2} GB)" -f $ctx.IsoFile.FullName, ($ctx.IsoFile.Length / 1GB))
    } -Enabled $runBuild

    Invoke-WinImagerStep 'Manifest schreiben' {
        $sha = Get-FileSha256 $ctx.IsoFile.FullName
        $drv = @(Get-DriverModelStatus -DriverConfig $cfg.drivers -Root $root | ForEach-Object { [ordered]@{ id = $_.Id; infCount = $_.InfCount; sizeMb = $_.SizeMb } })
        $swManifest = @(@($cfg.software.items) | Where-Object { $_.enabled } | ForEach-Object { [ordered]@{ name = [string]$_.name; installerSha256 = $(if ($ctx.Hashes.Contains([string]$_.name)) { $ctx.Hashes[[string]$_.name] } else { $null }); detectService = [string]$_.detectService } })
        $manifest = [ordered]@{
            built       = (Get-Date).ToString('s')
            iso         = [ordered]@{ file = $ctx.IsoFile.Name; sizeBytes = $ctx.IsoFile.Length; sha256 = $sha; wimSplit = $ctx.Split }
            image       = [ordered]@{ edition = $ctx.Image.Name; sourceVersion = $ctx.Image.Version; cumulativeUpdate = "$($ctx.Lcu)"; expectedCumulativeUpdate = "$(@($ctx.Updates | Where-Object { $_.PSObject.Properties['ExpectedVersion'] -and $_.ExpectedVersion } | ForEach-Object { $_.ExpectedVersion })[0])" }
            languages   = [ordered]@{ base = $cfg.languages.base; additional = @($cfg.languages.additional) }
            requireLcu  = [bool]$cfg.updates.requireLcu
            updates     = @($ctx.Updates | ForEach-Object { [ordered]@{ file = (Split-Path -Leaf $_.Path); kind = $_.Kind; kb = $_.Kb } })
            drivers     = $drv
            software    = $swManifest
            customization = [ordered]@{ appsRemoved = $ctx.AppsRemoved; featuresEnabled = @($cfg.features.enable); featuresDisabled = @($cfg.features.disable); capabilitiesRemoved = @($cfg.capabilities.remove); capabilitiesAdded = @($cfg.capabilities.add) }
            settings    = Get-SettingsVerification -Settings $cfg.settings
            wrapper     = [ordered]@{ accountName = $cfg.account.name; passwordSource = $cfg.account.passwordSource; confirmationMode = $cfg.safety.confirmationMode; domainJoin = [bool](Get-DomainJoinRuntime -Config $cfg).enabled; onNoMatch = $cfg.drivers.onNoMatch; cleanupMode = $cfg.account.cleanup.mode; baseLanguage = $cfg.languages.base; additionalLanguages = @($cfg.languages.additional); timeZone = $cfg.languages.timeZone; inputLocale = $cfg.languages.inputLocale }
            classification = 'INTERN'
        }
        Write-BuildManifest -Path ([System.IO.Path]::ChangeExtension($ctx.IsoFile.FullName, '.manifest.json')) -Data $manifest
        Write-WinImagerLog "ISO SHA-256: $sha"
    } -Enabled $runBuild

    Invoke-WinImagerStep 'Smoke-Test (Hyper-V)' {
        $build = 0
        if ($ctx.Image.Version -match '^\d+\.\d+\.(\d+)') { $build = [int]$Matches[1] }
        $ctx.Smoke = Invoke-SmokeTest -Config $cfg -IsoPath $ctx.IsoFile.FullName -MediaDir $mediaDir -Tools $ctx.Tools -Root $root -WorkDir $workDir -ExpectedBuild $build
        $lvl = $(if ($ctx.Smoke.verdict -eq 'Bestanden') { 'Info' } else { 'Warn' })
        Write-WinImagerLog ("SMOKE-TEST: {0}{1}" -f $ctx.Smoke.verdict.ToUpper(), $(if ($ctx.Smoke.reason) { ' - ' + $ctx.Smoke.reason } else { '' })) -Level $lvl
        foreach ($c in @($ctx.Smoke.checks | Where-Object { $_.result -ne 'PASS' })) { Write-WinImagerLog ("  FAIL: {0} {1}" -f $c.check, $c.detail) -Level Warn }
        # Ergebnis sofort festhalten (ein Abbruch danach darf es nicht verlieren)
        $mfPath = [System.IO.Path]::ChangeExtension($ctx.IsoFile.FullName, '.manifest.json')
        $mf = ConvertFrom-Json -InputObject (Get-Content -LiteralPath $mfPath -Raw -Encoding UTF8)
        $mf | Add-Member -NotePropertyName smokeTest -NotePropertyValue $ctx.Smoke -Force
        ConvertTo-Json -InputObject $mf -Depth 8 | Set-Content -LiteralPath $mfPath -Encoding UTF8
        ConvertTo-Json -InputObject $ctx.Smoke -Depth 6 | Set-Content -LiteralPath ([System.IO.Path]::ChangeExtension($ctx.IsoFile.FullName, '.smoketest.json')) -Encoding UTF8
    } -Enabled ($runBuild -and $smokeEnabled)

    Invoke-WinImagerStep 'Aufraeumen' {
        if (-not $KeepWork -and (Test-Path -LiteralPath $mediaDir)) { Remove-Item -LiteralPath $mediaDir -Recurse -Force -ErrorAction SilentlyContinue }
        Remove-OldBuildLogs -LogRoot $logRoot -Keep ([int]$cfg.logging.keepBuilds)
    } -Enabled $runBuild
    $success = $true
}
catch {
    Write-WinImagerLog ("BUILD FEHLGESCHLAGEN: " + $_.Exception.Message) -Level Error
    Write-WinImagerLog ($_.ScriptStackTrace) -Level Debug
}
finally {
    Dismount-AllWinImagerMounts
    Dismount-AllWinImagerIsos
    Remove-Item -LiteralPath $abortFile -Force -ErrorAction SilentlyContinue
    Set-WinImagerProgress -Name 'Ende' -Status $(if ($success) { 'done' } else { 'failed' })
}
if ($success) {
    if ($CheckOnly) { Write-WinImagerLog 'Pruefung erfolgreich.' }
    else {
        $verdict = $(if ($ctx.Smoke) { [string]$ctx.Smoke.verdict } else { '' })
        if (-not $verdict) { Write-WinImagerLog 'Build erfolgreich. Vor Einsatz auf Geraeten: Test in Hyper-V (Gen 2) - automatisch mit -SmokeTest oder per tests\Test-HyperV.ps1.' }
        elseif ($verdict -eq 'Bestanden') { Write-WinImagerLog 'Build erfolgreich, Smoke-Test BESTANDEN.' }
        elseif ($verdict -eq 'Durchgefallen') { Write-WinImagerLog 'Build hat die ISO erstellt, aber der Smoke-Test ist DURCHGEFALLEN. ISO NICHT einsetzen, bevor die Ursache geklaert ist (siehe Log und .smoketest.json).' -Level Warn }
        else { Write-WinImagerLog 'Smoke-Test wurde nicht ausgefuehrt (Grund siehe oben). Bitte manuell in Hyper-V testen (tests\Test-HyperV.ps1).' -Level Warn }
        Write-WinImagerLog "Ausgabe: $isoPath"
        $code = Get-SmokeExitCode -Verdict $verdict -Required ([bool]$cfg.smokeTest.required)
        if ($code -ne 0) { Write-WinImagerLog 'Exitcode 3: Smoke-Test nicht bestanden bzw. (smokeTest.required) nicht ausgefuehrt.' -Level Warn; exit $code }
    }
    exit 0
}
exit 1
