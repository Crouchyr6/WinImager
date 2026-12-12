# Laeuft ueber SetupComplete.cmd als SYSTEM beim ersten Start (-Trigger SetupComplete).
# Rueckfallweg: Windows ueberspringt SetupComplete.cmd bei OEM-Produktschluesseln (ausser Enterprise). Dann startet die Unattend
# (FirstLogonCommands) dieses Skript bei der ersten Anmeldung des temporaeren Administrators (-Trigger FirstLogon, mit erhoehten Rechten).
# Eine Erledigt-Marke (ProgramData\WinImager\postsetup.done) sorgt dafuer, dass die Nachinstallation genau einmal laeuft.
# Installiert die vorinstallierten Programme der Liste (z. B. Agent-Client; offline, Konfig liegt neben dem Installer),
# registriert die Aufraeumaufgabe fuer das temporaere Konto und entfernt Unattend-Reste.
# Jeder Abschnitt ist eigenstaendig abgesichert: ein Fehler bei einem Programm verhindert die uebrigen Schritte nicht.
# Es werden keine Inhalte von Installern oder Konfigurationsdateien gelesen oder protokolliert.
param([ValidateSet('SetupComplete', 'FirstLogon')][string]$Trigger = 'SetupComplete')

$ErrorActionPreference = 'Continue'
$script:Base = if ($PSScriptRoot) { $PSScriptRoot } elseif ($PSCommandPath) { Split-Path -Parent $PSCommandPath } elseif ($MyInvocation.MyCommand.Path) { Split-Path -Parent $MyInvocation.MyCommand.Path } else { (Get-Location).Path }
$script:DataDir = Join-Path $env:ProgramData 'WinImager'
$script:LogFile = Join-Path (Join-Path $script:DataDir 'Logs') 'postsetup.log'
$script:DoneMarker = Join-Path $script:DataDir 'postsetup.done'
$script:MutexName = 'Global\WinImager-PostSetup'

