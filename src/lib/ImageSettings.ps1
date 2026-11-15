# Weitere Einstellungen im Image: Registry/Richtlinien (Datenschutz, Telemetrie, Edge), Standard-Apps, Startmenue-Layout,
# BitLocker-Vorbereitung (nur Richtlinien, es wird NICHT verschluesselt) und Energieeinstellungen (laufen beim ersten Start).
# Der Plan (Get-ImageRegistryPlan, Get-PowerCommandPlan) ist rein und testbar; das Anwenden laedt die Registry-Hives des
# gemounteten Images (SOFTWARE, SYSTEM, Default-Benutzer) und entlaedt sie danach wieder.
# Alle Standardwerte sind "unveraendert": ohne Konfiguration aendert dieses Modul nichts.
# Hinweis: Welche Richtlinie in welcher Windows-Edition wirkt, haengt von Edition/Build ab [pruefen: Microsoft Learn Policy-CSP]. Datenschutz-/
# Telemetrie-Einstellungen sollten vor dem Einsatz mit Datenschutz/Betriebsrat abgestimmt werden (keine Rechtsberatung).

$script:HiveFiles = [ordered]@{ SOFTWARE = 'Windows\System32\config\SOFTWARE'; SYSTEM = 'Windows\System32\config\SYSTEM'; DEFAULT = 'Users\Default\NTUSER.DAT' }
$script:TelemetryLevels = [ordered]@{ security = 0; basic = 1; enhanced = 2; full = 3 }
$script:PowerSchemes = [ordered]@{ balanced = 'SCHEME_BALANCED'; highPerformance = 'SCHEME_MIN'; powerSaver = 'SCHEME_MAX' }
$script:PowerSchemeGuids = [ordered]@{ balanced = '381b4222-f694-41f0-9685-ff5bb260df2e'; highPerformance = '8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c'; powerSaver = 'a1841308-3541-4fab-bc81-f71556f20b4a' }
$script:LidActions = [ordered]@{ nothing = 0; sleep = 1; hibernate = 2; shutdown = 3 }
$script:RegistryKinds = @('DWord', 'QWord', 'String', 'ExpandString')
$script:RegistrySecretPattern = '(?i)(passw|passwd|pwd|secret|token|credential|api[-_]?key|private[-_]?key|license[-_]?key|connectionstring)'

function Get-ImageSettingsDefaults {
    [ordered]@{
        privacy     = [ordered]@{
            disableAdvertisingId       = $false
            disableTailoredExperiences = $false
            disableActivityHistory     = $false
            disableLocation            = $false
            disableWebSearch           = $false
            disableConsumerContent     = $false
            disableCopilot             = $false
            disableRecall              = $false
            disableWidgets             = $false
            disableOneDriveSync        = $false
        }
        telemetry   = [ordered]@{ level = 'unchanged'; disableFeedbackNotifications = $false }
        edge        = [ordered]@{ enabled = $false; homepage = ''; newTabPage = ''; startupMode = 'unchanged'; showHomeButton = $false; hideFirstRun = $false }
        defaultApps = [ordered]@{ associationsFile = ''; associations = @() }
        startMenu   = [ordered]@{ layoutFile = ''; taskbarLayoutFile = '' }
        bitlocker   = [ordered]@{ prepare = $false; encryptionMethod = 'XtsAes256'; preventAutoDeviceEncryption = $false }
        power       = [ordered]@{ enabled = $false; scheme = 'unchanged'; monitorTimeoutMin = -1; sleepTimeoutMin = -1; hibernate = 'unchanged'; fastStartup = 'unchanged'; lidCloseAction = 'unchanged' }
        registry    = @()
    }
}

