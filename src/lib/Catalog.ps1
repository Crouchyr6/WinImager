# Download von Updates aus dem Microsoft Update Catalog (nativ, ohne Community-Modul).
# Der Katalog hat keine offizielle API; die Seitenstruktur kann sich aendern.

$script:CatalogBase = 'https://www.catalog.update.microsoft.com'
$script:CatalogAllowedHosts = '(?i)\.(microsoft\.com|windowsupdate\.com|delivery\.mp\.microsoft\.com)$'

function ConvertFrom-CatalogSearchHtml {
    # Parst die Ergebnistabelle der Search.aspx in Objekte (rein, testbar).
    param([Parameter(Mandatory)][string]$Html)
    $results = @()
    $rows = [regex]::Matches($Html, '(?is)<tr[^>]*\sid="(?<id>[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})_R\d+"[^>]*>(?<row>.*?)</tr>')
    foreach ($row in $rows) {
        $cells = [regex]::Matches($row.Groups['row'].Value, '(?is)<td[^>]*>(?<c>.*?)</td>') | ForEach-Object {
            ([regex]::Replace($_.Groups['c'].Value, '<[^>]+>', ' ') -replace '&nbsp;', ' ' -replace '&amp;', '&' -replace '\s+', ' ').Trim()
        }
        $cells = @($cells)
        if ($cells.Count -lt 6) { continue }
        # Spalten: [Checkbox] Titel | Produkte | Klassifizierung | Zuletzt aktualisiert | Version | Groesse | Download
        $off = if ($cells.Count -ge 7 -and -not $cells[0]) { 1 } else { 0 }
        $date = $null
        $d = [datetime]::MinValue
        if ([datetime]::TryParse($cells[$off + 3], [cultureinfo]'en-US', [System.Globalization.DateTimeStyles]::None, [ref]$d)) { $date = $d }
        $kb = $null
        $m = [regex]::Match($cells[$off], '\((KB\d+)\)')
        if ($m.Success) { $kb = $m.Groups[1].Value }
        $results += [pscustomobject]@{
            UpdateId       = $row.Groups['id'].Value
            Title          = $cells[$off]
            Products       = $cells[$off + 1]
            Classification = $cells[$off + 2]
            LastUpdated    = $date
            Kb             = $kb
        }
    }
    , $results
}

function ConvertFrom-CatalogDownloadHtml {
    # Zieht die Download-URLs aus DownloadDialog.aspx
    param([Parameter(Mandatory)][string]$Html)
    $urls = @()
    foreach ($m in [regex]::Matches($Html, "(?i)downloadInformation\[\d+\]\.files\[\d+\]\.url\s*=\s*'(?<u>https://[^']+)'")) { $urls += $m.Groups['u'].Value }
    , $urls
}

function Select-CatalogUpdate {
    # Waehlt aus Suchergebnissen das neueste passende Update (rein, testbar).
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Results,
        [string]$Architecture = 'x64',
        [bool]$AllowPreview = $false,
        [string]$TitleRegex = ''
    )
    # Windows-Titel: "for x64-based Systems"; .NET-Titel: "for x64 (KB...)"
    $archRx = if ($Architecture -eq 'x64') { '(?i)\bx64\b' } else { '(?i)\barm64\b' }
    $cand = $Results | Where-Object {
        $_.Title -match $archRx -and
        ($AllowPreview -or $_.Title -notmatch '(?i)preview|vorschau') -and
        $_.Title -notmatch '(?i)\bserver\b' -and
        ($TitleRegex -or $_.Title -notmatch '(?i)dynamic update') -and
        $_.Kb -and
        (-not $TitleRegex -or $_.Title -match $TitleRegex)
    }
    $cand | Sort-Object -Property @{ Expression = { $_.LastUpdated }; Descending = $true }, @{ Expression = { [int64]($_.Kb -replace '\D', '') }; Descending = $true } | Select-Object -First 1
}

