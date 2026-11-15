# ADK-Werkzeuge finden, DISM aufrufen, DISM-Ausgaben parsen, Mounts verfolgen.

$script:Tools = $null
$script:TrackedMounts = New-Object System.Collections.ArrayList

function Find-WinImagerAdk {
    # Sucht das ADK (Deployment Tools + WinPE-Add-on). 'auto' = Registry, dann Standardpfad.
    param([string]$AdkRoot = 'auto')
    $roots = @()
    if ($AdkRoot -and $AdkRoot -ne 'auto') { $roots += $AdkRoot }
    else {
        try {
            $reg = Get-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots' -ErrorAction Stop
            if ($reg.KitsRoot10) { $roots += (Join-Path $reg.KitsRoot10 'Assessment and Deployment Kit') }
        }
        catch { Write-Verbose 'ADK-Registry nicht lesbar.' }
        $pf = ${env:ProgramFiles(x86)}
        if ($pf) { $roots += (Join-Path $pf 'Windows Kits\10\Assessment and Deployment Kit') }
    }
    foreach ($r in $roots) {
        $dt = Join-Path $r 'Deployment Tools\amd64'
        $dism = Join-Path $dt 'DISM\dism.exe'
        if (Test-Path -LiteralPath $dism) {
            return [pscustomobject]@{
                Root     = $r
                Dism     = $dism
                Oscdimg  = Join-Path $dt 'Oscdimg\oscdimg.exe'
                Etfsboot = Join-Path $dt 'Oscdimg\etfsboot.com'
                EfisysNP = Join-Path $dt 'Oscdimg\efisys_noprompt.bin'
                WinPEOCs = Join-Path $r 'Windows Preinstallation Environment\amd64\WinPE_OCs'
            }
        }
    }
    $null
}

function Set-WinImagerTools { param($Tools) $script:Tools = $Tools }
function Get-WinImagerTools { $script:Tools }

function Get-DismVersion {
    # Liefert [version] der ADK-dism.exe
    param([string]$DismPath)
    $v = (Get-Item -LiteralPath $DismPath).VersionInfo
    $m = [regex]::Match([string]$v.FileVersion, '(\d+)\.(\d+)\.(\d+)\.(\d+)')
    if (-not $m.Success) { return $null }
    [version]('{0}.{1}.{2}.{3}' -f $m.Groups[1].Value, $m.Groups[2].Value, $m.Groups[3].Value, $m.Groups[4].Value)
}

function Invoke-Dism {
    param(
        [Parameter(Mandatory)][string[]]$Arguments,
        [string]$Activity = 'DISM',
        [int[]]$AllowedExitCodes = @(0),
        [switch]$NoLogOutput
    )
    if (-not $script:Tools) { throw 'ADK-Werkzeuge nicht initialisiert (Set-WinImagerTools).' }
    $all = @('/English') + $Arguments
    if (Get-WinImagerLogDir) {
        $all += (Format-NativeOption '/LogPath' (Join-Path (Get-WinImagerLogDir) 'dism.log'))
        $all += '/LogLevel:3'
    }
    Invoke-Native -FilePath $script:Tools.Dism -Arguments $all -Activity $Activity -AllowedExitCodes $AllowedExitCodes -NoLogOutput:$NoLogOutput
}

# ---------- Parser (rein, testbar) ----------

function ConvertFrom-DismWimInfo {
    # Parst "dism /English /Get-WimInfo /WimFile:x" in Objekte (Index, Name, Description, Version, Size ...)
    param([string[]]$Lines)
    $items = @(); $cur = $null
    foreach ($l in $Lines) {
        if ($l -match '^\s*Index\s*:\s*(\d+)') {
            if ($cur) { $items += [pscustomobject]$cur }
            $cur = [ordered]@{ Index = [int]$Matches[1]; Name = ''; Description = ''; Version = $null; Build = 0; Size = 0L; Edition = ''; Languages = @() }
        }
        elseif ($cur) {
            if ($l -match '^\s*Name\s*:\s*(.+?)\s*$') { $cur.Name = $Matches[1] }
            elseif ($l -match '^\s*Description\s*:\s*(.+?)\s*$') { $cur.Description = $Matches[1] }
            elseif ($l -match '^\s*Size\s*:\s*([\d.,]+)\s*bytes') { $cur.Size = [int64](($Matches[1]) -replace '[.,]', '') }
            elseif ($l -match '^\s*Version\s*:\s*(\d+\.\d+\.(\d+)(?:\.\d+)?)') { $cur.Version = $Matches[1]; $cur.Build = [int]$Matches[2] }
            elseif ($l -match '^\s*Edition\s*:\s*(\S+)') { $cur.Edition = $Matches[1] }
            elseif ($l -match '^\s*([a-z]{2,3}-[A-Z]{2})\b' -and $cur.Languages -notcontains $Matches[1]) { $cur.Languages += $Matches[1] }
        }
    }
    if ($cur) { $items += [pscustomobject]$cur }
    , $items
}

function ConvertFrom-DismPackages {
    # Parst "dism /English /Get-Packages /Format:List"
    param([string[]]$Lines)
    $items = @(); $cur = $null
    foreach ($l in $Lines) {
        if ($l -match '^\s*Package Identity\s*:\s*(.+?)\s*$') {
            if ($cur) { $items += [pscustomobject]$cur }
            $cur = [ordered]@{ Identity = $Matches[1]; State = ''; ReleaseType = '' }
        }
        elseif ($cur -and $l -match '^\s*State\s*:\s*(.+?)\s*$') { $cur.State = $Matches[1] }
        elseif ($cur -and $l -match '^\s*Release Type\s*:\s*(.+?)\s*$') { $cur.ReleaseType = $Matches[1] }
    }
    if ($cur) { $items += [pscustomobject]$cur }
    , $items
}

