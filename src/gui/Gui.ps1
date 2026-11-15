# WinImager ISO Builder - Oberflaeche (WPF), Aufbau angelehnt an NTLite:
# links die Navigation (Quelle -> Integration -> Setup -> Anwenden), rechts die Einstellungen der Seite,
# oben Presets (= JSON-Konfiguration). Die GUI bearbeitet nur die Konfiguration und startet Build-WinImagerIso.ps1.
# Es werden keine Passwoerter und keine Agent-Inhalte angezeigt oder gespeichert.
param([string]$ConfigPath, [switch]$NoTheme)   # -NoTheme: Standarddesign (Rueckfall, falls das moderne Design auf dem System nicht laeuft)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Data
Add-Type -AssemblyName System.Windows.Forms

$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Import-Module (Join-Path $root 'src\WinImager.psm1') -Force
. (Join-Path $PSScriptRoot 'Theme.ps1')
if (-not $ConfigPath) { $ConfigPath = Join-Path $root 'config\build.config.json' }

$script:State = @{ Path = $ConfigPath; Config = $null; Ctl = @{}; Grids = @{}; AppChecks = @{}; AppExtra = $null; Proc = $null; LogPos = 0L; LogFile = $null; StartTime = $null; Abort = 0 }
$script:Pages = Get-GuiPages
$script:GridDefs = Get-GuiGridDefinitions

function Show-Info { param([string]$Text, [string]$Title = 'WinImager ISO Builder', [string]$Icon = 'Information')
    [void][System.Windows.MessageBox]::Show($Text, $Title, 'OK', $Icon)
}

function Show-InputDialog {
    param([string]$Title, [string]$Prompt, [string]$Default = '')
    $w = New-Object System.Windows.Window
    Initialize-DialogWindow $w
    $w.Title = $Title; $w.SizeToContent = 'WidthAndHeight'; $w.WindowStartupLocation = 'CenterScreen'; $w.ResizeMode = 'NoResize'
    $sp = New-Object System.Windows.Controls.StackPanel; $sp.Margin = '16'
    $tb = New-Object System.Windows.Controls.TextBlock; $tb.Text = $Prompt; $tb.Margin = '0,0,0,8'; $tb.MaxWidth = 420; $tb.TextWrapping = 'Wrap'
    $box = New-Object System.Windows.Controls.TextBox; $box.Text = $Default; $box.MinWidth = 360
    $bp = New-Object System.Windows.Controls.StackPanel; $bp.Orientation = 'Horizontal'; $bp.HorizontalAlignment = 'Right'; $bp.Margin = '0,12,0,0'
    $ok = New-Object System.Windows.Controls.Button; $ok.Content = 'OK'; $ok.Width = 80; $ok.IsDefault = $true; $ok.Margin = '0,0,8,0'
    $cn = New-Object System.Windows.Controls.Button; $cn.Content = 'Abbrechen'; $cn.Width = 80; $cn.IsCancel = $true
    $ok.Tag = $w
    $ok.Add_Click({ param($s, $e) $s.Tag.DialogResult = $true })
    [void]$bp.Children.Add($ok); [void]$bp.Children.Add($cn)
    [void]$sp.Children.Add($tb); [void]$sp.Children.Add($box); [void]$sp.Children.Add($bp)
    $w.Content = $sp
    if ($w.ShowDialog()) { return $box.Text }
    $null
}

function Resolve-Pick {
    param([string]$Pick, [string]$Filter, [string]$Current)
    if ($Pick -eq 'folder') {
        $d = New-Object System.Windows.Forms.FolderBrowserDialog
        if ($d.ShowDialog() -eq 'OK') { return $d.SelectedPath }
    }
    else {
        $d = New-Object Microsoft.Win32.OpenFileDialog
        if ($Filter) { $d.Filter = $Filter }
        if ($d.ShowDialog()) { return $d.FileName }
    }
    $null
}

function New-FieldRow {
    # Steuerelemente werden ohne Closures angebunden (Tag + Sender), damit Script-Variablen/-Funktionen im Handler sichtbar bleiben.
    param($Field)
    $row = New-Object System.Windows.Controls.StackPanel
    $row.Margin = '0,0,0,10'
    $type = $Field.Type
    $kind = 'text'
    if ($type -eq 'bool') {
        $c = New-Object System.Windows.Controls.CheckBox; $c.Content = $Field.Label
        [void]$row.Children.Add($c)
        $kind = 'check'
    }
    else {
        $l = New-Object System.Windows.Controls.TextBlock; $l.Text = $Field.Label; $l.Margin = '0,0,0,3'; $l.FontWeight = 'SemiBold'
        [void]$row.Children.Add($l)
        if ($type -eq 'enum') {
            $c = New-Object System.Windows.Controls.ComboBox; $c.MaxWidth = 460; $c.HorizontalAlignment = 'Left'; $c.MinWidth = 260
            foreach ($o in $Field.Options) { [void]$c.Items.Add($o) }
            [void]$row.Children.Add($c)
            $kind = 'combo'
        }
        elseif ($type -eq 'lines') {
            $c = New-Object System.Windows.Controls.TextBox; $c.AcceptsReturn = $true; $c.Height = 70; $c.MaxWidth = 460; $c.HorizontalAlignment = 'Left'; $c.MinWidth = 260; $c.VerticalScrollBarVisibility = 'Auto'
            [void]$row.Children.Add($c)
        }
        else {
            $dock = New-Object System.Windows.Controls.DockPanel; $dock.LastChildFill = $true; $dock.MaxWidth = 640; $dock.HorizontalAlignment = 'Left'
            $c = New-Object System.Windows.Controls.TextBox; $c.MinWidth = 300
            if ($type -eq 'path') {
                $b = New-Object System.Windows.Controls.Button; $b.Content = [string][char]0x2026; $b.MinWidth = 36; $b.Padding = '0,0'; $b.Margin = '6,0,0,0'
                [System.Windows.Controls.DockPanel]::SetDock($b, 'Right')
                $b.Tag = @{ Box = $c; Pick = $Field.Pick; Filter = $Field.Filter }
                $b.Add_Click({ param($s, $e) $t = $s.Tag; $r = Resolve-Pick -Pick $t.Pick -Filter $t.Filter -Current $t.Box.Text; if ($r) { $t.Box.Text = $r } })
                [void]$dock.Children.Add($b)
            }
            if ($type -eq 'int') { $c.Width = 120 }
            [void]$dock.Children.Add($c)
            [void]$row.Children.Add($dock)
        }
    }
    $script:State.Ctl[$Field.Path] = @{ Control = $c; Kind = $kind; Type = $type }
    $row
}

function Get-ControlValue {
    param($Ctl)
    switch ($Ctl.Kind) {
        'check' { $Ctl.Control.IsChecked -eq $true }
        'combo' { [string]$Ctl.Control.SelectedItem }
        default { $Ctl.Control.Text }
    }
}

function Set-ControlValue {
    param($Ctl, $Value)
    switch ($Ctl.Kind) {
        'check' { $Ctl.Control.IsChecked = [bool]$Value }
        'combo' { $Ctl.Control.SelectedItem = [string]$Value }
        default { $Ctl.Control.Text = [string]$Value }
    }
}

function New-GridEditor {
    param([string]$Grid)
    $def = $script:GridDefs[$Grid]
    $dt = New-Object System.Data.DataTable
    foreach ($col in $def.Columns) { [void]$dt.Columns.Add($col.Name, [string]) }
    $dg = New-Object System.Windows.Controls.DataGrid
    $dg.AutoGenerateColumns = $false; $dg.CanUserAddRows = $true; $dg.Height = 190; $dg.Margin = '0,6,0,6'
    foreach ($col in $def.Columns) {
        if ($col.Options) {
            $c = New-Object System.Windows.Controls.DataGridComboBoxColumn
            $c.ItemsSource = $col.Options
            $c.SelectedItemBinding = New-Object System.Windows.Data.Binding($col.Name)
        }
        else {
            $c = New-Object System.Windows.Controls.DataGridTextColumn
            $c.Binding = New-Object System.Windows.Data.Binding($col.Name)
        }
        $c.Header = $col.Header; $c.Width = New-Object System.Windows.Controls.DataGridLength(1, 'Star')
        [void]$dg.Columns.Add($c)
    }
    $dg.ItemsSource = $dt.DefaultView
    $script:State.Grids[$Grid] = @{ Table = $dt; Grid = $dg }
    $dg
}

function Update-UiFromConfig {
    param($Cfg)
    if ($script:State.AppExtra) {
        $sel = Split-AppSelection -Remove @((Get-ByPath -Object $Cfg -Path 'apps.remove')) -Curated @(Get-AppCandidates | ForEach-Object { $_.Pattern })
        foreach ($k in $script:State.AppChecks.Keys) { $script:State.AppChecks[$k].IsChecked = ($sel.Checked -contains $k) }
        $script:State.AppExtra.Text = (@($sel.Extra) -join "`r`n")
    }
    foreach ($p in $script:State.Ctl.Keys) {
        $ctl = $script:State.Ctl[$p]
        $v = Get-ByPath -Object $Cfg -Path $p
        Set-ControlValue -Ctl $ctl -Value (ConvertTo-GuiText -Type $ctl.Type -Value $v)
    }
    foreach ($g in $script:State.Grids.Keys) {
        $dt = $script:State.Grids[$g].Table
        $dt.Rows.Clear()
        foreach ($r in (ConvertTo-GridRows -Grid $g -Items (Get-ByPath -Object $Cfg -Path $script:GridDefs[$g].ConfigPath))) {
            $nr = $dt.NewRow()
            foreach ($col in $script:GridDefs[$g].Columns) { $nr[$col.Name] = [string]$r[$col.Name] }
            [void]$dt.Rows.Add($nr)
        }
    }
}