function Write-Log {
    param([string]$Message)
    try {
        New-Item -ItemType Directory -Path (Split-Path -Parent $script:LogFile) -Force -ErrorAction SilentlyContinue | Out-Null
        Add-Content -LiteralPath $script:LogFile -Value ('{0} {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Message) -Encoding UTF8
    }
    catch { Write-Verbose "Log nicht schreibbar: $_" }
}

function Get-InstallCommand {
    # Aufruf je Typ (rein, testbar). Pfade werden gequotet; Argumente stammen aus der Konfiguration (keine Geheimnisse).
    param([Parameter(Mandatory)][string]$Type, [Parameter(Mandatory)][string]$InstallerPath, [string]$Arguments = '')
    switch ($Type) {
        'exe' { [pscustomobject]@{ FilePath = $InstallerPath; Arguments = $Arguments } }
        'msi' { [pscustomobject]@{ FilePath = 'msiexec.exe'; Arguments = ('/i "{0}" /qn /norestart {1}' -f $InstallerPath, $Arguments).Trim() } }
        'ps1' { [pscustomobject]@{ FilePath = 'powershell.exe'; Arguments = ('-NoProfile -ExecutionPolicy Bypass -File "{0}" {1}' -f $InstallerPath, $Arguments).Trim() } }
        'cmd' { [pscustomobject]@{ FilePath = 'cmd.exe'; Arguments = ('/c ""{0}" {1}"' -f $InstallerPath, $Arguments).Trim() } }
        default { throw "Unbekannter Typ: $Type" }
    }
}

function Test-InstallSuccess {
    # Exitcode-Pruefung gegen die erlaubten Codes (Standard 0, 3010, 1641)
    param([int]$ExitCode, [int[]]$SuccessCodes)
    if (-not $SuccessCodes -or $SuccessCodes.Count -eq 0) { $SuccessCodes = @(0, 3010, 1641) }
    [bool]($SuccessCodes -contains $ExitCode)
}

function Install-SoftwareItem {
    param($Item)
    $dir = Join-Path (Join-Path $script:Base 'Software') $Item.folder
    $path = Join-Path $dir $Item.installer
    if (-not (Test-Path -LiteralPath $path)) { Write-Log "[$($Item.name)] Installer fehlt."; return [ordered]@{ name = $Item.name; status = 'installer-missing'; exitCode = $null } }
    $cmd = Get-InstallCommand -Type $Item.type -InstallerPath $path -Arguments ([string]$Item.args)
    Write-Log "[$($Item.name)] Starte Installation ($($Item.type))."
    $sp = @{ FilePath = $cmd.FilePath; WorkingDirectory = $dir; PassThru = $true; WindowStyle = 'Hidden' }
    if ($cmd.Arguments) { $sp.ArgumentList = $cmd.Arguments }   # leeres ArgumentList ist in Windows PowerShell 5.1 ungueltig
    $p = Start-Process @sp
    $timeoutMs = [int]$Item.timeoutMin * 60000
    if (-not $p.WaitForExit($timeoutMs)) { Write-Log "[$($Item.name)] Timeout nach $($Item.timeoutMin) min (Prozess laeuft weiter)."; return [ordered]@{ name = $Item.name; status = 'timeout'; exitCode = $null } }
    $code = $p.ExitCode
    Write-Log "[$($Item.name)] Exit $code."
    $ok = Test-InstallSuccess -ExitCode $code -SuccessCodes @($Item.successCodes)
    if ($ok -and $Item.detectService) {
        $svc = $null
        for ($i = 0; $i -lt 24 -and -not $svc; $i++) {
            $svc = Get-Service -Name $Item.detectService -ErrorAction SilentlyContinue
            if (-not $svc) { Start-Sleep -Seconds 5 }
        }
        if ($svc) { Write-Log "[$($Item.name)] Dienst '$($Item.detectService)' vorhanden ($($svc.Status))." }
        else { $ok = $false; Write-Log "[$($Item.name)] Dienst '$($Item.detectService)' nicht gefunden." }
    }
    if ($ok -and $Item.deleteStagingAfterInstall) { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue; Write-Log "[$($Item.name)] Staging-Dateien entfernt." }
    elseif (-not $ok) { Write-Log "[$($Item.name)] nicht erfolgreich - Staging bleibt fuer erneuten Versuch erhalten." }
    [ordered]@{ name = $Item.name; status = $(if ($ok) { 'installed' } else { 'failed' }); exitCode = $code }
}

function Invoke-PowerCommands {
    # Fuehrt die beim Build festgelegten powercfg-Aufrufe aus (Energieeinstellungen). Je Aufruf ein Eintrag mit Exitcode; Fehler stoppen nichts.
    # -Runner: Test-Einhaengepunkt (Standard: powercfg.exe)
    param([object[]]$Commands = @(), [scriptblock]$Runner = { param($a) & powercfg.exe @a 2>&1 | Out-Null; $LASTEXITCODE })
    $res = [ordered]@{ planned = @($Commands).Count; ok = 0; failed = 0; commands = @() }
    foreach ($c in @($Commands)) {
        $a = @($c.args | ForEach-Object { [string]$_ })
        if ($a.Count -eq 0) { continue }
        $code = -1
        try { $code = [int](& $Runner $a) } catch { Write-Log ("powercfg {0}: {1}" -f ($a -join ' '), $_.Exception.Message) }
        if ($code -eq 0) { $res.ok++ } else { $res.failed++ }
        Write-Log ("powercfg {0} -> Exit {1}" -f ($a -join ' '), $code)
        $res.commands += [ordered]@{ args = ($a -join ' '); exitCode = $code }
    }
    $res
}

function Get-PostSetupDecision {
    # Reine Entscheidungslogik (testbar): laufen oder nicht? Die Marke gilt fuer beide Wege; SetupComplete laeuft immer vor der ersten Anmeldung.
    param([bool]$AlreadyDone, [string]$Trigger)
    if ($AlreadyDone) { return [pscustomobject]@{ Run = $false; Reason = "bereits erledigt - Aufruf ueber $Trigger hat nichts zu tun" } }
    if ($Trigger -eq 'FirstLogon') { return [pscustomobject]@{ Run = $true; Reason = 'SetupComplete.cmd lief nicht (z. B. OEM-Produktschluessel) - Nachinstallation bei der ersten Anmeldung' } }
    [pscustomobject]@{ Run = $true; Reason = 'Nachinstallation ueber SetupComplete.cmd' }
}

function Invoke-PostSetupOnce {
    # Fuehrt Invoke-PostSetup hoechstens einmal aus (Marke + systemweiter Mutex gegen gleichzeitige Laeufe).
    # -Action: Test-Einhaengepunkt (Standard: Invoke-PostSetup)
    param([Parameter(Mandatory)][string]$Trigger, [scriptblock]$Action = { param($t) Invoke-PostSetup -Trigger $t })
    $mutex = $null; $owned = $false
    try {
        try { $mutex = New-Object System.Threading.Mutex($false, $script:MutexName) } catch { Write-Log ("Mutex nicht verfuegbar: " + $_.Exception.Message) }
        if ($mutex) {
            try { $owned = $mutex.WaitOne([TimeSpan]::FromHours(3)) }
            catch [System.Threading.AbandonedMutexException] { $owned = $true }   # frueherer Lauf wurde beendet - Marke entscheidet
            if (-not $owned) { Write-Log "Nachinstallation ($Trigger): anderer Lauf blockiert seit 3 Stunden - uebersprungen."; return 'busy' }
        }
        $d = Get-PostSetupDecision -AlreadyDone (Test-Path -LiteralPath $script:DoneMarker) -Trigger $Trigger
        Write-Log ("Nachinstallation: {0}." -f $d.Reason)
        if (-not $d.Run) { return 'already-done' }
        & $Action $Trigger
        try {
            New-Item -ItemType Directory -Path $script:DataDir -Force -ErrorAction SilentlyContinue | Out-Null
            Set-Content -LiteralPath $script:DoneMarker -Value ('{0} {1}' -f (Get-Date -Format 's'), $Trigger) -Encoding ASCII
        }
        catch { Write-Log ("Erledigt-Marke nicht schreibbar: " + $_.Exception.Message) }
        'done'
    }
    finally {
        if ($owned) { try { $mutex.ReleaseMutex() } catch { Write-Verbose "Mutex: $_" } }
        if ($mutex) { $mutex.Dispose() }
    }
}

function Invoke-PostSetup {
    param([string]$Trigger = 'SetupComplete')
    $status = [ordered]@{ trigger = $Trigger; started = (Get-Date).ToString('s'); software = @(); power = $null; settings = $null; cleanupTask = 'skipped'; unattendRemnants = 'skipped'; finished = $null }
    $cfg = $null
    try {
        $cfg = Get-Content -LiteralPath (Join-Path $script:Base 'payload.json') -Raw -Encoding UTF8 | ConvertFrom-Json
        Write-Log "Payload-Konfiguration gelesen (Version $($cfg.version))."
    }
    catch { Write-Log ("payload.json nicht lesbar: " + $_.Exception.Message) }

    if ($cfg) {
        # --- Programme (je Eintrag eigener Schutz) ---
        foreach ($item in @($cfg.software)) {
            try { $status.software += Install-SoftwareItem -Item $item }
            catch { Write-Log ("[$($item.name)] Fehler: " + $_.Exception.Message); $status.software += [ordered]@{ name = $item.name; status = 'error'; exitCode = $null } }
        }

        # --- Energieeinstellungen (powercfg) und Zusammenfassung der Image-Einstellungen ---
        try {
            $status.settings = $cfg.settings
            $status.power = Invoke-PowerCommands -Commands @($cfg.power.commands)
        }
        catch { Write-Log ("Energieeinstellungen: " + $_.Exception.Message) }

        # --- Aufraeumaufgabe fuer das temporaere Konto ---
        try {
            if ($cfg.account.cleanup.mode -ne 'none') {
                $script = Join-Path $script:DataDir 'Cleanup-TempAccount.ps1'
                Copy-Item -LiteralPath (Join-Path $script:Base 'Cleanup-TempAccount.ps1') -Destination $script -Force   # auch fuer manuelle Ausfuehrung durch den Techniker
            }
            if ($cfg.account.cleanup.mode -eq 'task-on-join') {
                $argLine = '-NoProfile -ExecutionPolicy Bypass -File "{0}" -AccountName "{1}" -Action {2} -Unregister' -f $script, $cfg.account.name, $cfg.account.cleanup.action
                $act = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument $argLine
                $t1 = New-ScheduledTaskTrigger -AtStartup
                $t2 = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(10) -RepetitionInterval (New-TimeSpan -Hours 1) -RepetitionDuration (New-TimeSpan -Days 30)
                $princ = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
                Register-ScheduledTask -TaskName 'WinImager-TempAccountCleanup' -Action $act -Trigger @($t1, $t2) -Principal $princ -Force | Out-Null
                $status.cleanupTask = 'registered'
                Write-Log 'Aufgabe WinImager-TempAccountCleanup registriert.'
            }
            else { $status.cleanupTask = "mode=$($cfg.account.cleanup.mode)" }
        }
        catch { $status.cleanupTask = 'error'; Write-Log ("Aufgabe nicht registriert: " + $_.Exception.Message) }
    }

    # --- Unattend-Reste ---
    try {
        foreach ($f in @("$env:SystemRoot\Panther\unattend.xml", "$env:SystemRoot\Panther\Unattend\unattend.xml", "$env:SystemRoot\System32\Sysprep\unattend.xml", "$env:SystemRoot\System32\Sysprep\Panther\unattend.xml")) {
            if (Test-Path -LiteralPath $f) { Remove-Item -LiteralPath $f -Force -ErrorAction SilentlyContinue; Write-Log "Entfernt: $f" }
        }
        # Domaenen-Join: Setup kann die Unattend (mit dem Join-Kennwort) an weiteren Stellen unter Panther ablegen.
        # Dateien mit UnattendedJoin werden geloescht; der Inhalt wird nur durchsucht und nie ausgegeben oder protokolliert (nur der Pfad).
        foreach ($f in @(Get-ChildItem -LiteralPath (Join-Path $env:SystemRoot 'Panther') -Recurse -File -Filter '*.xml' -ErrorAction SilentlyContinue)) {
            if ($f.Length -lt 2MB -and (Select-String -LiteralPath $f.FullName -Pattern 'UnattendedJoin' -Quiet -ErrorAction SilentlyContinue)) {
                Remove-Item -LiteralPath $f.FullName -Force -ErrorAction SilentlyContinue; Write-Log "Entfernt: $($f.FullName)"
            }
        }
        $status.unattendRemnants = 'cleaned'
    }
    catch { Write-Log ("Unattend-Reste: " + $_.Exception.Message) }

    $status.finished = (Get-Date).ToString('s')
    try { ($status | ConvertTo-Json -Depth 6) | Set-Content -LiteralPath (Join-Path $script:DataDir 'postsetup.status.json') -Encoding UTF8 } catch { Write-Log "Status nicht schreibbar: $_" }
}

# Hauptteil nur bei direkter Ausfuehrung (beim Dot-Sourcing in Tests nicht)
if ($MyInvocation.InvocationName -ne '.') {
    [void](Invoke-PostSetupOnce -Trigger $Trigger)
    exit 0
}
