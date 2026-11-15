# Farbpaletten und Einstellungen der Oberflaeche (rein, ohne WPF - testbar).
# Die Styles in src\gui\Styles.xaml verweisen ausschliesslich auf die hier definierten Schluessel (DynamicResource).

function Get-ThemePalette {
    # Hell = ruhiges Grau/Weiss mit blauem Akzent; Dunkel = Anthrazit (WCAG-taugliche Kontraste fuer Text auf Flaechen).
    param([Parameter(Mandatory)][ValidateSet('Light', 'Dark')][string]$Name)
    if ($Name -eq 'Dark') {
        [ordered]@{
            BrushWindow = '#16181D'; BrushSurface = '#1F232A'; BrushSurfaceAlt = '#2A2F38'; BrushBorder = '#3A404B'
            BrushText = '#E8EAED'; BrushTextMuted = '#9AA3B0'; BrushAccent = '#4C9AFF'; BrushAccentHover = '#6BB0FF'; BrushAccentText = '#0B1220'
            BrushHover = '#323844'; BrushSelected = '#2B4A73'; BrushInput = '#191C22'; BrushDanger = '#FF6B6B'; BrushScroll = '#566074'
        }
    }
    else {
        [ordered]@{
            BrushWindow = '#F3F5F8'; BrushSurface = '#FFFFFF'; BrushSurfaceAlt = '#EEF1F5'; BrushBorder = '#D5DAE1'
            BrushText = '#1B1F27'; BrushTextMuted = '#5B6573'; BrushAccent = '#0F62FE'; BrushAccentHover = '#0B4FD1'; BrushAccentText = '#FFFFFF'
            BrushHover = '#E4E9F0'; BrushSelected = '#D6E4FF'; BrushInput = '#FFFFFF'; BrushDanger = '#C62828'; BrushScroll = '#B3BBC8'
        }
    }
}

function Resolve-ThemeName {
    # 'System' folgt der Windows-Einstellung (AppsUseLightTheme: 0 = dunkel, 1 = hell); ungueltige Werte -> Light.
    param([string]$Preference = 'System', $AppsUseLightTheme = $null)
    switch ($Preference) {
        'Dark' { 'Dark' }
        'Light' { 'Light' }
        default { if ($null -ne $AppsUseLightTheme -and [int]$AppsUseLightTheme -eq 0) { 'Dark' } else { 'Light' } }
    }
}

function ConvertFrom-UiSettings {
    # Benutzereinstellungen (%APPDATA%\WinImagerIsoBuilder\ui.json) tolerant einlesen
    param([string]$Json)
    $theme = 'System'
    try {
        if ($Json) { $o = ConvertFrom-Json -InputObject $Json; if (@('System', 'Light', 'Dark') -contains [string]$o.theme) { $theme = [string]$o.theme } }
    }
    catch { Write-Verbose "ui.json ungueltig: $_" }
    [pscustomobject]@{ Theme = $theme }
}

function Get-StyleBrushKeys {
    # Alle in einer XAML-Datei per DynamicResource referenzierten Brush-Schluessel
    param([Parameter(Mandatory)][string]$XamlPath)
    $t = Get-Content -LiteralPath $XamlPath -Raw
    @([regex]::Matches($t, '\{DynamicResource\s+(\w+)\}') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
}
