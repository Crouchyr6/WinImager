<#
.SYNOPSIS
    Prueft Schritt fuer Schritt, ob der Dell-Treiberkatalog auf DIESEM Rechner geladen und gelesen werden kann.
.DESCRIPTION
    Laeuft auf jedem Windows-PC (kein Dell-Geraet noetig): laedt den oeffentlichen Katalog von downloads.dell.com, prueft die CAB,
    entpackt mit dem eingebauten CAB-Leser und zum Vergleich mit expand.exe, liest den Katalog und sucht optional ein Modell
    (-Modell 'Latitude 5350'; erreichbar-Pruefung des Treiberpakets nur per HEAD, ohne Download).
    Es werden keine Zugangsdaten verarbeitet oder ausgegeben. Bericht: logs\dell-katalog-test.log (zum Weitergeben geeignet).
    -LocalCab: statt Download eine bereits manuell geladene DriverPackCatalog.cab verwenden (falls der Download blockiert ist).
#>
param(
    [string]$Modell = 'Latitude 5350',
    [string]$LocalCab = '',
    [switch]$NoPause
)
$ErrorActionPreference = 'Continue'
$root = $PSScriptRoot
$logDir = Join-Path $root 'logs'
New-Item -ItemType Directory -Path $logDir -Force -ErrorAction SilentlyContinue | Out-Null
$log = Join-Path $logDir 'dell-katalog-test.log'
Set-Content -LiteralPath $log -Value '' -Encoding UTF8
$script:Fails = New-Object System.Collections.ArrayList

function Write-Step {
    param([string]$Status, [string]$Text)
    $line = '[{0}] {1}' -f $Status, $Text
    Add-Content -LiteralPath $log -Value $line -Encoding UTF8 -ErrorAction SilentlyContinue
    $color = switch ($Status) { 'OK' { 'Green' } 'FEHLER' { 'Red' } 'WARNUNG' { 'Yellow' } default { 'Gray' } }
    Write-Host $line -ForegroundColor $color
    if ($Status -eq 'FEHLER') { [void]$script:Fails.Add($Text) }
}