function Get-ConfigFromUi {
    $cfg = ConvertTo-HashtableDeep $script:State.Config   # unbekannte/nicht editierbare Teile bleiben erhalten
    if ($script:State.AppExtra) {
        $checked = @($script:State.AppChecks.Keys | Where-Object { $script:State.AppChecks[$_].IsChecked -eq $true } | Sort-Object)
        $extra = @(([string]$script:State.AppExtra.Text -split "`r?`n") | ForEach-Object { $_.Trim() } | Where-Object { $_ })
        Set-ByPath -Object $cfg -Path 'apps.remove' -Value @(Join-AppSelection -Checked $checked -Extra $extra)
    }
    foreach ($p in $script:State.Ctl.Keys) {
        $ctl = $script:State.Ctl[$p]
        Set-ByPath -Object $cfg -Path $p -Value (ConvertFrom-GuiText -Type $ctl.Type -Value (Get-ControlValue -Ctl $ctl))
    }
    foreach ($g in $script:State.Grids.Keys) {
        $rows = @()
        foreach ($dr in $script:State.Grids[$g].Table.Rows) {
            $h = @{}
            foreach ($col in $script:GridDefs[$g].Columns) { $h[$col.Name] = [string]$dr[$col.Name] }
            $rows += $h
        }
        Set-ByPath -Object $cfg -Path $script:GridDefs[$g].ConfigPath -Value (ConvertFrom-GridRows -Grid $g -Rows $rows)
    }
    $cfg
}

function Test-UiConfig {
    param([switch]$Quiet)
    $cfg = Get-ConfigFromUi
    $errs = @(Test-WinImagerConfig -Config $cfg)
    if ($errs.Count -gt 0) {
        if (-not $Quiet) { Show-Info -Text ("Bitte korrigieren:`n`n- " + ($errs -join "`n- ")) -Title 'Konfiguration ungueltig' -Icon 'Warning' }
        return $null
    }
    if (-not $Quiet) { Show-Info -Text 'Konfiguration ist gueltig.' }
    $cfg
}

function Save-UiConfig {
    param([string]$Path)
    $cfg = Get-ConfigFromUi
    Save-WinImagerConfig -Config $cfg -Path $Path
    $script:State.Config = $cfg; $script:State.Path = $Path
    $script:Window.Title = "WinImager ISO Builder - " + (Split-Path -Leaf $Path)
}

# ---------------- ISO-Erkennung ----------------
function Invoke-IsoDetectUi {
    # Erkennt Windows- und Sprach-/FoD-ISO in den Suchordnern und traegt sie in die Felder ein (nur fuer gefundene Arten).
    # -Silent: keine Meldungsfenster (Start der GUI); das Ergebnis erscheint in der Statuszeile.
    param([switch]$Silent)
    if ($script:State.Proc -and -not $script:State.Proc.HasExited) {   # ein laufender Build haengt dieselben ISOs ein
        if (-not $Silent) { Show-Info -Text 'Es laeuft bereits ein Vorgang.' -Icon 'Warning' }
        return
    }
    try {
        if (-not (Test-IsAdministrator)) {
            $t = 'ISO-Erkennung braucht Administratorrechte (die ISOs werden kurz eingehaengt). Bitte Start-Gui.cmd verwenden.'
            if ($Silent) { $status.Text = $t } else { Show-Info -Text $t -Title 'ISO-Erkennung' -Icon 'Warning' }
            return
        }
        $cfg = Get-ConfigFromUi
        $script:Window.Cursor = [System.Windows.Input.Cursors]::Wait
        try { $res = Invoke-IsoAutoDetect -Config $cfg -Root $root }
        finally { $script:Window.Cursor = $null }
        $msgs = @(Set-DetectedIsoPaths -Config $cfg -Result $res -Root $root)
        foreach ($p in 'source.isoPath', 'languages.lpFodIsoPath') {
            Set-ControlValue -Ctl $script:State.Ctl[$p] -Value (Get-ByPath -Object $cfg -Path $p)
        }
        $text = (@($msgs) + @($res.Warnings | ForEach-Object { 'Hinweis: ' + $_ })) -join "`n"
        if (-not $text) { $text = 'Keine ISOs gefunden.' }
        if ($Silent) { $status.Text = 'ISO-Erkennung: ' + (@($msgs) -join ' | ') + $(if (@($res.Warnings).Count -gt 0) { ' (Hinweise: Button "ISOs jetzt automatisch erkennen")' } else { '' }) }
        else { Show-Info -Text $text -Title 'ISO-Erkennung' -Icon $(if ($msgs.Count -gt 0) { 'Information' } else { 'Warning' }) }
    }
    catch {
        $script:Window.Cursor = $null
        $t = 'ISO-Erkennung fehlgeschlagen: ' + $_.Exception.Message
        if ($Silent) { $status.Text = $t } else { Show-Info -Text $t -Title 'ISO-Erkennung' -Icon 'Error' }
    }
}

# ---------------- Treiber-Aufgaben (eigener Prozess, UI bleibt bedienbar) ----------------
function Set-DriverRows {
    # Modelle in die Tabelle uebernehmen (gleiche ID = ersetzen)
    param($Models)
    $dt = $script:State.Grids['drivers'].Table
    foreach ($m in @($Models)) {
        $row = @($dt.Rows | Where-Object { [string]$_['id'] -eq [string]$m.id }) | Select-Object -First 1
        if (-not $row) { $row = $dt.NewRow(); [void]$dt.Rows.Add($row) }
        $row['id'] = [string]$m.id; $row['match'] = (@($m.match) -join ', '); $row['path'] = [string]$m.path; $row['dellSystemId'] = [string]$m.dellSystemId
        if ($null -eq $row['scope'] -or $row['scope'] -is [System.DBNull]) { $row['scope'] = '' }
    }
}

function Invoke-DriverAction {
    # Startet Invoke-DriverTask.ps1, zeigt einen Fortschrittsdialog mit Live-Log und liefert das Ergebnisobjekt.
    param([string]$Action, [string[]]$SystemIds = @(), [string]$Title = 'Treiber', [switch]$Silent, [string]$SourcePath = '', [string]$ModelId = '', [string[]]$Match = @())
    $cfg = Test-UiConfig -Quiet
    if (-not $cfg) { [void](Test-UiConfig); return $null }
    $workDir = Resolve-WinImagerPath $cfg.paths.workDir $root
    New-Item -ItemType Directory -Path $workDir -Force | Out-Null
    $runCfg = Join-Path $workDir 'gui-drivertask.config.json'
    $out = Join-Path $workDir 'drivertask.result.json'
    Save-WinImagerConfig -Config $cfg -Path $runCfg
    Remove-Item -LiteralPath $out -Force -ErrorAction SilentlyContinue
    $argLine = '-NoProfile -ExecutionPolicy Bypass -File "{0}" -Action {1} -ConfigPath "{2}" -OutFile "{3}"' -f (Join-Path $root 'Invoke-DriverTask.ps1'), $Action, $runCfg, $out
    if ($SystemIds.Count -gt 0) { $argLine += ' -SystemIds ' + (($SystemIds | ForEach-Object { '"' + $_ + '"' }) -join ',') }
    if ($SourcePath) { $argLine += ' -SourcePath "{0}"' -f $SourcePath }
    if ($ModelId) { $argLine += ' -ModelId "{0}"' -f $ModelId }
    if ($Match.Count -gt 0) { $argLine += ' -Match ' + (($Match | ForEach-Object { '"' + $_ + '"' }) -join ',') }
    $logRoot = Resolve-WinImagerPath $cfg.paths.logDir $root
    $start = Get-Date
    $proc = Start-Process -FilePath 'powershell.exe' -ArgumentList $argLine -WindowStyle Hidden -PassThru

    $w = New-Object System.Windows.Window
    Initialize-DialogWindow $w
    $w.Title = $Title; $w.Width = 760; $w.Height = 440; $w.WindowStartupLocation = 'CenterOwner'; $w.Owner = $script:Window
    $sp = New-Object System.Windows.Controls.DockPanel; $sp.Margin = '18'
    $pb = New-Object System.Windows.Controls.ProgressBar; $pb.IsIndeterminate = $true; $pb.Height = 6; $pb.Margin = '0,0,0,10'
    [System.Windows.Controls.DockPanel]::SetDock($pb, 'Top')
    $lb = New-Object System.Windows.Controls.TextBox; $lb.IsReadOnly = $true; $lb.FontFamily = 'Consolas'; $lb.FontSize = 12; $lb.VerticalScrollBarVisibility = 'Auto'; $lb.TextWrapping = 'Wrap'
    [void]$sp.Children.Add($pb); [void]$sp.Children.Add($lb)
    $w.Content = $sp
    $timer = New-Object System.Windows.Threading.DispatcherTimer
    $timer.Interval = [TimeSpan]::FromSeconds(1)
    $timer.Tag = @{ Proc = $proc; Win = $w; Box = $lb; LogRoot = $logRoot; Start = $start; File = $null; Pos = 0L }
    $timer.Add_Tick({
            param($s, $e)
            $st = $s.Tag
            if (-not $st.File -and (Test-Path -LiteralPath $st.LogRoot)) {
                $d = Get-ChildItem -LiteralPath $st.LogRoot -Directory | Where-Object { $_.CreationTime -ge $st.Start.AddSeconds(-5) -and (Test-Path -LiteralPath (Join-Path $_.FullName 'drivers.log')) } | Sort-Object Name -Descending | Select-Object -First 1
                if ($d) { $st.File = Join-Path $d.FullName 'drivers.log' }
            }
            if ($st.File) {
                try {
                    $fs = [System.IO.File]::Open($st.File, 'Open', 'Read', 'ReadWrite')
                    try { [void]$fs.Seek($st.Pos, 'Begin'); $txt = (New-Object System.IO.StreamReader($fs, [System.Text.Encoding]::UTF8)).ReadToEnd(); $st.Pos = $fs.Position } finally { $fs.Dispose() }
                    if ($txt) { $st.Box.AppendText($txt); $st.Box.ScrollToEnd() }
                } catch { Write-Verbose "Log lesen: $_" }
            }
            if ($st.Proc.HasExited) { $s.Stop(); $st.Win.Close() }
        })
    $timer.Start()
    [void]$w.ShowDialog()
    $timer.Stop()
    $res = $null
    if (Test-Path -LiteralPath $out) { $res = ConvertFrom-Json (Get-Content -LiteralPath $out -Raw) }
    if ($Silent) { return $res }
    if (-not $res -or -not $res.ok) { Show-Info -Text $(if ($res) { $res.message } else { 'Aufgabe wurde ohne Ergebnis beendet (siehe Log).' }) -Title $Title -Icon 'Error'; return $res }
    $models = @($res.models | ForEach-Object { [ordered]@{ id = $_.id; match = @($_.match); path = $_.path; dellSystemId = [string]$_.dellSystemId } })
    if ($models.Count -gt 0) { Set-DriverRows -Models $models }
    Show-Info -Text ($res.message + $(if ($models.Count -gt 0) { "`n`nPakete: " + (($models | ForEach-Object { $_.id }) -join ', ') } else { '' })) -Title $Title
    $res
}

