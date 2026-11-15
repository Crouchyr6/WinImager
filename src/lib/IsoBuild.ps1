# Medium fertigstellen: ei.cfg, Marker, WIM splitten, ISO mit oscdimg, Manifest.

$script:Fat32MaxFileBytes = 4294967295

function New-EiCfgContent {
    # Retail = Setup fragt nicht nach OEM-Key; der generische Key kommt per Unattend.
    param([ValidateSet('none', 'generic-pro')][string]$KeyMode)
    $channel = if ($KeyMode -eq 'none') { 'OEM' } else { 'Retail' }
    "[EditionID]`r`nProfessional`r`n[Channel]`r`n$channel`r`n[VL]`r`n0`r`n"
}

function Get-WimSplitDecision {
    param([int64]$WimSizeBytes, [ValidateSet('auto', 'always', 'never')][string]$Mode)
    switch ($Mode) {
        'always' { $true }
        'never' { $false }
        default { $WimSizeBytes -gt $script:Fat32MaxFileBytes }
    }
}

function Get-OscdimgArguments {
    # Kommandozeile fuer oscdimg: UDF, BIOS+UEFI-bootfaehig, ohne "Press any key"-Abfrage.
    param([Parameter(Mandatory)]$Tools, [Parameter(Mandatory)][string]$MediaDir, [Parameter(Mandatory)][string]$IsoPath, [Parameter(Mandatory)][string]$Label)
    $boot = '-bootdata:2#p0,e,b"{0}"#pEF,e,b"{1}"' -f $Tools.Etfsboot, $Tools.EfisysNP
    @('-m', '-o', '-u2', '-udfver102', "-l$Label", $boot, (Format-NativeArg $MediaDir), (Format-NativeArg $IsoPath))
}

function Write-MediaFiles {
    # ei.cfg, Marker, ggf. Hinweisdatei; entfernt eine eventuell vorhandene autounattend.xml (Sicherheit).
    param([Parameter(Mandatory)][string]$MediaDir, [Parameter(Mandatory)]$Config)
    Set-Content -LiteralPath (Join-Path $MediaDir 'sources\ei.cfg') -Value (New-EiCfgContent -KeyMode $Config.productKey.mode) -Encoding Ascii
    $tel = Join-Path $MediaDir 'WinImager'
    New-Item -ItemType Directory -Path $tel -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $tel 'media.marker') -Value ('WinImager Windows 11 Pro media ' + (Get-Date -Format 's')) -Encoding Ascii
    foreach ($n in 'autounattend.xml', 'Autounattend.xml') {
        $p = Join-Path $MediaDir $n
        if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Force; Write-WinImagerLog "autounattend.xml aus dem Medium entfernt (Sicherheitsabfrage laeuft ueber den Wrapper)." -Level Warn }
    }
}

function Split-InstallWim {
    param([Parameter(Mandatory)][string]$MediaDir, [Parameter(Mandatory)][int]$SizeMb)
    $wim = Join-Path $MediaDir 'sources\install.wim'
    $swm = Join-Path $MediaDir 'sources\install.swm'
    Invoke-Dism -Activity 'Split-Image' -Arguments @('/Split-Image', (Format-NativeOption '/ImageFile' $wim), (Format-NativeOption '/SWMFile' $swm), "/FileSize:$SizeMb") | Out-Null
    Remove-Item -LiteralPath $wim -Force
    @(Get-ChildItem -LiteralPath (Join-Path $MediaDir 'sources') -Filter 'install*.swm').Count
}

function Find-OversizedFiles {
    # Dateien >= 4 GiB (FAT32-Stick-Grenze) im Medium
    param([Parameter(Mandatory)][string]$MediaDir)
    @(Get-ChildItem -LiteralPath $MediaDir -Recurse -File | Where-Object { $_.Length -gt $script:Fat32MaxFileBytes })
}

function New-WinImagerIso {
    param([Parameter(Mandatory)]$Tools, [Parameter(Mandatory)][string]$MediaDir, [Parameter(Mandatory)][string]$IsoPath, [Parameter(Mandatory)][string]$Label)
    foreach ($t in 'Oscdimg', 'Etfsboot', 'EfisysNP') { if (-not (Test-Path -LiteralPath $Tools.$t)) { throw "ADK-Datei fehlt: $($Tools.$t)" } }
    $dir = Split-Path -Parent $IsoPath
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    if (Test-Path -LiteralPath $IsoPath) { Remove-Item -LiteralPath $IsoPath -Force }
    Invoke-Native -FilePath $Tools.Oscdimg -Arguments (Get-OscdimgArguments -Tools $Tools -MediaDir $MediaDir -IsoPath $IsoPath -Label $Label) -Activity 'oscdimg' | Out-Null
    if (-not (Test-Path -LiteralPath $IsoPath)) { throw 'ISO wurde nicht erzeugt.' }
    Get-Item -LiteralPath $IsoPath
}

function Write-BuildManifest {
    # Manifest neben der ISO: Versionen, KB-Liste, Hashes. Keine Geheimnisse, keine Agent-Inhalte.
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][hashtable]$Data)
    ConvertTo-Json -InputObject $Data -Depth 8 | Set-Content -LiteralPath $Path -Encoding UTF8
}

function Remove-OldBuildLogs {
    param([Parameter(Mandatory)][string]$LogRoot, [int]$Keep = 10)
    if (-not (Test-Path -LiteralPath $LogRoot)) { return }
    $dirs = @(Get-ChildItem -LiteralPath $LogRoot -Directory | Sort-Object Name -Descending)
    foreach ($d in ($dirs | Select-Object -Skip $Keep)) { Remove-Item -LiteralPath $d.FullName -Recurse -Force -ErrorAction SilentlyContinue }
}
