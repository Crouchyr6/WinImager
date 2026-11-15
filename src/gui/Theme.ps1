# Theme-Anbindung der WPF-Oberflaeche: Brushes (aus der Palette), Styles.xaml laden, Hell/Dunkel/System umschalten,
# dunkle Titelleiste, Einstellungen speichern. Wird von Gui.ps1 dot-sourced ($script:Window muss existieren).
# Faellt Styles.xaml aus (Parse-Fehler), laeuft die GUI mit den Standard-Styles weiter ($script:ThemeError enthaelt den Grund).

if (-not ('WinImagerDwm' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class WinImagerDwm {
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
}
'@
}

$script:ThemeBrushes = @{}
$script:ThemeBindings = New-Object System.Collections.ArrayList   # (Element als WeakReference, Property, Key): werden bei Themewechsel neu gesetzt
$script:ThemeError = $null
$script:ThemeName = 'Light'
$script:ThemePreference = 'System'

function Get-UiSettingsPath { Join-Path $env:APPDATA 'WinImagerIsoBuilder\ui.json' }

function Read-UiSettings {
    $p = Get-UiSettingsPath
    $json = $null
    try { if (Test-Path -LiteralPath $p) { $json = Get-Content -LiteralPath $p -Raw -Encoding UTF8 } } catch { Write-Verbose "ui.json nicht lesbar: $_" }
    ConvertFrom-UiSettings -Json $json
}

function Save-UiSettings {
    param([string]$Theme)
    try {
        $p = Get-UiSettingsPath
        New-Item -ItemType Directory -Path (Split-Path -Parent $p) -Force | Out-Null
        ConvertTo-Json -InputObject ([ordered]@{ theme = $Theme }) | Set-Content -LiteralPath $p -Encoding UTF8
    }
    catch { Write-Verbose "ui.json nicht schreibbar: $_" }
}

function Get-WindowsAppsTheme {
    # 0 = dunkel, 1 = hell; $null, wenn nicht lesbar
    try { (Get-ItemProperty -Path 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize' -Name AppsUseLightTheme -ErrorAction Stop).AppsUseLightTheme } catch { $null }
}

function New-ThemeBrush {
    # Neuer, roh (nicht als PSObject verpackt) abgelegter Brush: WPF akzeptiert in Resources/Properties nur den echten Brush
    param([Parameter(Mandatory)][string]$Hex)
    $b = (New-Object System.Windows.Media.SolidColorBrush).psobject.BaseObject
    $b.Color = [System.Windows.Media.ColorConverter]::ConvertFromString($Hex)
    $b
}

function Set-BrushRef {
    # Setzt eine Brush-Eigenschaft direkt auf den Theme-Brush und merkt sich die Zuordnung: beim Themewechsel werden die Brushes
    # ausgetauscht (nicht veraendert - WPF kann Brushes schreibschuetzen) und alle gemerkten Zuordnungen neu gesetzt.
    param([Parameter(Mandatory)]$Element, [Parameter(Mandatory)]$Property, [Parameter(Mandatory)][string]$Key)
    if (-not $script:ThemeBrushes[$Key]) { return }
    [void]$script:ThemeBindings.Add([pscustomobject]@{ Ref = (New-Object System.WeakReference($Element)); Property = $Property; Key = $Key })
    Set-BrushValue -Element $Element -Property $Property -Key $Key
}

function Set-BrushValue {
    param($Element, $Property, [string]$Key)
    $brush = $script:ThemeBrushes[$Key]
    if (-not $brush) { return }
    try { $Element.SetValue($Property, $brush) }
    catch {
        # Theme-Fehler duerfen die Oberflaeche nie blockieren: weiter im Standarddesign, Grund merken
        $script:ThemeError = "Brush '$Key' ($($brush.GetType().FullName)) konnte nicht gesetzt werden: $($_.Exception.Message)"
        Write-Warning $script:ThemeError
    }
}

function Update-ThemeBindings {
    # Alle gemerkten Element/Eigenschaft-Zuordnungen auf die aktuellen Brushes setzen; verwaiste Eintraege entfernen
    $dead = @()
    foreach ($b in @($script:ThemeBindings)) {
        $el = $b.Ref.Target
        if ($null -eq $el) { $dead += $b; continue }
        Set-BrushValue -Element $el -Property $b.Property -Key $b.Key
    }
    foreach ($d in $dead) { $script:ThemeBindings.Remove($d) }
}

function Set-WindowChrome {
    # Dunkle/helle Titelleiste (Windows 10 20H1+/11); Fehler sind unkritisch
    param([System.Windows.Window]$Window)
    try {
        $h = (New-Object System.Windows.Interop.WindowInteropHelper($Window)).EnsureHandle()
        $v = $(if ($script:ThemeName -eq 'Dark') { 1 } else { 0 })
        if ([WinImagerDwm]::DwmSetWindowAttribute($h, 20, [ref]$v, 4) -ne 0) { [void][WinImagerDwm]::DwmSetWindowAttribute($h, 19, [ref]$v, 4) }
    }
    catch { Write-Verbose "Titelleiste: $_" }
}

function Initialize-Theme {
    param([switch]$SkipStyles)
    # Brushes anlegen (veraenderbar, damit die Farben zur Laufzeit gewechselt werden koennen) und Styles laden
    $palette = Get-ThemePalette -Name Light
    foreach ($k in $palette.Keys) {
        $b = New-ThemeBrush -Hex $palette[$k]
        $script:ThemeBrushes[$k] = $b
        $script:Window.Resources[$k] = $b
    }
    if ($SkipStyles) { $script:ThemeError = 'Moderne Styles deaktiviert (-NoTheme)' }
    else {
    try {
        $path = Join-Path $PSScriptRoot 'Styles.xaml'
        $stream = [System.IO.File]::OpenRead($path)
        try { $dict = [System.Windows.Markup.XamlReader]::Load($stream) } finally { $stream.Dispose() }
        [void]$script:Window.Resources.MergedDictionaries.Add($dict)
    }
    catch {
        $script:ThemeError = $_.Exception.Message
        Write-Warning "Styles.xaml konnte nicht geladen werden - Standarddesign aktiv: $($_.Exception.Message)"
    }
    }
    Set-BrushRef -Element $script:Window -Property ([System.Windows.Window]::BackgroundProperty) -Key 'BrushWindow'
    Set-BrushRef -Element $script:Window -Property ([System.Windows.Window]::ForegroundProperty) -Key 'BrushText'
}

function Set-Theme {
    # Preference: System | Light | Dark
    param([ValidateSet('System', 'Light', 'Dark')][string]$Preference = 'System', [switch]$NoSave)
    $script:ThemePreference = $Preference
    $script:ThemeName = Resolve-ThemeName -Preference $Preference -AppsUseLightTheme (Get-WindowsAppsTheme)
    $palette = Get-ThemePalette -Name $script:ThemeName
    try {
        # Brushes austauschen statt Farbe aendern (kann schreibgeschuetzt sein); DynamicResource-Verweise aktualisieren sich dadurch selbst
        foreach ($k in $palette.Keys) {
            $b = New-ThemeBrush -Hex $palette[$k]
            $script:ThemeBrushes[$k] = $b
            $script:Window.Resources[$k] = $b
        }
        Update-ThemeBindings
    }
    catch { $script:ThemeError = "Farbwechsel nicht moeglich: $($_.Exception.Message)"; Write-Warning $script:ThemeError }
    Set-WindowChrome -Window $script:Window
    foreach ($w in @($script:OpenDialogs)) { if ($w) { Set-WindowChrome -Window $w } }
    if (-not $NoSave) { Save-UiSettings -Theme $Preference }
}

$script:OpenDialogs = New-Object System.Collections.ArrayList

function Initialize-DialogWindow {
    # Dialoge teilen Brushes/Styles mit dem Hauptfenster und bekommen die Titelleiste passend zum Theme
    param([System.Windows.Window]$Window)
    $Window.Resources = $script:Window.Resources
    $Window.FontFamily = New-Object System.Windows.Media.FontFamily('Segoe UI')
    $Window.FontSize = 13
    Set-BrushRef -Element $Window -Property ([System.Windows.Window]::BackgroundProperty) -Key 'BrushWindow'
    Set-BrushRef -Element $Window -Property ([System.Windows.Window]::ForegroundProperty) -Key 'BrushText'
    [void]$script:OpenDialogs.Add($Window)
    $Window.Add_SourceInitialized({ param($s, $e) Set-WindowChrome -Window $s })
    $Window.Add_Closed({ param($s, $e) $script:OpenDialogs.Remove($s) })
}