function Show-DellModelSearch {
    $res = Invoke-DriverAction -Action 'ListCatalog' -Title 'Dell-Katalog laden' -Silent
    if (-not $res -or -not $res.ok) {
        $hint = "`n`nDetails: Datei drivers.log im neuesten Unterordner des Log-Verzeichnisses (Standard: logs)."
        Show-Info -Text ($(if ($res) { $res.message } else { 'Katalog konnte nicht geladen werden.' }) + $hint) -Title 'Dell-Katalog' -Icon 'Error'; return
    }
    $all = @($res.catalog)
    $w = New-Object System.Windows.Window
    Initialize-DialogWindow $w
    $w.Title = "Dell-Modell suchen ($($all.Count) Modelle)"; $w.Width = 820; $w.Height = 600; $w.WindowStartupLocation = 'CenterOwner'; $w.Owner = $script:Window
    $dp = New-Object System.Windows.Controls.DockPanel; $dp.Margin = '16'
    $filter = New-Object System.Windows.Controls.TextBox; $filter.Margin = '0,0,0,10'; $filter.ToolTip = 'Modellname oder System-ID, z. B. "Latitude 5350" oder "0CB5"'
    [System.Windows.Controls.DockPanel]::SetDock($filter, 'Top')
    $bp = New-Object System.Windows.Controls.StackPanel; $bp.Orientation = 'Horizontal'; $bp.HorizontalAlignment = 'Right'; $bp.Margin = '0,10,0,0'
    [System.Windows.Controls.DockPanel]::SetDock($bp, 'Bottom')
    $list = New-Object System.Windows.Controls.ListBox; $list.SelectionMode = 'Extended'; $list.FontFamily = 'Consolas'
    $fill = {
        param($lb, $items, $text)
        $lb.Items.Clear()
        foreach ($m in $items) {
            if ($text -and $m.name -notlike "*$text*" -and $m.systemId -notlike "*$text*") { continue }
            $li = New-Object System.Windows.Controls.ListBoxItem
            $li.Content = ('{0,-34} {1,-5} v{2,-4} {3} {4,6} MB  {5}' -f $m.name, $m.systemId, $m.version, $m.date, $m.sizeMb, $m.format)
            $li.Tag = $m.systemId
            [void]$lb.Items.Add($li)
        }
    }
    & $fill $list $all ''
    $filter.Tag = @{ List = $list; All = $all; Fill = $fill }
    $filter.Add_TextChanged({ param($s, $e) $t = $s.Tag; & $t.Fill $t.List $t.All $s.Text })
    $ok = New-Object System.Windows.Controls.Button; $ok.Content = 'Laden und importieren'; $ok.Padding = '14,5'; $ok.Margin = '0,0,8,0'; $ok.Tag = @{ List = $list; Win = $w }
    $ok.Add_Click({ param($s, $e) $t = $s.Tag; if ($t.List.SelectedItems.Count -gt 0) { $t.Win.DialogResult = $true } })
    $cn = New-Object System.Windows.Controls.Button; $cn.Content = 'Abbrechen'; $cn.Padding = '14,5'; $cn.IsCancel = $true
    [void]$bp.Children.Add($ok); [void]$bp.Children.Add($cn)
    [void]$dp.Children.Add($filter); [void]$dp.Children.Add($bp); [void]$dp.Children.Add($list)
    $w.Content = $dp
    if (-not $w.ShowDialog()) { return }
    $ids = @($list.SelectedItems | ForEach-Object { [string]$_.Tag })
    [void](Invoke-DriverAction -Action 'ImportDell' -SystemIds $ids -Title ('{0} Dell-Paket(e) laden' -f $ids.Count))
}

# ---------------- Sprachauswahl (Dialog) ----------------
function Set-LanguageSelection {
    # Schreibt die Auswahl in die Felder der Seite "Sprachen" (testbar ohne Dialog)
    param([string]$Base, [string[]]$Additional, [string]$InputLocale, [string]$TimeZone, [string[]]$Fods)
    Set-ControlValue -Ctl $script:State.Ctl['languages.base'] -Value $Base
    Set-ControlValue -Ctl $script:State.Ctl['languages.additional'] -Value (@($Additional | Where-Object { $_ -and $_ -ne $Base }) -join "`r`n")
    Set-ControlValue -Ctl $script:State.Ctl['languages.inputLocale'] -Value $InputLocale
    Set-ControlValue -Ctl $script:State.Ctl['languages.timeZone'] -Value $TimeZone
    Set-ControlValue -Ctl $script:State.Ctl['languages.fods'] -Value (@($Fods | Where-Object { $_ }) -join "`r`n")
}

function Update-LanguageDialogList {
    # Liste der zusaetzlichen Sprachen nach Filter neu fuellen; Auswahl bleibt ueber Filterwechsel erhalten
    $d = $script:LangDlg
    $d.Filling = $true
    try {
        $d.List.Items.Clear()
        $txt = [string]$d.Filter.Text
        foreach ($c in $d.Choices) {
            if ($txt -and $c.Text -notlike "*$txt*") { continue }
            $li = New-Object System.Windows.Controls.ListBoxItem
            $li.Content = $c.Text; $li.Tag = $c.Tag
            [void]$d.List.Items.Add($li)
            if ($d.Selected.ContainsKey($c.Tag)) { $li.IsSelected = $true }
        }
    }
    finally { $d.Filling = $false }
}

function Set-LanguageDialogChoices {
    # Basissprach-Auswahl und Liste aus den (ggf. aus der ISO gelesenen) Sprachen aufbauen
    param([string[]]$Available = @())
    $d = $script:LangDlg
    $d.Choices = @(Get-LanguageChoices -Available $Available -Include @($d.Selected.Keys) + @($d.Base))
    $d.BaseBox.Items.Clear(); $d.TextToTag = @{}
    foreach ($c in $d.Choices) { [void]$d.BaseBox.Items.Add($c.Text); $d.TextToTag[$c.Text] = $c.Tag }
    $cur = $d.Choices | Where-Object { $_.Tag -eq $d.Base } | Select-Object -First 1
    if ($cur) { $d.BaseBox.SelectedItem = $cur.Text }
    Update-LanguageDialogList
}

