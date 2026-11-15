# Sprachpakete und Features on Demand (FoD) aus der "Languages and Optional Features"-ISO.

function Get-LanguagePackPlan {
    # Liefert die geordnete Liste der zu integrierenden CABs (Basissprache zuerst, LP vor FoD).
    # Fehlende Pflichtpakete (Client-Language-Pack) -> Missing; fehlende FoDs sind nur Warnungen.
    param(
        [Parameter(Mandatory)][string]$LpRoot,
        [Parameter(Mandatory)][string[]]$Languages,
        [string[]]$Fods = @(),
        [string]$Architecture = 'amd64'
    )
    $files = @(Get-ChildItem -LiteralPath $LpRoot -Recurse -File -Filter '*.cab' -ErrorAction SilentlyContinue)
    $plan = @(); $missing = @(); $warnings = @()
    $archShort = if ($Architecture -eq 'amd64') { 'x64' } else { $Architecture }
    foreach ($lang in $Languages) {
        $l = $lang.ToLower()
        $lp = $files | Where-Object { $_.Name -like "Microsoft-Windows-Client-Language-Pack_${archShort}_${l}.cab" } | Select-Object -First 1
        if ($lp) { $plan += [pscustomobject]@{ Language = $lang; Kind = 'LanguagePack'; Path = $lp.FullName; Required = $true } }
        else { $missing += "Sprachpaket $lang (Microsoft-Windows-Client-Language-Pack_${archShort}_${l}.cab)" }
        foreach ($f in $Fods) {
            $hit = $files | Where-Object { $_.Name -like "Microsoft-Windows-LanguageFeatures-$f-$l-Package*$Architecture*.cab" } | Select-Object -First 1
            if ($hit) { $plan += [pscustomobject]@{ Language = $lang; Kind = "FoD:$f"; Path = $hit.FullName; Required = $false } }
            else { $warnings += "FoD '$f' fuer $lang nicht in der Sprach-ISO gefunden." }
        }
    }
    [pscustomobject]@{ Plan = $plan; Missing = $missing; Warnings = $warnings }
}

function Test-PackageBuildMatch {
    # Stimmt die Build-Nummer des Pakets mit dem Image ueberein?
    param([version]$PackageVersion, [int]$ImageBuild)
    [bool]($PackageVersion -and $PackageVersion.Build -eq $ImageBuild)
}

function ConvertFrom-MumVersion {
    # Version aus dem <assemblyIdentity version="..."> einer update.mum (rein, testbar)
    param([string]$MumText)
    $m = [regex]::Match($MumText, '(?is)<assemblyIdentity\b[^>]*\bversion="(\d+\.\d+\.\d+\.\d+)"')
    if ($m.Success) { [version]$m.Groups[1].Value } else { $null }
}