function Initialize-CatalogNetwork {
    try { [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12 } catch { Write-Verbose 'TLS-Einstellung nicht moeglich.' }
    $script:ProgressPreference = 'SilentlyContinue'
}

function Find-CatalogUpdates {
    param([Parameter(Mandatory)][string]$Query)
    Initialize-CatalogNetwork
    $uri = "$script:CatalogBase/Search.aspx?q=" + [uri]::EscapeDataString($Query)
    Write-WinImagerLog "Katalogsuche: $Query"
    $r = Invoke-WebRequest -Uri $uri -UseBasicParsing -Headers @{ 'Accept-Language' = 'en-US' } -TimeoutSec 60
    ConvertFrom-CatalogSearchHtml -Html $r.Content
}

function Get-CatalogDownloadUrls {
    param([Parameter(Mandatory)][string]$UpdateId)
    Initialize-CatalogNetwork
    $body = @{ updateIDs = ('[{{"size":0,"languages":"","uidInfo":"{0}","updateID":"{0}"}}]' -f $UpdateId) }
    $r = Invoke-WebRequest -Uri "$script:CatalogBase/DownloadDialog.aspx" -Method Post -Body $body -UseBasicParsing -TimeoutSec 60
    $urls = ConvertFrom-CatalogDownloadHtml -Html $r.Content
    foreach ($u in $urls) {
        $h = ([uri]$u).Host
        if ($h -notmatch $script:CatalogAllowedHosts) { throw "Unerwarteter Download-Host '$h' - Abbruch." }
    }
    $urls
}

function Save-CatalogUpdate {
    # Laedt alle Dateien eines Katalogeintrags nach $Folder (vorhandene Dateien werden wiederverwendet).
    param([Parameter(Mandatory)][string]$UpdateId, [Parameter(Mandatory)][string]$Folder)
    if (-not (Test-Path -LiteralPath $Folder)) { New-Item -ItemType Directory -Path $Folder -Force | Out-Null }
    $saved = @()
    foreach ($u in (Get-CatalogDownloadUrls -UpdateId $UpdateId)) {
        $name = [System.IO.Path]::GetFileName(([uri]$u).AbsolutePath)
        $dest = Join-Path $Folder $name
        if (Test-Path -LiteralPath $dest) { Write-WinImagerLog "Bereits vorhanden, wiederverwendet: $name" }
        else {
            Write-WinImagerLog "Lade herunter: $name"
            $tmp = $dest + '.part'
            Invoke-WebRequest -Uri $u -OutFile $tmp -UseBasicParsing -TimeoutSec 3600
            Move-Item -LiteralPath $tmp -Destination $dest -Force
        }
        $saved += $dest
    }
    , $saved
}

function Get-CatalogQueryPlan {
    # Baut die Suchanfragen aus der Konfiguration (rein, testbar).
    param([Parameter(Mandatory)]$CatalogConfig)
    $ver = $CatalogConfig.osVersion
    $archLabel = if ($CatalogConfig.architecture -eq 'x64') { 'x64-based Systems' } else { 'ARM64-based Systems' }
    $plan = @()
    if ($CatalogConfig.includeLcu) {
        $plan += [pscustomobject]@{ Kind = 'LCU'; Query = "Cumulative Update for Windows 11 Version $ver for $archLabel"; TitleRegex = '^\d{4}-\d{2} Cumulative Update for Windows 11' }
    }
    if ($CatalogConfig.includeNet) {
        $plan += [pscustomobject]@{ Kind = 'NET'; Query = "Cumulative Update for .NET Framework Windows 11 $ver $($CatalogConfig.architecture)"; TitleRegex = '\.NET Framework.*Windows 11' }
    }
    if ($CatalogConfig.includeSafeOs) {
        $plan += [pscustomobject]@{ Kind = 'SafeOS'; Query = "Safe OS Dynamic Update Windows 11 $ver $($CatalogConfig.architecture)"; TitleRegex = 'Safe OS Dynamic Update for Windows 11' }
    }
    foreach ($q in @($CatalogConfig.extraQueries)) {
        $rx = ''
        if ($q.PSObject.Properties['titleRegex'] -or ($q -is [System.Collections.IDictionary] -and $q.Contains('titleRegex'))) { $rx = [string]$q.titleRegex }
        $plan += [pscustomobject]@{ Kind = [string]$q.kind; Query = [string]$q.query; TitleRegex = $rx }
    }
    , $plan
}

function Get-WinImagerCatalogUpdates {
    # Fuehrt den Plan aus, laedt die neuesten Updates und liefert Eintraege fuer Install-WinImagerUpdates.
    param([Parameter(Mandatory)]$CatalogConfig, [Parameter(Mandatory)][string]$Folder)
    $items = @()
    foreach ($step in (Get-CatalogQueryPlan -CatalogConfig $CatalogConfig)) {
        $res = Find-CatalogUpdates -Query $step.Query
        $pick = Select-CatalogUpdate -Results $res -Architecture $CatalogConfig.architecture -AllowPreview ([bool]$CatalogConfig.allowPreview) -TitleRegex $step.TitleRegex
        if (-not $pick) {
            Write-WinImagerLog "Kein passendes Update im Katalog fuer '$($step.Query)'. Bitte manuell ablegen." -Level Warn
            continue
        }
        Write-WinImagerLog ("Gewaehlt [{0}]: {1} ({2}, {3:yyyy-MM-dd})" -f $step.Kind, $pick.Title, $pick.Kb, $pick.LastUpdated)
        foreach ($f in (Save-CatalogUpdate -UpdateId $pick.UpdateId -Folder $Folder)) {
            if ($f -match '\.(msu|cab)$') {
                $exp = $null
                $m = [regex]::Match($pick.Title, '\((\d{5})\.(\d+)\)')
                if ($m.Success -and $step.Kind -eq 'LCU' -and $f -match [regex]::Escape($pick.Kb.ToLower())) { $exp = '{0}.{1}' -f $m.Groups[1].Value, $m.Groups[2].Value }
                $items += [pscustomobject]@{ Path = $f; Kind = $step.Kind; Kb = $pick.Kb; Title = $pick.Title; ExpectedVersion = $exp }
            }
        }
    }
    $items
}