function Get-RollupFixVersion {
    # Hoechste Version eines Package_for_RollupFix (= installiertes kumulatives Update)
    param($Packages)
    $best = $null
    foreach ($p in $Packages) {
        if ($p.State -notmatch 'Installed|Install Pending') { continue }
        $m = [regex]::Match($p.Identity, 'Package_for_RollupFix~[^~]*~[^~]*~~(\d+\.\d+\.\d+\.\d+)')
        if ($m.Success) {
            $v = [version]$m.Groups[1].Value
            if (-not $best -or $v -gt $best) { $best = $v }
        }
    }
    $best
}

function ConvertFrom-DismPackageInfo {
    # Version aus "dism /Get-PackageInfo /PackagePath:x.cab"
    param([string[]]$Lines)
    foreach ($l in $Lines) {
        if ($l -match '^\s*Package Identity\s*:\s*.*~(\d+\.\d+\.\d+\.\d+)\s*$') { return [version]$Matches[1] }
    }
    $null
}

function ConvertFrom-DismIntl {
    # Basissprache aus "dism /Get-Intl"
    param([string[]]$Lines)
    foreach ($l in $Lines) {
        if ($l -match '^\s*Default system UI language\s*:\s*([a-z]{2,3}-[A-Z]{2})') { return $Matches[1] }
    }
    $null
}

# ---------- Mount-Verwaltung ----------

function Mount-WinImagerWim {
    param([Parameter(Mandatory)][string]$WimPath, [Parameter(Mandatory)][int]$Index, [Parameter(Mandatory)][string]$MountDir, [switch]$ReadOnly)
    if (Test-Path -LiteralPath $MountDir) {
        if (@(Get-ChildItem -LiteralPath $MountDir -Force -ErrorAction SilentlyContinue).Count -gt 0) {
            throw "Mount-Verzeichnis ist nicht leer: $MountDir"
        }
    }
    else { New-Item -ItemType Directory -Path $MountDir -Force | Out-Null }
    $mountArgs = @('/Mount-Image', (Format-NativeOption '/ImageFile' $WimPath), "/Index:$Index", (Format-NativeOption '/MountDir' $MountDir))
    if ($ReadOnly) { $mountArgs += '/ReadOnly' }
    Invoke-Dism -Activity 'Mount-Image' -Arguments $mountArgs | Out-Null
    [void]$script:TrackedMounts.Add($MountDir)
}

function Dismount-WinImagerWim {
    param([Parameter(Mandatory)][string]$MountDir, [switch]$Commit)
    $mode = if ($Commit) { '/Commit' } else { '/Discard' }
    Invoke-Dism -Activity 'Unmount-Image' -Arguments @('/Unmount-Image', (Format-NativeOption '/MountDir' $MountDir), $mode) | Out-Null
    $script:TrackedMounts.Remove($MountDir)
}

function Dismount-AllWinImagerMounts {
    # Aufraeumen nach Fehler/Abbruch: zuerst verwaiste Registry-Hives entladen (sonst blockieren sie den Unmount), dann alle verfolgten Mounts verwerfen, dann /Cleanup-Wim.
    if (@($script:TrackedMounts).Count -gt 0 -and (Get-Command Clear-OfflineHives -ErrorAction SilentlyContinue)) { Clear-OfflineHives }
    foreach ($m in @($script:TrackedMounts)) {
        try {
            Write-WinImagerLog "Raeume Mount auf (verwerfen): $m" -Level Warn
            Dismount-WinImagerWim -MountDir $m
        }
        catch { Write-WinImagerLog "Unmount von '$m' fehlgeschlagen: $($_.Exception.Message)" -Level Error }
    }
    try { Invoke-Dism -Activity 'Cleanup-Wim' -Arguments @('/Cleanup-Wim') -AllowedExitCodes @(0, 1) | Out-Null }
    catch { Write-WinImagerLog "Cleanup-Wim: $($_.Exception.Message)" -Level Warn }
}

function Add-WinImagerPackage {
    # Fuegt ein Paket (cab/msu) ein. 0x800f081e/0x800f0823 = bereits installiert bzw. nicht anwendbar.
    param(
        [Parameter(Mandatory)][string]$MountDir,
        [Parameter(Mandatory)][string]$PackagePath,
        [string]$Label = '',
        [switch]$TolerateNotApplicable
    )
    $allowed = @(0, 3010)
    if ($TolerateNotApplicable) { $allowed += @(-2146498530) }  # 0x800f081e
    $name = [System.IO.Path]::GetFileName($PackagePath)
    Write-WinImagerLog ("Integriere Paket: {0} {1}" -f $name, $Label)
    $r = Invoke-Dism -Activity "Add-Package $name" -AllowedExitCodes $allowed -Arguments @(
        (Format-NativeOption '/Image' $MountDir), '/Add-Package', (Format-NativeOption '/PackagePath' $PackagePath))
    if ($r.ExitCode -notin 0, 3010) { Write-WinImagerLog "Paket '$name' nicht anwendbar/bereits vorhanden (Exit $($r.ExitCode))." -Level Warn }
    $r
}
