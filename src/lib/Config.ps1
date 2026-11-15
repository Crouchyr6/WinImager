# Konfiguration: Defaults, Laden/Speichern (JSON), Zusammenfuehren, Validierung.
# Die Konfiguration enthaelt bewusst KEINE Zugangsdaten und keine Agent-Inhalte,
# nur Dateipfade und Optionen.

$script:ReservedAccountNames = @('administrator', 'administrators', 'guest', 'defaultaccount', 'system', 'wdagutilityaccount', 'krbtgt', 'admin', 'root')

function Get-WinImagerDefaultConfig {
    [ordered]@{
        schemaVersion = 2
        paths         = [ordered]@{ workDir = 'work'; outputDir = 'output'; logDir = 'logs'; adkRoot = 'auto' }
        prerequisites = [ordered]@{ allowBuildMismatch = $false }   # nur wenn ADK/LP-Build nachweislich kompatibel ist (Warnung statt Abbruch)
        source        = [ordered]@{
            isoPath           = 'input/iso/Win11_DE_x64.iso'
            edition           = 'Windows 11 Pro'
            minFreeGb         = 60
            autoDetect        = $false   # true: Windows- und Sprach-/FoD-ISO automatisch erkennen und isoPath/lpFodIsoPath ersetzen (Build und GUI)
            autoDetectFolders = @()      # Suchordner; leer = input/iso und input/langpack (die Ordner der konfigurierten ISOs zaehlen immer mit)
        }
        languages     = [ordered]@{
            base         = 'de-DE'
            additional   = @('en-US')
            inputLocale  = '0407:00000407'
            timeZone     = 'W. Europe Standard Time'
            lpFodIsoPath = 'input/langpack/LanguagesAndOptionalFeatures.iso'
            fods         = @('Basic', 'OCR', 'Handwriting', 'TextToSpeech', 'Speech')
        }
        updates       = [ordered]@{
            folder         = 'input/updates'
            items          = @()
            requireLcu     = $true       # Build bricht ab, wenn kein kumulatives Update beschafft/integriert wurde
            resetBase      = $true
            applyToBootWim = $true
            updateWinRe    = $true
            catalog        = [ordered]@{
                enabled      = $true
                osVersion    = '25H2'
                architecture = 'x64'
                includeLcu   = $true
                includeNet   = $true
                includeSafeOs = $true
                allowPreview = $false
                extraQueries = @()
            }
        }
        drivers       = [ordered]@{
            root             = 'input/drivers'
            models           = @()
            winpeStoragePack = ''
            onNoMatch        = 'prompt'
            # Nur die wichtigsten Treiber ins Image (Speicher, Netzwerk, Chipsatz); alles weitere uebernimmt Dell Command Update nach der Installation.
            essentialOnly    = $true
            essentialClasses = @('SCSIAdapter', 'HDC', 'Net', 'System')   # INF-Klassen (SCSIAdapter = RAID/VMD/NVMe, HDC = SATA/IDE, Net = LAN/WLAN, System = Chipsatz)
            dell             = [ordered]@{
                autoUpdate = $false        # beim Build Modelle mit dellSystemId auf das neueste Dell-Paket pruefen/aktualisieren
                winpeAuto  = $true         # WinPE-11-Speichertreiber automatisch laden, wenn winpeStoragePack leer ist
                osCode     = 'Windows11'   # Windows11 oder Windows10 (Fallback, falls es kein Windows-11-Paket gibt)
                cacheHours = 24            # Katalog-Cache
            }
        }
        software      = [ordered]@{
            # Vorinstallierte Programme; Reihenfolge = Installationsreihenfolge. Agent ist nur ein Eintrag.
            items = @(
                [ordered]@{
                    name = 'Beispiel-Agent'; enabled = $true; installer = 'input/software/Agent/SetupClient.exe'
                    files = @('input/software/Agent/agent-init.dat'); args = '/S'; type = 'exe'
                    successCodes = @(0, 3010, 1641); detectService = 'Beispiel-Agent'; timeoutMin = 15; deleteStagingAfterInstall = $true
                }
            )
        }
        apps          = [ordered]@{ remove = @() }
        features      = [ordered]@{ enable = @(); disable = @(); removePayload = $false; failOnUnknown = $true }
        capabilities  = [ordered]@{ remove = @(); add = @() }
        oobe          = [ordered]@{ hideEula = $true; hideNetwork = $true; hideAccount = $true; hidePrivacy = $true }
        account       = [ordered]@{
            name           = 'WinImagerSetup'
            passwordSource = 'random-at-install'
            autoLogonCount = 3
            cleanup        = [ordered]@{ mode = 'task-on-join'; action = 'remove' }
        }
        productKey    = [ordered]@{ mode = 'generic-pro' }
        disk          = [ordered]@{ target = 'auto-internal'; layout = 'gpt-uefi'; efiMb = 260; recoveryMb = 1000; minDiskGb = 60 }
        safety        = [ordered]@{ confirmationMode = 'type-serial-suffix' }
        settings      = Get-ImageSettingsDefaults
        smokeTest     = [ordered]@{
            enabled           = $false   # nach dem Build: Test-ISO in Hyper-V (Gen 2) booten und das Ergebnis auswerten
            required          = $false   # true: ohne verwendbares Hyper-V gilt der Build als nicht abgenommen (Exitcode 3)
            memoryGB          = 8
            diskGB            = 100
            cpuCount          = 4
            switchName        = ''
            installTimeoutMin = 120
            keepVm            = $false
        }
        iso           = [ordered]@{ label = 'WINIMAGER_W11'; splitWim = 'auto'; splitSizeMb = 3800; fileSystem = 'UDF'; recompressWim = $true }
        phase2        = [ordered]@{
            enabled = $false     # true: Domaenen-Join waehrend des Setups (mode = domain); Zugangsdaten werden nie konfiguriert, sondern in der WinPE abgefragt
            mode    = 'none'     # none | domain | entra (entra ist per Unattend nicht moeglich und nicht umgesetzt)
            domain  = [ordered]@{
                name               = ''          # DNS-Name der Domaene, z. B. corp.example.com
                ou                 = ''          # optional: Ziel-OU (Distinguished Name), z. B. OU=Clients,DC=corp,DC=example,DC=com
                computerNameMode   = 'windows'   # windows = Windows vergibt den Namen | serial = Praefix + Seriennummer (max. 15 Zeichen)
                computerNamePrefix = ''          # optional, nur bei serial (max. 10 Zeichen: Buchstaben, Ziffern, -)
            }
        }
        logging       = [ordered]@{ level = 'Info'; keepBuilds = 10 }
    }
}