function Add-PlanEntry {
    param([System.Collections.Generic.List[object]]$Plan, [string]$Hive, [string]$Path, [string]$Name, [string]$Kind, $Value, [string]$Source)
    $online = ''
    if ($Hive -eq 'SOFTWARE') { $online = 'HKLM:\SOFTWARE\' + $Path }
    elseif ($Hive -eq 'SYSTEM') { $online = 'HKLM:\SYSTEM\' + ($Path -replace '^ControlSet001', 'CurrentControlSet') }
    $Plan.Add([pscustomobject]@{ Hive = $Hive; Path = $Path; Name = $Name; Kind = $Kind; Value = $Value; Source = $Source; OnlineKey = $online })
}

function Get-ImageRegistryPlan {
    # Liste der Registry-Werte, die ins Image geschrieben werden (rein). Hive: SOFTWARE | SYSTEM | DEFAULT (Default-Benutzer, gilt fuer neue Profile).
    param([Parameter(Mandatory)]$Settings)
    $p = New-Object System.Collections.Generic.List[object]
    $pr = $Settings.privacy
    $pol = 'Policies\Microsoft\Windows'
    if ($pr.disableAdvertisingId) { Add-PlanEntry $p SOFTWARE "$pol\AdvertisingInfo" DisabledByGroupPolicy DWord 1 'privacy.disableAdvertisingId' }
    if ($pr.disableTailoredExperiences) { Add-PlanEntry $p DEFAULT 'Software\Policies\Microsoft\Windows\CloudContent' DisableTailoredExperiencesWithDiagnosticData DWord 1 'privacy.disableTailoredExperiences' }
    if ($pr.disableActivityHistory) {
        foreach ($n in 'EnableActivityFeed', 'PublishUserActivities', 'UploadUserActivities') { Add-PlanEntry $p SOFTWARE "$pol\System" $n DWord 0 'privacy.disableActivityHistory' }
    }
    if ($pr.disableLocation) { Add-PlanEntry $p SOFTWARE "$pol\LocationAndSensors" DisableLocation DWord 1 'privacy.disableLocation' }
    if ($pr.disableWebSearch) {
        Add-PlanEntry $p SOFTWARE "$pol\Windows Search" DisableWebSearch DWord 1 'privacy.disableWebSearch'
        Add-PlanEntry $p SOFTWARE "$pol\Windows Search" ConnectedSearchUseWeb DWord 0 'privacy.disableWebSearch'
        Add-PlanEntry $p DEFAULT 'Software\Policies\Microsoft\Windows\Explorer' DisableSearchBoxSuggestions DWord 1 'privacy.disableWebSearch'
    }
    if ($pr.disableConsumerContent) {
        Add-PlanEntry $p SOFTWARE "$pol\CloudContent" DisableWindowsConsumerFeatures DWord 1 'privacy.disableConsumerContent'
        Add-PlanEntry $p SOFTWARE "$pol\CloudContent" DisableCloudOptimizedContent DWord 1 'privacy.disableConsumerContent'
        $cdm = 'Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager'
        foreach ($n in 'ContentDeliveryAllowed', 'OemPreInstalledAppsEnabled', 'PreInstalledAppsEnabled', 'SilentInstalledAppsEnabled', 'SoftLandingEnabled', 'SystemPaneSuggestionsEnabled',
            'SubscribedContent-338387Enabled', 'SubscribedContent-338388Enabled', 'SubscribedContent-338389Enabled', 'SubscribedContent-353694Enabled', 'SubscribedContent-353696Enabled', 'SubscribedContent-353698Enabled') {
            Add-PlanEntry $p DEFAULT $cdm $n DWord 0 'privacy.disableConsumerContent'
        }
    }
    if ($pr.disableCopilot) {
        Add-PlanEntry $p SOFTWARE "$pol\WindowsCopilot" TurnOffWindowsCopilot DWord 1 'privacy.disableCopilot'
        Add-PlanEntry $p DEFAULT 'Software\Policies\Microsoft\Windows\WindowsCopilot' TurnOffWindowsCopilot DWord 1 'privacy.disableCopilot'
    }
    if ($pr.disableWidgets) { Add-PlanEntry $p SOFTWARE 'Policies\Microsoft\Dsh' AllowNewsAndInterests DWord 0 'privacy.disableWidgets' }
    if ($pr.disableOneDriveSync) { Add-PlanEntry $p SOFTWARE "$pol\OneDrive" DisableFileSyncNGSC DWord 1 'privacy.disableOneDriveSync' }
    if ($pr.disableRecall) { Add-PlanEntry $p SOFTWARE "$pol\WindowsAI" DisableAIDataAnalysis DWord 1 'privacy.disableRecall' }

    $t = $Settings.telemetry
    if ($t.level -and $t.level -ne 'unchanged' -and $script:TelemetryLevels.Contains([string]$t.level)) {
        Add-PlanEntry $p SOFTWARE "$pol\DataCollection" AllowTelemetry DWord ([int]$script:TelemetryLevels[[string]$t.level]) 'telemetry.level'
    }
    if ($t.disableFeedbackNotifications) { Add-PlanEntry $p SOFTWARE "$pol\DataCollection" DoNotShowFeedbackNotifications DWord 1 'telemetry.disableFeedbackNotifications' }

    $ed = $Settings.edge
    if ($ed.enabled) {
        $ep = 'Policies\Microsoft\Edge'
        if ($ed.homepage) {
            Add-PlanEntry $p SOFTWARE $ep HomepageLocation String ([string]$ed.homepage) 'edge.homepage'
            Add-PlanEntry $p SOFTWARE $ep HomepageIsNewTabPage DWord 0 'edge.homepage'
        }
        if ($ed.newTabPage) { Add-PlanEntry $p SOFTWARE $ep NewTabPageLocation String ([string]$ed.newTabPage) 'edge.newTabPage' }
        if ($ed.showHomeButton) { Add-PlanEntry $p SOFTWARE $ep ShowHomeButton DWord 1 'edge.showHomeButton' }
        if ($ed.hideFirstRun) { Add-PlanEntry $p SOFTWARE $ep HideFirstRunExperience DWord 1 'edge.hideFirstRun' }
        switch ([string]$ed.startupMode) {
            'homepage' {
                if ($ed.homepage) {
                    Add-PlanEntry $p SOFTWARE $ep RestoreOnStartup DWord 4 'edge.startupMode'
                    Add-PlanEntry $p SOFTWARE "$ep\RestoreOnStartupURLs" '1' String ([string]$ed.homepage) 'edge.startupMode'
                }
            }
            'newtab' { Add-PlanEntry $p SOFTWARE $ep RestoreOnStartup DWord 5 'edge.startupMode' }
            'restore' { Add-PlanEntry $p SOFTWARE $ep RestoreOnStartup DWord 1 'edge.startupMode' }
        }
    }

    $bl = $Settings.bitlocker
    if ($bl.prepare) {
        $m = $(if ([string]$bl.encryptionMethod -eq 'XtsAes128') { 6 } else { 7 })
        foreach ($n in 'EncryptionMethodWithXtsOs', 'EncryptionMethodWithXtsFdv', 'EncryptionMethodWithXtsRdv') { Add-PlanEntry $p SOFTWARE 'Policies\Microsoft\FVE' $n DWord $m 'bitlocker.encryptionMethod' }
        if ($bl.preventAutoDeviceEncryption) { Add-PlanEntry $p SYSTEM 'ControlSet001\Control\BitLocker' PreventDeviceEncryption DWord 1 'bitlocker.preventAutoDeviceEncryption' }
    }

    if ($Settings.power.enabled -and [string]$Settings.power.fastStartup -eq 'off') {
        Add-PlanEntry $p SYSTEM 'ControlSet001\Control\Session Manager\Power' HiberbootEnabled DWord 0 'power.fastStartup'
    }

    foreach ($r in @($Settings.registry)) {
        if ($null -eq $r) { continue }
        $res = ConvertTo-RegistryTarget -Hive ([string]$r.hive) -Path ([string]$r.path)
        if (-not $res) { continue }
        $val = $r.value
        if ($r.type -eq 'DWord' -or $r.type -eq 'QWord') { $n = [int64]0; if ([int64]::TryParse(([string]$val).Trim(), [ref]$n)) { $val = $n } }
        Add-PlanEntry $p $res.Hive $res.Path ([string]$r.name) ([string]$r.type) $val 'registry'
    }
    $p.ToArray()   # ohne Komma-Trick: Aufrufer verwenden @(...)
}

function ConvertTo-RegistryTarget {
    # "HKLM" + "SOFTWARE\..." bzw. "SYSTEM\CurrentControlSet\..." und "HKCU" (= Default-Benutzer) -> Hive + Pfad im Offline-Hive; sonst $null
    param([string]$Hive, [string]$Path)
    $pt = $Path.Trim().Trim('\')
    switch ($Hive.Trim().ToUpperInvariant()) {
        'HKLM' {
            if ($pt -match '^(?i)SOFTWARE\\(.+)$') { return [pscustomobject]@{ Hive = 'SOFTWARE'; Path = $Matches[1] } }
            if ($pt -match '^(?i)SYSTEM\\(?:CurrentControlSet|ControlSet001)\\(.+)$') { return [pscustomobject]@{ Hive = 'SYSTEM'; Path = 'ControlSet001\' + $Matches[1] } }
            return $null
        }
        'HKCU' { if ($pt) { return [pscustomobject]@{ Hive = 'DEFAULT'; Path = $pt } } return $null }
        default { return $null }
    }
}

function Get-PowerCommandPlan {
    # powercfg-Aufrufe (je Eintrag eine Argumentliste), die beim ersten Start als SYSTEM laufen (rein)
    param([Parameter(Mandatory)]$Power)
    $c = New-Object System.Collections.Generic.List[object]
    if (-not $Power.enabled) { return @() }
    $s = [string]$Power.scheme
    if ($script:PowerSchemes.Contains($s)) { $c.Add(@('/setactive', $script:PowerSchemes[$s])) }
    $mt = 0; if ([int]::TryParse([string]$Power.monitorTimeoutMin, [ref]$mt) -and $mt -ge 0) { $c.Add(@('/change', 'monitor-timeout-ac', "$mt")); $c.Add(@('/change', 'monitor-timeout-dc', "$mt")) }
    $st = 0; if ([int]::TryParse([string]$Power.sleepTimeoutMin, [ref]$st) -and $st -ge 0) { $c.Add(@('/change', 'standby-timeout-ac', "$st")); $c.Add(@('/change', 'standby-timeout-dc', "$st")) }
    if ([string]$Power.hibernate -eq 'off') { $c.Add(@('/hibernate', 'off')) }
    $la = [string]$Power.lidCloseAction
    if ($script:LidActions.Contains($la)) {
        $v = [string]$script:LidActions[$la]
        $c.Add(@('/setacvalueindex', 'SCHEME_CURRENT', 'SUB_BUTTONS', 'LIDACTION', $v))
        $c.Add(@('/setdcvalueindex', 'SCHEME_CURRENT', 'SUB_BUTTONS', 'LIDACTION', $v))
        $c.Add(@('/setactive', 'SCHEME_CURRENT'))
    }
    $c.ToArray()   # ohne Komma-Trick: Aufrufer verwenden @(...)
}

function ConvertFrom-AssociationLine {
    # ".pdf|AcroExch.Document.DC|Adobe Acrobat" -> Objekt; ungueltig -> $null
    param([string]$Line)
    $parts = @($Line.Split('|') | ForEach-Object { $_.Trim() })
    if ($parts.Count -lt 2 -or -not $parts[0] -or -not $parts[1]) { return $null }
    [pscustomobject]@{ Identifier = $parts[0]; ProgId = $parts[1]; ApplicationName = $(if ($parts.Count -ge 3) { $parts[2] } else { '' }) }
}

function Test-AssociationLine {
    param([string]$Line)
    $a = ConvertFrom-AssociationLine -Line $Line
    if (-not $a) { return $false }
    [bool]($a.Identifier -match '^(\.[A-Za-z0-9_+-]{1,20}|[A-Za-z][A-Za-z0-9+.-]{0,30})$' -and $a.ProgId -match '^[A-Za-z0-9_.+!-]{1,120}$' -and $a.ApplicationName -notmatch '[<>"&]')
}

function New-DefaultAppAssociationsXml {
    # XML fuer DISM /Import-DefaultAppAssociations aus den Zeilen "Endung|ProgId|Anzeigename" (rein)
    param([string[]]$Lines)
    $sb = New-Object System.Text.StringBuilder
    [void]$sb.AppendLine('<?xml version="1.0" encoding="UTF-8"?>')
    [void]$sb.AppendLine('<DefaultAssociations>')
    foreach ($l in @($Lines)) {
        $a = ConvertFrom-AssociationLine -Line $l
        if (-not $a) { continue }
        $x = { param($t) [System.Security.SecurityElement]::Escape($t) }
        $appName = $(if ($a.ApplicationName) { $a.ApplicationName } else { $a.ProgId })   # DISM-Beispiele haben immer einen Anzeigenamen
        [void]$sb.AppendLine(('  <Association Identifier="{0}" ProgId="{1}" ApplicationName="{2}" />' -f (& $x $a.Identifier), (& $x $a.ProgId), (& $x $appName)))
    }
    [void]$sb.AppendLine('</DefaultAssociations>')
    $sb.ToString()
}

function Test-ImageSettings {
    # Fehlermeldungen (deutsch) zur Konfiguration von settings.* (rein); leer = gueltig
    param([Parameter(Mandatory)]$Config)
    $e = New-Object System.Collections.Generic.List[string]
    $s = $Config.settings
    if ($null -eq $s) { return $e.ToArray() }
    if ($s -isnot [System.Collections.IDictionary]) { $e.Add('settings muss ein Objekt sein.'); return $e.ToArray() }
    $defaults = Get-ImageSettingsDefaults
    # Struktur: jeder bekannte Abschnitt muss ein Objekt sein (registry: Liste), Schalter muessen echte Booleans sein
    $structureOk = $true
    foreach ($k in $s.Keys) {
        if (-not $defaults.Contains($k)) { continue }   # unbekannte Abschnitte meldet Test-WinImagerConfig
        if ($k -eq 'registry') { continue }
        if ($s[$k] -isnot [System.Collections.IDictionary]) { $e.Add("settings.$k muss ein Objekt sein."); $structureOk = $false; continue }
        foreach ($k2 in $s[$k].Keys) { if (-not $defaults[$k].Contains($k2)) { $e.Add("Unbekannter Schluessel 'settings.$k.$k2'.") } }
        foreach ($k2 in $defaults[$k].Keys) {
            if ($defaults[$k][$k2] -is [bool] -and $s[$k].Contains($k2) -and $s[$k][$k2] -isnot [bool]) { $e.Add("settings.$k.$k2 muss true oder false sein (ist '$($s[$k][$k2])').") }
        }
    }
    foreach ($k in $defaults.Keys) { if ($k -ne 'registry' -and -not $s.Contains($k)) { $structureOk = $false; $e.Add("settings.$k fehlt.") } }
    if (-not $structureOk) { return $e.ToArray() }
    $in = { param($path, $val, $allowed) if ($allowed -notcontains [string]$val) { $e.Add("$path muss einer von [$($allowed -join ', ')] sein (ist '$val').") } }
    & $in 'settings.telemetry.level' $s.telemetry.level (@('unchanged') + @($script:TelemetryLevels.Keys))
    $ed = $s.edge
    & $in 'settings.edge.startupMode' $ed.startupMode @('unchanged', 'homepage', 'newtab', 'restore')
    foreach ($f in 'homepage', 'newTabPage') {
        $v = [string]$ed[$f]
        if ($v -and -not ($v -match '^https?://[^\s"<>?@#]+$')) { $e.Add("settings.edge.$f muss eine http(s)-Adresse ohne Leerzeichen sein, ohne Zugangsdaten oder Token (keine Zeichen ? @ #); ist '$v'.") }
    }
    if ($ed.enabled -and [string]$ed.startupMode -eq 'homepage' -and -not $ed.homepage) { $e.Add("settings.edge.startupMode 'homepage' braucht settings.edge.homepage.") }
    $da = $s.defaultApps
    if ($da.associationsFile -and @($da.associations).Count -gt 0) { $e.Add('settings.defaultApps: entweder associationsFile ODER associations angeben, nicht beides.') }
    foreach ($l in @($da.associations)) { if (-not (Test-AssociationLine -Line ([string]$l))) { $e.Add("settings.defaultApps.associations: '$l' ungueltig (erwartet: Endung|ProgId|Anzeigename, z. B. .pdf|AcroExch.Document.DC|Adobe Acrobat).") } }
    & $in 'settings.bitlocker.encryptionMethod' $s.bitlocker.encryptionMethod @('XtsAes128', 'XtsAes256')
    $pw = $s.power
    & $in 'settings.power.scheme' $pw.scheme (@('unchanged') + @($script:PowerSchemes.Keys))
    & $in 'settings.power.hibernate' $pw.hibernate @('unchanged', 'off')
    & $in 'settings.power.fastStartup' $pw.fastStartup @('unchanged', 'off')
    & $in 'settings.power.lidCloseAction' $pw.lidCloseAction (@('unchanged') + @($script:LidActions.Keys))
    foreach ($f in 'monitorTimeoutMin', 'sleepTimeoutMin') {
        $n = 0
        if (-not [int]::TryParse([string]$pw[$f], [ref]$n) -or $n -lt -1 -or $n -gt 1440) { $e.Add("settings.power.$f muss -1 (unveraendert) oder 0..1440 Minuten sein (ist '$($pw[$f])').") }
    }
    $i = 0
    $regKeys = @('hive', 'path', 'name', 'type', 'value')
    foreach ($r in @($s.registry)) {
        $i++
        if ($null -eq $r) { continue }
        $tag = "settings.registry (Eintrag $i)"
        if ($r -isnot [System.Collections.IDictionary]) { $e.Add("$tag`: muss ein Objekt mit hive, path, name, type, value sein."); continue }
        foreach ($k in $r.Keys) { if ($regKeys -notcontains $k) { $e.Add("$tag`: unbekannter Schluessel '$k'.") } }
        foreach ($k in $regKeys) { if (-not $r.Contains($k)) { $e.Add("$tag`: Schluessel '$k' fehlt.") } }
        if (-not (ConvertTo-RegistryTarget -Hive ([string]$r.hive) -Path ([string]$r.path))) { $e.Add("$tag`: hive/path nicht erlaubt (HKLM nur SOFTWARE\... oder SYSTEM\CurrentControlSet\...; HKCU = Default-Benutzer).") }
        if (-not ([string]$r.name).Trim()) { $e.Add("$tag`: name fehlt.") }
        if ($script:RegistryKinds -notcontains [string]$r.type) { $e.Add("$tag`: type muss einer von [$($script:RegistryKinds -join ', ')] sein.") }
        elseif ($r.type -in 'DWord', 'QWord') {
            $n = [int64]0
            if (-not [int64]::TryParse(([string]$r.value).Trim(), [ref]$n)) { $e.Add("$tag`: value muss bei $($r.type) eine Ganzzahl sein.") }
            elseif ($r.type -eq 'DWord' -and ($n -lt -2147483648 -or $n -gt 4294967295)) { $e.Add("$tag`: DWord-Wert ausserhalb des Bereichs.") }
        }
        # keine Zugangsdaten/Geheimnisse in der Konfiguration (wie bei den Programm-Argumenten)
        if (("{0} {1} {2}" -f $r.path, $r.name, $r.value) -match $script:RegistrySecretPattern) { $e.Add("$tag`: Pfad, Name oder Wert wirkt wie ein Geheimnis (Passwort/Token/Schluessel) - Zugangsdaten gehoeren nicht in die Konfiguration.") }
    }
    if ($s.bitlocker.prepare) {
        foreach ($f in @($Config.features.disable) + @($Config.capabilities.remove)) { if ([string]$f -match '(?i)bitlocker') { $e.Add("settings.bitlocker.prepare ist aktiv, aber '$f' wird entfernt/deaktiviert.") } }
    }
    # Smoke-Test: Abhaengigkeiten, die sonst erst nach dem vollen Build (oder als Zeitlimit) auffallen
    $sm = $Config.smokeTest
    if ($sm) {
        if ($sm.required -and -not $sm.enabled) { $e.Add('smokeTest.required braucht smokeTest.enabled (sonst gibt es nie ein Urteil).') }
        if ($sm.enabled) {
            if ([string]$Config.drivers.onNoMatch -eq 'abort') { $e.Add("smokeTest: drivers.onNoMatch 'abort' bricht in der Test-VM (kein Dell-Modell) ab - fuer den Smoke-Test 'prompt' oder 'continue' verwenden.") }
            $d = 0; $m = 0
            if ([int]::TryParse([string]$sm.diskGB, [ref]$d) -and [int]::TryParse([string]$Config.disk.minDiskGb, [ref]$m) -and $d -lt $m) { $e.Add("smokeTest.diskGB ($d) ist kleiner als disk.minDiskGb ($m): der Wrapper wuerde die Test-VM-Platte ablehnen.") }
        }
    }
    $e.ToArray()
}

function Get-ImageSettingsSummary {
    # Kurzfassung fuer Manifest und Statusdatei: nur Namen/Anzahl, keine Werte
    param([Parameter(Mandatory)]$Settings)
    $plan = @(Get-ImageRegistryPlan -Settings $Settings)
    $pw = @(Get-PowerCommandPlan -Power $Settings.power)
    [ordered]@{
        registryEntries = $plan.Count
        sources         = @($plan | ForEach-Object { $_.Source } | Select-Object -Unique)
        defaultApps     = [bool]($Settings.defaultApps.associationsFile -or @($Settings.defaultApps.associations).Count -gt 0)
        startMenu       = [bool]($Settings.startMenu.layoutFile -or $Settings.startMenu.taskbarLayoutFile)
        bitlocker       = [ordered]@{ prepare = [bool]$Settings.bitlocker.prepare; method = $(if ($Settings.bitlocker.prepare) { [string]$Settings.bitlocker.encryptionMethod } else { '' }) }
        powerCommands   = $pw.Count
    }
}

# ---------- Anwenden im gemounteten Image ----------

function Mount-OfflineHive {
    param([Parameter(Mandatory)][string]$File, [Parameter(Mandatory)][string]$Name)
    if (-not (Test-Path -LiteralPath $File)) { throw "Registry-Hive nicht gefunden: $File" }
    Invoke-Native -FilePath 'reg.exe' -Arguments @('load', "HKLM\$Name", (Format-NativeArg $File)) -Activity "Hive laden ($Name)" -NoLogOutput | Out-Null
}

function Dismount-OfflineHive {
    # Entladen scheitert, solange .NET noch Handles haelt -> GC erzwingen und wiederholen
    param([Parameter(Mandatory)][string]$Name)
    $last = ''
    for ($i = 0; $i -lt 10; $i++) {
        [System.GC]::Collect(); [System.GC]::WaitForPendingFinalizers()
        try { Invoke-Native -FilePath 'reg.exe' -Arguments @('unload', "HKLM\$Name") -Activity "Hive entladen ($Name)" -NoLogOutput | Out-Null; return }
        catch { $last = $_.Exception.Message; Start-Sleep -Seconds 1 }
    }
    throw "Registry-Hive $Name konnte nicht entladen werden (das Image laesst sich sonst nicht speichern): $last"
}

function Set-OfflineRegistryValue {
    param([Parameter(Mandatory)][string]$HiveName, [Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][string]$Kind, $Value)
    $key = "HKEY_LOCAL_MACHINE\TLR_$HiveName\$Path"
    $c = ConvertTo-RegistryValue -Kind $Kind -Value $Value
    [Microsoft.Win32.Registry]::SetValue($key, $Name, $c.Value, [Microsoft.Win32.RegistryValueKind]$c.Kind)
}

function Clear-OfflineHives {
    # Raeumt verwaiste TLR_*-Hives auf (z. B. nach hartem Abbruch/Absturz); ein geladener Hive blockiert DISM Mount/Commit
    foreach ($h in $script:HiveFiles.Keys) {
        $name = "TLR_$h"
        try {
            $q = Invoke-Native -FilePath 'reg.exe' -Arguments @('query', "HKLM\$name") -AllowedExitCodes @(0, 1) -Activity "Hive pruefen ($name)" -NoLogOutput
            if ($q.ExitCode -eq 0) { Write-WinImagerLog "Verwaister Registry-Hive $name gefunden - wird entladen." -Level Warn; Dismount-OfflineHive -Name $name }
        }
        catch { Write-WinImagerLog "Hive $name konnte nicht bereinigt werden: $($_.Exception.Message)" -Level Warn }
    }
}

function ConvertTo-RegistryValue {
    # Wert + Art fuer Microsoft.Win32.Registry.SetValue (rein, testbar): DWord als vorzeichenbehafteter Int32 (0..4294967295 erlaubt)
    param([Parameter(Mandatory)][string]$Kind, $Value)
    switch ($Kind) {
        'DWord' { $n = [int64]$Value; if ($n -gt [int]::MaxValue) { $n = $n - 4294967296 }; [pscustomobject]@{ Kind = 'DWord'; Value = [int]$n } }
        'QWord' { [pscustomobject]@{ Kind = 'QWord'; Value = [int64]$Value } }
        'ExpandString' { [pscustomobject]@{ Kind = 'ExpandString'; Value = [string]$Value } }
        default { [pscustomobject]@{ Kind = 'String'; Value = [string]$Value } }
    }
}

function Invoke-OfflineRegistryPlan {
    param([Parameter(Mandatory)][string]$MountDir, [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Plan)
    if (@($Plan).Count -eq 0) { return 0 }
    Clear-OfflineHives
    $loaded = New-Object System.Collections.Generic.List[string]
    $count = 0
    try {
        foreach ($h in @($Plan | ForEach-Object { $_.Hive } | Select-Object -Unique)) {
            Mount-OfflineHive -File (Join-Path $MountDir $script:HiveFiles[$h]) -Name "TLR_$h"
            $loaded.Add("TLR_$h")
        }
        foreach ($e in $Plan) {
            Set-OfflineRegistryValue -HiveName $e.Hive -Path $e.Path -Name $e.Name -Kind $e.Kind -Value $e.Value
            $count++
            Write-WinImagerLog ("Registry [{0}] {1}\{2} ({3})" -f $e.Hive, $e.Path, $e.Name, $e.Source) -Level Debug   # Werte werden nicht protokolliert
        }
    }
    finally {
        # jeden Hive einzeln entladen (ein Fehler darf die uebrigen nicht geladen lassen); erst danach melden
        $unloadErrors = New-Object System.Collections.Generic.List[string]
        for ($i = $loaded.Count - 1; $i -ge 0; $i--) {
            try { Dismount-OfflineHive -Name $loaded[$i] } catch { $unloadErrors.Add($_.Exception.Message) }
        }
        if ($unloadErrors.Count -gt 0) { throw ("Registry-Hive(s) blieben geladen: " + ($unloadErrors -join ' | ')) }
    }
    $count
}

function Install-ImageSettings {
    # Wendet settings.* auf das gemountete Image an (Registry/Richtlinien, Standard-Apps, Startmenue-Layout)
    param([Parameter(Mandatory)][string]$MountDir, [Parameter(Mandatory)]$Config, [Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][string]$WorkDir)
    $s = $Config.settings
    $result = [ordered]@{ registryEntries = 0; defaultApps = $false; startMenu = @() }
    if ($s.telemetry.level -eq 'security') { Write-WinImagerLog 'Telemetrie "security": wirkt nur in Enterprise/Education, Windows 11 Pro behandelt den Wert wie "basic".' -Level Warn }
    if ($s.privacy.disableConsumerContent) { Write-WinImagerLog 'DisableWindowsConsumerFeatures wirkt nur in Enterprise/Education; unter Pro greifen die Einstellungen im Default-Benutzer (ContentDeliveryManager).' -Level Warn }

    $plan = @(Get-ImageRegistryPlan -Settings $s)
    if ($plan.Count -gt 0) {
        $result.registryEntries = Invoke-OfflineRegistryPlan -MountDir $MountDir -Plan $plan
        Write-WinImagerLog ("Image-Einstellungen: {0} Registry-Wert(e) gesetzt ({1})." -f $result.registryEntries, ((@($plan | ForEach-Object { $_.Source } | Select-Object -Unique)) -join ', '))
    }
    else { Write-WinImagerLog 'Image-Einstellungen: keine Registry-/Richtlinienwerte konfiguriert.' }

    # Standard-Apps (DISM importiert die Zuordnungen fuer neue Benutzerprofile)
    $assoc = ''
    if ($s.defaultApps.associationsFile) { $assoc = Resolve-WinImagerPath -Path ([string]$s.defaultApps.associationsFile) -Root $Root }
    elseif (@($s.defaultApps.associations).Count -gt 0) {
        $assoc = Join-Path $WorkDir 'defaultapps.xml'
        Set-Content -LiteralPath $assoc -Value (New-DefaultAppAssociationsXml -Lines @($s.defaultApps.associations)) -Encoding UTF8
    }
    if ($assoc) {
        if (-not (Test-Path -LiteralPath $assoc)) { throw "Datei fuer Standard-Apps fehlt: $(Get-LeafName $assoc)" }
        Invoke-Dism -Activity 'Import-DefaultAppAssociations' -Arguments @((Format-NativeOption '/Image' $MountDir), (Format-NativeOption '/Import-DefaultAppAssociations' $assoc)) | Out-Null
        $result.defaultApps = $true
        Write-WinImagerLog 'Standard-App-Zuordnungen importiert.'
    }

    # Startmenue-/Taskleisten-Layout fuer neue Profile (Windows 11: LayoutModification.json bzw. .xml im Shell-Ordner des Default-Benutzers)
    $shell = Join-Path $MountDir 'Users\Default\AppData\Local\Microsoft\Windows\Shell'
    foreach ($pair in @(@($s.startMenu.layoutFile, 'LayoutModification.json'), @($s.startMenu.taskbarLayoutFile, 'LayoutModification.xml'))) {
        if (-not $pair[0]) { continue }
        $src = Resolve-WinImagerPath -Path ([string]$pair[0]) -Root $Root
        if (-not (Test-Path -LiteralPath $src)) { throw "Layout-Datei fehlt: $(Get-LeafName $src)" }
        New-Item -ItemType Directory -Path $shell -Force | Out-Null
        Copy-Item -LiteralPath $src -Destination (Join-Path $shell $pair[1]) -Force
        $result.startMenu += $pair[1]
        Write-WinImagerLog "Layout-Datei ins Image kopiert: $($pair[1])"
    }
    $result
}

function Get-SettingsVerification {
    # Soll-Werte fuer den Smoke-Test (kommen ins Manifest): nur eingebaute Einstellungen, nur HKLM (im laufenden System pruefbar).
    # Eigene Registry-Eintraege (Quelle 'registry') werden nicht ins Manifest uebernommen.
    param([Parameter(Mandatory)]$Settings)
    $reg = @(@(Get-ImageRegistryPlan -Settings $Settings) | Where-Object { $_.OnlineKey -and $_.Source -ne 'registry' } |
            ForEach-Object { [ordered]@{ key = $_.OnlineKey; name = $_.Name; kind = $_.Kind; value = $_.Value; source = $_.Source } })
    $scheme = [string]$Settings.power.scheme
    $guid = ''
    if ($Settings.power.enabled -and $script:PowerSchemeGuids.Contains($scheme)) { $guid = [string]$script:PowerSchemeGuids[$scheme] }
    $files = @()
    if ($Settings.startMenu.layoutFile) { $files += 'LayoutModification.json' }
    if ($Settings.startMenu.taskbarLayoutFile) { $files += 'LayoutModification.xml' }
    [ordered]@{ registry = $reg; powerSchemeGuid = $guid; powerCommands = @(@(Get-PowerCommandPlan -Power $Settings.power)).Count; startMenuFiles = $files; bitlockerPrepare = [bool]$Settings.bitlocker.prepare }
}