Write-Step 'INFO' ("Start {0}; PowerShell {1} ({2}); Language Mode: {3}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $PSVersionTable.PSVersion, $PSVersionTable.PSEdition, $ExecutionContext.SessionState.LanguageMode)
Write-Step 'INFO' ("System: {0}" -f [System.Environment]::OSVersion.VersionString)

# 1) Modul laden
try { Import-Module (Join-Path $root 'src\WinImager.psm1') -Force -ErrorAction Stop; Write-Step 'OK' 'Modul geladen (inkl. eingebautem CAB-Leser).' }
catch { Write-Step 'FEHLER' "Modul konnte nicht geladen werden: $($_.Exception.Message)"; exit 1 }

$testDir = Join-Path $root 'work\dell-test'
if (Test-Path -LiteralPath $testDir) { Remove-Item -LiteralPath $testDir -Recurse -Force -ErrorAction SilentlyContinue }
New-Item -ItemType Directory -Path $testDir -Force | Out-Null
$cab = Join-Path $testDir 'DriverPackCatalog.cab'
$url = 'https://downloads.dell.com/catalog/DriverPackCatalog.cab'

# 2) Netzwerk
if (-not $LocalCab) {
    try { Write-Step 'INFO' ('Proxy laut System: {0}' -f ([System.Net.WebRequest]::GetSystemWebProxy().GetProxy([uri]$url))) } catch { Write-Step 'INFO' "Proxy nicht ermittelbar: $($_.Exception.Message)" }
    try { $ips = [System.Net.Dns]::GetHostAddresses('downloads.dell.com'); Write-Step 'OK' ("DNS downloads.dell.com: {0} Adresse(n)" -f @($ips).Count) }
    catch { Write-Step 'FEHLER' "DNS-Aufloesung fuer downloads.dell.com fehlgeschlagen: $($_.Exception.Message)" }
    try { [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12 } catch { Write-Step 'WARNUNG' 'TLS 1.2 konnte nicht erzwungen werden.' }
    $ProgressPreference = 'SilentlyContinue'
    try {
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $r = Invoke-WebRequest -Uri $url -OutFile $cab -UseBasicParsing -TimeoutSec 120 -PassThru
        Write-Step 'OK' ("Download: HTTP {0}, {1} Bytes, {2:N1} s" -f $r.StatusCode, (Get-Item -LiteralPath $cab).Length, $sw.Elapsed.TotalSeconds)
    }
    catch { Write-Step 'FEHLER' "Download fehlgeschlagen: $($_.Exception.Message)"; Write-Step 'INFO' "Tipp: Datei im Browser laden ($url) und mit -LocalCab '<Pfad>' erneut starten." }
}
else {
    if (Test-Path -LiteralPath $LocalCab) { Copy-Item -LiteralPath $LocalCab -Destination $cab -Force; Write-Step 'INFO' "Lokale CAB verwendet: $LocalCab" }
    else { Write-Step 'FEHLER' "LocalCab nicht gefunden: $LocalCab" }
}

# 3) CAB-Pruefung und Entpacken
if (Test-Path -LiteralPath $cab) {
    $mod = Get-Module WinImager
    try {
        if (& $mod { param($p) Test-CabSignature -Path $p } $cab) { Write-Step 'OK' 'Dateikopf ist eine CAB (MSCF).' }
        else {
            $head = ''; try { $head = ([System.IO.File]::ReadAllText($cab) -replace '\s+', ' '); if ($head.Length -gt 200) { $head = $head.Substring(0, 200) } } catch { $head = '(nicht lesbar)' }
            Write-Step 'FEHLER' "Download ist keine CAB. Anfang: $head"
        }
    }
    catch { Write-Step 'FEHLER' "CAB-Pruefung: $($_.Exception.Message)" }

    $own = Join-Path $testDir 'eigener-leser'
    try {
        $w = @(& $mod { param($c, $d) Expand-CabFile -CabPath $c -Destination $d -Name 'DriverPackCatalog.xml' } $cab $own)
        if ($w.Count -gt 0 -and (Test-Path -LiteralPath $w[0])) { Write-Step 'OK' ("Eigener CAB-Leser: {0} ({1:N0} Bytes)" -f (Split-Path -Leaf $w[0]), (Get-Item -LiteralPath $w[0]).Length) }
        else { Write-Step 'FEHLER' 'Eigener CAB-Leser: DriverPackCatalog.xml nicht in der CAB gefunden.' }
    }
    catch { Write-Step 'FEHLER' "Eigener CAB-Leser: $($_.Exception.Message)" }

    $expand = $(if ($env:SystemRoot) { Join-Path $env:SystemRoot 'System32\expand.exe' } else { '' })
    if ($expand -and (Test-Path -LiteralPath $expand)) {
        $exDir = Join-Path $testDir 'expand-exe'; New-Item -ItemType Directory -Path $exDir -Force | Out-Null
        try {
            $o = & $expand $cab '-F:DriverPackCatalog.xml' $exDir 2>&1 | Out-String
            $code = $LASTEXITCODE
            $present = Test-Path -LiteralPath (Join-Path $exDir 'DriverPackCatalog.xml')
            Write-Step $(if ($present) { 'OK' } else { 'WARNUNG' }) ("expand.exe (nur Vergleich): Exit {0}, Datei vorhanden: {1}. Ausgabe: {2}" -f $code, $present, (($o -replace '\s+', ' ').Trim()))
        }
        catch { Write-Step 'WARNUNG' "expand.exe: $($_.Exception.Message)" }
    }
    else { Write-Step 'INFO' 'expand.exe nicht gefunden (kein Windows?) - Vergleich uebersprungen.' }

    # 4) Katalog lesen
    $xmlFile = Join-Path $own 'DriverPackCatalog.xml'
    if (Test-Path -LiteralPath $xmlFile) {
        try {
            $packs = & $mod { param($f) $x = New-Object System.Xml.XmlDocument; $x.Load($f); ConvertFrom-DellCatalogXml -Xml $x } $xmlFile
            $models = @(& $mod { param($p) Get-DellModelList -Packs $p -OsCode 'Windows11' } $packs)
            Write-Step $(if ($models.Count -gt 0) { 'OK' } else { 'FEHLER' }) ("Katalog gelesen: {0} Pakete, {1} Modelle (Windows 11)" -f @($packs).Count, $models.Count)
            # 5) Modell
            if ($Modell) {
                $hit = & $mod { param($p, $m) Find-DellDriverPack -Packs $p -Model $m } $packs $Modell
                if ($hit) {
                    $pk = $hit.Pack
                    Write-Step 'OK' ("Modell '{0}': {1} (Version {2}, {3} MB, {4})" -f $Modell, $pk.FileName, $pk.DellVersion, [int]($pk.Size / 1MB), $pk.Format)
                    try {
                        $h = Invoke-WebRequest -Uri $pk.Url -Method Head -UseBasicParsing -TimeoutSec 60
                        Write-Step 'OK' ("Paket erreichbar: HTTP {0}, Host {1}, Content-Length {2}" -f $h.StatusCode, ([uri]$pk.Url).Host, (@($h.Headers['Content-Length']) -join ','))
                    }
                    catch { Write-Step 'WARNUNG' "Paket-URL nicht per HEAD erreichbar: $($_.Exception.Message)" }
                }
                else { Write-Step 'WARNUNG' "Modell '$Modell' nicht im Katalog (mit -Modell anderen Namen testen)." }
            }
        }
        catch { Write-Step 'FEHLER' "Katalog lesen: $($_.Exception.Message)" }
    }
    else { Write-Step 'FEHLER' 'Katalog-XML fehlt - Lesen uebersprungen.' }
}

# 6) Ergebnis
Write-Host ''
if ($script:Fails.Count -eq 0) { Write-Step 'OK' 'ERGEBNIS: Dell-Katalog funktioniert auf diesem Rechner.' }
else { Write-Step 'FEHLER' ("ERGEBNIS: {0} Problem(e). Bitte logs\dell-katalog-test.log weitergeben." -f $script:Fails.Count) }
Write-Host "Bericht: $log"
if (-not $NoPause -and $Host.Name -eq 'ConsoleHost') { Read-Host 'Mit Enter beenden' | Out-Null }
exit $(if ($script:Fails.Count -eq 0) { 0 } else { 1 })
