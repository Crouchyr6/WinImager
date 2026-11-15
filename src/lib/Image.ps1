# Quell-ISO einhaengen, Medienbaum kopieren, Pro-Edition exportieren.

$script:MountedIsos = New-Object System.Collections.ArrayList

function Mount-WinImagerIso {
    # Haengt eine ISO schreibgeschuetzt ein und liefert das Laufwerks-Root (z. B. "E:\").
    param([Parameter(Mandatory)][string]$IsoPath)
    if (-not (Test-Path -LiteralPath $IsoPath)) { throw "ISO nicht gefunden: $IsoPath" }
    $img = Mount-DiskImage -ImagePath $IsoPath -StorageType ISO -Access ReadOnly -PassThru
    $vol = $null
    for ($i = 0; $i -lt 20 -and -not $vol; $i++) {
        $vol = Get-Volume -DiskImage $img -ErrorAction SilentlyContinue | Where-Object { $_.DriveLetter } | Select-Object -First 1
        if (-not $vol) { Start-Sleep -Milliseconds 500 }
    }
    if (-not $vol) { Dismount-DiskImage -ImagePath $IsoPath | Out-Null; throw "ISO wurde eingehaengt, aber kein Laufwerksbuchstabe vergeben: $IsoPath" }
    [void]$script:MountedIsos.Add($IsoPath)
    "{0}:\" -f $vol.DriveLetter
}

function Dismount-WinImagerIso {
    param([Parameter(Mandatory)][string]$IsoPath)
    try { Dismount-DiskImage -ImagePath $IsoPath -ErrorAction Stop | Out-Null } catch { Write-WinImagerLog "ISO konnte nicht ausgehaengt werden ($IsoPath): $($_.Exception.Message)" -Level Warn }
    $script:MountedIsos.Remove($IsoPath)
}

function Dismount-AllWinImagerIsos {
    foreach ($i in @($script:MountedIsos)) { Dismount-WinImagerIso -IsoPath $i }
}

function Get-SourceWimFile {
    # install.wim oder install.esd im Medium
    param([Parameter(Mandatory)][string]$MediaRoot)
    foreach ($n in 'install.wim', 'install.esd') {
        $p = Join-Path (Join-Path $MediaRoot 'sources') $n
        if (Test-Path -LiteralPath $p) { return $p }
    }
    $null
}

function Get-WimImages {
    param([Parameter(Mandatory)][string]$WimPath)
    $r = Invoke-Dism -Activity 'Get-WimInfo' -NoLogOutput -Arguments @('/Get-WimInfo', (Format-NativeOption '/WimFile' $WimPath))
    ConvertFrom-DismWimInfo -Lines $r.Output
}

function Get-WimImageDetail {
    # /Get-WimInfo ohne /Index liefert KEINE Version - erst die Detailabfrage mit /Index:N enthaelt Version/Build.
    param([Parameter(Mandatory)][string]$WimPath, [Parameter(Mandatory)][int]$Index)
    $r = Invoke-Dism -Activity "Get-WimInfo Index $Index" -NoLogOutput -Arguments @('/Get-WimInfo', (Format-NativeOption '/WimFile' $WimPath), "/Index:$Index")
    $d = ConvertFrom-DismWimInfo -Lines $r.Output   # Zuweisung entpackt den Komma-Wrapper
    $d = @($d)
    if ($d.Count -ne 1) { throw "Detailinformationen zu Index $Index nicht lesbar." }
    if (-not $d[0].Build) { throw "Image-Build zu Index $Index nicht ermittelbar." }
    $d[0]
}

function Find-EditionIndex {
    # Exakter Namensvergleich: "Windows 11 Pro" darf nicht "Windows 11 Pro N" treffen.
    param($Images, [string]$Edition)
    $hit = @($Images | Where-Object { $_.Name -eq $Edition })
    if ($hit.Count -eq 1) { return $hit[0] }
    if ($hit.Count -gt 1) { throw "Edition '$Edition' ist im Image mehrdeutig." }
    $names = ($Images | ForEach-Object { "[{0}] {1}" -f $_.Index, $_.Name }) -join '; '
    throw "Edition '$Edition' nicht im Image gefunden. Vorhanden: $names"
}

function Copy-MediaTree {
    # Kopiert den Medieninhalt ohne install.wim/esd (wird neu erzeugt).
    param([Parameter(Mandatory)][string]$Source, [Parameter(Mandatory)][string]$Destination)
    if (-not (Test-Path -LiteralPath $Destination)) { New-Item -ItemType Directory -Path $Destination -Force | Out-Null }
    $args2 = @((Format-NativeArg $Source.TrimEnd('\')), (Format-NativeArg $Destination.TrimEnd('\')), '/E', '/R:1', '/W:1', '/NFL', '/NDL', '/NJH', '/NJS', '/NP', '/XF', 'install.wim', 'install.esd')
    $r = Invoke-Native -FilePath 'robocopy.exe' -Arguments $args2 -AllowedExitCodes @(0, 1, 2, 3, 4, 5, 6, 7) -Activity 'Medienbaum kopieren' -NoLogOutput
    Write-WinImagerLog "Medienbaum kopiert (robocopy Exit $($r.ExitCode))."
    # Kopierte Dateien sind schreibgeschuetzt (ISO) - Attribute zuruecksetzen
    Get-ChildItem -LiteralPath $Destination -Recurse -File -Force | ForEach-Object { if ($_.IsReadOnly) { $_.IsReadOnly = $false } }
}

function Export-EditionImage {
    param([Parameter(Mandatory)][string]$SourceWim, [Parameter(Mandatory)][int]$Index, [Parameter(Mandatory)][string]$DestinationWim)
    if (Test-Path -LiteralPath $DestinationWim) { Remove-Item -LiteralPath $DestinationWim -Force }
    Invoke-Dism -Activity 'Export-Image (Pro)' -Arguments @(
        '/Export-Image', (Format-NativeOption '/SourceImageFile' $SourceWim), "/SourceIndex:$Index",
        (Format-NativeOption '/DestinationImageFile' $DestinationWim), '/Compress:max', '/CheckIntegrity') | Out-Null
}
