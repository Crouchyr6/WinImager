# Payload ins Windows-Image: SetupComplete.cmd, Agent-Dateien (nur kopiert, nie gelesen), Aufraeumskript.

function New-PayloadConfig {
    # payload.json im Image: Dateinamen und Optionen, KEINE Inhalte oder Zugangsdaten.
    param([Parameter(Mandatory)]$Config)
    [ordered]@{
        version  = 3
        software = @(New-SoftwarePayload -Items @($Config.software.items))
        settings = Get-ImageSettingsSummary -Settings $Config.settings
        power    = [ordered]@{ commands = @(@(Get-PowerCommandPlan -Power $Config.settings.power) | ForEach-Object { [ordered]@{ args = @($_) } }) }
        account  = [ordered]@{
            name    = [string]$Config.account.name
            cleanup = [ordered]@{ mode = [string]$Config.account.cleanup.mode; action = [string]$Config.account.cleanup.action }
        }
    }
}

function Install-PayloadIntoImage {
    # Kopiert SetupComplete, Skripte und die Programme (Installer + Zusatzdateien unveraendert, nie gelesen) ins Image.
    # Gibt die SHA-256-Werte der Installer zurueck (nur fuer das Build-Manifest; Konfigdateien werden NICHT gehasht/ausgegeben).
    param([Parameter(Mandatory)][string]$MountDir, [Parameter(Mandatory)]$Config, [Parameter(Mandatory)][string]$Root)
    $scripts = Join-Path $MountDir 'Windows\Setup\Scripts'
    New-Item -ItemType Directory -Path $scripts -Force | Out-Null
    foreach ($f in 'SetupComplete.cmd', 'Invoke-WinImagerPostSetup.ps1', 'Cleanup-TempAccount.ps1') {
        Copy-Item -LiteralPath (Join-Path $Root "src\payload\$f") -Destination $scripts -Force
    }
    ConvertTo-Json -InputObject (New-PayloadConfig -Config $Config) -Depth 8 | Set-Content -LiteralPath (Join-Path $scripts 'payload.json') -Encoding UTF8

    $hashes = [ordered]@{}
    $enabled = @(@($Config.software.items) | Where-Object { $_.enabled })
    if ($enabled.Count -eq 0) { Write-WinImagerLog 'Keine Programme zur Vorinstallation konfiguriert.' -Level Warn }
    $idx = 0
    foreach ($it in $enabled) {
        $folder = Join-Path (Join-Path $scripts 'Software') (ConvertTo-SoftwareFolderName -Index $idx -Name ([string]$it.name))
        New-Item -ItemType Directory -Path $folder -Force | Out-Null
        $inst = Resolve-WinImagerPath -Path ([string]$it.installer) -Root $Root
        if (-not (Test-Path -LiteralPath $inst)) { throw "Installer fehlt fuer '$($it.name)': $(Get-LeafName $inst)" }
        Copy-Item -LiteralPath $inst -Destination $folder -Force
        $hashes[[string]$it.name] = Get-FileSha256 $inst
        foreach ($f in @($it.files)) {
            $src = Resolve-WinImagerPath -Path ([string]$f) -Root $Root
            if (-not (Test-Path -LiteralPath $src)) { throw "Zusatzdatei fehlt fuer '$($it.name)': $(Get-LeafName $src)" }
            Copy-Item -LiteralPath $src -Destination $folder -Force
        }
        # nur Namen, Groesse und gekuerzter Installer-Hash ins Log - keine Inhalte
        Write-WinImagerLog ("Programm im Image: {0} ({1}, {2:N0} Byte, SHA-256 {3}..., {4} Zusatzdatei(en))" -f $it.name, (Get-LeafName $inst), (Get-Item -LiteralPath $inst).Length, $hashes[[string]$it.name].Substring(0, 12), @($it.files).Count)
        $idx++
    }
    $hashes
}

function Update-WinRe {
    # Optional: WinRE im gemounteten Image mit Safe-OS-Dynamic-Update aktualisieren.
    param([Parameter(Mandatory)][string]$MountDir, [Parameter(Mandatory)][string]$ReMountDir, [object[]]$SafeOsItems = @())
    $re = Join-Path $MountDir 'Windows\System32\Recovery\winre.wim'
    if (-not (Test-Path -LiteralPath $re)) { Write-WinImagerLog 'winre.wim nicht im Image - WinRE-Update uebersprungen.' -Level Warn; return }
    if ($SafeOsItems.Count -eq 0) { Write-WinImagerLog 'Kein Safe-OS-Dynamic-Update vorhanden - WinRE bleibt unveraendert.' -Level Warn; return }
    Mount-WinImagerWim -WimPath $re -Index 1 -MountDir $ReMountDir
    $commit = $false
    try {
        Install-WinImagerUpdates -MountDir $ReMountDir -Items $SafeOsItems -ResetBase $true -OnlyKinds @('SafeOS') | Out-Null
        $commit = $true
    }
    finally { if ($commit) { Dismount-WinImagerWim -MountDir $ReMountDir -Commit } else { Dismount-WinImagerWim -MountDir $ReMountDir } }
    # Komprimieren (verkleinert die winre.wim nach dem Update)
    $tmp = $re + '.new'
    Invoke-Dism -Activity 'Export winre.wim' -Arguments @('/Export-Image', (Format-NativeOption '/SourceImageFile' $re), '/SourceIndex:1', (Format-NativeOption '/DestinationImageFile' $tmp), '/Compress:max') | Out-Null
    Move-Item -LiteralPath $tmp -Destination $re -Force
}