function Show-LanguageDialog {
    $get = { param($p) [string](Get-ControlValue -Ctl $script:State.Ctl[$p]) }
    $curBase = (& $get 'languages.base').Trim()
    $curAdd = @(((& $get 'languages.additional') -split "`r?`n") | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    $curKbd = (& $get 'languages.inputLocale').Trim()
    $curTz = (& $get 'languages.timeZone').Trim()
    $curFods = @(((& $get 'languages.fods') -split "`r?`n") | ForEach-Object { $_.Trim() } | Where-Object { $_ })

    $w = New-Object System.Windows.Window
    Initialize-DialogWindow $w
    $w.Title = 'Sprachen auswaehlen'; $w.Width = 780; $w.Height = 740; $w.WindowStartupLocation = 'CenterOwner'; $w.Owner = $script:Window
    $dp = New-Object System.Windows.Controls.DockPanel; $dp.Margin = '16'
    $top = New-Object System.Windows.Controls.StackPanel
    [System.Windows.Controls.DockPanel]::SetDock($top, 'Top')
    $lbl = { param($t) $x = New-Object System.Windows.Controls.TextBlock; $x.Text = $t; $x.FontWeight = 'SemiBold'; $x.Margin = '0,10,0,4'; $x }

    # Quelle der Sprachpakete
    $srcInfo = New-Object System.Windows.Controls.TextBlock; $srcInfo.TextWrapping = 'Wrap'; $srcInfo.Margin = '0,0,0,4'
    $srcInfo.Text = 'Es wird eine Auswahl gaengiger Sprachen angezeigt. Mit "Aus ISO/Ordner einlesen" werden nur Sprachen angeboten, die in Ihrer Languages-and-Optional-Features-Quelle wirklich vorhanden sind.'
    Set-BrushRef -Element $srcInfo -Property ([System.Windows.Controls.TextBlock]::ForegroundProperty) -Key 'BrushTextMuted'
    $scan = New-Object System.Windows.Controls.Button; $scan.Content = 'Aus ISO/Ordner einlesen'; $scan.Padding = '10,3'; $scan.HorizontalAlignment = 'Left'
    [void]$top.Children.Add($srcInfo); [void]$top.Children.Add($scan)

    $baseBox = New-Object System.Windows.Controls.ComboBox
    $kbdBox = New-Object System.Windows.Controls.ComboBox
    $tzBox = New-Object System.Windows.Controls.ComboBox
    [void]$top.Children.Add((& $lbl 'Basissprache (Windows-Anzeigesprache)')); [void]$top.Children.Add($baseBox)

    $kbdMap = @{}
    foreach ($c in (Get-LanguageCatalog)) { $t = '{0}   [{1}]' -f $c.Name, $c.Keyboard; if (-not $kbdMap.ContainsKey($t)) { $kbdMap[$t] = $c.Keyboard; [void]$kbdBox.Items.Add($t) } }
    if ($curKbd -and -not ($kbdMap.Values -contains $curKbd)) { $t = 'Aktuell eingestellt   [{0}]' -f $curKbd; $kbdMap[$t] = $curKbd; [void]$kbdBox.Items.Add($t) }
    foreach ($t in $kbdMap.Keys) { if ($kbdMap[$t] -eq $curKbd) { $kbdBox.SelectedItem = $t } }
    [void]$top.Children.Add((& $lbl 'Tastatur')); [void]$top.Children.Add($kbdBox)

    $tzMap = @{}
    foreach ($z in (Get-TimeZoneChoices)) { $tzMap[$z.Text] = $z.Id; [void]$tzBox.Items.Add($z.Text) }
    if ($curTz -and -not ($tzMap.Values -contains $curTz)) { $t = 'Aktuell eingestellt   [{0}]' -f $curTz; $tzMap[$t] = $curTz; [void]$tzBox.Items.Add($t) }
    foreach ($t in $tzMap.Keys) { if ($tzMap[$t] -eq $curTz) { $tzBox.SelectedItem = $t } }
    [void]$top.Children.Add((& $lbl 'Zeitzone')); [void]$top.Children.Add($tzBox)

    # Features on Demand
    [void]$top.Children.Add((& $lbl 'Sprach-Features (Features on Demand, gelten fuer alle gewaehlten Sprachen)'))
    $fodPanel = New-Object System.Windows.Controls.WrapPanel
    $fodChecks = @{}
    foreach ($n in (@(Get-StandardFodNames) + $curFods | Select-Object -Unique)) {
        $cb = New-Object System.Windows.Controls.CheckBox; $cb.Content = $n; $cb.Margin = '0,2,16,2'; $cb.IsChecked = ($curFods -contains $n)
        $fodChecks[$n] = $cb; [void]$fodPanel.Children.Add($cb)
    }
    [void]$top.Children.Add($fodPanel)

    [void]$top.Children.Add((& $lbl 'Zusaetzliche Anzeigesprachen (Mehrfachauswahl mit Strg/Umschalt)'))
    $filter = New-Object System.Windows.Controls.TextBox; $filter.Margin = '0,0,0,6'; $filter.ToolTip = 'Filter, z. B. "fran" oder "en-"'
    [void]$top.Children.Add($filter)

    $bp = New-Object System.Windows.Controls.StackPanel; $bp.Orientation = 'Horizontal'; $bp.HorizontalAlignment = 'Right'; $bp.Margin = '0,10,0,0'
    [System.Windows.Controls.DockPanel]::SetDock($bp, 'Bottom')
    $ok = New-Object System.Windows.Controls.Button; $ok.Content = 'Uebernehmen'; $ok.Padding = '14,5'; $ok.Margin = '0,0,8,0'; $ok.Tag = $w
    $ok.Add_Click({ param($s, $e) $s.Tag.DialogResult = $true })
    $cn = New-Object System.Windows.Controls.Button; $cn.Content = 'Abbrechen'; $cn.Padding = '14,5'; $cn.IsCancel = $true
    [void]$bp.Children.Add($ok); [void]$bp.Children.Add($cn)
    $list = New-Object System.Windows.Controls.ListBox; $list.SelectionMode = 'Extended'

    $sel = @{}; foreach ($a in $curAdd) { $sel[$a] = $true }
    $script:LangDlg = @{ Selected = $sel; Base = $curBase; BaseBox = $baseBox; List = $list; Filter = $filter; Choices = @(); TextToTag = @{}; Filling = $false; FodChecks = $fodChecks; FodPanel = $fodPanel; SrcInfo = $srcInfo }

    $list.Add_SelectionChanged({
            param($s, $e)
            $d = $script:LangDlg
            if ($d.Filling) { return }
            foreach ($i in @($e.RemovedItems)) { $d.Selected.Remove([string]$i.Tag) }
            foreach ($i in @($e.AddedItems)) { $d.Selected[[string]$i.Tag] = $true }
        })
    $filter.Add_TextChanged({ param($s, $e) Update-LanguageDialogList })
    $baseBox.Add_SelectionChanged({
            param($s, $e)
            $d = $script:LangDlg
            $t = [string]$s.SelectedItem
            if ($t -and $d.TextToTag.ContainsKey($t)) { $d.Base = $d.TextToTag[$t] }
        })
    $scan.Add_Click({
            param($s, $e)
            $d = $script:LangDlg
            try {
                $p = Resolve-WinImagerPath ([string](Get-ControlValue -Ctl $script:State.Ctl['languages.lpFodIsoPath'])) $root
                if (-not $p -or -not (Test-Path -LiteralPath $p)) { Show-Info -Text "Die Languages-and-Optional-Features-ISO ist nicht gefunden. Bitte zuerst den Pfad im Feld 'Languages-and-Optional-Features-ISO' (Seite Sprachen) setzen.`n`nPfad: $p" -Title 'Sprachen' -Icon 'Warning'; return }
                $arch = $(if ([string]$script:State.Config.updates.catalog.architecture -eq 'arm64') { 'arm64' } else { 'amd64' })
                $r = Get-LanguageSource -Path $p -Architecture $arch
                if (@($r.Languages).Count -eq 0) { Show-Info -Text 'In der Quelle wurden keine Sprachpakete gefunden (erwartet: Microsoft-Windows-Client-Language-Pack_x64_<sprache>.cab).' -Title 'Sprachen' -Icon 'Warning'; return }
                Set-LanguageDialogChoices -Available @($r.Languages)
                foreach ($f in @($r.Fods.Values | ForEach-Object { $_ } | Select-Object -Unique)) {
                    if (-not $d.FodChecks.ContainsKey($f)) { $cb = New-Object System.Windows.Controls.CheckBox; $cb.Content = $f; $cb.Margin = '0,2,16,2'; $d.FodChecks[$f] = $cb; [void]$d.FodPanel.Children.Add($cb) }
                }
                $d.SrcInfo.Text = ('Quelle gelesen: {0} Sprachpakete gefunden. Nur diese werden angeboten.' -f @($r.Languages).Count)
            }
            catch { Show-Info -Text ("Quelle konnte nicht gelesen werden:`n`n" + $_.Exception.Message) -Title 'Sprachen' -Icon 'Error' }
        })
    Set-LanguageDialogChoices

    [void]$dp.Children.Add($top); [void]$dp.Children.Add($bp); [void]$dp.Children.Add($list)
    $w.Content = $dp
    if (-not $w.ShowDialog()) { return }
    $d = $script:LangDlg
    $kbd = $(if ($kbdBox.SelectedItem -and $kbdMap.ContainsKey([string]$kbdBox.SelectedItem)) { $kbdMap[[string]$kbdBox.SelectedItem] } else { $curKbd })
    $tz = $(if ($tzBox.SelectedItem -and $tzMap.ContainsKey([string]$tzBox.SelectedItem)) { $tzMap[[string]$tzBox.SelectedItem] } else { $curTz })
    $fods = @($d.FodChecks.Keys | Where-Object { $d.FodChecks[$_].IsChecked -eq $true } | Sort-Object)
    Set-LanguageSelection -Base $d.Base -Additional @($d.Selected.Keys | Sort-Object) -InputLocale $kbd -TimeZone $tz -Fods $fods
}

function Export-DefaultApps {
    # Exportiert die Standard-App-Zuordnungen des laufenden PCs (DISM /Online /Export-DefaultAppAssociations) und traegt die Datei ein
    $d = New-Object Microsoft.Win32.SaveFileDialog; $d.Filter = 'XML-Dateien (*.xml)|*.xml'; $d.FileName = 'DefaultAppAssociations.xml'
    $d.InitialDirectory = $(if (Test-Path -LiteralPath (Join-Path $root 'input')) { Join-Path $root 'input' } else { $root })
    if (-not $d.ShowDialog()) { return }
    try {
        $dism = Join-Path $env:SystemRoot 'System32\dism.exe'
        $o = & $dism /Online "/Export-DefaultAppAssociations:$($d.FileName)" 2>&1 | Out-String
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $d.FileName)) { Show-Info -Text ("Export fehlgeschlagen (Administratorrechte noetig):`n`n" + $o.Trim()) -Title 'Standard-Apps' -Icon 'Error'; return }
        Set-ControlValue -Ctl $script:State.Ctl['settings.defaultApps.associationsFile'] -Value $d.FileName
        Show-Info -Text "Exportiert nach:`n$($d.FileName)`n`nDie Datei enthaelt die Zuordnungen DIESES PCs. Vor dem Einsatz pruefen und ggf. kuerzen (Programme, die auf dem Zielsystem fehlen, sollten nicht enthalten sein)." -Title 'Standard-Apps'
    }
    catch { Show-Info -Text ("Export fehlgeschlagen:`n`n" + $_.Exception.Message) -Title 'Standard-Apps' -Icon 'Error' }
}