function ConvertTo-HashtableDeep {
    param($InputObject)
    if ($null -eq $InputObject) { return $null }
    if ($InputObject -is [System.Collections.IDictionary]) {
        $h = [ordered]@{}
        foreach ($k in $InputObject.Keys) { $h[$k] = ConvertTo-HashtableDeep $InputObject[$k] }
        return $h
    }
    if ($InputObject -is [pscustomobject]) {
        $h = [ordered]@{}
        foreach ($p in $InputObject.PSObject.Properties) { $h[$p.Name] = ConvertTo-HashtableDeep $p.Value }
        return $h
    }
    if ($InputObject -is [string]) { return $InputObject }
    if ($InputObject -is [System.Collections.IEnumerable]) {
        $list = @()
        foreach ($i in $InputObject) { $list += , (ConvertTo-HashtableDeep $i) }
        return , $list
    }
    $InputObject
}

function Merge-WinImagerConfig {
    # Nutzerwerte ueberschreiben Defaults; Arrays werden komplett ersetzt.
    param($Defaults, $User)
    $result = [ordered]@{}
    foreach ($k in $Defaults.Keys) { $result[$k] = $Defaults[$k] }
    foreach ($k in $User.Keys) {
        if ($result.Contains($k) -and ($result[$k] -is [System.Collections.IDictionary]) -and ($User[$k] -is [System.Collections.IDictionary])) {
            $result[$k] = Merge-WinImagerConfig -Defaults $result[$k] -User $User[$k]
        }
        else { $result[$k] = $User[$k] }
    }
    $result
}

