# WinImager WinPE-Wrapper: laeuft in der boot.wim (Index 2) statt direkt setup.exe.
# Ablauf: Zielplatte bestimmen -> Treibermodell -> Sicherheitsabfrage -> Passwort -> (optional) Domaenen-Join -> Unattend rendern -> setup.exe.
# Bei JEDEM Fehler wird Setup NICHT gestartet; es folgt eine Shell zur Diagnose.
# Passwoerter (auch das Join-Kennwort) werden nie protokolliert.

param([string]$Root = 'X:\WinImager', [string]$SetupExe = 'X:\sources\setup.exe', [string]$MediaDrive = '')   # Parameter nur fuer Tests/Diagnose
$ErrorActionPreference = 'Stop'
$root = $Root
. (Join-Path (Join-Path $root 'lib') 'Unattend.ps1')
. (Join-Path (Join-Path $root 'lib') 'WinPE.ps1')
$script:WinPELogFile = Join-Path $root 'wrapper.log'
$script:EditionName = ''

function Show-Banner {
    param([string]$Edition = $script:EditionName)
    if (-not $Edition) { $Edition = 'Windows 11' }
    Clear-Host
    Write-Host '=============================================================' -ForegroundColor Cyan
    Write-Host "  WINIMAGER  $Edition - automatische Installation" -ForegroundColor Cyan
    Write-Host '=============================================================' -ForegroundColor Cyan
    Write-Host ''
}

function Read-Plain { param([string]$Prompt)
    $s = Read-Host -Prompt $Prompt -AsSecureString
    $b = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($s)
    try { [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b) }
}