# ---------------- Inventar (Apps/Features/Capabilities aus der ISO) ----------------
function Add-ToLinesField {
    # Namen zu einem "lines"-Feld hinzufuegen (ohne Duplikate); bei Gegenliste entfernen
    param([string]$Path, [string[]]$Names, [string]$RemoveFromPath = '')
    $ctl = $script:State.Ctl[$Path]
    $cur = @(([string](Get-ControlValue -Ctl $ctl) -split "`r?`n") | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    Set-ControlValue -Ctl $ctl -Value (@(@($cur) + @($Names) | Select-Object -Unique) -join "`r`n")
    if ($RemoveFromPath) {
        $o = $script:State.Ctl[$RemoveFromPath]
        $oc = @(([string](Get-ControlValue -Ctl $o) -split "`r?`n") | ForEach-Object { $_.Trim() } | Where-Object { $_ -and ($Names -notcontains $_) })
        Set-ControlValue -Ctl $o -Value ($oc -join "`r`n")
    }
}

function Show-InventoryDialog {
    param($Inv)
    $w = New-Object System.Windows.Window
    Initialize-DialogWindow $w
    $w.Title = 'Inventar: ' + $Inv.edition; $w.Width = 760; $w.Height = 560; $w.WindowStartupLocation = 'CenterOwner'; $w.Owner = $script:Window
    $tabs = New-Object System.Windows.Controls.TabControl
    $mk = {
        param($Header, $Items, $Buttons)
        $ti = New-Object System.Windows.Controls.TabItem; $ti.Header = $Header
        $dp = New-Object System.Windows.Controls.DockPanel
        $bp = New-Object System.Windows.Controls.StackPanel; $bp.Orientation = 'Horizontal'; $bp.Margin = '6'
        [System.Windows.Controls.DockPanel]::SetDock($bp, 'Bottom')
        $lb = New-Object System.Windows.Controls.ListBox; $lb.SelectionMode = 'Extended'; $lb.Margin = '6'
        foreach ($it in $Items) {
            $li = New-Object System.Windows.Controls.ListBoxItem; $li.Content = $it.Text; $li.Tag = $it.Name
            if ($it.Disabled) { $li.IsEnabled = $false }
            [void]$lb.Items.Add($li)
        }
        foreach ($b in $Buttons) {
            $btn = New-Object System.Windows.Controls.Button; $btn.Content = $b.Text; $btn.Padding = '10,3'; $btn.Margin = '0,0,8,0'
            $btn.Tag = @{ List = $lb; Target = $b.Target; Other = $b.Other; Apps = [bool]$b.Apps }
            $btn.Add_Click({
                    param($s, $e)
                    $t = $s.Tag
                    $names = @($t.List.SelectedItems | ForEach-Object { [string]$_.Tag })
                    if ($names.Count -eq 0) { return }
                    if ($t.Apps) {
                        foreach ($n in $names) {
                            if ($script:State.AppChecks.ContainsKey($n)) { $script:State.AppChecks[$n].IsChecked = $true }
                            else { $cur = @(([string]$script:State.AppExtra.Text -split "`r?`n") | ForEach-Object { $_.Trim() } | Where-Object { $_ }); if ($cur -notcontains $n) { $script:State.AppExtra.Text = (@($cur) + $n) -join "`r`n" } }
                        }
                    }
                    else { Add-ToLinesField -Path $t.Target -Names $names -RemoveFromPath $t.Other }
                })
            [void]$bp.Children.Add($btn)
        }
        [void]$dp.Children.Add($bp); [void]$dp.Children.Add($lb)
        $ti.Content = $dp
        $ti
    }
    $apps = @($Inv.apps | ForEach-Object { @{ Name = $_.name; Text = $(if ($_.protected) { "$($_.name)   (geschuetzt)" } else { $_.name }); Disabled = [bool]$_.protected } })
    $feats = @($Inv.features | ForEach-Object { @{ Name = $_.name; Text = ('{0}   [{1}]' -f $_.name, $_.state) } })
    $caps = @($Inv.capabilities | ForEach-Object { @{ Name = $_.name; Text = ('{0}   [{1}]' -f $_.name, $_.state) } })
    [void]$tabs.Items.Add((& $mk ('Apps ({0})' -f $apps.Count) $apps @(@{ Text = 'Zum Entfernen vormerken'; Apps = $true })))
    [void]$tabs.Items.Add((& $mk ('Features ({0})' -f $feats.Count) $feats @(@{ Text = 'Aktivieren'; Target = 'features.enable'; Other = 'features.disable' }, @{ Text = 'Deaktivieren'; Target = 'features.disable'; Other = 'features.enable' })))
    [void]$tabs.Items.Add((& $mk ('Funktionen ({0})' -f $caps.Count) $caps @(@{ Text = 'Entfernen'; Target = 'capabilities.remove'; Other = 'capabilities.add' }, @{ Text = 'Installieren'; Target = 'capabilities.add'; Other = 'capabilities.remove' })))
    $w.Content = $tabs
    [void]$w.ShowDialog()
}

function Start-InventoryRead {
    $cfg = Test-UiConfig -Quiet
    if (-not $cfg) { [void](Test-UiConfig); return }
    $workDir = Resolve-WinImagerPath $cfg.paths.workDir $root
    New-Item -ItemType Directory -Path $workDir -Force | Out-Null
    $runCfg = Join-Path $workDir 'gui-inventory.config.json'
    $out = Join-Path $workDir 'inventory.latest.json'
    Save-WinImagerConfig -Config $cfg -Path $runCfg
    Remove-Item -LiteralPath $out -Force -ErrorAction SilentlyContinue
    $script:Window.Cursor = 'Wait'
    try {
        $argLine = '-NoProfile -ExecutionPolicy Bypass -File "{0}" -ConfigPath "{1}" -OutFile "{2}"' -f (Join-Path $root 'Export-ImageInventory.ps1'), $runCfg, $out
        $p = Start-Process -FilePath 'powershell.exe' -ArgumentList $argLine -WindowStyle Hidden -PassThru -Wait
    }
    finally { $script:Window.Cursor = 'Arrow' }
    if ($p.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $out)) { Show-Info -Text 'Inventar konnte nicht gelesen werden. Details im Log (logs\...\inventory.log).' -Title 'Inventar' -Icon 'Error'; return }
    Show-InventoryDialog -Inv (ConvertFrom-Json (Get-Content -LiteralPath $out -Raw))
}

# ---------------- Fenster ----------------
$win = New-Object System.Windows.Window
$script:Window = $win
$win.Title = 'WinImager ISO Builder'; $win.Width = 1240; $win.Height = 820; $win.MinWidth = 980; $win.MinHeight = 600
$win.WindowStartupLocation = 'CenterScreen'; $win.FontFamily = 'Segoe UI'; $win.FontSize = 13

Initialize-Theme -SkipStyles:$NoTheme
$dock = New-Object System.Windows.Controls.DockPanel

function Add-Button { param($Parent, [string]$Text, [scriptblock]$Click)
    $b = New-Object System.Windows.Controls.Button; $b.Content = $Text
    if (-not $script:ThemeLoaded) { $b.Padding = '10,3'; $b.Margin = '2,0' }
    $b.Add_Click($Click)
    if ($Parent -is [System.Windows.Controls.ToolBar]) { [void]$Parent.Items.Add($b) } else { [void]$Parent.Children.Add($b) }
    $b
}
$script:ThemeLoaded = (-not $script:ThemeError)

function Set-ThemedBorder {
    # Flaeche (Karte/Leiste) mit Theme-Farben
    param([System.Windows.Controls.Border]$Border, [string]$Background = 'BrushSurface', [string]$Thickness = '1', [string]$Radius = '0')
    Set-BrushRef -Element $Border -Property ([System.Windows.Controls.Border]::BackgroundProperty) -Key $Background
    Set-BrushRef -Element $Border -Property ([System.Windows.Controls.Border]::BorderBrushProperty) -Key 'BrushBorder'
    $Border.BorderThickness = $Thickness
    $Border.CornerRadius = $Radius
}

# Kopfleiste: Titel, Preset-Aktionen, Design-Auswahl
$top = New-Object System.Windows.Controls.Border
Set-ThemedBorder -Border $top -Thickness '0,0,0,1'
$top.Padding = '18,10'
[System.Windows.Controls.DockPanel]::SetDock($top, 'Top')
$topDock = New-Object System.Windows.Controls.DockPanel
$themeBox = New-Object System.Windows.Controls.ComboBox; $themeBox.Width = 130; $themeBox.VerticalAlignment = 'Center'; $themeBox.ToolTip = 'Design: System, Hell oder Dunkel'
foreach ($t in @(@('System', 'Design: System'), @('Light', 'Design: Hell'), @('Dark', 'Design: Dunkel'))) {
    $ci = New-Object System.Windows.Controls.ComboBoxItem; $ci.Content = $t[1]; $ci.Tag = $t[0]; [void]$themeBox.Items.Add($ci)
}
[System.Windows.Controls.DockPanel]::SetDock($themeBox, 'Right')
[void]$topDock.Children.Add($themeBox)
$brand = New-Object System.Windows.Controls.TextBlock; $brand.Text = 'WinImager ISO Builder'; $brand.FontSize = 17; $brand.FontWeight = 'SemiBold'; $brand.VerticalAlignment = 'Center'; $brand.Margin = '0,0,26,0'
[System.Windows.Controls.DockPanel]::SetDock($brand, 'Left')
[void]$topDock.Children.Add($brand)
$bar = New-Object System.Windows.Controls.WrapPanel; $bar.VerticalAlignment = 'Center'
[void](Add-Button $bar 'Neu' { $script:State.Config = ConvertTo-HashtableDeep (Get-WinImagerDefaultConfig); Update-UiFromConfig $script:State.Config })
[void](Add-Button $bar 'Preset oeffnen...' {
        $d = New-Object Microsoft.Win32.OpenFileDialog; $d.Filter = 'Konfiguration (*.json)|*.json'; $d.InitialDirectory = (Join-Path $root 'config')
        if ($d.ShowDialog()) { $script:State.Config = Read-WinImagerConfig -Path $d.FileName; $script:State.Path = $d.FileName; Update-UiFromConfig $script:State.Config; $script:Window.Title = "WinImager ISO Builder - " + (Split-Path -Leaf $d.FileName) }
    })
