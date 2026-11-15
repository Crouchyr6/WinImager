# WinImager ISO Builder - Root-Modul: laedt alle Bibliotheksdateien in einen gemeinsamen Modulbereich.
$lib = Join-Path $PSScriptRoot 'lib'
foreach ($f in 'Common', 'Native', 'Config', 'Dism', 'Image', 'Language', 'IsoDetect', 'Updates', 'Catalog', 'Cab', 'Drivers', 'Dell',
    'Software', 'Customize', 'ThemeModel', 'Unattend', 'WinPE', 'BootWim', 'ImageSettings', 'SmokeTest', 'Payload', 'IsoBuild', 'Phase2', 'Prereq', 'GuiModel') {
    $p = Join-Path $lib ($f + '.ps1')
    if (Test-Path -LiteralPath $p) { . $p }
}
Export-ModuleMember -Function * -Variable @()
