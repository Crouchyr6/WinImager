# Fuehrt das ECHTE src\gui\Gui.ps1 gegen WPF-Attrappen aus (siehe WpfStubs.cs) und prueft Startpfad, Seiten, Navigation,
# Themes, Konfig-Round-Trip und Klick-Handler. Ausgabe: JSON auf stdout. Nur fuer Tests (Linux/ohne WPF).
param([Parameter(Mandatory)][string]$Root)
$ErrorActionPreference = 'Stop'
$tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('guismoke-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmp | Out-Null
$env:APPDATA = $tmp
Add-Type -TypeDefinition (Get-Content (Join-Path $PSScriptRoot 'WpfStubs.cs') -Raw) -Language CSharp
$gui = Join-Path $Root 'src/gui/Gui.ps1'
$copy = Join-Path $Root 'src/gui/.smoke.Gui.ps1'
(Get-Content $gui -Raw) -replace '(?m)^Add-Type -AssemblyName .*$', '' | Set-Content -LiteralPath $copy -Encoding UTF8
$r = [ordered]@{ started = $false; error = $null; checks = [ordered]@{} }
function Click { param($Panel, [string]$Text) $b = @($Panel.Children | Where-Object { $_.Content -eq $Text })[0]; if (-not $b) { throw "Button '$Text' nicht gefunden" }; foreach ($h in $b.Handlers('Click')) { & $h $b $null } }
try {
    . $copy -ConfigPath (Join-Path $tmp 'nicht-vorhanden.json')
    $r.started = $true
    $c = $r.checks
    # --- Startzustand
    $c.pages = @($script:Pages).Count
    $c.navPageItems = @($nav.Items | Where-Object { $_.Tag }).Count
    $c.navHeaders = @($nav.Items | Where-Object { -not $_.Tag }).Count
    $c.firstNav = [string]$script:FirstNavItem.Tag
    $c.panels = $panels.Count
    # --- Round-Trip der Defaults ueber die echte UI-Logik
    $cfg = Get-ConfigFromUi
    $c.defaultsValidErrors = @(Test-WinImagerConfig -Config $cfg).Count
    $c.software0 = [string]$cfg.software.items[0].name
    $c.essentialClasses = (@($cfg.drivers.essentialClasses) -join ',')
    $c.grids = @($script:State.Grids.Keys | Sort-Object) -join ','
    # --- Prueffunktion per Klick

} catch { $r.error = ($_.Exception.Message + ' @ ' + $_.InvocationInfo.PositionMessage) }
finally { Remove-Item -LiteralPath $copy -Force -ErrorAction SilentlyContinue }
if (-not $r.error) {
    try {
        $c = $r.checks
        $msg = { [System.Windows.MessageBox]::LastText }
        Click $bar 'Konfiguration pruefen'; $c.checkOk = (& $msg)
        $script:State.Ctl['languages.base'].Control.Text = 'xx'
        Click $bar 'Konfiguration pruefen'; $c.checkBad = (& $msg)
        $script:State.Ctl['languages.base'].Control.Text = 'de-DE'
        # --- Navigation
        $apps = @($nav.Items | Where-Object { $_.Tag -eq 'apps' })[0]
        $nav.SelectedItem = $apps
        foreach ($h in $nav.Handlers('SelectionChanged')) { & $h $nav $null }
        $c.appsVisible = [string]$panels['apps'].Visibility; $c.sourceCollapsed = [string]$panels['source'].Visibility
        # --- Apps-Checkliste -> Config
        $script:State.AppChecks['Microsoft.BingNews'].IsChecked = $true
        $script:State.AppExtra.Text = "Eigene.App`r`n"
        $c.appsRemove = (@((Get-ConfigFromUi).apps.remove) -join ',')
        # --- Tabelle: Programm + Treibermodell hinzufuegen, Round-Trip
        $dt = $script:State.Grids['software'].Table; $nr = $dt.NewRow()
        $nr['name'] = '7-Zip'; $nr['enabled'] = 'true'; $nr['installer'] = 'input/software/7z.msi'; $nr['files'] = ''; $nr['args'] = ''; $nr['type'] = 'msi'
        $nr['successCodes'] = '0, 3010'; $nr['detectService'] = ''; $nr['timeoutMin'] = '10'; $nr['deleteStaging'] = 'true'; [void]$dt.Rows.Add($nr)
        Set-DriverRows -Models @([ordered]@{ id = 'Latitude-5350'; match = @('Latitude 5350', '0CB5'); path = 'Latitude-5350'; dellSystemId = '0CB5' })
        $cfg2 = Get-ConfigFromUi
        $c.software = (@($cfg2.software.items | ForEach-Object { $_.name }) -join ',')
        $c.driverModel = [string]$cfg2.drivers.models[0].dellSystemId
        $c.cfg2Errors = @(Test-WinImagerConfig -Config $cfg2).Count
        # --- Speichern und Neu-Laden
        $path = Join-Path $tmp 'preset.json'; Save-UiConfig -Path $path
        $script:State.Config = Read-WinImagerConfig -Path $path; Update-UiFromConfig $script:State.Config
        $c.reloadSoftwareRows = $script:State.Grids['software'].Table.Rows.Count
        $c.reloadDriverRows = $script:State.Grids['drivers'].Table.Rows.Count
        # --- Sprachauswahl: Dialog baut sich auf, Auswahl-Handler pflegen die Auswahl, Uebernahme schreibt in die Felder
        Show-LanguageDialog
        $c.langChoices = @($script:LangDlg.Choices).Count
        $c.langBaseItems = @($script:LangDlg.BaseBox.Items).Count
        $item = New-Object System.Windows.Controls.ListBoxItem; $item.Tag = 'fr-FR'
        foreach ($h in $script:LangDlg.List.Handlers('SelectionChanged')) { & $h $script:LangDlg.List ([pscustomobject]@{ AddedItems = @($item); RemovedItems = @() }) }
        $c.langSelected = (@($script:LangDlg.Selected.Keys) -join ',')
        $script:LangDlg.Filter.Text = 'fran'; Update-LanguageDialogList
        $c.langFiltered = @($script:LangDlg.List.Items).Count
        Set-LanguageSelection -Base 'en-US' -Additional @('de-DE', 'en-US', 'fr-FR') -InputLocale '0409:00000409' -TimeZone 'GMT Standard Time' -Fods @('Basic', 'OCR')
        $cfgL = Get-ConfigFromUi
        $c.langBase = [string]$cfgL.languages.base; $c.langAdditional = (@($cfgL.languages.additional) -join ','); $c.langKbd = [string]$cfgL.languages.inputLocale
        $c.langTz = [string]$cfgL.languages.timeZone; $c.langFods = (@($cfgL.languages.fods) -join ',')
        $c.langErrors = @(Test-WinImagerConfig -Config $cfgL).Count
        Update-UiFromConfig $script:State.Config
        # --- Neu
        Click $bar 'Neu'; $c.afterNewSoftwareRows = $script:State.Grids['software'].Table.Rows.Count
        # --- Theme umschalten (Dunkel) ueber die Auswahl
        $dark = @($themeBox.Items | Where-Object { $_.Tag -eq 'Dark' })[0]
        $themeBox.SelectedItem = $dark
        foreach ($h in $themeBox.Handlers('SelectionChanged')) { & $h $themeBox $null }
        $c.themeName = $script:ThemeName
        $c.windowBrush = [string]$script:ThemeBrushes['BrushWindow'].Color
        $c.themeSaved = (Get-Content (Get-UiSettingsPath) -Raw | ConvertFrom-Json).theme
        $c.windowBgSet = [bool]$win.Props['DP:WindowBackgroundProperty']
        $c.themeError = [string]$script:ThemeError
        $c.windowBrushCurrent = [object]::ReferenceEquals($win.Props['DP:WindowBackgroundProperty'], $script:ThemeBrushes['BrushWindow'])
        $c.resourceBrushCurrent = [object]::ReferenceEquals($win.Resources['BrushWindow'], $script:ThemeBrushes['BrushWindow'])
        # --- Dialoge: Eingabedialog und Inventar
        $c.inputDialog = [string](Show-InputDialog -Title 't' -Prompt 'p' -Default 'x')
        Show-InventoryDialog -Inv ([pscustomobject]@{ edition = 'Windows 11 Pro'; apps = @([pscustomobject]@{ name = 'Microsoft.BingNews'; protected = $false }); features = @([pscustomobject]@{ name = 'NetFx3'; state = 'Disabled' }); capabilities = @([pscustomobject]@{ name = 'OpenSSH.Client'; identity = 'OpenSSH.Client~~~~0.0.1.0'; state = 'Not Present' }) })
        $c.inventoryOk = $true
    } catch { $r.error = ($_.Exception.Message + ' @ ' + $_.InvocationInfo.PositionMessage) }
}
Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
$r | ConvertTo-Json -Depth 6
