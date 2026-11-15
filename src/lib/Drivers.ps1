# Dell-Treiberpakete: pro Modell getrennter, austauschbarer Ordner (entpackt) -> auf das Medium.

function Import-DriverPack {
    # Entpackt ein Dell-Driver-Pack (CAB oder EXE) in input/drivers/<Id>/pack und schreibt manifest.json.
    param(
        [Parameter(Mandatory)][string]$CabPath,
        [Parameter(Mandatory)][string]$Id,
        [Parameter(Mandatory)][string[]]$Match,
        [Parameter(Mandatory)][string]$DriversRoot
    )
    if ($Id -notmatch '^[A-Za-z0-9._-]+$') { throw "Ungueltige Modell-ID: $Id" }
    if (-not (Test-Path -LiteralPath $CabPath)) { throw "Paketdatei nicht gefunden: $CabPath" }
    $dest = Join-Path $DriversRoot $Id
    $pack = Join-Path $dest 'pack'
    [void](Expand-DellPackFile -File $CabPath -Destination $pack)   # CAB (expand.exe) oder selbstentpackende EXE; prueft, dass INF-Dateien entstanden sind
    $manifest = [ordered]@{
        id = $Id; match = @($Match); source = 'manual'; packName = [System.IO.Path]::GetFileName($CabPath)
        sha256 = (Get-FileSha256 $CabPath); importedAt = (Get-Date).ToString('s')
    }
    ConvertTo-Json -InputObject $manifest | Set-Content -LiteralPath (Join-Path $dest 'manifest.json') -Encoding UTF8
    Write-WinImagerLog "Treiberpaket importiert: $Id ($([System.IO.Path]::GetFileName($CabPath)))"
    $manifest
}

