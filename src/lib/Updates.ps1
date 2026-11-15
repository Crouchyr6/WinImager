# Updates (MSU/CAB) in der richtigen Reihenfolge ins Image integrieren.

$script:UpdateKindRank = @{ SSU = 1; LCU = 2; NET = 3; SafeOS = 4; Other = 5 }

function Get-UpdateOrder {
    # Reihenfolge: SSU -> LCU (inkl. Checkpoints, aufsteigend nach KB) -> .NET -> SafeOS -> Sonstige.
    # Eintraege: [pscustomobject]@{ Path; Kind; Order (optional) }
    param([Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Items)
    $decorated = foreach ($i in $Items) {
        $kb = 0
        $m = [regex]::Match([string][System.IO.Path]::GetFileName($i.Path), '(?i)kb(\d{6,8})')
        if ($m.Success) { $kb = [int64]$m.Groups[1].Value }
        $ord = 0
        if ($i.PSObject.Properties['Order'] -and $i.Order) { $ord = [int]$i.Order }
        [pscustomobject]@{ Item = $i; Rank = $script:UpdateKindRank[[string]$i.Kind]; Ord = $ord; Kb = $kb; Name = [System.IO.Path]::GetFileName($i.Path) }
    }
    @($decorated | Sort-Object -Property Rank, Ord, Kb, Name | ForEach-Object { $_.Item })
}

function Test-LcuEffective {
    # Pure Pruefung: Hat die LCU-Integration das Image wirklich aktualisiert?
    # Mit erwarteter Version (Build.Revision) muss After >= Expected sein; sonst muss After > Before sein.
    param([version]$Before, [version]$After, [version]$Expected)
    if (-not $After) { return $false }
    if ($Expected) { return [bool]($After.Major -eq $Expected.Major -and $After.Minor -ge $Expected.Minor) }
    if ($Before) { return [bool]($After -gt $Before) }
    $true
}

function Get-ImagePackages {
    param([Parameter(Mandatory)][string]$MountDir)
    $r = Invoke-Dism -Activity 'Get-Packages' -NoLogOutput -Arguments @((Format-NativeOption '/Image' $MountDir), '/Get-Packages', '/Format:List')
    ConvertFrom-DismPackages -Lines $r.Output
}

function Install-WinImagerUpdates {
    # Integriert die Updates und gibt die erreichte LCU-Version zurueck.
    param(
        [Parameter(Mandatory)][string]$MountDir,
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Items,
        [bool]$ResetBase = $true,
        [string[]]$OnlyKinds = @(),
        [switch]$SkipCleanup
    )
    $ordered = Get-UpdateOrder -Items $Items
    if ($OnlyKinds.Count -gt 0) { $ordered = @($ordered | Where-Object { $OnlyKinds -contains $_.Kind }) }
    if ($ordered.Count -eq 0) { Write-WinImagerLog 'Keine Updates zu integrieren.' -Level Warn; return $null }

    $before = Get-RollupFixVersion -Packages (Get-ImagePackages -MountDir $MountDir)
    $expected = $null
    foreach ($u in $ordered) {
        if ($u.Kind -eq 'LCU' -and $u.PSObject.Properties['ExpectedVersion'] -and $u.ExpectedVersion) {
            if (-not $expected -or [version]$u.ExpectedVersion -gt $expected) { $expected = [version]$u.ExpectedVersion }
        }
    }
    foreach ($u in $ordered) {
        # Nicht anwendbar (z. B. Checkpoint bereits enthalten) wird toleriert, die LCU-Pruefung folgt unten
        Add-WinImagerPackage -MountDir $MountDir -PackagePath $u.Path -Label ("[{0}]" -f $u.Kind) -TolerateNotApplicable | Out-Null
    }
    if (-not $SkipCleanup) {
        $clean = @((Format-NativeOption '/Image' $MountDir), '/Cleanup-Image', '/StartComponentCleanup')
        if ($ResetBase) { $clean += '/ResetBase' }
        Invoke-Dism -Activity 'Cleanup-Image' -Arguments $clean | Out-Null
    }
    $pk = Get-ImagePackages -MountDir $MountDir
    $lcu = Get-RollupFixVersion -Packages $pk
    if (@($ordered | Where-Object { $_.Kind -eq 'LCU' }).Count -gt 0) {
        # Nachweis: erwartete Version (aus dem Katalogtitel) bzw. mindestens Fortschritt gegenueber dem Quellimage
        if (-not (Test-LcuEffective -Before $before -After $lcu -Expected $expected)) {
            throw ("Kumulatives Update nicht wirksam: vorher '{0}', nachher '{1}', erwartet '{2}'. Fehlt ein Checkpoint-Update oder passt die MSU nicht zum Image?" -f $before, $lcu, $expected)
        }
    }
    if ($lcu) { Write-WinImagerLog "Kumulatives Update im Image: $lcu" }
    $lcu
}
