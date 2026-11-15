# Automatische ISO-Erkennung (erste Funktion des Builds): findet die Windows-11-ISO und die
# Languages-and-Optional-Features-ISO in den Suchordnern, erkennt die Art am INHALT (nicht am Dateinamen)
# und waehlt je Art die passende ISO. Die ISOs werden nur kurz schreibgeschuetzt eingehaengt.
#
# Schalter in der Konfiguration (manuell ein-/ausschaltbar, Standard: aus):
#   source.autoDetect         true = beim Build und in der GUI erkennen und source.isoPath / languages.lpFodIsoPath ersetzen
#   source.autoDetectFolders  Suchordner (leer = input\iso und input\langpack); die Ordner der konfigurierten ISOs zaehlen immer mit
# Ohne Treffer bleiben die konfigurierten Pfade unveraendert.

function Get-IsoKind {
    # Art des Mediums aus der Dateiliste (Pfade relativ zum Medienstamm; rein, testbar): Windows | LanguagePack | Unknown
    param([AllowEmptyCollection()][string[]]$RelativeFiles = @())
    $norm = @($RelativeFiles | ForEach-Object { ([string]$_).Replace('/', '\').TrimStart('\').ToLowerInvariant() })
    if (($norm -contains 'sources\install.wim') -or ($norm -contains 'sources\install.esd') -or ($norm -contains 'sources\install.swm')) { return 'Windows' }
    if (@($norm | Where-Object { $_ -match '(^|\\)microsoft-windows-client-language-pack_[^\\]*\.cab$' }).Count -gt 0) { return 'LanguagePack' }
    'Unknown'
}

function Select-BestIso {
    # Waehlt je Art die beste ISO (rein, testbar).
    # Windows: nur mit der gewuenschten Edition (HasEdition) und - sofern bekannt - der Basissprache, hoechster Build, bei Gleichstand die neueste Datei.
    # Sprach-ISO: Build wie die gewaehlte Windows-ISO, dann hoechster Build, dann die neueste Datei.
    param([AllowEmptyCollection()][object[]]$Candidates = @(), [string]$BaseLanguage = '')
    $warn = New-Object System.Collections.Generic.List[string]
    $win = @($Candidates | Where-Object { $_.Kind -eq 'Windows' })
    foreach ($w in @($win | Where-Object { -not $_.HasEdition })) {
        $why = if ($w.Error) { $w.Error } else { 'gewuenschte Edition nicht enthalten' }
        $warn.Add(("Windows-ISO uebersprungen ({0}): {1}" -f $why, $w.Name))
    }
    $winOk = @($win | Where-Object { $_.HasEdition })
    # Sprache: ist sie bekannt und enthaelt nicht die Basissprache (languages.base), wird die ISO nicht gewaehlt (keine stille Ersetzung durch eine andere Sprache)
    if ($BaseLanguage) {
        foreach ($w in @($winOk | Where-Object { @($_.Languages).Count -gt 0 -and @($_.Languages | Where-Object { $_ -ieq $BaseLanguage }).Count -eq 0 })) {
            $warn.Add(("Windows-ISO uebersprungen (Sprache {0}, erwartet {1}): {2}" -f (@($w.Languages) -join ', '), $BaseLanguage, $w.Name))
        }
        $winOk = @($winOk | Where-Object { @($_.Languages).Count -eq 0 -or @($_.Languages | Where-Object { $_ -ieq $BaseLanguage }).Count -gt 0 })
    }
    $bestWin = $null
    if ($winOk.Count -gt 0) {
        $sorted = @($winOk | Sort-Object -Property @{ Expression = { [int]$_.Build }; Descending = $true }, @{ Expression = { $_.LastWriteUtc }; Descending = $true })
        $bestWin = $sorted[0]
        $same = @($sorted | Where-Object { [int]$_.Build -eq [int]$bestWin.Build })
        if ($same.Count -gt 1) { $warn.Add(("Mehrere Windows-ISOs mit Build {0}: die neueste Datei wurde gewaehlt ({1})." -f $bestWin.Build, $bestWin.Name)) }
    }
    $lp = @($Candidates | Where-Object { $_.Kind -eq 'LanguagePack' })
    $bestLp = $null
    if ($lp.Count -gt 0) {
        $winBuild = if ($bestWin) { [int]$bestWin.Build } else { 0 }
        $sortedLp = @($lp | Sort-Object -Property @{ Expression = { if ($winBuild -gt 0 -and [int]$_.Build -eq $winBuild) { 1 } else { 0 } }; Descending = $true }, @{ Expression = { [int]$_.Build }; Descending = $true }, @{ Expression = { $_.LastWriteUtc }; Descending = $true })
        $bestLp = $sortedLp[0]
        if ($bestWin -and [int]$bestLp.Build -gt 0 -and [int]$bestWin.Build -gt 0 -and [int]$bestLp.Build -ne [int]$bestWin.Build) {
            $warn.Add(("Keine Sprach-ISO mit passendem Build: Windows-ISO Build {0}, Sprach-ISO Build {1} ({2}). Der Build bricht bei Abweichung ab (prerequisites.allowBuildMismatch)." -f $bestWin.Build, $bestLp.Build, $bestLp.Name))
        }
    }
    [pscustomobject]@{ Windows = $bestWin; LanguagePack = $bestLp; Warnings = $warn.ToArray() }
}

function ConvertTo-ConfigPath {
    # Pfad fuer die Konfiguration: relativ zum Projektstamm (mit /), wenn er darunter liegt; sonst unveraendert (rein).
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$Root)
    $r = [System.IO.Path]::GetFullPath($Root).TrimEnd('\', '/')
    $full = [System.IO.Path]::GetFullPath($Path)
    foreach ($sep in '\', '/') {
        $prefix = $r + $sep
        if ($full.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) { return $full.Substring($prefix.Length).Replace('\', '/') }
    }
    $full
}

function Get-IsoSearchFolders {
    # Suchordner: source.autoDetectFolders (leer = input\iso und input\langpack) plus die Ordner der konfigurierten ISOs; nur vorhandene.
    param([Parameter(Mandatory)]$Config, [Parameter(Mandatory)][string]$Root)
    $list = @()
    $custom = @(@($Config.source.autoDetectFolders) | Where-Object { $_ })
    if ($custom.Count -gt 0) { foreach ($c in $custom) { $list += (Resolve-WinImagerPath ([string]$c) $Root) } }
    else {
        $inDir = Join-Path $Root 'input'
        $list += (Join-Path $inDir 'iso'); $list += (Join-Path $inDir 'langpack')
    }
    foreach ($p in @($Config.source.isoPath, $Config.languages.lpFodIsoPath)) {
        if ($p) { $list += (Split-Path -Parent (Resolve-WinImagerPath ([string]$p) $Root)) }
    }
    @($list | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Container) } | Select-Object -Unique)
}

function Find-IsoFiles {
    # *.iso direkt in den Ordnern (nicht rekursiv), ohne Doppelte.
    param([AllowEmptyCollection()][string[]]$Folders = @())
    $seen = @{}
    foreach ($d in $Folders) {
        foreach ($f in @(Get-ChildItem -LiteralPath $d -File -Filter '*.iso' -ErrorAction SilentlyContinue)) {
            $k = $f.FullName.ToLowerInvariant()
            if (-not $seen.ContainsKey($k)) { $seen[$k] = $true; $f }
        }
    }
}

function Get-IsoProbeFiles {
    # Relative Dateiliste fuer die Erkennung. Windows-Medien erkennt man an install.wim/esd/swm (kein Scan des ganzen Mediums);
    # sonst werden die CABs aufgelistet (Sprach-/FoD-ISO).
    param([Parameter(Mandatory)][string]$MediaRoot)
    $root = $MediaRoot
    if ($root.Length -gt 3) { $root = $root.TrimEnd('\', '/') }   # Laufwerkswurzel "E:\" bleibt unveraendert ("E:" waere das aktuelle Verzeichnis)
    $out = @()
    $sources = Join-Path $root 'sources'
    foreach ($n in 'install.wim', 'install.esd', 'install.swm') {
        if (Test-Path -LiteralPath (Join-Path $sources $n)) { $out += ('sources\' + $n) }
    }
    if ($out.Count -gt 0) { return $out }
    foreach ($c in @(Get-ChildItem -LiteralPath $root -Recurse -File -Filter '*.cab' -ErrorAction SilentlyContinue)) {
        $out += $c.FullName.Substring($root.Length).Replace('/', '\').TrimStart('\')
    }
    $out
}

function Get-IsoInfo {
    # Haengt die ISO schreibgeschuetzt ein, bestimmt Art, Build und (Windows) Edition bzw. (Sprach-ISO) Sprachen und haengt sie wieder aus.
    # Fehler beim Lesen brechen nicht ab, sondern landen in Error (die ISO wird dann nicht gewaehlt).
    param([Parameter(Mandatory)][string]$Path, [string]$Edition = 'Windows 11 Pro', [string]$Architecture = 'amd64')
    $f = Get-Item -LiteralPath $Path
    $info = [ordered]@{ Path = $f.FullName; Name = $f.Name; Size = $f.Length; LastWriteUtc = $f.LastWriteTimeUtc; Kind = 'Unknown'; Build = 0; Version = ''; HasEdition = $false; Languages = @(); Error = '' }
    $mounted = $false
    try {
        $media = Mount-WinImagerIso -IsoPath $f.FullName; $mounted = $true
        $files = @(Get-IsoProbeFiles -MediaRoot $media)
        $info.Kind = Get-IsoKind -RelativeFiles $files
        if ($info.Kind -eq 'Windows') {
            $wim = Get-SourceWimFile -MediaRoot $media
            if (-not $wim) { throw 'Weder sources\install.wim noch install.esd gefunden.' }
            $hit = @(@(Get-WimImages -WimPath $wim) | Where-Object { $_.Name -eq $Edition })
            if ($hit.Count -eq 1) {
                $d = Get-WimImageDetail -WimPath $wim -Index $hit[0].Index
                $info.HasEdition = $true; $info.Build = [int]$d.Build; $info.Version = [string]$d.Version; $info.Languages = @($d.Languages)
            }
        }
        elseif ($info.Kind -eq 'LanguagePack') {
            $leafs = @($files | ForEach-Object { $_.Substring($_.LastIndexOf('\') + 1) })
            $info.Languages = @((Get-LanguageSourceFiles -FileNames $leafs -Architecture $Architecture).Languages)
            $first = @($files | Where-Object { $_ -match '(?i)(^|\\)Microsoft-Windows-Client-Language-Pack_[^\\]*\.cab$' } | Select-Object -First 1)
            if ($first.Count -gt 0) {
                $cab = Join-Path $media ($first[0].Replace('\', [string][System.IO.Path]::DirectorySeparatorChar))
                $ver = Get-CabVersion -CabPath $cab
                if ($ver) { $info.Build = [int]$ver.Build; $info.Version = [string]$ver }
            }
        }
    }
    catch { $info.Error = $_.Exception.Message }
    finally { if ($mounted) { Dismount-WinImagerIso -IsoPath $f.FullName } }
    [pscustomobject]$info
}

function Initialize-IsoDetectTools {
    # DISM (Windows-ISO lesen) braucht die ADK-Werkzeuge; sie werden sonst erst in den Voraussetzungen gesetzt, also NACH der Erkennung.
    # Liefert $false, wenn kein ADK gefunden wird (dann sind nur Sprach-ISOs lesbar).
    param([Parameter(Mandatory)]$Config)
    if (Get-WinImagerTools) { return $true }
    $t = Find-WinImagerAdk -AdkRoot ([string]$Config.paths.adkRoot)
    if (-not $t) { return $false }
    Set-WinImagerTools $t
    $true
}

function Invoke-IsoAutoDetect {
    # Sucht in den Suchordnern, liest jede ISO und waehlt die passenden. Aendert die Konfiguration NICHT (dafuer Set-DetectedIsoPaths).
    # -InfoProvider: Einhaengepunkt fuer Tests (Standard: Get-IsoInfo; Argumente: Pfad, Edition, Architektur).
    param(
        [Parameter(Mandatory)]$Config,
        [Parameter(Mandatory)][string]$Root,
        [scriptblock]$InfoProvider = { param($p, $e, $a) Get-IsoInfo -Path $p -Edition $e -Architecture $a }
    )
    $arch = if ([string]$Config.updates.catalog.architecture -eq 'arm64') { 'arm64' } else { 'amd64' }
    $warn = New-Object System.Collections.Generic.List[string]
    if (-not $PSBoundParameters.ContainsKey('InfoProvider') -and -not (Initialize-IsoDetectTools -Config $Config)) {
        $warn.Add('Windows-ADK nicht gefunden (paths.adkRoot): Windows-ISOs koennen nicht gelesen werden, nur Sprach-/FoD-ISOs.')
    }
    $folders = @(Get-IsoSearchFolders -Config $Config -Root $Root)
    if ($folders.Count -eq 0) { $warn.Add('Keine Suchordner vorhanden (erwartet: input\iso und input\langpack oder source.autoDetectFolders).') }
    $cands = @()
    foreach ($f in @(Find-IsoFiles -Folders $folders)) {
        try { $cands += & $InfoProvider $f.FullName ([string]$Config.source.edition) $arch }
        catch { $warn.Add(("ISO nicht lesbar ({0}): {1}" -f $f.Name, $_.Exception.Message)) }
    }
    foreach ($c in @($cands | Where-Object { $_.Kind -eq 'Unknown' })) {
        $why = if ($c.Error) { $c.Error } else { 'weder Windows- noch Sprach-/FoD-ISO' }
        $warn.Add(("ISO nicht zugeordnet ({0}): {1}" -f $why, $c.Name))
    }
    foreach ($c in @($cands | Where-Object { $_.Kind -eq 'LanguagePack' -and $_.Error })) { $warn.Add(("Sprach-ISO nur teilweise gelesen ({0}): {1}" -f $c.Error, $c.Name)) }
    $sel = Select-BestIso -Candidates $cands -BaseLanguage ([string]$Config.languages.base)
    foreach ($w in $sel.Warnings) { $warn.Add($w) }
    if (-not $sel.Windows) { $warn.Add('Keine passende Windows-ISO gefunden - source.isoPath bleibt unveraendert.') }
    if (-not $sel.LanguagePack) { $warn.Add('Keine Sprach-/FoD-ISO gefunden - languages.lpFodIsoPath bleibt unveraendert.') }
    [pscustomobject]@{ Windows = $sel.Windows; LanguagePack = $sel.LanguagePack; Candidates = $cands; Folders = $folders; Warnings = $warn.ToArray() }
}

function Set-DetectedIsoPaths {
    # Traegt die erkannten ISOs in die Konfiguration ein (nur fuer gefundene Arten) und liefert Meldungen fuer Log/GUI.
    param([Parameter(Mandatory)]$Config, [Parameter(Mandatory)]$Result, [Parameter(Mandatory)][string]$Root)
    $msg = @()
    if ($Result.Windows) {
        $new = ConvertTo-ConfigPath -Path $Result.Windows.Path -Root $Root
        $state = if ($Config.source.isoPath -eq $new) { 'bestaetigt' } else { 'uebernommen' }
        $Config.source.isoPath = $new
        $msg += ("Windows-ISO {0}: {1} (Build {2})" -f $state, $new, $Result.Windows.Build)
    }
    if ($Result.LanguagePack) {
        $new = ConvertTo-ConfigPath -Path $Result.LanguagePack.Path -Root $Root
        $state = if ($Config.languages.lpFodIsoPath -eq $new) { 'bestaetigt' } else { 'uebernommen' }
        $Config.languages.lpFodIsoPath = $new
        $msg += ("Sprach-/FoD-ISO {0}: {1} (Build {2}, {3} Sprachen)" -f $state, $new, $Result.LanguagePack.Build, @($Result.LanguagePack.Languages).Count)
    }
    $msg
}
