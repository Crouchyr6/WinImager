# Dell-Treiberpakete automatisch beschaffen (oeffentlicher Dell-Katalog, Pruefsummen werden verifiziert),
# Geraet erkennen, Treiber des laufenden Geraets exportieren. Parser/Auswahl sind rein und testbar.
# Quelle: https://downloads.dell.com/catalog/DriverPackCatalog.cab (Dell Command | Deploy Driver Pack Catalog).

$script:DellCatalogUrl = 'https://downloads.dell.com/catalog/DriverPackCatalog.cab'
$script:DellAllowedHosts = '(?i)^(downloads|dl)\.dell\.com$'

function ConvertTo-ModelId {
    # "Latitude 5550" -> "Latitude-5550" (dateisystemsicher, passt zu drivers.models[].id)
    param([Parameter(Mandatory)][string]$ModelName)
    $id = ($ModelName.Trim() -replace '[^A-Za-z0-9._]+', '-').Trim('-')
    if (-not $id) { throw "Modellname ergibt keine gueltige ID: '$ModelName'" }
    $id
}

function ConvertFrom-DellCatalogXml {
    # Parst DriverPackCatalog.xml (Namespace openmanage/cm/dm) in Objekte.
    param([Parameter(Mandatory)][xml]$Xml)
    $ns = New-Object System.Xml.XmlNamespaceManager($Xml.NameTable)
    $ns.AddNamespace('d', 'openmanage/cm/dm')
    $base = $Xml.DocumentElement.GetAttribute('baseLocation')
    if (-not $base) { $base = 'downloads.dell.com' }
    $out = @()
    foreach ($p in $Xml.SelectNodes('/d:DriverPackManifest/d:DriverPackage', $ns)) {
        $path = $p.GetAttribute('path')
        if (-not $path) { continue }
        $sha = $p.SelectSingleNode("d:Cryptography/d:Hash[@algorithm='SHA256']", $ns)
        $date = [datetime]::MinValue
        [void][datetime]::TryParse($p.GetAttribute('dateTime'), [cultureinfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::None, [ref]$date)
        $size = 0L; [void][int64]::TryParse($p.GetAttribute('size'), [ref]$size)
        $oss = @(); foreach ($o in $p.SelectNodes('d:SupportedOperatingSystems/d:OperatingSystem', $ns)) { $oss += ('{0}|{1}' -f $o.GetAttribute('osCode'), $o.GetAttribute('osArch')) }
        $models = @(); foreach ($m in $p.SelectNodes('d:SupportedSystems/d:Brand/d:Model', $ns)) { $models += [pscustomobject]@{ Name = $m.GetAttribute('name'); SystemId = $m.GetAttribute('systemID') } }
        $out += [pscustomobject]@{
            FileName    = ($path -split '/')[-1]
            Url         = "https://$base/$path"
            Format      = ([string]$p.GetAttribute('format')).ToLower()
            Size        = $size
            Sha256      = $(if ($sha) { $sha.InnerText.Trim() } else { '' })
            Md5         = $p.GetAttribute('hashMD5')
            Date        = $date
            DellVersion = $p.GetAttribute('dellVersion')
            Release     = $p.GetAttribute('releaseID')
            Type        = $p.GetAttribute('type')
            Os          = $oss
            Models      = $models
        }
    }
    , $out
}

function Find-DellDriverPack {
    # Neuestes Windows-Paket zu SystemID oder Modellname; Fallback auf Windows 10, wenn es kein Windows-11-Paket gibt.
    param([Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Packs, [string]$SystemId, [string]$Model, [ValidateSet('Windows11', 'Windows10')][string]$OsCode = 'Windows11')
    $match = {
        param($p)
        ($SystemId -and @($p.Models | Where-Object { $_.SystemId -ieq $SystemId }).Count -gt 0) -or
        ($Model -and @($p.Models | Where-Object { $_.Name -ieq $Model }).Count -gt 0)
    }
    foreach ($os in @($OsCode) + $(if ($OsCode -eq 'Windows11') { @('Windows10') } else { @() })) {
        $c = @($Packs | Where-Object { $_.Type -eq 'win' -and @('cab', 'exe') -contains $_.Format -and $_.Os -contains "$os|x64" -and (& $match $_) })
        if ($c.Count -gt 0) {
            $best = $c | Sort-Object -Property @{ Expression = { $_.Date }; Descending = $true }, @{ Expression = { $_.DellVersion }; Descending = $true } | Select-Object -First 1
            return [pscustomobject]@{ Pack = $best; OsUsed = $os; Fallback = ($os -ne $OsCode) }
        }
    }
    $null
}

function Find-DellWinPEPack {
    # Neuestes WinPE-Treiberpaket (z. B. WinPE11.0-Drivers: Speichertreiber fuer RAID/VMD in der boot.wim)
    param([Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Packs, [string]$PeCode = 'winpe11x')
    @($Packs | Where-Object { $_.Type -eq 'winpe' -and $_.Os -contains "$PeCode|x64" -and $_.Format -eq 'cab' }) |
        Sort-Object -Property @{ Expression = { $_.Date }; Descending = $true } | Select-Object -First 1
}

function Get-DellModelList {
    # Liste fuer die Modellsuche: je Modell/SystemID das neueste Paket (rein, testbar)
    param([Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Packs, [string]$Filter = '', [ValidateSet('Windows11', 'Windows10')][string]$OsCode = 'Windows11')
    $rows = @{}
    foreach ($p in ($Packs | Where-Object { $_.Type -eq 'win' -and @('cab', 'exe') -contains $_.Format })) {
        $os = @($OsCode, 'Windows10') | Where-Object { $p.Os -contains "$_|x64" } | Select-Object -First 1
        if (-not $os) { continue }
        foreach ($m in $p.Models) {
            if ($Filter -and $m.Name -notlike "*$Filter*" -and $m.SystemId -notlike "*$Filter*") { continue }
            $key = $m.SystemId
            if (-not $rows.ContainsKey($key) -or ($os -eq $OsCode -and $rows[$key].OsUsed -ne $OsCode) -or ($os -eq $rows[$key].OsUsed -and $p.Date -gt $rows[$key].Date)) {
                $rows[$key] = [pscustomobject]@{ Name = $m.Name; SystemId = $m.SystemId; PackName = $p.FileName; Version = $p.DellVersion; Date = $p.Date; SizeMb = [int]($p.Size / 1MB); Format = $p.Format; OsUsed = $os }
            }
        }
    }
    @($rows.Values | Sort-Object Name, SystemId)
}

function Test-DriverPackCurrent {
    # Ist das lokal importierte Paket (manifest.json) noch das neueste?
    param($Manifest, [Parameter(Mandatory)]$Pack)
    [bool]($Manifest -and $Manifest.source -eq 'dell' -and $Manifest.dellRelease -eq $Pack.Release -and $Manifest.dellVersion -eq $Pack.DellVersion)
}

# ---------- Netzwerk / Dateien ----------

function Test-CabSignature {
    # Eine echte CAB-Datei beginnt mit "MSCF" (sonst z. B. eine Fehler- oder Anmeldeseite von Proxy/Firewall).
    param([Parameter(Mandatory)][string]$Path)
    $fs = [System.IO.File]::OpenRead($Path)
    try {
        $buf = New-Object byte[] 4
        $n = $fs.Read($buf, 0, 4)
        $n -eq 4 -and [System.Text.Encoding]::ASCII.GetString($buf) -eq 'MSCF'
    }
    finally { $fs.Dispose() }
}

function Expand-DellCatalogCab {
    # Entpackt DriverPackCatalog.xml aus der CAB; erst gezielt, dann (falls die Datei anders heisst) alles und die erste XML nehmen.
    param([Parameter(Mandatory)][string]$CabPath, [Parameter(Mandatory)][string]$XmlPath)
    $size = (Get-Item -LiteralPath $CabPath).Length
    Write-WinImagerLog "Dell-Katalog heruntergeladen: $size Bytes"
    if (-not (Test-CabSignature -Path $CabPath)) {
        $head = ''
        try { $head = (([System.IO.File]::ReadAllText($CabPath, [System.Text.Encoding]::UTF8)) -replace '\s+', ' ').Trim(); if ($head.Length -gt 120) { $head = $head.Substring(0, 120) } } catch { Write-Verbose "Dateianfang nicht lesbar: $_" }
        Remove-Item -LiteralPath $CabPath -Force -ErrorAction SilentlyContinue
        throw "Der Download ist keine CAB-Datei (vermutlich Proxy/Firewall oder Fehlerseite). Anfang der Antwort: $head"
    }
    $dir = Split-Path -Parent $XmlPath
    # 1) eigener CAB-Leser (unabhaengig von expand.exe und Signatur/Reservebereich der Dell-CAB)
    try {
        [void](Expand-CabFile -CabPath $CabPath -Destination $dir -Name 'DriverPackCatalog.xml')
        if (Test-Path -LiteralPath $XmlPath) { Write-WinImagerLog 'Dell-Katalog entpackt (eigener CAB-Leser).'; return }
        Write-WinImagerLog 'Eigener CAB-Leser: Datei DriverPackCatalog.xml nicht in der CAB.' -Level Warn
    }
    catch { Write-WinImagerLog "Eigener CAB-Leser fehlgeschlagen: $($_.Exception.Message)" -Level Warn }
    # 2) Rueckfall: expand.exe (gezielt, dann alles)
    $expand = 'expand.exe'
    if ($env:SystemRoot -and (Test-Path -LiteralPath (Join-Path $env:SystemRoot 'System32\expand.exe'))) { $expand = Join-Path $env:SystemRoot 'System32\expand.exe' }
    try { Invoke-Native -FilePath $expand -Arguments @((Format-NativeArg $CabPath), '-F:DriverPackCatalog.xml', (Format-NativeArg $dir)) -Activity 'Dell-Katalog entpacken' | Out-Null }
    catch { Write-WinImagerLog "Gezieltes Entpacken fehlgeschlagen: $($_.Exception.Message)" -Level Warn }
    if (Test-Path -LiteralPath $XmlPath) { return }
    $tmp = Join-Path $dir '_expand'
    if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Recurse -Force }
    New-Item -ItemType Directory -Path $tmp -Force | Out-Null
    try {
        Invoke-Native -FilePath $expand -Arguments @((Format-NativeArg $CabPath), '-F:*', (Format-NativeArg $tmp)) -Activity 'Dell-Katalog vollstaendig entpacken' | Out-Null
        $found = Get-ChildItem -LiteralPath $tmp -Recurse -File -Filter '*.xml' | Select-Object -First 1
        if ($found) { Copy-Item -LiteralPath $found.FullName -Destination $XmlPath -Force }
    }
    catch { Write-WinImagerLog "Vollstaendiges Entpacken fehlgeschlagen: $($_.Exception.Message)" -Level Warn }
    finally { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
}

function Get-DellCatalog {
    # Laedt (mit Cache) und parst den Dell-Katalog. Windows: expand.exe fuer die CAB.
    param([Parameter(Mandatory)][string]$CacheDir, [int]$MaxAgeHours = 24)
    New-Item -ItemType Directory -Path $CacheDir -Force | Out-Null
    $cab = Join-Path $CacheDir 'DriverPackCatalog.cab'
    $xmlPath = Join-Path $CacheDir 'DriverPackCatalog.xml'
    $fresh = (Test-Path -LiteralPath $xmlPath) -and ((Get-Date) - (Get-Item -LiteralPath $xmlPath).LastWriteTime).TotalHours -lt $MaxAgeHours
    if (-not $fresh) {
        Initialize-CatalogNetwork
        Write-WinImagerLog 'Lade Dell-Treiberpaket-Katalog ...'
        $downloaded = $false
        try { Invoke-WebRequest -Uri $script:DellCatalogUrl -OutFile $cab -UseBasicParsing -TimeoutSec 120; $downloaded = $true }
        catch {
            if (Test-Path -LiteralPath $xmlPath) { Write-WinImagerLog "Dell-Katalog nicht erreichbar, verwende Cache: $($_.Exception.Message)" -Level Warn }
            else { throw "Dell-Katalog nicht erreichbar und kein Cache vorhanden: $($_.Exception.Message)" }
        }
        if ($downloaded) {
            if (Test-Path -LiteralPath $xmlPath) { Remove-Item -LiteralPath $xmlPath -Force }
            Expand-DellCatalogCab -CabPath $cab -XmlPath $xmlPath
        }
    }
    if (-not (Test-Path -LiteralPath $xmlPath)) { throw "Dell-Katalog nicht vorhanden: $xmlPath (Download oder Entpacken fehlgeschlagen, Details im Log)." }
    $xml = New-Object System.Xml.XmlDocument
    $xml.Load($xmlPath)
    ConvertFrom-DellCatalogXml -Xml $xml
}

function Save-DellPackFile {
    [Diagnostics.CodeAnalysis.SuppressMessage('PSAvoidUsingBrokenHashAlgorithms', '', Justification = 'MD5 nur als Ersatz-Integritaetspruefung, wenn der Dell-Katalog keinen SHA-256-Wert liefert (Normalfall: SHA-256).')]
    # Download mit Host-Allowlist und SHA-256-Pruefung; vorhandene, passende Datei wird wiederverwendet.
    param([Parameter(Mandatory)]$Pack, [Parameter(Mandatory)][string]$Folder)
    $h = ([uri]$Pack.Url).Host
    if ($h -notmatch $script:DellAllowedHosts) { throw "Unerwarteter Download-Host '$h' - Abbruch." }
    New-Item -ItemType Directory -Path $Folder -Force | Out-Null
    $dest = Join-Path $Folder $Pack.FileName
    $ok = {
        param($f)
        if ($Pack.Sha256) { (Get-FileSha256 $f) -ieq $Pack.Sha256 }
        elseif ($Pack.Md5) { (Get-FileHash -LiteralPath $f -Algorithm MD5).Hash -ieq $Pack.Md5 }
        else { $true }
    }
    if ((Test-Path -LiteralPath $dest) -and (& $ok $dest)) { Write-WinImagerLog "Treiberpaket bereits geladen (Pruefsumme ok): $($Pack.FileName)"; return $dest }
    Initialize-CatalogNetwork
    Write-WinImagerLog ("Lade Treiberpaket {0} ({1:N0} MB) ..." -f $Pack.FileName, ($Pack.Size / 1MB))
    $tmp = $dest + '.part'
    Invoke-WebRequest -Uri $Pack.Url -OutFile $tmp -UseBasicParsing -TimeoutSec 7200
    if (-not (& $ok $tmp)) { Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue; throw "Pruefsumme von $($Pack.FileName) stimmt nicht mit dem Dell-Katalog ueberein - Datei verworfen." }
    Move-Item -LiteralPath $tmp -Destination $dest -Force
    $dest
}

function Expand-DellPackFile {
    # CAB: expand.exe. EXE: selbstentpackend mit /s /e=<Ziel> [pruefen: Dell-Konvention, im ersten Windows-Lauf bestaetigen].
    param([Parameter(Mandatory)][string]$File, [Parameter(Mandatory)][string]$Destination)
    if (Test-Path -LiteralPath $Destination) { Remove-Item -LiteralPath $Destination -Recurse -Force }
    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
    if ($File -match '(?i)\.cab$') {
        Invoke-Native -FilePath 'expand.exe' -Arguments @((Format-NativeArg $File), '-F:*', (Format-NativeArg $Destination)) -Activity 'Treiberpaket entpacken (CAB)' -NoLogOutput | Out-Null
    }
    else {
        Invoke-Native -FilePath $File -Arguments @('/s', ('/e="{0}"' -f $Destination)) -AllowedExitCodes @(0, 2) -Activity 'Treiberpaket entpacken (EXE)' -NoLogOutput | Out-Null
    }
    $n = @(Get-ChildItem -LiteralPath $Destination -Recurse -Filter '*.inf' -File -ErrorAction SilentlyContinue).Count
    if ($n -eq 0) { throw "Nach dem Entpacken von $(Split-Path -Leaf $File) wurden keine .inf-Dateien gefunden. Paket manuell entpacken und den Ordner importieren." }
    $n
}

function Write-DriverManifest {
    param([Parameter(Mandatory)][string]$Dir, [Parameter(Mandatory)][hashtable]$Data)
    ConvertTo-Json -InputObject $Data -Depth 5 | Set-Content -LiteralPath (Join-Path $Dir 'manifest.json') -Encoding UTF8
}

function Read-DriverManifest {
    param([Parameter(Mandatory)][string]$Dir)
    $p = Join-Path $Dir 'manifest.json'
    if (Test-Path -LiteralPath $p) { try { Get-Content -LiteralPath $p -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $null } } else { $null }
}

function Import-DellDriverPackAuto {
    # Paket laden (mit Cache), entpacken nach <drivers.root>/<Id>/pack, manifest.json schreiben.
    param([Parameter(Mandatory)]$Pack, [Parameter(Mandatory)][string]$Id, [Parameter(Mandatory)][string[]]$Match, [Parameter(Mandatory)][string]$DriversRoot, [string]$SystemId = '')
    if ($Id -notmatch '^[A-Za-z0-9._-]+$') { throw "Ungueltige Modell-ID: $Id" }
    $file = Save-DellPackFile -Pack $Pack -Folder (Join-Path $DriversRoot '_downloads')
    $dest = Join-Path $DriversRoot $Id
    $n = Expand-DellPackFile -File $file -Destination (Join-Path $dest 'pack')
    Write-DriverManifest -Dir $dest -Data @{
        id = $Id; match = @($Match); source = 'dell'; dellSystemId = $SystemId; dellRelease = $Pack.Release; dellVersion = $Pack.DellVersion
        packName = $Pack.FileName; sha256 = $Pack.Sha256; infCount = $n; importedAt = (Get-Date).ToString('s')
    }
    Write-WinImagerLog "Dell-Treiberpaket importiert: $Id ($($Pack.FileName), Version $($Pack.DellVersion), $n INF)"
    [ordered]@{ id = $Id; match = @($Match); path = $Id; dellSystemId = $SystemId; packName = $Pack.FileName; dellVersion = $Pack.DellVersion }
}

function Get-LocalDeviceInfo {
    $cs = Get-CimInstance -ClassName Win32_ComputerSystem
    [pscustomobject]@{ Manufacturer = [string]$cs.Manufacturer; Model = [string]$cs.Model; SystemSku = ([string]$cs.SystemSKUNumber).Trim() }
}

function Export-LocalDeviceDrivers {
    # Ausweichloesung (z. B. Modell nicht im Katalog): Treiber des laufenden Geraets exportieren.
    # Exportiert nur Treiber von Drittanbietern (OEM-INF); Inbox-Treiber von Windows sind ohnehin im Image.
    param([Parameter(Mandatory)][string]$Id, [Parameter(Mandatory)][string]$DriversRoot, [Parameter(Mandatory)][string[]]$Match)
    if ($Id -notmatch '^[A-Za-z0-9._-]+$') { throw "Ungueltige Modell-ID: $Id" }
    $dest = Join-Path $DriversRoot $Id
    $pack = Join-Path $dest 'pack'
    if (Test-Path -LiteralPath $pack) { Remove-Item -LiteralPath $pack -Recurse -Force }
    New-Item -ItemType Directory -Path $pack -Force | Out-Null
    Write-WinImagerLog "Exportiere Treiber dieses Geraets nach $pack ..."
    Export-WindowsDriver -Online -Destination $pack | Out-Null
    $n = @(Get-ChildItem -LiteralPath $pack -Recurse -Filter '*.inf' -File).Count
    if ($n -eq 0) { throw 'Export enthielt keine Treiber.' }
    Write-DriverManifest -Dir $dest -Data @{ id = $Id; match = @($Match); source = 'device-export'; infCount = $n; importedAt = (Get-Date).ToString('s') }
    [ordered]@{ id = $Id; match = @($Match); path = $Id; dellSystemId = ''; packName = 'Geraete-Export'; dellVersion = '' }
}

function Update-DellDriverPacks {
    # Build-Schritt: Pakete aller Modelle mit dellSystemId auf den neuesten Stand bringen (nur wenn noetig) und
    # bei Bedarf das WinPE-Speichertreiberpaket automatisch beschaffen. Gibt Ergebnis + WinPE-Pfad zurueck.
    param([Parameter(Mandatory)]$Config, [Parameter(Mandatory)][string]$Root)
    $dc = $Config.drivers.dell
    $driversRoot = Resolve-WinImagerPath $Config.drivers.root $Root
    $models = @(@($Config.drivers.models) | Where-Object { $_.dellSystemId })
    $needPe = [bool]($dc.winpeAuto -and -not $Config.drivers.winpeStoragePack)
    $result = [ordered]@{ Updated = @(); Current = @(); Failed = @(); WinPEPath = '' }
    if ($models.Count -eq 0 -and -not $needPe) { return [pscustomobject]$result }
    $packs = Get-DellCatalog -CacheDir (Join-Path $driversRoot '_catalog') -MaxAgeHours ([int]$dc.cacheHours)
    foreach ($m in $models) {
        $dir = Join-Path $driversRoot ([string]$m.path)
        try {
            $f = Find-DellDriverPack -Packs $packs -SystemId ([string]$m.dellSystemId) -OsCode ([string]$dc.osCode)
            if (-not $f) { throw "Kein Dell-Paket zur System-ID $($m.dellSystemId) im Katalog." }
            if ($f.Fallback) { Write-WinImagerLog "[$($m.id)] Kein Windows-11-Paket, verwende $($f.OsUsed)-Paket." -Level Warn }
            if ((Test-Path -LiteralPath (Join-Path $dir 'pack')) -and (Test-DriverPackCurrent -Manifest (Read-DriverManifest -Dir $dir) -Pack $f.Pack)) {
                Write-WinImagerLog "[$($m.id)] Treiberpaket aktuell ($($f.Pack.DellVersion))."; $result.Current += $m.id
            }
            else {
                [void](Import-DellDriverPackAuto -Pack $f.Pack -Id ([string]$m.id) -Match @($m.match) -DriversRoot $driversRoot -SystemId ([string]$m.dellSystemId))
                $result.Updated += $m.id
            }
        }
        catch {
            $result.Failed += $m.id
            if (Test-Path -LiteralPath (Join-Path $dir 'pack')) { Write-WinImagerLog "[$($m.id)] Aktualisierung nicht moeglich, vorhandenes Paket wird verwendet: $($_.Exception.Message)" -Level Warn }
            else { throw "[$($m.id)] Treiberpaket fehlt und konnte nicht geladen werden: $($_.Exception.Message)" }
        }
    }
    if ($needPe) {
        $pe = Find-DellWinPEPack -Packs $packs
        if (-not $pe) { Write-WinImagerLog 'Kein WinPE-11-Treiberpaket im Dell-Katalog gefunden.' -Level Warn }
        else {
            $peDir = Join-Path $driversRoot '_winpe-auto'
            $man = Read-DriverManifest -Dir $peDir
            if (-not ((Test-Path -LiteralPath (Join-Path $peDir 'pack')) -and $man -and $man.dellRelease -eq $pe.Release)) {
                $file = Save-DellPackFile -Pack $pe -Folder (Join-Path $driversRoot '_downloads')
                $n = Expand-DellPackFile -File $file -Destination (Join-Path $peDir 'pack')
                Write-DriverManifest -Dir $peDir -Data @{ id = '_winpe-auto'; source = 'dell'; dellRelease = $pe.Release; dellVersion = $pe.DellVersion; packName = $pe.FileName; sha256 = $pe.Sha256; infCount = $n; importedAt = (Get-Date).ToString('s') }
            }
            else { Write-WinImagerLog "WinPE-Treiberpaket aktuell ($($pe.DellVersion))." }
            $result.WinPEPath = Join-Path $peDir 'pack'
        }
    }
    [pscustomobject]$result
}