function Read-WinImagerConfig {
    param([Parameter(Mandatory)][string]$Path, [switch]$DefaultsOnly)
    $defaults = Get-WinImagerDefaultConfig
    if ($DefaultsOnly -or -not (Test-Path -LiteralPath $Path)) { return $defaults }
    $raw = Get-Content -LiteralPath $Path -Raw -Encoding UTF8
    $user = ConvertTo-HashtableDeep (ConvertFrom-Json -InputObject $raw)
    $user = Convert-LegacyAgentConfig -User $user   # schemaVersion 1 (Abschnitt agent) -> software.items
    Merge-WinImagerConfig -Defaults $defaults -User $user
}

function Save-WinImagerConfig {
    param([Parameter(Mandatory)]$Config, [Parameter(Mandatory)][string]$Path)
    $dir = Split-Path -Parent $Path
    if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $json = ConvertTo-Json -InputObject $Config -Depth 12
    Set-Content -LiteralPath $Path -Value $json -Encoding UTF8
}

function Resolve-WinImagerPath {
    # Relative Pfade beziehen sich auf die Projektwurzel.
    param([string]$Path, [string]$Root)
    if (-not $Path) { return $Path }
    if ([System.IO.Path]::IsPathRooted($Path)) { return $Path }
    if (-not $Root) { $Root = Get-WinImagerRoot }
    [System.IO.Path]::GetFullPath((Join-Path $Root $Path))
}

function Test-DomainName {
    # DNS-Name einer Domaene (mind. zwei Labels, z. B. corp.example.com); rein.
    param([string]$Name)
    [bool]($Name -match '^(?=.{3,253}$)([A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)+[A-Za-z]{2,63}$')
}

function Test-DistinguishedName {
    # Distinguished Name aus OU=/CN=/DC=-Teilen (Komma in Werten mit \ maskiert); rein.
    param([string]$Name)
    [bool]($Name -match '^(?i:(OU|CN|DC))=(?:[^,\\]|\\.)+(?:,(?i:(OU|CN|DC))=(?:[^,\\]|\\.)+)*$')
}