function Get-CabVersion {
    # Liest die Paketversion aus der update.mum der CAB (expand.exe, ohne DISM-Image-Kontext).
    param([Parameter(Mandatory)][string]$CabPath)
    $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('mum-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tmp -Force | Out-Null
    try {
        Invoke-Native -FilePath 'expand.exe' -Arguments @((Format-NativeArg $CabPath), '-F:*.mum', (Format-NativeArg $tmp)) -Activity 'CAB-Version lesen' -NoLogOutput | Out-Null
        $mum = Get-ChildItem -LiteralPath $tmp -Filter '*.mum' -File -Recurse | Select-Object -First 1
        if (-not $mum) { throw "Keine .mum-Datei in $(Split-Path -Leaf $CabPath)" }
        ConvertFrom-MumVersion -MumText (Get-Content -LiteralPath $mum.FullName -Raw)
    }
    finally { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
}

function Install-WinImagerLanguages {
    param(
        [Parameter(Mandatory)][string]$MountDir,
        [Parameter(Mandatory)][string]$LpRoot,
        [Parameter(Mandatory)]$LanguageConfig
    )
    $langs = @($LanguageConfig.base) + @($LanguageConfig.additional)
    $plan = Get-LanguagePackPlan -LpRoot $LpRoot -Languages $langs -Fods @($LanguageConfig.fods)
    if ($plan.Missing.Count -gt 0) { throw ("Pflichtpakete fehlen: " + ($plan.Missing -join '; ')) }
    foreach ($w in $plan.Warnings) { Write-WinImagerLog $w -Level Warn }

    $intl = Invoke-Dism -Activity 'Get-Intl' -NoLogOutput -Arguments @((Format-NativeOption '/Image' $MountDir), '/Get-Intl')
    $current = ConvertFrom-DismIntl -Lines $intl.Output
    if ($current -and $current -ne $LanguageConfig.base) {
        Write-WinImagerLog "Basissprache des Quellimages ist '$current', gewuenscht '$($LanguageConfig.base)'. Empfehlung: passende Quell-ISO verwenden." -Level Warn
    }
    foreach ($p in $plan.Plan) {
        # "bereits installiert/nicht anwendbar" (z. B. Basissprache der Quell-ISO) ist hier kein Fehler; die Build-Pruefung der Sprach-ISO laeuft vorab
        Add-WinImagerPackage -MountDir $MountDir -PackagePath $p.Path -Label ("({0} {1})" -f $p.Language, $p.Kind) -TolerateNotApplicable | Out-Null
    }
    # Basissprache, Tastatur, Zeitzone im Offline-Image setzen
    Invoke-Dism -Activity 'Set-AllIntl' -Arguments @((Format-NativeOption '/Image' $MountDir), "/Set-AllIntl:$($LanguageConfig.base)") | Out-Null
    Invoke-Dism -Activity 'Set-InputLocale' -Arguments @((Format-NativeOption '/Image' $MountDir), "/Set-InputLocale:$($LanguageConfig.inputLocale)") | Out-Null
    Invoke-Dism -Activity 'Set-TimeZone' -Arguments @((Format-NativeOption '/Image' $MountDir), (Format-NativeOption '/Set-TimeZone' $LanguageConfig.timeZone)) | Out-Null
}

# ---------- Auswahlhilfen fuer die Oberflaeche (Sprachen, Tastaturen, Zeitzonen) ----------

function Get-LanguageCatalog {
    # Gaengige Sprachen mit deutschem Namen und zugehoeriger Tastatur (Eingabegebietsschema "Sprach-ID:Layout-ID").
    # Die Layout-IDs folgen den Standard-Tastaturen von Windows [pruefen: gegen eine Referenzinstallation bestaetigen].
    $rows = @(
        @('de-DE', 'Deutsch (Deutschland)', '0407:00000407'), @('de-AT', 'Deutsch (Oesterreich)', '0C07:00000407'), @('de-CH', 'Deutsch (Schweiz)', '0807:00000807'),
        @('en-US', 'Englisch (USA)', '0409:00000409'), @('en-GB', 'Englisch (Vereinigtes Koenigreich)', '0809:00000809'),
        @('fr-FR', 'Franzoesisch (Frankreich)', '040C:0000040C'), @('fr-BE', 'Franzoesisch (Belgien)', '080C:0000080C'), @('fr-CH', 'Franzoesisch (Schweiz)', '100C:0000100C'),
        @('es-ES', 'Spanisch (Spanien)', '0C0A:0000040A'), @('it-IT', 'Italienisch (Italien)', '0410:00000410'),
        @('nl-NL', 'Niederlaendisch (Niederlande)', '0413:00020409'), @('nl-BE', 'Niederlaendisch (Belgien)', '0813:00000813'),
        @('pt-PT', 'Portugiesisch (Portugal)', '0816:00000816'), @('pt-BR', 'Portugiesisch (Brasilien)', '0416:00000416'),
        @('pl-PL', 'Polnisch (Polen)', '0415:00000415'), @('cs-CZ', 'Tschechisch (Tschechien)', '0405:00000405'), @('sk-SK', 'Slowakisch (Slowakei)', '041B:0000041B'),
        @('hu-HU', 'Ungarisch (Ungarn)', '040E:0000040E'), @('ro-RO', 'Rumaenisch (Rumaenien)', '0418:00000418'), @('bg-BG', 'Bulgarisch (Bulgarien)', '0402:00000402'),
        @('hr-HR', 'Kroatisch (Kroatien)', '041A:0000041A'), @('sl-SI', 'Slowenisch (Slowenien)', '0424:00000424'), @('el-GR', 'Griechisch (Griechenland)', '0408:00000408'),
        @('da-DK', 'Daenisch (Daenemark)', '0406:00000406'), @('sv-SE', 'Schwedisch (Schweden)', '041D:0000041D'), @('nb-NO', 'Norwegisch Bokmal (Norwegen)', '0414:00000414'),
        @('fi-FI', 'Finnisch (Finnland)', '040B:0000040B'), @('tr-TR', 'Tuerkisch (Tuerkei)', '041F:0000041F'),
        @('ru-RU', 'Russisch (Russland)', '0419:00000419'), @('uk-UA', 'Ukrainisch (Ukraine)', '0422:00000422'),
        @('ja-JP', 'Japanisch (Japan)', '0411:00000411'), @('ko-KR', 'Koreanisch (Korea)', '0412:00000412'),
        @('zh-CN', 'Chinesisch vereinfacht (China)', '0804:00000804'), @('zh-TW', 'Chinesisch traditionell (Taiwan)', '0404:00000404'),
        @('ar-SA', 'Arabisch (Saudi-Arabien)', '0401:00000401'), @('he-IL', 'Hebraeisch (Israel)', '040D:0000040D')
    )
    foreach ($r in $rows) { [pscustomobject]@{ Tag = $r[0]; Name = $r[1]; Keyboard = $r[2] } }
}

function ConvertTo-LanguageTag {
    # "de-de" -> "de-DE", "sr-latn-rs" -> "sr-Latn-RS", "zh-cn" -> "zh-CN"
    param([Parameter(Mandatory)][string]$Value)
    $parts = $Value.Split('-')
    $out = @()
    for ($i = 0; $i -lt $parts.Count; $i++) {
        $p = $parts[$i]
        if ($i -eq 0) { $out += $p.ToLowerInvariant() }
        elseif ($p.Length -eq 4 -and $p -match '^[A-Za-z]+$') { $out += ($p.Substring(0, 1).ToUpperInvariant() + $p.Substring(1).ToLowerInvariant()) }
        else { $out += $p.ToUpperInvariant() }
    }
    $out -join '-'
}

function Get-LanguageSourceFiles {
    # Liest aus Dateinamen der Languages-and-Optional-Features-Quelle, welche Sprachpakete und FoDs vorhanden sind (rein, testbar).
    # Erwartetes Namensschema: Microsoft-Windows-Client-Language-Pack_<arch>_<sprache>.cab und
    # Microsoft-Windows-LanguageFeatures-<Feature>-<sprache>-Package~...cab [unverifiziert: gegen echte Sprach-ISO bestaetigen].
    param([AllowEmptyCollection()][string[]]$FileNames = @(), [string]$Architecture = 'amd64')
    $archShort = $(if ($Architecture -eq 'amd64') { 'x64' } else { $Architecture })
    $langs = @{}; $fods = @{}
    foreach ($n in $FileNames) {
        $m = [regex]::Match($n, '^Microsoft-Windows-Client-Language-Pack_(?<arch>[A-Za-z0-9]+)_(?<lang>[A-Za-z]{2,3}(?:-[A-Za-z0-9]+)+)\.cab$')
        if ($m.Success) { if ($m.Groups['arch'].Value -ieq $archShort) { $langs[(ConvertTo-LanguageTag $m.Groups['lang'].Value)] = $true }; continue }
        $f = [regex]::Match($n, '^Microsoft-Windows-LanguageFeatures-(?<feat>[A-Za-z]+)-(?<lang>[A-Za-z]{2,3}(?:-[A-Za-z0-9]+)+)-Package')
        if ($f.Success -and $n -match "(?i)$([regex]::Escape($Architecture))|$([regex]::Escape($archShort))") {
            $tag = ConvertTo-LanguageTag $f.Groups['lang'].Value
            if (-not $fods.ContainsKey($tag)) { $fods[$tag] = @() }
            if ($fods[$tag] -notcontains $f.Groups['feat'].Value) { $fods[$tag] += $f.Groups['feat'].Value }
        }
    }
    [pscustomobject]@{ Languages = @($langs.Keys | Sort-Object); Fods = $fods }
}

function Get-LanguageSource {
    # Ordner oder ISO einlesen. Eine ISO wird nur kurz schreibgeschuetzt eingehaengt und danach wieder ausgehaengt.
    param([Parameter(Mandatory)][string]$Path, [string]$Architecture = 'amd64')
    if (-not (Test-Path -LiteralPath $Path)) { throw "Nicht gefunden: $Path" }
    $mounted = $false; $root = $Path
    if (-not (Test-Path -LiteralPath $Path -PathType Container)) {
        if ([System.IO.Path]::GetExtension($Path) -ine '.iso') { throw "Weder Ordner noch ISO-Datei: $Path" }
        $root = Mount-WinImagerIso -IsoPath $Path; $mounted = $true
    }
    try {
        $names = @(Get-ChildItem -LiteralPath $root -Recurse -File -Filter '*.cab' -ErrorAction SilentlyContinue | ForEach-Object { $_.Name })
        Get-LanguageSourceFiles -FileNames $names -Architecture $Architecture
    }
    finally { if ($mounted) { Dismount-WinImagerIso -IsoPath $Path } }
}

function Get-LanguageChoices {
    # Auswahlliste fuer die Oberflaeche. Mit -Available (Tags aus der ISO): nur diese; sonst gaengige Sprachen (Pruefung erst beim Build).
    param([AllowEmptyCollection()][string[]]$Available = @(), [string[]]$Include = @())
    $cat = @(Get-LanguageCatalog)
    $tags = @($Available) + @($Include) | Where-Object { $_ } | Select-Object -Unique
    $list = @()
    if (@($Available).Count -gt 0) {
        foreach ($t in ($tags | Sort-Object)) {
            $c = $cat | Where-Object { $_.Tag -ieq $t } | Select-Object -First 1
            $list += [pscustomobject]@{ Tag = $t; Name = $(if ($c) { $c.Name } else { $t }); Keyboard = $(if ($c) { $c.Keyboard } else { '' }); InSource = (@($Available) -contains $t) }
        }
    }
    else {
        foreach ($c in $cat) { $list += [pscustomobject]@{ Tag = $c.Tag; Name = $c.Name; Keyboard = $c.Keyboard; InSource = $null } }
        foreach ($t in @($Include)) { if ($t -and -not ($list | Where-Object { $_.Tag -ieq $t })) { $list += [pscustomobject]@{ Tag = $t; Name = $t; Keyboard = ''; InSource = $null } } }
    }
    foreach ($l in $list) { $l | Add-Member -NotePropertyName Text -NotePropertyValue ('{0}   [{1}]' -f $l.Name, $l.Tag) -PassThru }
}

function Get-TimeZoneChoices {
    # Zeitzonen mit Windows-ID (wie DISM /Set-TimeZone sie erwartet); Anzeige mit Klartext. Ohne Windows: kleine feste Liste.
    $zones = @()
    try { $zones = @([System.TimeZoneInfo]::GetSystemTimeZones() | ForEach-Object { [pscustomobject]@{ Id = $_.Id; Text = ('{0}   [{1}]' -f $_.DisplayName, $_.Id) } }) } catch { Write-Verbose "Zeitzonen nicht lesbar: $_" }
    if ($zones.Count -eq 0 -or -not ($zones | Where-Object { $_.Id -eq 'W. Europe Standard Time' })) {
        $zones = @(
            [pscustomobject]@{ Id = 'W. Europe Standard Time'; Text = '(UTC+01:00) Amsterdam, Berlin, Bern, Rom, Stockholm, Wien   [W. Europe Standard Time]' },
            [pscustomobject]@{ Id = 'GMT Standard Time'; Text = '(UTC+00:00) Dublin, Edinburgh, Lissabon, London   [GMT Standard Time]' },
            [pscustomobject]@{ Id = 'Central Europe Standard Time'; Text = '(UTC+01:00) Belgrad, Bratislava, Budapest, Ljubljana, Prag   [Central Europe Standard Time]' },
            [pscustomobject]@{ Id = 'Romance Standard Time'; Text = '(UTC+01:00) Bruessel, Kopenhagen, Madrid, Paris   [Romance Standard Time]' },
            [pscustomobject]@{ Id = 'E. Europe Standard Time'; Text = '(UTC+02:00) Chisinau   [E. Europe Standard Time]' },
            [pscustomobject]@{ Id = 'FLE Standard Time'; Text = '(UTC+02:00) Helsinki, Kiew, Riga, Sofia, Tallinn, Vilnius   [FLE Standard Time]' },
            [pscustomobject]@{ Id = 'Turkey Standard Time'; Text = '(UTC+03:00) Istanbul   [Turkey Standard Time]' },
            [pscustomobject]@{ Id = 'Eastern Standard Time'; Text = '(UTC-05:00) Ostkueste (USA und Kanada)   [Eastern Standard Time]' },
            [pscustomobject]@{ Id = 'Pacific Standard Time'; Text = '(UTC-08:00) Pazifikkueste (USA und Kanada)   [Pacific Standard Time]' }
        )
    }
    $zones
}

function Get-StandardFodNames { @('Basic', 'OCR', 'Handwriting', 'TextToSpeech', 'Speech') }
