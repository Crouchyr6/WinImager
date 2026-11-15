# Image-Anpassung: Windows-Apps (provisionierte Appx) entfernen, Windows-Features und Capabilities schalten,
# Inventar eines Images lesen. Parser/Auswahl sind rein und testbar; die DISM-Aufrufe stehen in den Install-/Set-Funktionen.

# Nie entfernbar (System, Store, Laufzeiten, Codecs). Schutz gewinnt immer gegen die Entfernen-Liste.
$script:ProtectedAppPatterns = @(
    'Microsoft.WindowsStore*', 'Microsoft.StorePurchaseApp*', 'Microsoft.DesktopAppInstaller*', 'Microsoft.SecHealthUI*',
    'Microsoft.VCLibs*', 'Microsoft.NET.Native*', 'Microsoft.UI.Xaml*', 'Microsoft.WindowsAppRuntime*',
    'MicrosoftWindows.Client.*', 'Microsoft.*Extension*', 'Microsoft.WindowsTerminal*'
)

function Get-ProtectedAppPatterns { $script:ProtectedAppPatterns }

function Test-AppProtected {
    param([string]$DisplayName, [string[]]$Protected = (Get-ProtectedAppPatterns))
    [bool]($Protected | Where-Object { Test-NamePatternMatch -Name $DisplayName -Pattern $_ })
}

function Get-AppCandidates {
    # Gaengige Kandidaten fuer die GUI (Anzeigename der provisionierten Pakete). [pruefen] je Windows-Build mit dem Inventar abgleichen.
    @(
        @{ Pattern = 'Clipchamp.Clipchamp'; Label = 'Clipchamp (Videoeditor)' }
        @{ Pattern = 'Microsoft.BingNews'; Label = 'Nachrichten (Bing News)' }
        @{ Pattern = 'Microsoft.BingWeather'; Label = 'Wetter' }
        @{ Pattern = 'Microsoft.BingSearch'; Label = 'Bing-Suche' }
        @{ Pattern = 'Microsoft.GamingApp'; Label = 'Xbox-App' }
        @{ Pattern = 'Microsoft.XboxGamingOverlay'; Label = 'Xbox Game Bar' }
        @{ Pattern = 'Microsoft.Xbox.TCUI'; Label = 'Xbox TCUI' }
        @{ Pattern = 'Microsoft.XboxSpeechToTextOverlay'; Label = 'Xbox Speech-to-Text' }
        @{ Pattern = 'Microsoft.MicrosoftSolitaireCollection'; Label = 'Solitaire Collection' }
        @{ Pattern = 'Microsoft.WindowsFeedbackHub'; Label = 'Feedback-Hub' }
        @{ Pattern = 'Microsoft.GetHelp'; Label = 'Hilfe anfordern' }
        @{ Pattern = 'Microsoft.Getstarted'; Label = 'Tipps' }
        @{ Pattern = 'Microsoft.MicrosoftOfficeHub'; Label = 'Microsoft 365 (Office-Hub)' }
        @{ Pattern = 'Microsoft.OutlookForWindows'; Label = 'Neues Outlook' }
        @{ Pattern = 'Microsoft.People'; Label = 'Kontakte' }
        @{ Pattern = 'Microsoft.PowerAutomateDesktop'; Label = 'Power Automate' }
        @{ Pattern = 'Microsoft.Todos'; Label = 'Microsoft To Do' }
        @{ Pattern = 'Microsoft.WindowsMaps'; Label = 'Karten' }
        @{ Pattern = 'Microsoft.ZuneMusic'; Label = 'Medienwiedergabe (Groove)' }
        @{ Pattern = 'Microsoft.ZuneVideo'; Label = 'Filme & TV' }
        @{ Pattern = 'Microsoft.YourPhone'; Label = 'Link zu Windows / Phone Link' }
        @{ Pattern = 'MicrosoftCorporationII.QuickAssist'; Label = 'Schnellhilfe' }
        @{ Pattern = 'MSTeams'; Label = 'Microsoft Teams (Privat)' }
        @{ Pattern = 'Microsoft.549981C3F5F10'; Label = 'Cortana' }
        @{ Pattern = 'Microsoft.Windows.DevHome'; Label = 'Dev Home' }
        @{ Pattern = 'Microsoft.MicrosoftStickyNotes'; Label = 'Haftnotizen' }
        @{ Pattern = 'Microsoft.Copilot'; Label = 'Copilot' }
    )
}