function Import-DriverFolder {
    # Bereits entpackten Treiberordner (z. B. eigenes Paket) als Modellpaket uebernehmen: <drivers.root>/<Id>/pack
    param(
        [Parameter(Mandatory)][string]$SourceFolder,
        [Parameter(Mandatory)][string]$Id,
        [Parameter(Mandatory)][string[]]$Match,
        [Parameter(Mandatory)][string]$DriversRoot
    )
    if ($Id -notmatch '^[A-Za-z0-9._-]+$') { throw "Ungueltige Modell-ID: $Id" }
    if (-not (Test-Path -LiteralPath $SourceFolder -PathType Container)) { throw "Ordner nicht gefunden: $SourceFolder" }
    $n = @(Get-ChildItem -LiteralPath $SourceFolder -Recurse -Filter '*.inf' -File -ErrorAction SilentlyContinue).Count
    if ($n -eq 0) { throw 'Der Ordner enthaelt keine .inf-Dateien.' }
    $dest = Join-Path $DriversRoot $Id
    $pack = Join-Path $dest 'pack'
    if (Test-Path -LiteralPath $pack) { Remove-Item -LiteralPath $pack -Recurse -Force }
    New-Item -ItemType Directory -Path $pack -Force | Out-Null
    Invoke-Native -FilePath 'robocopy.exe' -Arguments @((Format-NativeArg $SourceFolder.TrimEnd('\', '/')), (Format-NativeArg $pack), '/E', '/R:1', '/W:1', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -AllowedExitCodes @(0, 1, 2, 3, 4, 5, 6, 7) -Activity "Ordner importieren ($Id)" -NoLogOutput | Out-Null
    $manifest = [ordered]@{ id = $Id; match = @($Match); source = 'manual-folder'; packName = (Get-LeafName $SourceFolder); infCount = $n; importedAt = (Get-Date).ToString('s') }
    ConvertTo-Json -InputObject $manifest | Set-Content -LiteralPath (Join-Path $dest 'manifest.json') -Encoding UTF8
    Write-WinImagerLog "Treiberordner importiert: $Id ($n INF)"
    [ordered]@{ id = $Id; match = @($Match); path = $Id; dellSystemId = ''; packName = (Get-LeafName $SourceFolder); dellVersion = '' }
}

function Get-DriverModelStatus {
    # Prueft jedes konfigurierte Modell: Ordner vorhanden, INF-Dateien, Groesse.
    param([Parameter(Mandatory)]$DriverConfig, [Parameter(Mandatory)][string]$Root)
    $base = Resolve-WinImagerPath -Path $DriverConfig.root -Root $Root
    foreach ($m in @($DriverConfig.models)) {
        $p = Join-Path $base $m.path
        $exists = Test-Path -LiteralPath $p
        $infs = 0; $bytes = 0L
        if ($exists) {
            $infs = @(Get-ChildItem -LiteralPath $p -Recurse -Filter '*.inf' -File -ErrorAction SilentlyContinue).Count
            $bytes = [int64](Get-ChildItem -LiteralPath $p -Recurse -File -ErrorAction SilentlyContinue | Measure-Object -Property Length -Sum).Sum
        }
        [pscustomobject]@{ Id = $m.id; Path = $p; Exists = $exists; InfCount = $infs; SizeMb = [int]($bytes / 1MB) }
    }
}

$script:InfClassGuids = @{
    '4D36E97B-E325-11CE-BFC1-08002BE10318' = 'SCSIAdapter'; '4D36E96A-E325-11CE-BFC1-08002BE10318' = 'HDC'
    '4D36E972-E325-11CE-BFC1-08002BE10318' = 'Net'; '4D36E97D-E325-11CE-BFC1-08002BE10318' = 'System'
    '4D36E968-E325-11CE-BFC1-08002BE10318' = 'Display'; '4D36E96C-E325-11CE-BFC1-08002BE10318' = 'MEDIA'
    'E0CBF06C-CD8B-4647-BB8A-263B43F0F974' = 'Bluetooth'; '745A17A0-74D3-11D0-B6FE-00A0C90F57DA' = 'HIDClass'
}

function Get-InfClassInfo {
    # INF-Klasse aus [Version] (Class= oder ClassGUID=), ohne die Datei weiter auszuwerten
    param([Parameter(Mandatory)][string]$Path)
    $cls = $null; $guid = $null
    foreach ($line in (Get-Content -LiteralPath $Path -TotalCount 120 -ErrorAction SilentlyContinue)) {
        $t = ($line -replace ';.*$', '').Trim()
        if (-not $cls -and $t -match '^(?i)Class\s*=\s*"?([A-Za-z0-9_-]+)"?\s*$') { $cls = $Matches[1] }
        if (-not $guid -and $t -match '^(?i)ClassGuid\s*=\s*\{?([0-9A-Fa-f-]{36})\}?') { $guid = $Matches[1].ToUpper() }
        if ($cls -and $guid) { break }
    }
    if (-not $cls -and $guid -and $script:InfClassGuids.ContainsKey($guid)) { $cls = $script:InfClassGuids[$guid] }
    [pscustomobject]@{ Class = $cls; ClassGuid = $guid }
}

function Select-EssentialDriverDirs {
    # Waehlt die Treiberordner (Verzeichnis einer .inf), deren INF-Klasse in $Classes liegt. Unterordner bereits gewaehlter Ordner entfallen.
    param([Parameter(Mandatory)][string]$PackRoot, [Parameter(Mandatory)][string[]]$Classes)
    $infs = @(Get-ChildItem -LiteralPath $PackRoot -Recurse -Filter '*.inf' -File -ErrorAction SilentlyContinue)
    $dirs = @{}; $counts = @{}
    foreach ($f in $infs) {
        $ci = Get-InfClassInfo -Path $f.FullName
        if ($ci.Class -and ($Classes | Where-Object { $_ -ieq $ci.Class })) {
            $dirs[$f.DirectoryName] = $true
            $counts[$ci.Class] = 1 + [int]$counts[$ci.Class]
        }
    }
    $sorted = @($dirs.Keys | Sort-Object { $_.Length })
    $min = @()
    foreach ($d in $sorted) {
        $sep = [System.IO.Path]::DirectorySeparatorChar
        if (-not ($min | Where-Object { $d.StartsWith($_.TrimEnd($sep) + $sep, [StringComparison]::OrdinalIgnoreCase) })) { $min += $d }
    }
    [pscustomobject]@{ Dirs = $min; Counts = $counts; TotalInf = $infs.Count; SelectedInf = ($counts.Values | Measure-Object -Sum).Sum }
}

function Copy-DriverPacksToMedia {
    # Kopiert die Modellordner nach <Medium>\WinImager\Drivers\<Id>. Mit essentialOnly nur die wichtigen Treiber (nach INF-Klasse);
    # findet der Filter nichts, wird das ganze Paket kopiert (Warnung) statt ein Geraet ohne Treiber zu liefern.
    param([Parameter(Mandatory)]$DriverConfig, [Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][string]$MediaDir)
    $base = Resolve-WinImagerPath -Path $DriverConfig.root -Root $Root
    $target = Join-Path $MediaDir 'WinImager\Drivers'
    New-Item -ItemType Directory -Path $target -Force | Out-Null
    $robo = { param($s, $d) Invoke-Native -FilePath 'robocopy.exe' -Arguments @((Format-NativeArg $s), (Format-NativeArg $d), '/E', '/R:1', '/W:1', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -AllowedExitCodes @(0, 1, 2, 3, 4, 5, 6, 7) -Activity "Treiber kopieren ($d)" -NoLogOutput | Out-Null }
    foreach ($m in @($DriverConfig.models)) {
        $src = Join-Path $base $m.path
        if (-not (Test-Path -LiteralPath $src)) { throw "Treiberordner fehlt: $src" }
        $dst = Join-Path $target $m.id
        $sel = $null
        # scope je Modell: 'all' = ganzes Paket, 'essential' = nur wichtige Treiber, leer = globale Einstellung essentialOnly
        $scope = if ($m.Contains('scope')) { [string]$m['scope'] } else { '' }
        $filter = switch ($scope) { 'all' { $false } 'essential' { $true } default { [bool]$DriverConfig.essentialOnly } }
        if ($filter) {
            $packSrc = if (Test-Path -LiteralPath (Join-Path $src 'pack')) { Join-Path $src 'pack' } else { $src }
            $sel = Select-EssentialDriverDirs -PackRoot $packSrc -Classes @($DriverConfig.essentialClasses)
            if ($sel.Dirs.Count -eq 0) { Write-WinImagerLog "[$($m.id)] Keine Treiber der Klassen $(@($DriverConfig.essentialClasses) -join ', ') gefunden - kopiere das ganze Paket." -Level Warn; $sel = $null }
            else {
                Write-WinImagerLog ("[{0}] Nur wichtige Treiber: {1} von {2} INF ({3}); Rest uebernimmt Dell Command Update." -f $m.id, $sel.SelectedInf, $sel.TotalInf, ((@($sel.Counts.Keys) | Sort-Object | ForEach-Object { "$_=$($sel.Counts[$_])" }) -join ', '))
                foreach ($dir in $sel.Dirs) {
                    $rel = $dir.Substring($packSrc.TrimEnd([System.IO.Path]::DirectorySeparatorChar).Length).TrimStart([System.IO.Path]::DirectorySeparatorChar)
                    & $robo $dir (Join-Path $dst $rel)
                }
            }
        }
        if (-not $sel) { Write-WinImagerLog "Kopiere Treiberpaket $($m.id) (vollstaendig)"; & $robo $src $dst }
    }
}
