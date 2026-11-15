# boot.wim (Index 2 = Windows Setup): WinPE-Komponenten, Speichertreiber, Wrapper, winpeshl.ini.

$script:WinPEOcOrder = @('WinPE-WMI', 'WinPE-NetFx', 'WinPE-Scripting', 'WinPE-PowerShell', 'WinPE-StorageWMI')

function New-RuntimeConfig {
    # Laufzeitkonfiguration fuer den Wrapper (kommt in die boot.wim). Enthaelt KEINE Geheimnisse.
    param([Parameter(Mandatory)]$Config)
    $models = @()
    foreach ($m in @($Config.drivers.models)) { $models += [ordered]@{ id = $m.id; match = @($m.match) } }
    [ordered]@{
        languages  = [ordered]@{ base = $Config.languages.base; inputLocale = $Config.languages.inputLocale; timeZone = $Config.languages.timeZone }
        oobe       = $Config.oobe
        account    = [ordered]@{ name = $Config.account.name; passwordSource = $Config.account.passwordSource; autoLogonCount = $Config.account.autoLogonCount }
        productKey = $Config.productKey
        disk       = $Config.disk
        safety     = $Config.safety
        drivers    = [ordered]@{ onNoMatch = $Config.drivers.onNoMatch; models = $models }
        domainJoin = Get-DomainJoinRuntime -Config $Config   # nur Domaene/OU/Namensschema; Join-Konto und Kennwort werden erst in der WinPE abgefragt
    }
}

function Get-WinPEOcPlan {
    # Liefert (Datei, Label) in Installationsreihenfolge inkl. Sprachvariante.
    param([Parameter(Mandatory)][string]$OcRoot, [Parameter(Mandatory)][string]$Language)
    $l = $Language.ToLower()
    $plan = @(); $missing = @()
    foreach ($oc in $script:WinPEOcOrder) {
        $base = Join-Path $OcRoot "$oc.cab"
        $loc = Join-Path (Join-Path $OcRoot $l) "${oc}_$l.cab"
        if (Test-Path -LiteralPath $base) { $plan += [pscustomobject]@{ Path = $base; Label = $oc } } else { $missing += $base }
        if (Test-Path -LiteralPath $loc) { $plan += [pscustomobject]@{ Path = $loc; Label = "$oc ($l)" } } else { $missing += $loc }
    }
    [pscustomobject]@{ Plan = $plan; Missing = $missing }
}

function Update-BootWim {
    param(
        [Parameter(Mandatory)][string]$BootWim,
        [Parameter(Mandatory)][string]$MountDir,
        [Parameter(Mandatory)]$Config,
        [Parameter(Mandatory)]$Tools,
        [Parameter(Mandatory)][string]$Root,
        [object[]]$LcuItems = @(),
        [string]$WinPEPackPath = ''   # automatisch beschafftes Dell-WinPE-Paket (hat Vorrang vor drivers.winpeStoragePack)
    )
    Mount-WinImagerWim -WimPath $BootWim -Index 2 -MountDir $MountDir
    $commit = $false
    try {
        # a) WinPE-Komponenten (zuerst, damit das Update sie mit patcht) fuer PowerShell/Storage-Cmdlets
        $oc = Get-WinPEOcPlan -OcRoot $Tools.WinPEOCs -Language $Config.languages.base
        if ($oc.Missing.Count -gt 0) { throw ("WinPE-Komponenten fehlen im ADK-Add-on: " + ($oc.Missing -join '; ')) }
        foreach ($p in $oc.Plan) { Add-WinImagerPackage -MountDir $MountDir -PackagePath $p.Path -Label $p.Label | Out-Null }

        # b) Kumulatives Update NACH den Komponenten (best effort - DISM arbeitet transaktional, Fehler sind hier nur Warnungen)
        if ($Config.updates.applyToBootWim -and $LcuItems.Count -gt 0) {
            try { Install-WinImagerUpdates -MountDir $MountDir -Items $LcuItems -ResetBase $false -OnlyKinds @('LCU') | Out-Null }
            catch { Write-WinImagerLog "Update der boot.wim nicht moeglich (wird uebersprungen): $($_.Exception.Message)" -Level Warn }
        }
        # c) Speichertreiber (RAID/VMD) fuer WinPE
        if ($WinPEPackPath -or $Config.drivers.winpeStoragePack) {
            $dp = if ($WinPEPackPath) { $WinPEPackPath } else { Resolve-WinImagerPath -Path $Config.drivers.winpeStoragePack -Root $Root }
            if (-not (Test-Path -LiteralPath $dp)) { throw "WinPE-Treiberpaket fehlt: $dp" }
            Invoke-Dism -Activity 'Add-Driver (WinPE)' -Arguments @((Format-NativeOption '/Image' $MountDir), '/Add-Driver', (Format-NativeOption '/Driver' $dp), '/Recurse') | Out-Null
        }
        else { Write-WinImagerLog 'Kein WinPE-Speichertreiberpaket konfiguriert: Geraete im RAID/VMD-Modus zeigen die Platte ggf. nicht an.' -Level Warn }

        # d) Wrapper-Dateien
        $tel = Join-Path $MountDir 'WinImager'
        New-Item -ItemType Directory -Path (Join-Path $tel 'lib') -Force | Out-Null
        foreach ($f in 'Start-WinImagerSetup.ps1', 'Start-WinImager.cmd') { Copy-Item -LiteralPath (Join-Path $Root "src\winpe\$f") -Destination $tel -Force }
        foreach ($f in 'Unattend.ps1', 'WinPE.ps1') { Copy-Item -LiteralPath (Join-Path $Root "src\lib\$f") -Destination (Join-Path $tel 'lib') -Force }
        Copy-Item -LiteralPath (Join-Path $Root 'src\templates\unattend.template.xml') -Destination $tel -Force
        ConvertTo-Json -InputObject (New-RuntimeConfig -Config $Config) -Depth 8 | Set-Content -LiteralPath (Join-Path $tel 'runtime.json') -Encoding UTF8

        # e) winpeshl.ini: Original sichern (Diagnose), dann Wrapper statt setup.exe starten
        $ini = Join-Path $MountDir 'Windows\System32\winpeshl.ini'
        if (Test-Path -LiteralPath $ini) {
            Copy-Item -LiteralPath $ini -Destination (Join-Path $tel 'winpeshl.ini.orig') -Force
            Write-WinImagerLog ("Original-winpeshl.ini: " + ((Get-Content -LiteralPath $ini) -join ' | '))
        }
        else { Write-WinImagerLog 'Keine winpeshl.ini in boot.wim Index 2 gefunden - lege neue an. [pruefen] Startverhalten im Hyper-V-Test bestaetigen.' -Level Warn }
        $content = "[LaunchApps]`r`nwpeinit.exe`r`n%SYSTEMDRIVE%\WinImager\Start-WinImager.cmd`r`n"
        Set-Content -LiteralPath $ini -Value $content -Encoding Ascii
        $commit = $true
    }
    finally {
        if ($commit) { Dismount-WinImagerWim -MountDir $MountDir -Commit }
        else { Dismount-WinImagerWim -MountDir $MountDir }
    }
}