[void](Add-Button $bar 'Speichern' { Save-UiConfig -Path $script:State.Path })
[void](Add-Button $bar 'Speichern unter...' {
        $d = New-Object Microsoft.Win32.SaveFileDialog; $d.Filter = 'Konfiguration (*.json)|*.json'; $d.InitialDirectory = (Join-Path $root 'config')
        if ($d.ShowDialog()) { Save-UiConfig -Path $d.FileName }
    })
[void](Add-Button $bar 'Konfiguration pruefen' { [void](Test-UiConfig) })
[void]$topDock.Children.Add($bar)
$top.Child = $topDock
[void]$dock.Children.Add($top)

# Statuszeile
$statusBar = New-Object System.Windows.Controls.Border
Set-ThemedBorder -Border $statusBar -Thickness '0,1,0,0'
$statusBar.Padding = '18,7'
[System.Windows.Controls.DockPanel]::SetDock($statusBar, 'Bottom')
$status = New-Object System.Windows.Controls.TextBlock
$status.TextWrapping = 'Wrap'
$status.Text = 'Bereit. Konfiguration enthaelt keine Zugangsdaten; ISO und Logs sind intern zu behandeln.'
Set-BrushRef -Element $status -Property ([System.Windows.Controls.TextBlock]::ForegroundProperty) -Key 'BrushTextMuted'
$statusBar.Child = $status
[void]$dock.Children.Add($statusBar)

# Navigation (gruppiert wie bei NTLite: Quellen -> Integration -> Setup -> Anwenden)
$navCard = New-Object System.Windows.Controls.Border
Set-ThemedBorder -Border $navCard -Thickness '0,0,1,0'
$navCard.Width = 244
[System.Windows.Controls.DockPanel]::SetDock($navCard, 'Left')
$nav = New-Object System.Windows.Controls.ListBox
$navStyle = $script:Window.TryFindResource('NavListBox'); if ($navStyle) { $nav.Style = $navStyle } else { $nav.Width = 200; $nav.FontSize = 14 }
$navCard.Child = $nav
[void]$dock.Children.Add($navCard)
$script:NavLayout = [ordered]@{
    'QUELLEN'     = @(@('source', [string][char]0xE8B7), @('languages', [string][char]0xE774))
    'INTEGRATION' = @(@('updates', [string][char]0xE895), @('drivers', [string][char]0xE772), @('software', [string][char]0xE896), @('apps', [string][char]0xE74D), @('features', [string][char]0xE713))
    'EINSTELLUNGEN' = @(@('privacy', [string][char]0xE72E), @('edge', [string][char]0xE774), @('shell', [string][char]0xE8FD), @('bitpower', [string][char]0xE7E8), @('registry', [string][char]0xE70F))
    'SETUP'       = @(@('oobe', [string][char]0xE713), @('account', [string][char]0xE77B), @('disk', [string][char]0xE72E), @('iso', [string][char]0xE8B7), @('phase2', [string][char]0xE713))
    'ANWENDEN'    = @(@('smoke', [string][char]0xE9D9), @('apply', [string][char]0xE768))
}

# Inhalt
$content = New-Object System.Windows.Controls.Grid
[void]$dock.Children.Add($content)
$panels = @{}
$script:PageTitles = @{}

