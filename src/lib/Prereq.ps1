# Voraussetzungspruefung (Baustein 1): Admin, ADK, DISM-Version, Platz, Quell-ISO, Sprach-ISO, Updates, Treiber, Agent.

function New-PrereqResult {
    param([string]$Id, [string]$Name, [ValidateSet('OK', 'Warn', 'Fail')][string]$Status, [string]$Detail = '')
    [pscustomobject]@{ Id = $Id; Name = $Name; Status = $Status; Detail = $Detail }
}

function Test-DismCompatible {
    # ADK-DISM muss mindestens so neu sein wie der Build des Images (Major.Minor.Build).
    param([version]$DismVersion, [int]$ImageBuild)
    [bool]($DismVersion -and $DismVersion.Build -ge $ImageBuild)
}

function Test-FreeSpace {
    param([int64]$FreeBytes, [int]$NeedGb)
    [bool]($FreeBytes -ge ([int64]$NeedGb * 1GB))
}

function Test-IsAdministrator {
    try {
        $id = [Security.Principal.WindowsIdentity]::GetCurrent()
        (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    }
    catch { $false }
}

function Get-FreeBytesForPath {
    param([string]$Path)
    # UNC-Pfade (\\server\share) kennt DriveInfo nicht -> $null (Aufrufer meldet "nicht pruefbar")
    try {
        $full = [System.IO.Path]::GetFullPath($Path)
        $root = [System.IO.Path]::GetPathRoot($full)
        if ($root -like '\\*') { return $null }
        (New-Object System.IO.DriveInfo($root)).AvailableFreeSpace
    }
    catch { $null }
}

function Test-WinImagerPrerequisites {
    # Liefert eine Liste von Ergebnissen. Setzt -Tools voraus (Find-WinImagerAdk) fuer die Image-Pruefungen.
    param([Parameter(Mandatory)]$Config, [Parameter(Mandatory)][string]$Root, [switch]$SkipImageChecks, [switch]$SmokeTestRequested)
    $r = New-Object System.Collections.Generic.List[object]

    # 1. Host / Rechte
    if ($PSVersionTable.PSVersion -lt [version]'5.1') { $r.Add((New-PrereqResult 'ps' 'PowerShell >= 5.1' 'Fail' "Gefunden: $($PSVersionTable.PSVersion)")) }
    else { $r.Add((New-PrereqResult 'ps' 'PowerShell >= 5.1' 'OK' "$($PSVersionTable.PSVersion)")) }
    if (Test-IsAdministrator) { $r.Add((New-PrereqResult 'admin' 'Administratorrechte' 'OK')) }
    else { $r.Add((New-PrereqResult 'admin' 'Administratorrechte' 'Fail' 'Bitte als Administrator starten.')) }

    # 2. ADK
    $tools = Find-WinImagerAdk -AdkRoot $Config.paths.adkRoot
    if (-not $tools) {
        $r.Add((New-PrereqResult 'adk' 'Windows ADK (Deployment Tools)' 'Fail' 'ADK nicht gefunden. Installieren (Deployment Tools + WinPE-Add-on) oder paths.adkRoot setzen.'))
        return $r.ToArray()
    }
    $missing = @($tools.Dism, $tools.Oscdimg, $tools.Etfsboot, $tools.EfisysNP) | Where-Object { -not (Test-Path -LiteralPath $_) }
    if ($missing) { $r.Add((New-PrereqResult 'adk' 'Windows ADK (Deployment Tools)' 'Fail' ("Fehlende Dateien: " + (($missing | ForEach-Object { Split-Path -Leaf $_ }) -join ', ')))) }
    else { $r.Add((New-PrereqResult 'adk' 'Windows ADK (Deployment Tools)' 'OK' $tools.Root)) }
    if (-not (Test-Path -LiteralPath $tools.WinPEOCs)) { $r.Add((New-PrereqResult 'adkpe' 'ADK WinPE-Add-on' 'Fail' 'WinPE_OCs nicht gefunden - das WinPE-Add-on zum ADK installieren.')) }
    else { $r.Add((New-PrereqResult 'adkpe' 'ADK WinPE-Add-on' 'OK')) }
    Set-WinImagerTools $tools
    $dismVer = Get-DismVersion -DismPath $tools.Dism

    # 3. Platz
    $work = Resolve-WinImagerPath $Config.paths.workDir $Root
    $out = Resolve-WinImagerPath $Config.paths.outputDir $Root
    foreach ($p in @(@('Arbeitsverzeichnis', $work), @('Ausgabeverzeichnis', $out))) {
        $free = Get-FreeBytesForPath $p[1]
        if ($null -eq $free) { $r.Add((New-PrereqResult "space-$($p[0])" "Freier Platz: $($p[0])" 'Warn' 'Pfad nicht pruefbar (UNC) - Platz manuell sicherstellen.')); continue }
        if (Test-FreeSpace -FreeBytes $free -NeedGb ([int]$Config.source.minFreeGb)) { $r.Add((New-PrereqResult "space-$($p[0])" "Freier Platz: $($p[0])" 'OK' ('{0:N0} GB frei' -f ($free / 1GB)))) }
        else { $r.Add((New-PrereqResult "space-$($p[0])" "Freier Platz: $($p[0])" 'Fail' ('{0:N0} GB frei, benoetigt {1} GB' -f ($free / 1GB), $Config.source.minFreeGb))) }
    }

    # 4. Mounts
    try {
        $mi = Invoke-Dism -Activity 'Get-MountedImageInfo' -NoLogOutput -Arguments @('/Get-MountedImageInfo')
        if (($mi.Output -join "`n") -match 'Mount Dir') { $r.Add((New-PrereqResult 'mounts' 'Keine verwaisten DISM-Mounts' 'Warn' 'Es sind Images gemountet; Build ruft /Cleanup-Wim auf.')) }
        else { $r.Add((New-PrereqResult 'mounts' 'Keine verwaisten DISM-Mounts' 'OK')) }
    }
    catch { $r.Add((New-PrereqResult 'mounts' 'Keine verwaisten DISM-Mounts' 'Warn' $_.Exception.Message)) }

    # 5. Quell-ISO, DISM-Version, Edition
    $imageBuild = 0
    $iso = Resolve-WinImagerPath $Config.source.isoPath $Root
    if (-not (Test-Path -LiteralPath $iso)) { $r.Add((New-PrereqResult 'iso' 'Quell-ISO' 'Fail' "Nicht gefunden: $iso")) }
    elseif ($SkipImageChecks) { $r.Add((New-PrereqResult 'iso' 'Quell-ISO' 'OK' 'vorhanden (Inhalt nicht geprueft)')) }
    else {
        try {
            $media = Mount-WinImagerIso -IsoPath $iso
            try {
                $wim = Get-SourceWimFile -MediaRoot $media
                if (-not $wim) { throw 'Weder sources\install.wim noch install.esd gefunden.' }
                $imgs = Get-WimImages -WimPath $wim
                $ed = Get-WimImageDetail -WimPath $wim -Index (Find-EditionIndex -Images $imgs -Edition $Config.source.edition).Index
                $imageBuild = $ed.Build
                $r.Add((New-PrereqResult 'iso' 'Quell-ISO' 'OK' ("{0}, Build {1}" -f $ed.Name, $ed.Version)))
                if (Test-DismCompatible -DismVersion $dismVer -ImageBuild $imageBuild) { $r.Add((New-PrereqResult 'dism' 'ADK-DISM >= Image-Build' 'OK' "DISM $dismVer, Image $($ed.Version)")) }
                else {
                    $st = if ($Config.prerequisites.allowBuildMismatch) { 'Warn' } else { 'Fail' }
                    $r.Add((New-PrereqResult 'dism' 'ADK-DISM >= Image-Build' $st "DISM $dismVer ist aelter als Image-Build $imageBuild. Passendes ADK installieren (oder prerequisites.allowBuildMismatch setzen, wenn kompatibel)."))
                }
                if (-not (Test-Path -LiteralPath (Join-Path $media 'sources\boot.wim'))) { $r.Add((New-PrereqResult 'bootwim' 'boot.wim im Medium' 'Fail' 'sources\boot.wim fehlt.')) }
            }
            finally { Dismount-WinImagerIso -IsoPath $iso }
        }
        catch { $r.Add((New-PrereqResult 'iso' 'Quell-ISO' 'Fail' $_.Exception.Message)) }
    }

    # 6. Sprach-/FoD-ISO
    $lp = Resolve-WinImagerPath $Config.languages.lpFodIsoPath $Root
    if (-not (Test-Path -LiteralPath $lp)) { $r.Add((New-PrereqResult 'lp' 'Sprach-/FoD-ISO' 'Fail' "Nicht gefunden: $lp")) }
    elseif ($SkipImageChecks) { $r.Add((New-PrereqResult 'lp' 'Sprach-/FoD-ISO' 'OK' 'vorhanden (Inhalt nicht geprueft)')) }
    else {
        try {
            $lpm = Mount-WinImagerIso -IsoPath $lp
            try {
                $langs = @($Config.languages.base) + @($Config.languages.additional)
                $plan = Get-LanguagePackPlan -LpRoot $lpm -Languages $langs -Fods @($Config.languages.fods)
                if ($plan.Missing.Count -gt 0) { $r.Add((New-PrereqResult 'lp' 'Sprach-/FoD-ISO' 'Fail' ('Fehlt: ' + ($plan.Missing -join '; ')))) }
                else {
                    $first = $plan.Plan | Where-Object { $_.Kind -eq 'LanguagePack' } | Select-Object -First 1
                    $ver = Get-CabVersion -CabPath $first.Path
                    if ($imageBuild -gt 0 -and -not (Test-PackageBuildMatch -PackageVersion $ver -ImageBuild $imageBuild)) {
                        $st = if ($Config.prerequisites.allowBuildMismatch) { 'Warn' } else { 'Fail' }
                        $r.Add((New-PrereqResult 'lp' 'Sprach-/FoD-ISO' $st "Build-Mismatch: Sprachpaket $ver, Image-Build $imageBuild. Passende 'Languages and Optional Features'-ISO verwenden (oder prerequisites.allowBuildMismatch setzen, wenn kompatibel)."))
                    }
                    else { $r.Add((New-PrereqResult 'lp' 'Sprach-/FoD-ISO' 'OK' "Pakete vollstaendig, Version $ver")) }
                    foreach ($w in $plan.Warnings) { $r.Add((New-PrereqResult 'lp-fod' 'FoD' 'Warn' $w)) }
                }
            }
            finally { Dismount-WinImagerIso -IsoPath $lp }
        }
        catch { $r.Add((New-PrereqResult 'lp' 'Sprach-/FoD-ISO' 'Fail' $_.Exception.Message)) }
    }

    # 7. Updates
    $uf = Resolve-WinImagerPath $Config.updates.folder $Root
    $manual = @($Config.updates.items)
    foreach ($it in $manual) {
        $p = if ([System.IO.Path]::IsPathRooted($it.file)) { $it.file } else { Join-Path $uf $it.file }
        if (-not (Test-Path -LiteralPath $p)) { $r.Add((New-PrereqResult 'upd' "Update $($it.file)" 'Fail' 'Datei fehlt.')) }
    }
    if ($manual.Count -eq 0 -and -not $Config.updates.catalog.enabled) { $r.Add((New-PrereqResult 'upd' 'Updates' 'Warn' 'Weder manuelle Updates noch Katalog-Download konfiguriert - Image bleibt ohne aktuelles Update.')) }
    elseif ($Config.updates.catalog.enabled) { $r.Add((New-PrereqResult 'upd' 'Updates' 'OK' 'Download aus dem Microsoft Update Catalog beim Build (Internetzugang noetig).')) }
    else { $r.Add((New-PrereqResult 'upd' 'Updates' 'OK' "$($manual.Count) manuelle Datei(en)")) }

    # 8. Treiber
    if (@($Config.drivers.models).Count -eq 0) { $r.Add((New-PrereqResult 'drv' 'Treiberpakete' 'Warn' 'Keine Modelle konfiguriert.')) }
    foreach ($s in @(Get-DriverModelStatus -DriverConfig $Config.drivers -Root $Root)) {
        $auto = @(@($Config.drivers.models) | Where-Object { $_.id -eq $s.Id -and $_.dellSystemId }).Count -gt 0 -and $Config.drivers.dell.autoUpdate
        if (-not $s.Exists -and $auto) { $r.Add((New-PrereqResult 'drv' "Treiber $($s.Id)" 'Warn' 'Wird beim Build aus dem Dell-Katalog geladen (Internet noetig).')) }
        elseif (-not $s.Exists) { $r.Add((New-PrereqResult 'drv' "Treiber $($s.Id)" 'Fail' "Ordner fehlt: $($s.Path)")) }
        elseif ($s.InfCount -eq 0) { $r.Add((New-PrereqResult 'drv' "Treiber $($s.Id)" 'Fail' 'Keine .inf-Dateien (Paket entpackt?)')) }
        else { $r.Add((New-PrereqResult 'drv' "Treiber $($s.Id)" 'OK' "$($s.InfCount) INF, $($s.SizeMb) MB")) }
    }
    if ($Config.drivers.winpeStoragePack) {
        $wp = Resolve-WinImagerPath $Config.drivers.winpeStoragePack $Root
        if (Test-Path -LiteralPath $wp) { $r.Add((New-PrereqResult 'drv-pe' 'WinPE-Speichertreiber' 'OK' $wp)) } else { $r.Add((New-PrereqResult 'drv-pe' 'WinPE-Speichertreiber' 'Fail' "Fehlt: $wp")) }
    }
    elseif ($Config.drivers.dell.winpeAuto) { $r.Add((New-PrereqResult 'drv-pe' 'WinPE-Speichertreiber' 'OK' 'Wird automatisch aus dem Dell-Katalog geladen (WinPE 11).')) }
    else { $r.Add((New-PrereqResult 'drv-pe' 'WinPE-Speichertreiber' 'Warn' 'Nicht konfiguriert (RAID/VMD-Geraete koennten die Platte nicht sehen).')) }

    # 9. Vorinstallierte Programme (nur Existenz und Namen, nie Inhalt)
    $enabledSw = @(@($Config.software.items) | Where-Object { $_.enabled })
    if ($enabledSw.Count -eq 0) { $r.Add((New-PrereqResult 'sw' 'Vorinstallierte Programme' 'Warn' 'Keine Programme aktiviert.')) }
    foreach ($it in $enabledSw) {
        foreach ($f in @(@($it.installer) + @($it.files))) {
            $p2 = Resolve-WinImagerPath ([string]$f) $Root
            if (Test-Path -LiteralPath $p2) { $r.Add((New-PrereqResult 'sw' "Programm '$($it.name)'" 'OK' (Get-LeafName $p2))) }
            else { $r.Add((New-PrereqResult 'sw' "Programm '$($it.name)'" 'Fail' "Fehlt: $(Get-LeafName $p2)")) }
        }
    }
    if (@($Config.features.enable) -contains 'NetFx3') { $r.Add((New-PrereqResult 'netfx3' 'NetFx3-Quelle' 'OK' 'sources\sxs wird aus der Windows-ISO verwendet.')) }

    # 10. Weitere Image-Einstellungen: Dateien (Standard-Apps, Startmenue-Layout) vorhanden und lesbar; Smoke-Test-Voraussetzungen
    $st = $Config.settings
    if ($st.defaultApps.associationsFile) {
        $f = Resolve-WinImagerPath ([string]$st.defaultApps.associationsFile) $Root
        $r.Add((Test-SettingsFile -Id 'set-da' -Name 'Standard-Apps-Datei' -Path $f -Kind Xml))
    }
    if ($st.startMenu.layoutFile) { $r.Add((Test-SettingsFile -Id 'set-sm' -Name 'Startmenue-Layout (JSON)' -Path (Resolve-WinImagerPath ([string]$st.startMenu.layoutFile) $Root) -Kind Json)) }
    if ($st.startMenu.taskbarLayoutFile) { $r.Add((Test-SettingsFile -Id 'set-tb' -Name 'Taskleisten-Layout (XML)' -Path (Resolve-WinImagerPath ([string]$st.startMenu.taskbarLayoutFile) $Root) -Kind Xml)) }
    if ($Config.smokeTest.enabled -or $SmokeTestRequested) {
        $h = Test-SmokeTestHost
        if ($h.Available) { $r.Add((New-PrereqResult 'smoke' 'Smoke-Test (Hyper-V)' 'OK' 'Hyper-V verfuegbar.')) }
        else { $r.Add((New-PrereqResult 'smoke' 'Smoke-Test (Hyper-V)' $(if ($Config.smokeTest.required) { 'Fail' } else { 'Warn' }) ('Nicht moeglich: ' + ($h.Reasons -join '; ') + $(if ($Config.smokeTest.required) { ' (smokeTest.required ist aktiv).' } else { ' - der Test wird uebersprungen.' })))) }
    }

    $r.ToArray()
}

function Test-SettingsFile {
    # Existiert die Datei und ist sie gueltiges XML bzw. JSON? (Inhalt wird nur auf Syntax geprueft, nicht protokolliert)
    param([string]$Id, [string]$Name, [string]$Path, [ValidateSet('Xml', 'Json')][string]$Kind)
    if (-not (Test-Path -LiteralPath $Path)) { return (New-PrereqResult $Id $Name 'Fail' "Fehlt: $(Get-LeafName $Path)") }
    try {
        $raw = Get-Content -LiteralPath $Path -Raw -Encoding UTF8
        if ($Kind -eq 'Json') { [void](ConvertFrom-Json -InputObject $raw) } else { $x = New-Object System.Xml.XmlDocument; $x.LoadXml($raw) }
        New-PrereqResult $Id $Name 'OK' (Get-LeafName $Path)
    }
    catch { New-PrereqResult $Id $Name 'Fail' ("{0} ist kein gueltiges {1}: {2}" -f (Get-LeafName $Path), $Kind.ToUpper(), $_.Exception.Message) }
}