function Get-RecommendedAppPatterns {
    # "Typische Auswahl" fuer Firmen-Clients (Unterhaltung/Consumer). Anpassbar; vor Einsatz fachlich pruefen.
    @('Clipchamp.Clipchamp', 'Microsoft.BingNews', 'Microsoft.BingWeather', 'Microsoft.GamingApp', 'Microsoft.XboxGamingOverlay',
        'Microsoft.Xbox.TCUI', 'Microsoft.XboxSpeechToTextOverlay', 'Microsoft.MicrosoftSolitaireCollection', 'Microsoft.WindowsFeedbackHub',
        'Microsoft.GetHelp', 'Microsoft.Getstarted', 'Microsoft.MicrosoftOfficeHub', 'Microsoft.People', 'Microsoft.PowerAutomateDesktop',
        'Microsoft.WindowsMaps', 'Microsoft.ZuneMusic', 'Microsoft.ZuneVideo', 'Microsoft.YourPhone', 'MSTeams', 'Microsoft.549981C3F5F10')
}

function Split-AppSelection {
    # Remove-Liste -> angehakte Kandidaten + zusaetzliche freie Muster
    param([string[]]$Remove = @(), [Parameter(Mandatory)][string[]]$Curated)
    $checked = @($Remove | Where-Object { $Curated -contains $_ })
    $extra = @($Remove | Where-Object { $Curated -notcontains $_ })
    [pscustomobject]@{ Checked = $checked; Extra = $extra }
}

function Join-AppSelection {
    param([string[]]$Checked = @(), [string[]]$Extra = @())
    @(@($Checked) + @($Extra) | Where-Object { $_ } | Select-Object -Unique)
}

# ---------- Parser (DISM /English, /Format:List) ----------

function ConvertFrom-DismAppx {
    param([string[]]$Lines)
    $items = @(); $name = $null
    foreach ($l in $Lines) {
        if ($l -match '^\s*DisplayName\s*:\s*(.+?)\s*$') { $name = $Matches[1] }
        elseif ($l -match '^\s*PackageName\s*:\s*(.+?)\s*$' -and $name) { $items += [pscustomobject]@{ DisplayName = $name; PackageName = $Matches[1] }; $name = $null }
    }
    , $items
}

function ConvertFrom-DismFeatures {
    param([string[]]$Lines)
    $items = @(); $name = $null
    foreach ($l in $Lines) {
        if ($l -match '^\s*Feature Name\s*:\s*(.+?)\s*$') { $name = $Matches[1] }
        elseif ($l -match '^\s*State\s*:\s*(.+?)\s*$' -and $name) { $items += [pscustomobject]@{ Name = $name; State = $Matches[1] }; $name = $null }
    }
    , $items
}

function ConvertFrom-DismCapabilities {
    param([string[]]$Lines)
    $items = @(); $id = $null
    foreach ($l in $Lines) {
        if ($l -match '^\s*Capability Identity\s*:\s*(.+?)\s*$') { $id = $Matches[1] }
        elseif ($l -match '^\s*State\s*:\s*(.+?)\s*$' -and $id) { $items += [pscustomobject]@{ Identity = $id; Name = ($id -split '~~~~')[0]; State = $Matches[1] }; $id = $null }
    }
    , $items
}

# ---------- Auswahl (rein) ----------

function Test-NamePatternMatch {
    # Ohne Platzhalter exakter Vergleich, mit * oder ? Wildcard (jeweils ohne Beachtung der Gross-/Kleinschreibung)
    param([string]$Name, [string]$Pattern)
    if (-not $Pattern) { return $false }
    if ($Pattern -match '[\*\?]') { return [bool]($Name -like $Pattern) }
    [bool]($Name -ieq $Pattern)
}

