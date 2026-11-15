<#
.SYNOPSIS
    Liest Windows-Apps, Features und Capabilities aus der Quell-ISO (schreibgeschuetzt) und schreibt ein Inventar als JSON.
.DESCRIPTION
    Dient der GUI ("Inventar aus ISO lesen"), damit Namen nicht geraten werden muessen. Die ISO wird nicht veraendert:
    install.wim wird mit /ReadOnly gemountet und danach verworfen. Benoetigt Administratorrechte und das ADK.
#>
[CmdletBinding()]
param(
    [string]$ConfigPath = (Join-Path $PSScriptRoot 'config\build.config.json'),
    [string]$OutFile = (Join-Path $PSScriptRoot 'work\inventory.latest.json')
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'src\WinImager.psm1') -Force
$root = $PSScriptRoot
$cfg = Read-WinImagerConfig -Path $ConfigPath
$workDir = Resolve-WinImagerPath $cfg.paths.workDir $root
$null = Initialize-WinImagerLog -LogRoot (Resolve-WinImagerPath $cfg.paths.logDir $root) -Level $cfg.logging.level -Name 'inventory'
$mount = Join-Path $workDir 'mount_inv'
$iso = Resolve-WinImagerPath $cfg.source.isoPath $root
$ok = $false
try {
    if (-not (Test-IsAdministrator)) { throw 'Administratorrechte erforderlich.' }
    $tools = Find-WinImagerAdk -AdkRoot $cfg.paths.adkRoot
    if (-not $tools) { throw 'Windows ADK nicht gefunden.' }
    Set-WinImagerTools $tools
    New-Item -ItemType Directory -Path $workDir -Force | Out-Null
    Invoke-Dism -Activity 'Cleanup-Wim' -Arguments @('/Cleanup-Wim') -AllowedExitCodes @(0, 1) | Out-Null
    if (Test-Path -LiteralPath $mount) { Remove-Item -LiteralPath $mount -Recurse -Force }
    $media = Mount-WinImagerIso -IsoPath $iso
    $wim = Get-SourceWimFile -MediaRoot $media
    if (-not $wim) { throw 'install.wim/esd nicht gefunden.' }
    $ed = Find-EditionIndex -Images (Get-WimImages -WimPath $wim) -Edition $cfg.source.edition
    Write-WinImagerLog "Lese Inventar aus '$($ed.Name)' (Index $($ed.Index)), schreibgeschuetzt."
    Mount-WinImagerWim -WimPath $wim -Index $ed.Index -MountDir $mount -ReadOnly
    $inv = Get-ImageInventory -MountDir $mount
    $inv['edition'] = $ed.Name
    New-Item -ItemType Directory -Path (Split-Path -Parent $OutFile) -Force | Out-Null
    ConvertTo-Json -InputObject $inv -Depth 6 | Set-Content -LiteralPath $OutFile -Encoding UTF8
    Write-WinImagerLog ("Inventar: {0} Apps, {1} Features, {2} Capabilities -> {3}" -f @($inv.apps).Count, @($inv.features).Count, @($inv.capabilities).Count, $OutFile)
    $ok = $true
}
catch { Write-WinImagerLog ("Inventar fehlgeschlagen: " + $_.Exception.Message) -Level Error }
finally {
    Dismount-AllWinImagerMounts
    Dismount-AllWinImagerIsos
}
if ($ok) { exit 0 } else { exit 1 }