foreach ($page in $script:Pages) {
    $sv = New-Object System.Windows.Controls.ScrollViewer; $sv.VerticalScrollBarVisibility = 'Auto'; $sv.Visibility = 'Collapsed'
    $outer = New-Object System.Windows.Controls.StackPanel; $outer.Margin = '30,26,30,26'; $outer.HorizontalAlignment = 'Left'; $outer.MaxWidth = 1040
    $h = New-Object System.Windows.Controls.TextBlock; $h.Text = $page.Title; $h.FontSize = 26; $h.FontWeight = 'SemiBold'; $h.Margin = '0,0,0,6'
    $help = New-Object System.Windows.Controls.TextBlock; $help.Text = $page.Help; $help.TextWrapping = 'Wrap'; $help.Margin = '0,0,0,18'
    Set-BrushRef -Element $help -Property ([System.Windows.Controls.TextBlock]::ForegroundProperty) -Key 'BrushTextMuted'
    [void]$outer.Children.Add($h); [void]$outer.Children.Add($help)
    $card = New-Object System.Windows.Controls.Border
    Set-ThemedBorder -Border $card -Radius '10'
    $card.Padding = '24,22'
    $sp = New-Object System.Windows.Controls.StackPanel
    $card.Child = $sp
    [void]$outer.Children.Add($card)
    foreach ($f in $page.Fields) { [void]$sp.Children.Add((New-FieldRow $f)) }
    if ($page.Id -eq 'shell') {
        $xb = New-Object System.Windows.Controls.Button; $xb.Content = 'Standard-Apps von diesem PC exportieren...'; $xb.Padding = '12,5'; $xb.HorizontalAlignment = 'Left'; $xb.Margin = '0,4,0,0'
        $xb.Add_Click({ Export-DefaultApps })
        [void]$sp.Children.Insert(0, $xb)
    }
    if ($page.Id -eq 'source') {
        $db = New-Object System.Windows.Controls.Button; $db.Content = 'ISOs jetzt automatisch erkennen'; $db.Padding = '12,5'; $db.HorizontalAlignment = 'Left'; $db.Margin = '0,4,0,10'
        $db.Add_Click({ Invoke-IsoDetectUi })
        [void]$sp.Children.Insert(0, $db)
    }
    if ($page.Id -eq 'languages') {
        $lb = New-Object System.Windows.Controls.Button; $lb.Content = 'Sprachen auswaehlen...'; $lb.Padding = '12,5'; $lb.HorizontalAlignment = 'Left'; $lb.Margin = '0,4,0,0'
        $lb.Add_Click({ Show-LanguageDialog })
        [void]$sp.Children.Insert(0, $lb)
    }

    if ($page.Grid) {
        $gl = New-Object System.Windows.Controls.TextBlock
        $gl.Text = $(switch ($page.Grid) { 'updates' { 'Manuelle Update-Dateien (zusaetzlich zum Katalog)' } 'software' { 'Programme (Reihenfolge = Installationsreihenfolge)' } 'registry' { 'Registry-Werte (Hive HKLM oder HKCU = Default-Benutzer)' } default { 'Modelle' } }); $gl.FontWeight = 'SemiBold'; $gl.Margin = '0,8,0,0'
        [void]$sp.Children.Add($gl)
        [void]$sp.Children.Add((New-GridEditor -Grid $page.Grid))
        $bp = New-Object System.Windows.Controls.StackPanel; $bp.Orientation = 'Horizontal'
        $grid = $page.Grid
        $rm = Add-Button $bp 'Ausgewaehlte Zeile entfernen' {
            param($s, $e)
            $g = $script:State.Grids[[string]$s.Tag]
            $sel = $g.Grid.SelectedItem
            if ($sel -is [System.Data.DataRowView]) { $sel.Row.Delete() }
        }
        $rm.Tag = $grid
        $rm.Margin = '0,0,8,0'
        if ($page.Grid -eq 'drivers') {
            $br2 = New-Object System.Windows.Controls.WrapPanel; $br2.Margin = '0,0,0,6'
            [void](Add-Button $br2 'Dieses Geraet erkennen und Dell-Paket laden' { Invoke-DriverAction -Action 'ImportThisDevice' -Title 'Dieses Geraet erkennen' })
            [void](Add-Button $br2 'Dell-Modell suchen...' { Show-DellModelSearch })
            [void](Add-Button $br2 'Pakete jetzt aktualisieren' { Invoke-DriverAction -Action 'Update' -Title 'Dell-Pakete aktualisieren' })
            [void](Add-Button $br2 'Treiber dieses Geraets exportieren' {
                    $a = [System.Windows.MessageBox]::Show("Exportiert die Treiber des LAUFENDEN Rechners (nur Treiber von Drittanbietern) als Paket fuer dieses Modell.`n`nNur sinnvoll, wenn das Modell nicht im Dell-Katalog steht oder dies kein Dell-Geraet ist. Fortfahren?", 'Treiber exportieren', 'YesNo', 'Question')
                    if ($a -eq 'Yes') { Invoke-DriverAction -Action 'ExportThisDevice' -Title 'Treiber exportieren' }
                })
            $imp = New-Object System.Windows.Controls.Button; $imp.Content = 'Eigenes Paket (CAB/EXE) importieren...'; $imp.Padding = '10,3'; $imp.Margin = '2,0'
            $imp.Add_Click({
                    $d = New-Object Microsoft.Win32.OpenFileDialog; $d.Filter = 'Driver-Pack (*.cab;*.exe)|*.cab;*.exe'
                    if (-not $d.ShowDialog()) { return }
                    $id = Show-InputDialog -Title 'Modell-ID' -Prompt 'Ordnername/ID fuer das Modell (nur Buchstaben, Ziffern, . _ -):' -Default ([System.IO.Path]::GetFileNameWithoutExtension($d.FileName) -replace '[^A-Za-z0-9._-]', '-')
                    if (-not $id) { return }
                    $match = Show-InputDialog -Title 'Erkennung' -Prompt 'Modellname laut Geraet (Teilstring, mehrere mit Komma), z. B. "Latitude 5550":' -Default ''
                    if (-not $match) { return }
                    [void](Invoke-DriverAction -Action 'ImportFile' -SourcePath $d.FileName -ModelId $id -Match @(($match -split ',') | ForEach-Object { $_.Trim() }) -Title 'Paket importieren')
                })
            $impF = New-Object System.Windows.Controls.Button; $impF.Content = 'Eigenen Treiberordner importieren...'; $impF.Padding = '10,3'; $impF.Margin = '2,0'
            $impF.Add_Click({
                    $fd = New-Object System.Windows.Forms.FolderBrowserDialog; $fd.Description = 'Bereits entpackten Treiberordner (mit .inf-Dateien) waehlen'
                    if ($fd.ShowDialog() -ne 'OK') { return }
                    $id = Show-InputDialog -Title 'Modell-ID' -Prompt 'Ordnername/ID fuer das Modell (nur Buchstaben, Ziffern, . _ -):' -Default ((Split-Path -Leaf $fd.SelectedPath) -replace '[^A-Za-z0-9._-]', '-')
                    if (-not $id) { return }
                    $match = Show-InputDialog -Title 'Erkennung' -Prompt 'Modellname laut Geraet (Teilstring, mehrere mit Komma), z. B. "Latitude 5550":' -Default ''
                    if (-not $match) { return }
                    [void](Invoke-DriverAction -Action 'ImportFolder' -SourcePath $fd.SelectedPath -ModelId $id -Match @(($match -split ',') | ForEach-Object { $_.Trim() }) -Title 'Ordner importieren')
                })
            [void]$br2.Children.Add($impF)
            [void]$br2.Children.Add($imp)
            [void]$sp.Children.Add($br2)
        }
        if ($page.Grid -eq 'software') {
            $addSw = New-Object System.Windows.Controls.Button; $addSw.Content = 'Programm hinzufuegen...'; $addSw.Padding = '10,3'; $addSw.Margin = '0,0,8,0'
            $addSw.Add_Click({
                    $d = New-Object Microsoft.Win32.OpenFileDialog; $d.Filter = 'Installer (*.exe;*.msi;*.ps1;*.cmd;*.bat)|*.exe;*.msi;*.ps1;*.cmd;*.bat'
                    if (-not $d.ShowDialog()) { return }
                    $type = Get-SoftwareTypeFromPath $d.FileName
                    $dt = $script:State.Grids['software'].Table
                    $nr = $dt.NewRow()
                    $nr['name'] = ([System.IO.Path]::GetFileNameWithoutExtension($d.FileName) -replace '[^A-Za-z0-9 ._-]', '-'); $nr['enabled'] = 'true'; $nr['installer'] = $d.FileName
                    $nr['files'] = ''; $nr['args'] = $(if ($type -eq 'exe') { '/S' } else { '' }); $nr['type'] = $type; $nr['successCodes'] = '0, 3010, 1641'
                    $nr['detectService'] = ''; $nr['timeoutMin'] = '15'; $nr['deleteStaging'] = 'true'
                    [void]$dt.Rows.Add($nr)
                })
            [void]$bp.Children.Add($addSw)
            $addFile = New-Object System.Windows.Controls.Button; $addFile.Content = 'Zusatzdatei zur Auswahl hinzufuegen...'; $addFile.Padding = '10,3'
            $addFile.Add_Click({
                    $sel = $script:State.Grids['software'].Grid.SelectedItem
                    if ($sel -isnot [System.Data.DataRowView]) { Show-Info -Text 'Bitte zuerst eine Zeile in der Tabelle auswaehlen.' -Icon 'Warning'; return }
                    $d = New-Object Microsoft.Win32.OpenFileDialog; $d.Multiselect = $true
                    if (-not $d.ShowDialog()) { return }
                    $cur = [string]$sel.Row['files']
                    $sel.Row['files'] = ((@($cur -split ';' | ForEach-Object { $_.Trim() } | Where-Object { $_ }) + @($d.FileNames)) -join '; ')
                })
            [void]$bp.Children.Add($addFile)
        }
        [void]$sp.Children.Add($bp)
    }

    if ($page.Inventory) {
        $inv = New-Object System.Windows.Controls.Button; $inv.Content = 'Inventar aus ISO lesen...'; $inv.Padding = '10,3'; $inv.HorizontalAlignment = 'Left'; $inv.Margin = '0,6,0,0'
        $inv.Add_Click({ Start-InventoryRead })
        [void]$sp.Children.Add($inv)
    }

    if ($page.Custom -eq 'apps') {
        $capApps = New-Object System.Windows.Controls.TextBlock; $capApps.Text = 'Haken = App wird aus dem Image ENTFERNT (nicht installiert). Ohne Haken bleibt die App erhalten.'; $capApps.FontWeight = 'SemiBold'; $capApps.TextWrapping = 'Wrap'; $capApps.Margin = '0,0,0,8'
        [void]$sp.Children.Add($capApps)
        $wrapBox = New-Object System.Windows.Controls.StackPanel; $wrapBox.MaxWidth = 640; $wrapBox.HorizontalAlignment = 'Left'
        foreach ($cand in (Get-AppCandidates)) {
            $cb = New-Object System.Windows.Controls.CheckBox; $cb.Content = ('Entfernen: {0}   ({1})' -f $cand.Label, $cand.Pattern); $cb.Margin = '0,2,0,2'
            $script:State.AppChecks[$cand.Pattern] = $cb
            [void]$wrapBox.Children.Add($cb)
        }
        [void]$sp.Children.Add($wrapBox)
        $exl = New-Object System.Windows.Controls.TextBlock; $exl.Text = 'Weitere App-Namen (eine pro Zeile; Platzhalter * erlaubt)'; $exl.FontWeight = 'SemiBold'; $exl.Margin = '0,12,0,3'
        $script:State.AppExtra = New-Object System.Windows.Controls.TextBox
        $script:State.AppExtra.AcceptsReturn = $true; $script:State.AppExtra.Height = 80; $script:State.AppExtra.MaxWidth = 460; $script:State.AppExtra.HorizontalAlignment = 'Left'; $script:State.AppExtra.MinWidth = 260
        [void]$sp.Children.Add($exl); [void]$sp.Children.Add($script:State.AppExtra)
        $br = New-Object System.Windows.Controls.StackPanel; $br.Orientation = 'Horizontal'; $br.Margin = '0,8,0,0'
        [void](Add-Button $br 'Typische Auswahl setzen' { foreach ($k in $script:State.AppChecks.Keys) { $script:State.AppChecks[$k].IsChecked = ((Get-RecommendedAppPatterns) -contains $k) } })
        [void](Add-Button $br 'Alle abwaehlen' { foreach ($k in $script:State.AppChecks.Keys) { $script:State.AppChecks[$k].IsChecked = $false }; $script:State.AppExtra.Text = '' })
        [void](Add-Button $br 'Inventar aus ISO lesen...' { Start-InventoryRead })
        [void]$sp.Children.Add($br)
    }

    if ($page.Apply) {
        $btnRow = New-Object System.Windows.Controls.StackPanel; $btnRow.Orientation = 'Horizontal'; $btnRow.Margin = '0,0,0,10'
        $script:BtnCheck = Add-Button $btnRow 'Voraussetzungen pruefen' { Start-BuildProcess -CheckOnly }
        $script:BtnBuild = Add-Button $btnRow 'ISO erstellen' { Start-BuildProcess }
        $primary = $script:Window.TryFindResource('PrimaryButton'); if ($primary) { $script:BtnBuild.Style = $primary }
        $script:BtnAbort = Add-Button $btnRow 'Abbrechen' { Stop-BuildProcess }
        $script:BtnAbort.IsEnabled = $false
        [void]$sp.Children.Add($btnRow)
        $script:ProgressBar = New-Object System.Windows.Controls.ProgressBar; $script:ProgressBar.Height = 16; $script:ProgressBar.Maximum = 12
        $script:StepLabel = New-Object System.Windows.Controls.TextBlock; $script:StepLabel.Margin = '0,4,0,8'; $script:StepLabel.Text = 'Kein Build aktiv.'
        $script:LogBox = New-Object System.Windows.Controls.TextBox
        $script:LogBox.IsReadOnly = $true; $script:LogBox.FontFamily = 'Consolas'; $script:LogBox.FontSize = 12; $script:LogBox.Height = 380
        $script:LogBox.VerticalScrollBarVisibility = 'Auto'; $script:LogBox.HorizontalScrollBarVisibility = 'Auto'; $script:LogBox.TextWrapping = 'NoWrap'
        [void]$sp.Children.Add($script:ProgressBar); [void]$sp.Children.Add($script:StepLabel); [void]$sp.Children.Add($script:LogBox)
    }

    $sv.Content = $outer
    [void]$content.Children.Add($sv)
    $panels[$page.Id] = $sv
    $script:PageTitles[$page.Id] = $page.Title
}

