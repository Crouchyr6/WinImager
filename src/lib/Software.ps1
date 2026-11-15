# Vorinstallierte Programme: allgemeine Liste (Agent ist nur ein Eintrag). Rein/testbar; das Kopieren ins Image
# macht Payload.ps1, die Installation beim ersten Start Invoke-WinImagerPostSetup.ps1.
# Es werden nur Pfade/Namen gehandhabt - nie der Inhalt von Installern oder Konfigurationsdateien.

$script:SoftwareTypes = @('exe', 'msi', 'ps1', 'cmd')
$script:SoftwareSecretArgs = '(?i)(password|passwd|pwd|secret|token|api[-_]?key|license[-_]?key|key=|server|credential|auth)'

function Get-SoftwareTypeFromPath {
    param([string]$Path)
    switch -Regex ((Get-LeafName $Path).ToLower()) {
        '\.exe$' { 'exe'; break }
        '\.msi$' { 'msi'; break }
        '\.ps1$' { 'ps1'; break }
        '\.(cmd|bat)$' { 'cmd'; break }
        default { $null }
    }
}

function ConvertTo-SoftwareFolderName {
    # Stabiler, dateisystemsicherer Ordnername je Eintrag: "01_Agent_Client"
    param([int]$Index, [string]$Name)
    '{0:00}_{1}' -f ($Index + 1), (($Name -replace '[^A-Za-z0-9._-]+', '_').Trim('_'))
}

function Test-SoftwareItems {
    # Liefert deutsche Fehlermeldungen (leer = gueltig).
    param([AllowEmptyCollection()][object[]]$Items)
    $e = New-Object System.Collections.Generic.List[string]
    $names = @{}
    $i = 0
    foreach ($it in @($Items)) {
        $i++
        $label = "software.items[$i]"
        $n = [string]$it.name
        if ($n -notmatch '^[A-Za-z0-9][A-Za-z0-9 ._-]{0,40}$') { $e.Add("${label}.name ungueltig (1-41 Zeichen: Buchstaben, Ziffern, Leerzeichen . _ -): '$n'."); continue }
        if ($names.ContainsKey($n.ToLower())) { $e.Add("${label}.name '$n' doppelt.") } else { $names[$n.ToLower()] = $true }
        $label = "software '$n'"
        if (-not $it.installer) { $e.Add("${label}: installer fehlt."); continue }
        $ext = Get-SoftwareTypeFromPath ([string]$it.installer)
        if (-not $ext) { $e.Add("${label}: Installer muss .exe, .msi, .ps1, .cmd oder .bat sein.") }
        if ($script:SoftwareTypes -notcontains [string]$it.type) { $e.Add("${label}.type muss einer von [$($script:SoftwareTypes -join ', ')] sein.") }
        elseif ($ext -and $ext -ne [string]$it.type) { $e.Add("${label}: type '$($it.type)' passt nicht zur Dateiendung ($ext).") }
        if ([string]$it.args -match $script:SoftwareSecretArgs) { $e.Add("${label}.args darf keine Zugangs-/Serverdaten enthalten; diese gehoeren in eine mitgelieferte Konfigdatei (files).") }
        foreach ($c in @($it.successCodes)) { $x = 0; if (-not [int]::TryParse([string]$c, [ref]$x)) { $e.Add("${label}.successCodes: '$c' ist keine Zahl.") } }
        $t = 0
        if (-not [int]::TryParse([string]$it.timeoutMin, [ref]$t) -or $t -lt 1 -or $t -gt 240) { $e.Add("${label}.timeoutMin muss 1-240 sein.") }
        if ($it.detectService -and [string]$it.detectService -notmatch '^[A-Za-z0-9 ._-]{1,80}$') { $e.Add("${label}.detectService ungueltig.") }
    }
    $e.ToArray()
}

function New-SoftwarePayload {
    # Eintraege fuer payload.json: nur Namen/Optionen, keine Inhalte. Nur aktivierte Eintraege, in Listenreihenfolge.
    param([AllowEmptyCollection()][object[]]$Items)
    $out = @(); $idx = 0
    foreach ($it in @($Items)) {
        if (-not $it.enabled) { continue }
        $codes = @($it.successCodes | ForEach-Object { [int]$_ })
        if ($codes.Count -eq 0) { $codes = @(0, 3010, 1641) }
        $out += [ordered]@{
            order = $idx + 1; name = [string]$it.name; folder = (ConvertTo-SoftwareFolderName -Index $idx -Name ([string]$it.name))
            installer = (Get-LeafName ([string]$it.installer)); type = [string]$it.type; args = [string]$it.args
            successCodes = $codes; detectService = [string]$it.detectService; timeoutMin = [int]$it.timeoutMin
            deleteStagingAfterInstall = [bool]$it.deleteStagingAfterInstall
        }
        $idx++
    }
    , $out
}

function Convert-LegacyAgentConfig {
    # Migration alter Konfigurationen (schemaVersion 1, Abschnitt "agent") in die allgemeine Software-Liste.
    param([Parameter(Mandatory)]$User)
    if ($User.Contains('agent') -and -not $User.Contains('software')) {
        $t = $User['agent']
        if ($t.Contains('enabled') -or $t.Contains('installer')) {
            $files = @(); if ($t['configFile']) { $files += [string]$t['configFile'] }
            $item = [ordered]@{
                name = 'Beispiel-Agent'; enabled = $(if ($t.Contains('enabled')) { [bool]$t['enabled'] } else { $true })
                installer = $(if ($t['installer']) { [string]$t['installer'] } else { 'input/agent/SetupClient.exe' })
                files = $files; args = $(if ($t.Contains('installArgs')) { [string]$t['installArgs'] } else { '/S' }); type = 'exe'
                successCodes = @(0, 3010, 1641); detectService = 'Beispiel-Agent'; timeoutMin = 15
                deleteStagingAfterInstall = $(if ($t.Contains('deleteStagingAfterInstall')) { [bool]$t['deleteStagingAfterInstall'] } else { $true })
            }
            $User['software'] = [ordered]@{ items = @($item) }
        }
    }
    if ($User.Contains('agent')) { $User.Remove('agent') }
    if ($User.Contains('schemaVersion') -and $User['schemaVersion'] -eq 1) { $User['schemaVersion'] = 2 }
    $User
}
