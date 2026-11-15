<#
.SYNOPSIS
    Treiber-Aufgaben fuer die GUI (laufen als eigener Prozess, damit die Oberflaeche bedienbar bleibt).
.DESCRIPTION
    Actions:
      ListCatalog       Modelle des Dell-Katalogs als JSON (fuer die Modellsuche)
      ImportDell        Pakete zu -SystemIds laden und importieren
      ImportThisDevice  Dell-Modell dieses Rechners erkennen, Paket laden und importieren
      ExportThisDevice  Treiber dieses (laufenden) Rechners exportieren (Ausweichloesung)
      Update            Modelle mit dellSystemId auf das neueste Paket bringen
      ImportFile        eigene Paketdatei (CAB/EXE) importieren (-SourcePath -ModelId -Match)
      ImportFolder      eigenen, bereits entpackten Treiberordner importieren (-SourcePath -ModelId -Match)
    Ergebnis (JSON) steht in -OutFile; Details im Log (logs\...\drivers.log). Zugangsdaten werden nicht verwendet.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('ListCatalog', 'ImportDell', 'ImportThisDevice', 'ExportThisDevice', 'Update', 'ImportFile', 'ImportFolder')][string]$Action,
    [string]$ConfigPath = (Join-Path $PSScriptRoot 'config\build.config.json'),
    [string[]]$SystemIds = @(),
    [string]$SourcePath = '',      # ImportFile: CAB/EXE, ImportFolder: entpackter Ordner
    [string]$ModelId = '',
    [string[]]$Match = @(),
    [string]$OutFile = (Join-Path $PSScriptRoot 'work\drivertask.result.json')
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'src\WinImager.psm1') -Force
$root = $PSScriptRoot
$cfg = Read-WinImagerConfig -Path $ConfigPath
$null = Initialize-WinImagerLog -LogRoot (Resolve-WinImagerPath $cfg.paths.logDir $root) -Level $cfg.logging.level -Name 'drivers'
$driversRoot = Resolve-WinImagerPath $cfg.drivers.root $root
$result = [ordered]@{ action = $Action; ok = $false; message = ''; models = @(); catalog = @() }
try {
    New-Item -ItemType Directory -Path (Split-Path -Parent $OutFile) -Force | Out-Null
    $os = [string]$cfg.drivers.dell.osCode
    switch ($Action) {
        'ListCatalog' {
            $packs = Get-DellCatalog -CacheDir (Join-Path $driversRoot '_catalog') -MaxAgeHours ([int]$cfg.drivers.dell.cacheHours)
            $result.catalog = @(Get-DellModelList -Packs $packs -OsCode $os | ForEach-Object { [ordered]@{ name = $_.Name; systemId = $_.SystemId; pack = $_.PackName; version = $_.Version; date = $_.Date.ToString('yyyy-MM-dd'); sizeMb = $_.SizeMb; format = $_.Format; os = $_.OsUsed } })
            $result.message = "$(@($result.catalog).Count) Modelle"
        }
        'ImportDell' {
            $packs = Get-DellCatalog -CacheDir (Join-Path $driversRoot '_catalog') -MaxAgeHours ([int]$cfg.drivers.dell.cacheHours)
            foreach ($sid in $SystemIds) {
                $f = Find-DellDriverPack -Packs $packs -SystemId $sid -OsCode $os
                if (-not $f) { throw "Kein Dell-Treiberpaket zur System-ID $sid gefunden." }
                $name = ($f.Pack.Models | Where-Object { $_.SystemId -ieq $sid } | Select-Object -First 1).Name
                $imp = Import-DellDriverPackAuto -Pack $f.Pack -Id (ConvertTo-ModelId $name) -Match @($name, $sid) -DriversRoot $driversRoot -SystemId $sid
                $result.models += $imp
            }
            $result.message = "$(@($result.models).Count) Paket(e) importiert"
        }
        'ImportThisDevice' {
            $dev = Get-LocalDeviceInfo
            if ($dev.Manufacturer -notmatch '(?i)dell') { throw "Dieses Geraet ist kein Dell-Geraet (Hersteller '$($dev.Manufacturer)'). Bitte 'Treiber dieses Geraets exportieren' verwenden." }
            if (-not $dev.SystemSku) { throw 'System-ID (SystemSKUNumber) konnte nicht gelesen werden.' }
            $packs = Get-DellCatalog -CacheDir (Join-Path $driversRoot '_catalog') -MaxAgeHours ([int]$cfg.drivers.dell.cacheHours)
            $f = Find-DellDriverPack -Packs $packs -SystemId $dev.SystemSku -Model $dev.Model -OsCode $os
            if (-not $f) { throw "Kein Dell-Treiberpaket fuer '$($dev.Model)' (System-ID $($dev.SystemSku)) im Katalog. Ausweichloesung: Treiber dieses Geraets exportieren." }
            $result.models += Import-DellDriverPackAuto -Pack $f.Pack -Id (ConvertTo-ModelId $dev.Model) -Match @($dev.Model, $dev.SystemSku) -DriversRoot $driversRoot -SystemId $dev.SystemSku
            $result.message = "Erkannt: $($dev.Model) (System-ID $($dev.SystemSku))"
        }
        'ExportThisDevice' {
            $dev = Get-LocalDeviceInfo
            $result.models += Export-LocalDeviceDrivers -Id (ConvertTo-ModelId $dev.Model) -DriversRoot $driversRoot -Match @(@($dev.Model, $dev.SystemSku) | Where-Object { $_ })
            $result.message = "Treiber von '$($dev.Model)' exportiert"
        }
        'ImportFile' {
            if (-not $ModelId -or -not $SourcePath) { throw 'ModelId und SourcePath sind erforderlich.' }
            $result.models += Import-DriverPack -CabPath $SourcePath -Id $ModelId -Match @($Match) -DriversRoot $driversRoot | ForEach-Object { [ordered]@{ id = $_.id; match = @($_.match); path = $_.id; dellSystemId = ''; packName = $_.packName; dellVersion = '' } }
            $result.message = "Paketdatei importiert: $ModelId"
        }
        'ImportFolder' {
            if (-not $ModelId -or -not $SourcePath) { throw 'ModelId und SourcePath sind erforderlich.' }
            $result.models += Import-DriverFolder -SourceFolder $SourcePath -Id $ModelId -Match @($Match) -DriversRoot $driversRoot
            $result.message = "Ordner importiert: $ModelId"
        }
        'Update' {
            $r = Update-DellDriverPacks -Config $cfg -Root $root
            $result.message = ("{0} aktualisiert, {1} aktuell, {2} fehlgeschlagen" -f @($r.Updated).Count, @($r.Current).Count, @($r.Failed).Count)
        }
    }
    $result.ok = $true
}
catch {
    $result.message = $_.Exception.Message
    Write-WinImagerLog ("Treiber-Aufgabe fehlgeschlagen: " + $_.Exception.Message) -Level Error
}
ConvertTo-Json -InputObject $result -Depth 6 | Set-Content -LiteralPath $OutFile -Encoding UTF8
if ($result.ok) { exit 0 } else { exit 1 }