# Navigationseintraege nach Gruppen (Kopfzeilen sind nicht anklickbar)
$script:FirstNavItem = $null
$itemStyle = $script:Window.TryFindResource('NavItem')
foreach ($grp in $script:NavLayout.Keys) {
    $hd = New-Object System.Windows.Controls.ListBoxItem; $hd.Content = $grp; $hd.IsHitTestVisible = $false; $hd.Focusable = $false
    $hd.FontSize = 11; $hd.FontWeight = 'SemiBold'; $hd.Margin = '0,10,0,0'; $hd.Padding = '16,6,8,2'
    Set-BrushRef -Element $hd -Property ([System.Windows.Controls.Control]::ForegroundProperty) -Key 'BrushTextMuted'
    [void]$nav.Items.Add($hd)
    foreach ($entry in $script:NavLayout[$grp]) {
        if (-not $script:PageTitles.ContainsKey($entry[0])) { continue }
        $item = New-Object System.Windows.Controls.ListBoxItem; $item.Content = $script:PageTitles[$entry[0]]; $item.Tag = $entry[0]; $item.Uid = $entry[1]
        if ($itemStyle) { $item.Style = $itemStyle } else { $item.Padding = '14,9' }
        [void]$nav.Items.Add($item)
        if (-not $script:FirstNavItem) { $script:FirstNavItem = $item }
    }
}

$nav.Add_SelectionChanged({
        foreach ($k in $panels.Keys) { $panels[$k].Visibility = 'Collapsed' }
        if ($nav.SelectedItem -and $nav.SelectedItem.Tag) { $panels[[string]$nav.SelectedItem.Tag].Visibility = 'Visible' }
    })

# ---------------- Build starten / verfolgen ----------------
$script:Timer = New-Object System.Windows.Threading.DispatcherTimer
$script:Timer.Interval = [TimeSpan]::FromSeconds(1)

function Start-BuildProcess {
    param([switch]$CheckOnly)
    if ($script:State.Proc -and -not $script:State.Proc.HasExited) { Show-Info -Text 'Es laeuft bereits ein Vorgang.' -Icon 'Warning'; return }
    $cfg = Test-UiConfig -Quiet
    if (-not $cfg) { [void](Test-UiConfig); return }
    if (-not $CheckOnly) {
        $ans = [System.Windows.MessageBox]::Show("Die ISO wird gebaut (dauert je nach Rechner 30-90 Minuten, benoetigt Internet fuer den Update-Download).`n`nFortfahren?", 'ISO erstellen', 'YesNo', 'Question')
        if ($ans -ne 'Yes') { return }
    }
    $workDir = Resolve-WinImagerPath $cfg.paths.workDir $root
    New-Item -ItemType Directory -Path $workDir -Force | Out-Null
    $runCfg = Join-Path $workDir 'gui-run.config.json'
    Save-WinImagerConfig -Config $cfg -Path $runCfg
    $logRoot = Resolve-WinImagerPath $cfg.paths.logDir $root
    $script:State.StartTime = Get-Date
    $script:State.LogFile = $null; $script:State.LogPos = 0L; $script:State.Abort = 0
    $script:LogBox.Clear()
    $argLine = '-NoProfile -ExecutionPolicy Bypass -File "{0}" -ConfigPath "{1}"' -f (Join-Path $root 'Build-WinImagerIso.ps1'), $runCfg
    if ($CheckOnly) { $argLine += ' -CheckOnly' }
    $script:State.LogRoot = $logRoot
    $script:State.AbortFile = Join-Path $workDir 'abort.flag'
    $script:State.Proc = Start-Process -FilePath 'powershell.exe' -ArgumentList $argLine -WindowStyle Hidden -PassThru
    $script:BtnCheck.IsEnabled = $false; $script:BtnBuild.IsEnabled = $false; $script:BtnAbort.IsEnabled = $true
    $status.Text = if ($CheckOnly) { 'Pruefung laeuft...' } else { 'Build laeuft...' }
    $script:Timer.Start()
}

function Stop-BuildProcess {
    if (-not $script:State.Proc -or $script:State.Proc.HasExited) { return }
    $script:State.Abort++
    if ($script:State.Abort -eq 1) {
        New-Item -ItemType File -Path $script:State.AbortFile -Force | Out-Null
        $status.Text = 'Abbruch nach dem aktuellen Schritt angefordert. Erneut klicken erzwingt den Abbruch sofort.'
    }
    else {
        & taskkill.exe /PID $script:State.Proc.Id /T /F | Out-Null
        $adk = Find-WinImagerAdk -AdkRoot 'auto'
        if ($adk) { & $adk.Dism /Cleanup-Wim | Out-Null }
        $status.Text = 'Build hart abgebrochen; DISM-Mounts wurden bereinigt.'
    }
}

$script:Timer.Add_Tick({
        # Logdatei finden (neuester Ordner seit Start) und anhaengen
        if (-not $script:State.LogFile -and (Test-Path -LiteralPath $script:State.LogRoot)) {
            $d = Get-ChildItem -LiteralPath $script:State.LogRoot -Directory | Where-Object { $_.CreationTime -ge $script:State.StartTime.AddSeconds(-5) } | Sort-Object Name -Descending | Select-Object -First 1
            if ($d) { $script:State.LogFile = Join-Path $d.FullName 'build.log'; $script:State.LogDir = $d.FullName }
        }
        if ($script:State.LogFile -and (Test-Path -LiteralPath $script:State.LogFile)) {
            try {
                $fs = [System.IO.File]::Open($script:State.LogFile, 'Open', 'Read', 'ReadWrite')
                try {
                    [void]$fs.Seek($script:State.LogPos, 'Begin')
                    $sr = New-Object System.IO.StreamReader($fs, [System.Text.Encoding]::UTF8)
                    $txt = $sr.ReadToEnd(); $script:State.LogPos = $fs.Position
                }
                finally { $fs.Dispose() }
                if ($txt) {
                    $script:LogBox.AppendText($txt)
                    if ($script:LogBox.Text.Length -gt 400000) { $script:LogBox.Text = $script:LogBox.Text.Substring(200000) }
                    $script:LogBox.ScrollToEnd()
                }
            }
            catch { Write-Verbose "Log lesen: $_" }
            $pj = Join-Path $script:State.LogDir 'progress.json'
            if (Test-Path -LiteralPath $pj) {
                try {
                    $p = Get-Content -LiteralPath $pj -Raw | ConvertFrom-Json
                    $script:ProgressBar.Maximum = [Math]::Max(1, [int]$p.total); $script:ProgressBar.Value = [int]$p.step
                    $script:StepLabel.Text = ("Schritt {0}/{1}: {2} [{3}]" -f $p.step, $p.total, $p.name, $p.status)
                }
                catch { Write-Verbose "Fortschritt lesen: $_" }
            }
        }
        if ($script:State.Proc.HasExited) {
            $script:Timer.Stop()
            $script:BtnCheck.IsEnabled = $true; $script:BtnBuild.IsEnabled = $true; $script:BtnAbort.IsEnabled = $false
            $ok = ($script:State.Proc.ExitCode -eq 0)
            $status.Text = if ($ok) { 'Fertig - erfolgreich. Wenn der Smoke-Test nicht aktiv war: vor dem Einsatz in Hyper-V testen (tests\Test-HyperV.ps1). ISO ist intern zu behandeln.' } elseif ($script:State.Proc.ExitCode -eq 3) { 'ISO erstellt, aber der Smoke-Test ist NICHT bestanden (bzw. nicht ausgefuehrt, obwohl erforderlich). ISO nicht einsetzen - Details im Log und in der .smoketest.json neben der ISO.' } else { "Beendet mit Fehler (Exit $($script:State.Proc.ExitCode)). Siehe Log." }
            Show-Info -Text $status.Text -Icon $(if ($ok) { 'Information' } else { 'Error' })
        }
    })

$win.Add_Closing({
        param($s, $e)
        if ($script:State.Proc -and -not $script:State.Proc.HasExited) {
            $r = [System.Windows.MessageBox]::Show('Ein Build laeuft noch. Fenster trotzdem schliessen? (Der Build laeuft im Hintergrund weiter.)', 'Beenden', 'YesNo', 'Warning')
            if ($r -ne 'Yes') { $e.Cancel = $true }
        }
    })

# ---------------- Start ----------------
$script:State.Config = Read-WinImagerConfig -Path $ConfigPath
Update-UiFromConfig $script:State.Config
$win.Title = 'WinImager ISO Builder - ' + (Split-Path -Leaf $ConfigPath)
if (-not (Test-IsAdministrator)) { $status.Text = 'Hinweis: Nicht als Administrator gestartet - der Build benoetigt Adminrechte (Start-Gui.cmd verwenden).' }
$win.Content = $dock
# Design: gespeicherte Einstellung (System/Hell/Dunkel) anwenden und Umschalter anbinden
$uiSettings = Read-UiSettings
foreach ($ci in $themeBox.Items) { if ($ci.Tag -eq $uiSettings.Theme) { $themeBox.SelectedItem = $ci } }
Set-Theme -Preference $uiSettings.Theme -NoSave
$themeBox.Add_SelectionChanged({ param($s, $e) if ($s.SelectedItem) { Set-Theme -Preference ([string]$s.SelectedItem.Tag) } })
$win.Add_SourceInitialized({ param($s, $e) Set-WindowChrome -Window $s })
if ($script:ThemeError) { $status.Text = 'Hinweis: Das moderne Design konnte nicht geladen werden (Standarddesign aktiv): ' + $script:ThemeError }
if ($script:FirstNavItem) { $nav.SelectedItem = $script:FirstNavItem }
# Erste Funktion beim Start: ISOs automatisch erkennen (nur wenn source.autoDetect eingeschaltet ist)
$script:IsoDetectAtStart = [bool]$script:State.Config.source.autoDetect
$win.Add_ContentRendered({
        if ($script:IsoDetectAtStart) { $script:IsoDetectAtStart = $false; Invoke-IsoDetectUi -Silent }
    })
[void]$win.ShowDialog()
