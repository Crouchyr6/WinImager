# Logik des WinPE-Wrappers (Zielplatte, Treibermodell, Bestaetigung).
# EIGENSTAENDIG und ohne Windows-Cmdlets in den reinen Funktionen, damit sie unter Pester testbar sind.

$script:BlockedBusTypes = @('USB', 'SD', 'MMC', '1394', 'File Backed Virtual', 'Storage Spaces', 'Spaces', 'iSCSI', 'Fibre Channel', 'Unknown')
$script:AllowedBusTypes = @('ATA', 'SATA', 'NVMe', 'SAS', 'SCSI', 'RAID', 'Virtual')

function Write-WinPELog {
    param([string]$Message, [string]$Level = 'INFO', [string]$LogFile = $(if ($script:WinPELogFile) { $script:WinPELogFile } else { 'X:\WinImager\wrapper.log' }))
    $line = '{0} [{1}] {2}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Level, $Message
    try { Add-Content -LiteralPath $LogFile -Value $line -Encoding UTF8 -ErrorAction Stop } catch { Write-Verbose "Wrapper-Log nicht schreibbar: $_" }
}

function Select-TargetDisk {
    # Waehlt die Zielplatte: interne Platten (kein USB/SD/virtuell-gemountet), nicht die Medienplatte,
    # nicht zu klein, nicht offline/schreibgeschuetzt. Auswahl = niedrigste Nummer ("erste Platte").
    # Disk-Objekte: Number, BusType, Size (Byte), FriendlyName, SerialNumber, IsOffline, IsReadOnly
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Disks,
        [int[]]$MediaDiskNumbers = @(),
        [int]$MinDiskGb = 60
    )
    $eligible = @(); $rejected = @()
    foreach ($d in $Disks) {
        $reason = $null
        if ($MediaDiskNumbers -contains [int]$d.Number) { $reason = 'Datentraeger mit dem Installationsmedium' }
        elseif ($script:BlockedBusTypes -contains [string]$d.BusType) { $reason = "Busart '$($d.BusType)' wird nie geloescht" }
        elseif ($script:AllowedBusTypes -notcontains [string]$d.BusType) { $reason = "Busart '$($d.BusType)' unbekannt" }
        elseif ($d.IsOffline) { $reason = 'offline' }
        elseif ($d.IsReadOnly) { $reason = 'schreibgeschuetzt' }
        elseif (([int64]$d.Size / 1GB) -lt $MinDiskGb) { $reason = ('kleiner als {0} GB' -f $MinDiskGb) }
        if ($reason) { $rejected += [pscustomobject]@{ Disk = $d; Reason = $reason } } else { $eligible += $d }
    }
    $eligible = @($eligible | Sort-Object -Property { [int]$_.Number })
    [pscustomobject]@{
        Selected   = $(if ($eligible.Count -gt 0) { $eligible[0] } else { $null })
        Candidates = $eligible
        Others     = @($eligible | Select-Object -Skip 1)
        Rejected   = $rejected
    }
}

function Test-MediaDiskKnown {
    # Fail-closed: Medienplatte muss bekannt sein, ausser das Medium ist ein optisches Laufwerk (ISO/DVD).
    param([int[]]$MediaDisks = @(), [bool]$IsOptical = $false)
    [bool]($IsOptical -or @($MediaDisks).Count -gt 0)
}

function Find-DriverModel {
    # Findet das Treibermodell zum Geraet. Muster werden als Teilstring (ohne Beachtung der Gross-/Kleinschreibung)
    # gegen Modellname und SystemSKU geprueft; bei mehreren Treffern gewinnt das laengste Muster.
    param([string]$Model, [string]$Sku, [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Models)
    $best = $null; $bestLen = -1
    foreach ($m in $Models) {
        foreach ($p in @($m.match)) {
            if (-not $p) { continue }
            $hit = ($Model -and $Model.IndexOf($p, [StringComparison]::OrdinalIgnoreCase) -ge 0) -or ($Sku -and $Sku.IndexOf($p, [StringComparison]::OrdinalIgnoreCase) -ge 0)
            if ($hit -and $p.Length -gt $bestLen) { $best = $m; $bestLen = $p.Length }
        }
    }
    $best
}

function Get-ConfirmationToken {
    # Was der Techniker tippen muss: letzte 4 Zeichen der Seriennummer oder (Fallback/Modus) das Wort.
    param([Parameter(Mandatory)]$Disk, [ValidateSet('type-serial-suffix', 'type-word')][string]$Mode = 'type-serial-suffix')
    $word = 'LOESCHEN'
    if ($Mode -eq 'type-word') { return $word }
    $serial = ([string]$Disk.SerialNumber).Trim() -replace '[^A-Za-z0-9]', ''
    if ($serial.Length -lt 4) { return $word }
    $serial.Substring($serial.Length - 4).ToUpperInvariant()
}

function Test-ConfirmationInput {
    param([string]$InputText, [Parameter(Mandatory)][string]$Expected)
    [bool]($InputText -and ($InputText.Trim().ToUpperInvariant() -eq $Expected.ToUpperInvariant()))
}

function ConvertTo-DiskInfo {
    # Wandelt Get-Disk-Objekte in einfache Objekte (Entkopplung von der Storage-API).
    param([Parameter(Mandatory)][AllowEmptyCollection()][object[]]$StorageDisks)
    foreach ($d in $StorageDisks) {
        [pscustomobject]@{
            Number       = [int]$d.Number
            BusType      = [string]$d.BusType
            Size         = [int64]$d.Size
            FriendlyName = ([string]$d.FriendlyName).Trim()
            SerialNumber = ([string]$d.SerialNumber).Trim()
            IsOffline    = [bool]$d.IsOffline
            IsReadOnly   = [bool]$d.IsReadOnly
        }
    }
}

function Find-WinImagerMediaDrive {
    # Laufwerk mit dem Marker \WinImager\media.marker (Installationsmedium).
    param([string[]]$Candidates = ([char[]]'CDEFGHIJKLMNOPQRSTUVWXYZ' | ForEach-Object { "${_}:" }))
    foreach ($c in $Candidates) {
        if (Test-Path -LiteralPath (Join-Path $c 'WinImager\media.marker')) { return $c }
    }
    $null
}
