# Gemeinsame Funktionen: Logging mit Schwaerzung, Fortschritt, Schrittausfuehrung.
# Kompatibel mit Windows PowerShell 5.1.

$script:LogFile = $null
$script:LogDir = $null
$script:LogLevel = 'Info'
$script:LogSecrets = New-Object System.Collections.ArrayList
$script:LevelRank = @{ Debug = 0; Info = 1; Warn = 2; Error = 3 }
$script:StepTotal = 0
$script:StepIndex = 0
$script:AbortFile = $null

function Get-WinImagerRoot {
    # src/lib -> src -> Projektwurzel
    Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
}

function Add-LogSecret {
    # Registriert einen Wert, der in keiner Logzeile erscheinen darf.
    param([string]$Value)
    if ($Value -and $Value.Length -ge 4 -and -not $script:LogSecrets.Contains($Value)) {
        [void]$script:LogSecrets.Add($Value)
    }
}

function Protect-LogText {
    param([AllowEmptyString()][string]$Text)
    if (-not $Text) { return $Text }
    $t = $Text
    foreach ($s in $script:LogSecrets) { $t = $t.Replace($s, '***') }
    # Schluessel=Wert-Paare mit sensiblen Namen
    $t = [regex]::Replace($t, '(?i)\b(password|passwd|pwd|secret|token|apikey|api[-_ ]key|kennwort|passwort)(\s*[=:]\s*)("[^"]*"|\S+)', '$1$2***')
    # Unattend-Passwortwerte (Base64)
    $t = [regex]::Replace($t, '(?i)(<Value>)[A-Za-z0-9+/=]{12,}(</Value>)', '$1***$2')
    # Lange Base64-Bloecke
    # (reine Hex-Zeichenfolgen wie SHA-256-Hashes bleiben lesbar)
    $t = [regex]::Replace($t, '(?<![A-Za-z0-9+/=])[A-Za-z0-9+/]{60,}={0,2}(?![A-Za-z0-9+/=])', { param($m) if ($m.Value -match '^[0-9A-Fa-f]+$') { $m.Value } else { '***' } })
    $t
}

function Initialize-WinImagerLog {
    param(
        [Parameter(Mandatory)][string]$LogRoot,
        [ValidateSet('Debug', 'Info', 'Warn', 'Error')][string]$Level = 'Info',
        [string]$Name = 'build'
    )
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $dir = Join-Path $LogRoot $stamp
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    $script:LogDir = $dir
    $script:LogFile = Join-Path $dir ($Name + '.log')
    $script:LogLevel = $Level
    $dir
}

function Write-WinImagerLog {
    param(
        [Parameter(Mandatory, Position = 0)][AllowEmptyString()][string]$Message,
        [ValidateSet('Debug', 'Info', 'Warn', 'Error')][string]$Level = 'Info'
    )
    if ($script:LevelRank[$Level] -lt $script:LevelRank[$script:LogLevel]) { return }
    $clean = Protect-LogText $Message
    $line = '{0} [{1,-5}] {2}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Level.ToUpper(), $clean
    if ($script:LogFile) {
        try { Add-Content -LiteralPath $script:LogFile -Value $line -Encoding UTF8 } catch { Write-Verbose "Logschreiben fehlgeschlagen: $_" }
    }
    switch ($Level) {
        'Error' { Write-Host $line -ForegroundColor Red }
        'Warn' { Write-Host $line -ForegroundColor Yellow }
        'Debug' { Write-Host $line -ForegroundColor DarkGray }
        default { Write-Host $line }
    }
}

function Get-WinImagerLogDir { $script:LogDir }

function Get-LeafName {
    # Dateiname unabhaengig vom Trennzeichen (\ oder /)
    param([string]$Path)
    if (-not $Path) { return '' }
    ($Path -split '[\\/]')[-1]
}

function Get-FileSha256 {
    param([Parameter(Mandatory)][string]$Path)
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

function Set-WinImagerProgress {
    param([string]$Name, [ValidateSet('running', 'ok', 'warn', 'failed', 'done', 'skipped')][string]$Status)
    if (-not $script:LogDir) { return }
    $obj = [ordered]@{
        step = $script:StepIndex; total = $script:StepTotal; name = $Name; status = $Status
        time = (Get-Date).ToString('s')
    }
    try { ($obj | ConvertTo-Json) | Set-Content -LiteralPath (Join-Path $script:LogDir 'progress.json') -Encoding UTF8 } catch { Write-Verbose "Fortschritt nicht schreibbar: $_" }
}

function Set-WinImagerAbortFile { param([string]$Path) $script:AbortFile = $Path }

function Test-WinImagerAbortRequested {
    [bool]($script:AbortFile -and (Test-Path -LiteralPath $script:AbortFile))
}

function Start-WinImagerSteps { param([int]$Total) $script:StepTotal = $Total; $script:StepIndex = 0 }

function Invoke-WinImagerStep {
    # Fuehrt einen Bauschritt mit Logging, Zeitmessung und Abbruchpruefung aus.
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][scriptblock]$Action,
        [bool]$Enabled = $true
    )
    $script:StepIndex++
    if (-not $Enabled) {
        Write-WinImagerLog ("Schritt {0}/{1} uebersprungen: {2}" -f $script:StepIndex, $script:StepTotal, $Name)
        Set-WinImagerProgress -Name $Name -Status skipped
        return
    }
    if (Test-WinImagerAbortRequested) { throw "Abbruch angefordert (vor Schritt '$Name')." }
    Write-WinImagerLog ("=== Schritt {0}/{1}: {2} ===" -f $script:StepIndex, $script:StepTotal, $Name)
    Set-WinImagerProgress -Name $Name -Status running
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        & $Action
    }
    catch {
        Write-WinImagerLog ("Schritt '{0}' fehlgeschlagen: {1}" -f $Name, $_.Exception.Message) -Level Error
        Set-WinImagerProgress -Name $Name -Status failed
        throw
    }
    $sw.Stop()
    Write-WinImagerLog ("Schritt '{0}' abgeschlossen in {1:N0} s." -f $Name, $sw.Elapsed.TotalSeconds)
    Set-WinImagerProgress -Name $Name -Status ok
}