function Select-AppsToRemove {
    param([Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Installed, [string[]]$Patterns = @(), [string[]]$Protected = (Get-ProtectedAppPatterns))
    $remove = @(); $skipped = @(); $hitPatterns = @{}
    foreach ($app in $Installed) {
        foreach ($p in $Patterns) {
            if (Test-NamePatternMatch -Name $app.DisplayName -Pattern $p) {
                $hitPatterns[$p] = $true
                $prot = $Protected | Where-Object { Test-NamePatternMatch -Name $app.DisplayName -Pattern $_ } | Select-Object -First 1
                if ($prot) { $skipped += [pscustomobject]@{ App = $app; Reason = "geschuetzt ($prot)" } }
                elseif (@($remove | Where-Object { $_.PackageName -eq $app.PackageName }).Count -eq 0) { $remove += $app }
                break
            }
        }
    }
    [pscustomobject]@{ Remove = $remove; Skipped = $skipped; Unmatched = @($Patterns | Where-Object { -not $hitPatterns.ContainsKey($_) }) }
}

function Select-CapabilityMatches {
    # Treffer ueber Name ohne Version ("Microsoft.Windows.Notepad.System") oder volle Identitaet; Wildcards erlaubt
    param([Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Capabilities, [string[]]$Patterns = @(), [string[]]$States = @())
    $hit = @()
    foreach ($c in $Capabilities) {
        if ($States.Count -gt 0 -and $States -notcontains $c.State) { continue }
        foreach ($p in $Patterns) {
            if ((Test-NamePatternMatch -Name $c.Name -Pattern $p) -or (Test-NamePatternMatch -Name $c.Identity -Pattern $p)) { $hit += $c; break }
        }
    }
    $hit
}

function Test-FeatureLists {
    # Konfigurationspruefung: gleiche Namen duerfen nicht in beiden Listen stehen
    param([string[]]$Enable = @(), [string[]]$Disable = @())
    @($Enable | Where-Object { $Disable -contains $_ })
}

# ---------- DISM-Aufrufe ----------

function Get-ImageApps { param([string]$MountDir) $r = Invoke-Dism -Activity 'Get-ProvisionedAppxPackages' -NoLogOutput -Arguments @((Format-NativeOption '/Image' $MountDir), '/Get-ProvisionedAppxPackages'); ConvertFrom-DismAppx -Lines $r.Output }
function Get-ImageFeatures { param([string]$MountDir) $r = Invoke-Dism -Activity 'Get-Features' -NoLogOutput -Arguments @((Format-NativeOption '/Image' $MountDir), '/Get-Features', '/Format:List'); ConvertFrom-DismFeatures -Lines $r.Output }
function Get-ImageCapabilities { param([string]$MountDir) $r = Invoke-Dism -Activity 'Get-Capabilities' -NoLogOutput -Arguments @((Format-NativeOption '/Image' $MountDir), '/Get-Capabilities', '/Format:List'); ConvertFrom-DismCapabilities -Lines $r.Output }

function Remove-WinImagerApps {
    param([Parameter(Mandatory)][string]$MountDir, [string[]]$Patterns = @())
    if ($Patterns.Count -eq 0) { Write-WinImagerLog 'Keine Windows-Apps zum Entfernen konfiguriert.'; return 0 }
    $sel = Select-AppsToRemove -Installed (Get-ImageApps -MountDir $MountDir) -Patterns $Patterns
    foreach ($s in $sel.Skipped) { Write-WinImagerLog ("App nicht entfernt, {0}: {1}" -f $s.Reason, $s.App.DisplayName) -Level Warn }
    foreach ($u in $sel.Unmatched) { Write-WinImagerLog "Muster ohne Treffer im Image: $u" -Level Warn }
    $n = 0
    foreach ($a in $sel.Remove) {
        try {
            Invoke-Dism -Activity "Remove-ProvisionedAppxPackage $($a.DisplayName)" -NoLogOutput -Arguments @((Format-NativeOption '/Image' $MountDir), '/Remove-ProvisionedAppxPackage', "/PackageName:$($a.PackageName)") | Out-Null
            Write-WinImagerLog "App entfernt: $($a.DisplayName)"; $n++
        }
        catch { Write-WinImagerLog "App konnte nicht entfernt werden ($($a.DisplayName)): $($_.Exception.Message)" -Level Warn }
    }
    $n
}

function Set-WinImagerFeatures {
    param(
        [Parameter(Mandatory)][string]$MountDir, [string[]]$Enable = @(), [string[]]$Disable = @(),
        [string]$Source = '', [bool]$RemovePayload = $false, [bool]$FailOnUnknown = $true
    )
    if ($Enable.Count + $Disable.Count -eq 0) { Write-WinImagerLog 'Keine Windows-Features zu schalten.'; return }
    $known = Get-ImageFeatures -MountDir $MountDir
    $unknown = @(@($Enable) + @($Disable) | Where-Object { $n = $_; -not ($known | Where-Object { $_.Name -ieq $n }) })
    if ($unknown.Count -gt 0) {
        $msg = "Unbekannte Features im Image: " + ($unknown -join ', ')
        if ($FailOnUnknown) { throw $msg } else { Write-WinImagerLog $msg -Level Warn }
    }
    foreach ($f in $Disable) {
        if ($unknown -contains $f) { continue }
        $a = @((Format-NativeOption '/Image' $MountDir), '/Disable-Feature', "/FeatureName:$f"); if ($RemovePayload) { $a += '/Remove' }
        Invoke-Dism -Activity "Disable-Feature $f" -Arguments $a | Out-Null
    }
    foreach ($f in $Enable) {
        if ($unknown -contains $f) { continue }
        $a = @((Format-NativeOption '/Image' $MountDir), '/Enable-Feature', "/FeatureName:$f", '/All')
        if ($Source -and (Test-Path -LiteralPath $Source)) { $a += (Format-NativeOption '/Source' $Source); $a += '/LimitAccess' }
        elseif ($f -ieq 'NetFx3') { Write-WinImagerLog 'NetFx3 ohne Quelle (sources\sxs der Windows-ISO) - Aktivierung wird voraussichtlich scheitern.' -Level Warn }
        Invoke-Dism -Activity "Enable-Feature $f" -Arguments $a | Out-Null
    }
}

function Update-WinImagerCapabilities {
    param([Parameter(Mandatory)][string]$MountDir, [string[]]$Remove = @(), [string[]]$Add = @(), [string]$Source = '')
    if ($Remove.Count + $Add.Count -eq 0) { Write-WinImagerLog 'Keine Capabilities zu schalten.'; return }
    $caps = Get-ImageCapabilities -MountDir $MountDir
    foreach ($c in (Select-CapabilityMatches -Capabilities $caps -Patterns $Remove -States @('Installed'))) {
        Invoke-Dism -Activity "Remove-Capability $($c.Name)" -Arguments @((Format-NativeOption '/Image' $MountDir), '/Remove-Capability', "/CapabilityName:$($c.Identity)") | Out-Null
    }
    $toAdd = @(Select-CapabilityMatches -Capabilities $caps -Patterns $Add -States @('Not Present'))
    if ($Add.Count -gt 0 -and $toAdd.Count -eq 0) { Write-WinImagerLog 'Keine der zu installierenden Capabilities gefunden oder bereits vorhanden.' -Level Warn }
    foreach ($c in $toAdd) {
        $a = @((Format-NativeOption '/Image' $MountDir), '/Add-Capability', "/CapabilityName:$($c.Identity)")
        if ($Source) { $a += (Format-NativeOption '/Source' $Source); $a += '/LimitAccess' }
        Invoke-Dism -Activity "Add-Capability $($c.Name)" -Arguments $a | Out-Null
    }
}

function Get-ImageInventory {
    # Inventar fuer die GUI (Apps/Features/Capabilities) aus einem gemounteten Image
    param([Parameter(Mandatory)][string]$MountDir)
    [ordered]@{
        created      = (Get-Date).ToString('s')
        apps         = @(Get-ImageApps -MountDir $MountDir | ForEach-Object { [ordered]@{ name = $_.DisplayName; protected = (Test-AppProtected -DisplayName $_.DisplayName) } })
        features     = @(Get-ImageFeatures -MountDir $MountDir | ForEach-Object { [ordered]@{ name = $_.Name; state = $_.State } })
        capabilities = @(Get-ImageCapabilities -MountDir $MountDir | ForEach-Object { [ordered]@{ name = $_.Name; identity = $_.Identity; state = $_.State } })
    }
}