try {
    Show-Banner
    $rt = Get-Content -LiteralPath (Join-Path $root 'runtime.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($rt.edition -and $rt.edition.name) { $script:EditionName = [string]$rt.edition.name; Show-Banner }
    Write-WinPELog 'Wrapper gestartet.'

    # 1. Installationsmedium und dessen Platte
    $media = if ($MediaDrive) { $MediaDrive } else { Find-WinImagerMediaDrive }
    if (-not $media) { throw 'Installationsmedium (Marker \WinImager\media.marker) nicht gefunden.' }
    $mediaDisks = @(); $optical = $false
    try { $optical = ((Get-Volume -DriveLetter $media.TrimEnd(':') -ErrorAction Stop).DriveType -eq 'CD-ROM') } catch { Write-WinPELog "Laufwerkstyp nicht ermittelbar: $_" 'WARN' }
    try { $mediaDisks = @(Get-Partition -DriveLetter $media.TrimEnd(':') -ErrorAction Stop | ForEach-Object { $_.DiskNumber }) } catch { Write-WinPELog "Medienplatte nicht ermittelbar: $_" 'WARN' }
    # Fail-closed: Wenn die Medienplatte unbekannt ist und das Medium nicht optisch ist (z. B. USB-Stick), wird NICHT geloescht.
    if (-not (Test-MediaDiskKnown -MediaDisks $mediaDisks -IsOptical $optical)) { throw 'Platte des Installationsmediums nicht bestimmbar - Abbruch, damit der Stick nicht versehentlich Ziel wird.' }
    Write-WinPELog "Medium: $media (Disk $($mediaDisks -join ','))"

    # 2. Zielplatte
    $disks = @(ConvertTo-DiskInfo -StorageDisks @(Get-Disk))
    $sel = Select-TargetDisk -Disks $disks -MediaDiskNumbers $mediaDisks -MinDiskGb ([int]$rt.disk.minDiskGb)
    foreach ($r in $sel.Rejected) { Write-WinPELog ("Platte {0} ausgeschlossen: {1}" -f $r.Disk.Number, $r.Reason) }
    if (-not $sel.Selected) {
        Write-Host 'Keine geeignete interne Zielplatte gefunden:' -ForegroundColor Red
        foreach ($r in $sel.Rejected) { Write-Host ("  Disk {0}: {1} {2:N0} GB [{3}] - {4}" -f $r.Disk.Number, $r.Disk.FriendlyName, ($r.Disk.Size / 1GB), $r.Disk.BusType, $r.Reason) }
        Write-Host 'Hinweis: Bei RAID/VMD-Modus fehlt ggf. der Speichertreiber in der boot.wim.' -ForegroundColor Yellow
        throw 'Keine Zielplatte.'
    }
    $target = $sel.Selected

    # 3. Treibermodell
    $cs = Get-CimInstance -ClassName Win32_ComputerSystem
    $model = [string]$cs.Model; $sku = [string]$cs.SystemSKUNumber
    $driverPath = ''
    $m = Find-DriverModel -Model $model -Sku $sku -Models @($rt.drivers.models)
    if ($m) {
        $dp = Join-Path $media ('WinImager\Drivers\' + $m.id)
        if (Test-Path -LiteralPath $dp) { $driverPath = $dp; Write-WinPELog "Treiberpaket: $($m.id)" }
        else { Write-WinPELog "Treiberordner fehlt auf dem Medium: $dp" 'WARN' }
    }
    if (-not $driverPath) {
        Write-WinPELog "Kein Treiberpaket fuer Modell '$model' / SKU '$sku'." 'WARN'
        switch ([string]$rt.drivers.onNoMatch) {
            'abort' { throw "Kein Treiberpaket fuer '$model' (drivers.onNoMatch = abort)." }
            'prompt' {
                Write-Host ("Kein Treiberpaket fuer dieses Modell gefunden: '{0}' (SKU {1})" -f $model, $sku) -ForegroundColor Yellow
                $list = @($rt.drivers.models)
                for ($i = 0; $i -lt $list.Count; $i++) { Write-Host ("  [{0}] {1}" -f ($i + 1), $list[$i].id) }
                Write-Host '  [0] ohne Treiberpaket fortfahren'
                $ans = Read-Host 'Auswahl'
                if ($ans -match '^\d+$' -and [int]$ans -ge 1 -and [int]$ans -le $list.Count) {
                    $dp = Join-Path $media ('WinImager\Drivers\' + $list[[int]$ans - 1].id)
                    if (Test-Path -LiteralPath $dp) { $driverPath = $dp } else { throw "Treiberordner fehlt: $dp" }
                }
                elseif ($ans -ne '0') { throw 'Ungueltige Auswahl.' }
            }
        }
    }

    # 4. Sicherheitsabfrage
    Show-Banner
    Write-Host 'ZIELPLATTE (wird vollstaendig geloescht):' -ForegroundColor Yellow
    Write-Host ("  Disk {0}: {1}" -f $target.Number, $target.FriendlyName)
    Write-Host ("  Groesse: {0:N0} GB   Bus: {1}   Seriennr.: {2}" -f ($target.Size / 1GB), $target.BusType, $(if ($target.SerialNumber) { $target.SerialNumber } else { '(keine)' }))
    Write-Host ("  Geraet:  {0} (SKU {1})" -f $model, $sku)
    Write-Host ("  Treiber: {0}" -f $(if ($driverPath) { $driverPath } else { 'keine' }))
    if ($sel.Others.Count -gt 0) {
        Write-Host ("  {0} weitere interne Platte(n) werden NICHT veraendert." -f $sel.Others.Count) -ForegroundColor DarkYellow
    }
    Write-Host ''
    # Die Sicherheitsabfrage ist IMMER aktiv (kein Konfigurationsschalter, kein Umgehungsweg).
    if ($true) {
        $token = Get-ConfirmationToken -Disk $target -Mode ([string]$rt.safety.confirmationMode)
        $what = if ($token -eq 'LOESCHEN') { "das Wort  LOESCHEN" } else { "die letzten 4 Zeichen der Seriennummer ($token)" }
        Write-Host "ALLE DATEN AUF DIESER PLATTE GEHEN VERLOREN." -ForegroundColor Red
        $ok = $false
        for ($try = 1; $try -le 3 -and -not $ok; $try++) {
            $in = Read-Host "Zum Bestaetigen tippen Sie $what (Abbruch: leer lassen)"
            if (-not $in) { break }
            $ok = Test-ConfirmationInput -InputText $in -Expected $token
            if (-not $ok) { Write-Host 'Falsche Eingabe.' -ForegroundColor Yellow }
        }
        if (-not $ok) { Write-WinPELog 'Bestaetigung nicht erteilt - Abbruch.' 'WARN'; Write-Host 'Abgebrochen. Es wurde nichts veraendert.' -ForegroundColor Green; exit 2 }
        Write-WinPELog "Loeschen von Disk $($target.Number) bestaetigt."
    }

    # 5. Passwort des temporaeren Kontos
    $plain = $null
    if ([string]$rt.account.passwordSource -eq 'prompt-at-install') {
        do {
            $plain = Read-Plain -Prompt ("Passwort fuer temporaeres Konto '{0}' (min. 8 Zeichen, 3 Zeichenklassen)" -f $rt.account.name)
            $again = Read-Plain -Prompt 'Wiederholen'
            if ($plain -ne $again) { Write-Host 'Eingaben stimmen nicht ueberein.' -ForegroundColor Yellow; $plain = $null }
            elseif (-not (Test-PasswordComplexity -Password $plain)) { Write-Host 'Passwort zu schwach.' -ForegroundColor Yellow; $plain = $null }
        } while (-not $plain)
    }
    else {
        $plain = New-RandomPassword -Length 20
        Write-Host ''
        Write-Host ("Temporaeres Konto: {0}" -f $rt.account.name) -ForegroundColor Cyan
        Write-Host ("Zufallspasswort:   {0}" -f $plain) -ForegroundColor Cyan
        Write-Host 'Wird nur jetzt angezeigt und nirgends gespeichert. Anmeldung erfolgt automatisch;' -ForegroundColor Gray
        Write-Host 'notieren Sie es, falls eine manuelle Anmeldung noetig wird.' -ForegroundColor Gray
        [void](Read-Host 'Mit Enter fortfahren')
    }
    Write-WinPELog "Passwortquelle: $($rt.account.passwordSource) (Wert nicht protokolliert)"

    # 5b. Domaenen-Join (optional: phase2.enabled + phase2.mode=domain im Medium). Join-Konto und Kennwort werden NUR hier abgefragt
    # (RAM der WinPE), nie gespeichert oder protokolliert. Leere Eingabe = ohne Join fortfahren (Join danach manuell).
    $joinUser = ''; $joinDomain = ''; $joinPlain = ''; $computerName = ''
    $dj = $rt.domainJoin
    if ($dj -and $dj.enabled) {
        Write-Host ''
        Write-Host ("Domaenen-Join: {0}{1}" -f $dj.name, $(if ($dj.ou) { "   (OU: $($dj.ou))" } else { '' })) -ForegroundColor Cyan
        if ([string]$dj.computerNameMode -eq 'serial') {
            $serialNo = ''
            try { $serialNo = [string](Get-CimInstance -ClassName Win32_BIOS -ErrorAction Stop).SerialNumber } catch { Write-WinPELog "Seriennummer nicht lesbar: $_" 'WARN' }
            $computerName = Get-ComputerNameFromSerial -Serial $serialNo -Prefix ([string]$dj.computerNamePrefix)
            if ($computerName) { Write-Host ("Computername:  {0}" -f $computerName); Write-WinPELog "Computername: $computerName" }
            else { Write-Host 'Computername:  Seriennummer nicht verwendbar - Windows vergibt den Namen.' -ForegroundColor Yellow; Write-WinPELog 'Seriennummer nicht fuer den Computernamen verwendbar.' 'WARN' }
        }
        $resolved = $false
        try { $resolved = (@([System.Net.Dns]::GetHostAddresses([string]$dj.name)).Count -gt 0) } catch { Write-WinPELog "Domaene in der WinPE nicht aufloesbar: $($_.Exception.Message)" 'WARN' }
        if (-not $resolved) {
            Write-Host 'Hinweis: Die Domaene ist in der WinPE nicht aufloesbar (kein Netzwerk/DHCP/DNS?). Der Beitritt erfolgt erst nach dem Neustart in Windows und braucht dort Verbindung zu einem Domaenencontroller.' -ForegroundColor Yellow
            $go = Read-Host 'Trotzdem fortfahren? (j/N)'
            if ($go -notmatch '^(j|ja|y|yes)$') { Write-WinPELog 'Abbruch wegen nicht aufloesbarer Domaene.' 'WARN'; Write-Host 'Abgebrochen. Es wurde nichts veraendert.' -ForegroundColor Green; exit 2 }
        }
        for ($jt = 1; $jt -le 3 -and -not $joinUser; $jt++) {
            $joinIn = Read-Host 'Benutzer fuer den Domaenen-Join (user, DOMAIN\user oder user@domain; leer = ohne Join fortfahren)'
            if (-not $joinIn) { break }
            $acct = ConvertTo-JoinAccount -InputText $joinIn -DefaultDomain ([string]$dj.name)
            if (-not $acct) { Write-Host 'Eingabe nicht verwertbar.' -ForegroundColor Yellow; continue }
            $joinPw = Read-Plain -Prompt ("Kennwort fuer {0}\{1}" -f $acct.Domain, $acct.Username)
            if (-not $joinPw) { Write-Host 'Kein Kennwort eingegeben.' -ForegroundColor Yellow; continue }
            # Ein Tippfehler faellt sonst erst nach der Installation auf (Geraet bliebe in der Arbeitsgruppe).
            if ($joinPw -cne (Read-Plain -Prompt 'Kennwort wiederholen')) { Write-Host 'Eingaben stimmen nicht ueberein.' -ForegroundColor Yellow; $joinPw = $null; continue }
            $joinUser = $acct.Username; $joinDomain = $acct.Domain; $joinPlain = $joinPw; $joinPw = $null
        }
        if ($joinUser) { Write-WinPELog 'Domaenen-Join: Konto angegeben (Benutzername und Kennwort nicht protokolliert).'; Write-Host 'Domaenen-Join wird in der Installation versucht.' -ForegroundColor Gray }
        else { Write-WinPELog 'Domaenen-Join: ohne Join fortgefahren (kein Konto eingegeben).' 'WARN'; Write-Host 'Kein Join-Konto: Das Geraet wird NICHT beigetreten; Join danach manuell.' -ForegroundColor Yellow }
    }

    # 6. Unattend rendern und Setup starten
    $template = Get-Content -LiteralPath (Join-Path $root 'unattend.template.xml') -Raw -Encoding UTF8
    $values = Get-UnattendValues -Runtime $rt -DiskNumber $target.Number -DiskSizeMb ([int64]($target.Size / 1MB)) -PlainPassword $plain -DriverPath $driverPath `
        -ComputerName $computerName -JoinDomain $joinDomain -JoinUser $joinUser -JoinPlainPassword $joinPlain
    $xml = Resolve-UnattendTemplate -Template $template -Values $values
    $plain = $null; $joinPlain = $null; $values = $null
    $outFile = Join-Path $root 'unattend.runtime.xml'
    Set-Content -LiteralPath $outFile -Value $xml -Encoding UTF8
    $xml = $null
    Write-WinPELog 'Unattend gerendert; starte Setup.'

    $setup = $SetupExe
    if (-not (Test-Path -LiteralPath $setup)) { throw "setup.exe nicht gefunden: $setup" }
    $p = Start-Process -FilePath $setup -ArgumentList ('/unattend:"{0}"' -f $outFile) -Wait -PassThru
    Write-WinPELog "Setup beendet (Exit $($p.ExitCode))."
    Remove-Item -LiteralPath $outFile -Force -ErrorAction SilentlyContinue
    if ($p.ExitCode -ne 0) { Write-Host ("Setup wurde mit Code {0} beendet - bitte Meldung beachten." -f $p.ExitCode) -ForegroundColor Yellow; exit 3 }
    exit 0
}
catch {
    # Die Laufzeit-Unattend kann das Join-Kennwort im Klartext enthalten: bei jedem Fehler sofort loeschen.
    Remove-Item -LiteralPath (Join-Path $root 'unattend.runtime.xml') -Force -ErrorAction SilentlyContinue
    Write-WinPELog ("FEHLER: " + $_.Exception.Message) 'ERROR'
    Write-Host ''
    Write-Host ("FEHLER: " + $_.Exception.Message) -ForegroundColor Red
    Write-Host 'Setup wurde NICHT gestartet. Es wurde nichts veraendert.' -ForegroundColor Green
    exit 1
}