function Test-WinImagerConfig {
    # Gibt eine Liste deutscher Fehlermeldungen zurueck (leer = gueltig).
    param([Parameter(Mandatory)]$Config)
    $e = New-Object System.Collections.Generic.List[string]
    $defaults = Get-WinImagerDefaultConfig

    foreach ($k in $Config.Keys) {
        if (-not $defaults.Contains($k)) { $e.Add("Unbekannter Abschnitt '$k'.") }
        elseif ($defaults[$k] -is [System.Collections.IDictionary] -and $Config[$k] -is [System.Collections.IDictionary]) {
            foreach ($k2 in $Config[$k].Keys) {
                if (-not $defaults[$k].Contains($k2)) { $e.Add("Unbekannter Schluessel '$k.$k2'.") }
            }
        }
    }
    function Assert-In($path, $val, $allowed) { if ($allowed -notcontains $val) { $e.Add("$path muss einer von [$($allowed -join ', ')] sein (ist '$val').") } }
    function Assert-Range($path, $val, $min, $max) {
        $n = 0
        if (-not [int]::TryParse([string]$val, [ref]$n) -or $n -lt $min -or $n -gt $max) { $e.Add("$path muss eine Zahl zwischen $min und $max sein (ist '$val').") }
    }
    function Assert-Match($path, $val, $rx, $hint) { if (-not ([string]$val -match $rx)) { $e.Add("$path ungueltig ($hint): '$val'.") } }

    if ($Config.schemaVersion -ne 2) { $e.Add("schemaVersion muss 2 sein.") }

    # Pfade / Quelle
    if (-not $Config.source.isoPath) { $e.Add('source.isoPath fehlt.') }
    if ($Config.source.autoDetect -isnot [bool]) { $e.Add("source.autoDetect muss true oder false sein (ist '$($Config.source.autoDetect)').") }
    foreach ($f in @($Config.source.autoDetectFolders)) { if (-not ([string]$f).Trim()) { $e.Add('source.autoDetectFolders: leerer Eintrag.') } }
    if (-not $Config.source.edition) { $e.Add('source.edition fehlt.') }
    Assert-Range 'source.minFreeGb' $Config.source.minFreeGb 1 5000

    # Sprachen
    $langRx = '^[a-z]{2,3}-[A-Z]{2}$'
    Assert-Match 'languages.base' $Config.languages.base $langRx 'z. B. de-DE'
    foreach ($l in @($Config.languages.additional)) { Assert-Match 'languages.additional' $l $langRx 'z. B. en-US' }
    if (@($Config.languages.additional) -contains $Config.languages.base) { $e.Add('languages.additional darf die Basissprache nicht enthalten.') }
    Assert-Match 'languages.inputLocale' $Config.languages.inputLocale '^[0-9A-Fa-f]{4}:[0-9A-Fa-f]{8}$' 'z. B. 0407:00000407'
    if (-not $Config.languages.timeZone) { $e.Add('languages.timeZone fehlt.') }
    if (-not $Config.languages.lpFodIsoPath) { $e.Add('languages.lpFodIsoPath fehlt.') }

    # Updates
    $kinds = @('SSU', 'LCU', 'NET', 'SafeOS', 'Other')
    foreach ($it in @($Config.updates.items)) {
        if (-not $it.file) { $e.Add('updates.items: Eintrag ohne file.') }
        if ($it.kind) { Assert-In 'updates.items.kind' $it.kind $kinds }
        else { $e.Add("updates.items: Eintrag '$($it.file)' ohne kind.") }
    }
    $cat = $Config.updates.catalog
    Assert-Match 'updates.catalog.osVersion' $cat.osVersion '^[0-9]{2}H[12]$' 'z. B. 25H2'
    Assert-In 'updates.catalog.architecture' $cat.architecture @('x64', 'arm64')
    foreach ($q in @($cat.extraQueries)) {
        if (-not $q.query) { $e.Add('updates.catalog.extraQueries: Eintrag ohne query.') }
        if ($q.kind) { Assert-In 'updates.catalog.extraQueries.kind' $q.kind $kinds } else { $e.Add('updates.catalog.extraQueries: Eintrag ohne kind.') }
    }

    # Treiber
    Assert-In 'drivers.onNoMatch' $Config.drivers.onNoMatch @('prompt', 'continue', 'abort')
    if ($Config.drivers.essentialOnly -and @($Config.drivers.essentialClasses).Count -eq 0) { $e.Add('drivers.essentialClasses darf nicht leer sein, wenn essentialOnly aktiv ist.') }
    foreach ($cl in @($Config.drivers.essentialClasses)) { if ([string]$cl -notmatch '^[A-Za-z0-9_-]{2,40}$') { $e.Add("drivers.essentialClasses: '$cl' ist keine gueltige INF-Klasse.") } }
    Assert-In 'drivers.dell.osCode' $Config.drivers.dell.osCode @('Windows11', 'Windows10')
    Assert-Range 'drivers.dell.cacheHours' $Config.drivers.dell.cacheHours 1 720
    $ids = @{}
    foreach ($m in @($Config.drivers.models)) {
        if ($m.id -notmatch '^[A-Za-z0-9._-]+$') { $e.Add("drivers.models: id '$($m.id)' ungueltig (nur Buchstaben, Ziffern, . _ -).") }
        elseif ($ids.ContainsKey($m.id.ToLower())) { $e.Add("drivers.models: id '$($m.id)' doppelt.") }
        else { $ids[$m.id.ToLower()] = $true }
        if (-not $m.match -or @($m.match).Count -eq 0) { $e.Add("drivers.models: '$($m.id)' braucht mindestens ein match-Muster.") }
        if (-not $m.path) { $e.Add("drivers.models: '$($m.id)' ohne path.") }
        if ($m.Contains('scope') -and @('', 'all', 'essential') -notcontains [string]$m['scope']) { $e.Add("drivers.models: '$($m.id)' scope muss leer, 'all' oder 'essential' sein.") }
        if ($m.Contains('dellSystemId') -and $m['dellSystemId'] -and ([string]$m['dellSystemId'] -notmatch '^[0-9A-Fa-f]{4}$')) { $e.Add("drivers.models: '$($m.id)' dellSystemId muss 4 Hex-Zeichen haben (z. B. 0CB5).") }
    }

    # Vorinstallierte Programme (nur Pfade/Argumente, keine Inhalte)
    foreach ($m in @(Test-SoftwareItems -Items @($Config.software.items))) { $e.Add($m) }

    # Windows-Apps, Features, Capabilities
    foreach ($p in @($Config.apps.remove)) { if (-not ([string]$p).Trim()) { $e.Add('apps.remove enthaelt einen leeren Eintrag.') } }
    foreach ($d in @(Test-FeatureLists -Enable @($Config.features.enable) -Disable @($Config.features.disable))) { $e.Add("features: '$d' steht in enable und disable.") }
    foreach ($d in @(Test-FeatureLists -Enable @($Config.capabilities.add) -Disable @($Config.capabilities.remove))) { $e.Add("capabilities: '$d' steht in add und remove.") }

    # Konto
    Assert-Match 'account.name' $Config.account.name '^[A-Za-z0-9_-]{1,20}$' '1-20 Zeichen A-Z a-z 0-9 _ -'
    if ($script:ReservedAccountNames -contains ([string]$Config.account.name).ToLower()) { $e.Add("account.name '$($Config.account.name)' ist reserviert.") }
    Assert-In 'account.passwordSource' $Config.account.passwordSource @('random-at-install', 'prompt-at-install')
    Assert-Range 'account.autoLogonCount' $Config.account.autoLogonCount 1 99
    Assert-In 'account.cleanup.mode' $Config.account.cleanup.mode @('task-on-join', 'manual-script', 'none')
    Assert-In 'account.cleanup.action' $Config.account.cleanup.action @('remove', 'disable')
    Assert-In 'productKey.mode' $Config.productKey.mode @('none', 'generic-pro')

    # Datentraeger / Sicherheit
    Assert-In 'disk.target' $Config.disk.target @('auto-internal')
    Assert-In 'disk.layout' $Config.disk.layout @('gpt-uefi')
    Assert-Range 'disk.efiMb' $Config.disk.efiMb 100 1024
    Assert-Range 'disk.recoveryMb' $Config.disk.recoveryMb 500 4096
    Assert-Range 'disk.minDiskGb' $Config.disk.minDiskGb 32 4096
    if ($Config.safety.Contains('confirmWipe')) { $e.Add('safety.confirmWipe wird nicht mehr unterstuetzt: die Sicherheitsabfrage vor dem Loeschen ist immer aktiv. Schluessel entfernen.') }
    Assert-In 'safety.confirmationMode' $Config.safety.confirmationMode @('type-serial-suffix', 'type-word')

    # Weitere Image-Einstellungen und Smoke-Test
    foreach ($m in @(Test-ImageSettings -Config $Config)) { $e.Add($m) }
    Assert-Range 'smokeTest.memoryGB' $Config.smokeTest.memoryGB 2 256
    Assert-Range 'smokeTest.diskGB' $Config.smokeTest.diskGB 64 4096
    Assert-Range 'smokeTest.cpuCount' $Config.smokeTest.cpuCount 1 64
    Assert-Range 'smokeTest.installTimeoutMin' $Config.smokeTest.installTimeoutMin 20 600
    if ($Config.smokeTest.switchName -and [string]$Config.smokeTest.switchName -notmatch '^[\w .-]{1,64}$') { $e.Add("smokeTest.switchName enthaelt unzulaessige Zeichen.") }

    # ISO
    Assert-Match 'iso.label' $Config.iso.label '^[A-Za-z0-9_]{1,32}$' '1-32 Zeichen A-Z a-z 0-9 _'
    Assert-In 'iso.splitWim' $Config.iso.splitWim @('auto', 'always', 'never')
    Assert-Range 'iso.splitSizeMb' $Config.iso.splitSizeMb 1000 4000
    Assert-In 'iso.fileSystem' $Config.iso.fileSystem @('UDF')

    # Phase 2: Domaenen-Join (manuell ein-/ausschaltbar)
    if ($Config.phase2.enabled -isnot [bool]) { $e.Add("phase2.enabled muss true oder false sein (ist '$($Config.phase2.enabled)').") }
    Assert-In 'phase2.mode' $Config.phase2.mode @('none', 'domain', 'entra')
    if ($Config.phase2.domain -isnot [System.Collections.IDictionary]) { $e.Add('phase2.domain muss ein Objekt sein.') }
    foreach ($k in @(if ($Config.phase2.domain -is [System.Collections.IDictionary]) { $Config.phase2.domain.Keys })) {
        if (-not $defaults.phase2.domain.Contains($k)) { $e.Add("Unbekannter Schluessel 'phase2.domain.$k' (Zugangsdaten gehoeren nicht in die Konfiguration; sie werden in der WinPE abgefragt).") }
    }
    Assert-In 'phase2.domain.computerNameMode' $Config.phase2.domain.computerNameMode @('windows', 'serial')
    if ($Config.phase2.domain.computerNamePrefix) { Assert-Match 'phase2.domain.computerNamePrefix' $Config.phase2.domain.computerNamePrefix '^[A-Za-z0-9-]{1,10}$' 'max. 10 Zeichen: Buchstaben, Ziffern, -' }
    if ($Config.phase2.enabled) {
        switch ([string]$Config.phase2.mode) {
            'domain' {
                if (-not (Test-DomainName -Name ([string]$Config.phase2.domain.name))) { $e.Add("phase2.domain.name ungueltig (DNS-Name wie corp.example.com erwartet): '$($Config.phase2.domain.name)'.") }
                if ($Config.phase2.domain.ou -and -not (Test-DistinguishedName -Name ([string]$Config.phase2.domain.ou))) { $e.Add("phase2.domain.ou ungueltig (Distinguished Name wie OU=Clients,DC=corp,DC=example,DC=com erwartet): '$($Config.phase2.domain.ou)'.") }
            }
            'entra' { $e.Add('phase2.mode=entra: Entra-Join ist per Unattend nicht moeglich und nicht umgesetzt. Bitte domain waehlen oder phase2.enabled ausschalten.') }
            default { $e.Add('phase2.enabled ist gesetzt, aber phase2.mode ist none. Bitte phase2.mode=domain waehlen oder phase2.enabled ausschalten.') }
        }
    }

    Assert-In 'logging.level' $Config.logging.level @('Debug', 'Info', 'Warn', 'Error')
    Assert-Range 'logging.keepBuilds' $Config.logging.keepBuilds 1 1000

    # Ohne Komma-Trick: Aufrufer verwenden @(Test-WinImagerConfig ...)
    $e.ToArray()
}
