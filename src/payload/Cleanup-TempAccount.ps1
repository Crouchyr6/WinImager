# Entfernt oder deaktiviert das temporaere lokale Konto - aber erst, wenn das Geraet
# Domaene/Entra beigetreten ist UND ein anderer Administrator existiert (Aussperr-Schutz).
# Aufrufbar als geplante Aufgabe (SYSTEM) oder manuell durch den Techniker (-Force).
param(
    [Parameter(Mandatory)][string]$AccountName,
    [ValidateSet('remove', 'disable')][string]$Action = 'remove',
    [switch]$Force,        # Bedingungen ignorieren (manuelle Ausfuehrung durch Techniker)
    [switch]$Unregister,   # Aufgabe nach erfolgreichem Abschluss entfernen
    [switch]$DryRun
)

function Get-CleanupDecision {
    # Reine Entscheidungslogik (testbar): darf aufgeraeumt werden?
    param([bool]$Joined, [int]$OtherEnabledAdmins, [bool]$Force)
    if ($Force) { return [pscustomobject]@{ Proceed = $true; Reason = 'Force' } }
    if (-not $Joined) { return [pscustomobject]@{ Proceed = $false; Reason = 'Geraet ist weder Domaene noch Entra beigetreten' } }
    if ($OtherEnabledAdmins -lt 1) { return [pscustomobject]@{ Proceed = $false; Reason = 'Kein anderer aktivierter Administrator vorhanden' } }
    [pscustomobject]@{ Proceed = $true; Reason = 'Beigetreten und anderer Administrator vorhanden' }
}

function Write-CleanupLog {
    param([string]$Message)
    $d = Join-Path $env:ProgramData 'WinImager\Logs'
    New-Item -ItemType Directory -Path $d -Force -ErrorAction SilentlyContinue | Out-Null
    Add-Content -LiteralPath (Join-Path $d 'cleanup-tempaccount.log') -Value ('{0} {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Message) -Encoding UTF8
}

function Test-DeviceJoined {
    $cs = Get-CimInstance -ClassName Win32_ComputerSystem
    if ($cs.PartOfDomain) { return $true }
    $out = & dsregcmd.exe /status 2>$null
    [bool]($out -match 'AzureAdJoined\s*:\s*YES')
}

function ConvertFrom-NetLocalGroup {
    # Mitglieder aus der Ausgabe von "net localgroup <Gruppe>" (sprachunabhaengig: Zeilen nach der Strichlinie, ohne die Abschlusszeile)
    param([string[]]$Lines)
    $dash = -1
    for ($i = 0; $i -lt $Lines.Count; $i++) { if ($Lines[$i] -match '^-{5,}\s*$') { $dash = $i; break } }
    if ($dash -lt 0) { return @() }
    $rest = @($Lines[($dash + 1)..($Lines.Count - 1)] | Where-Object { $_ -and $_.Trim() })
    if ($rest.Count -eq 0) { return @() }
    @($rest[0..($rest.Count - 2)] | ForEach-Object { $_.Trim() })   # letzte nicht leere Zeile = "Der Befehl wurde erfolgreich ausgefuehrt."
}

function Get-OtherEnabledAdminCount {
    # Zaehlt aktivierte Administratoren ausser dem temporaeren Konto. Get-LocalGroupMember scheitert in Windows PowerShell 5.1
    # bei AzureAD-Mitgliedern -> Fallback ueber "net localgroup". Bei Fehlern wird geloggt statt geschwiegen.
    param([string]$Exclude)
    $n = 0
    try {
        foreach ($m in @(Get-LocalGroupMember -SID 'S-1-5-32-544' -ErrorAction Stop)) {
            if ($m.Name -like "*\$Exclude") { continue }
            if ($m.ObjectClass -eq 'User' -and $m.PrincipalSource -eq 'Local') {
                $u = Get-LocalUser -SID $m.SID -ErrorAction SilentlyContinue
                if ($u -and $u.Enabled) { $n++ }
            }
            else { $n++ }   # Domaenen-/Entra-Konten und Gruppen
        }
        Write-CleanupLog "Administratoren gezaehlt (Get-LocalGroupMember): $n"
        return $n
    }
    catch { Write-CleanupLog ("Get-LocalGroupMember fehlgeschlagen ({0}) - Fallback net localgroup." -f $_.Exception.Message) }
    try {
        $names = ConvertFrom-NetLocalGroup -Lines @(& net.exe localgroup 'Administrators' 2>$null)
        foreach ($nm in $names) {
            $leaf = ($nm -split '\\')[-1]
            if ($leaf -ieq $Exclude) { continue }
            if ($nm -match '\\' -and ($nm -split '\\')[0] -ine $env:COMPUTERNAME) { $n++; continue }   # Domaene/AzureAD
            $u = Get-LocalUser -Name $leaf -ErrorAction SilentlyContinue
            if ($u -and $u.Enabled) { $n++ } elseif (-not $u) { $n++ }   # unbekannt (Gruppe/Alias) zaehlt als vorhanden
        }
        Write-CleanupLog "Administratoren gezaehlt (net localgroup): $n"
        return $n
    }
    catch { Write-CleanupLog ("Admin-Zaehlung nicht moeglich: {0} - es wird nicht aufgeraeumt." -f $_.Exception.Message); return 0 }
}

function Invoke-TempAccountCleanup {
    $acct = Get-LocalUser -Name $AccountName -ErrorAction SilentlyContinue
    if (-not $acct) { Write-CleanupLog "Konto '$AccountName' existiert nicht (mehr)."; return $true }
    $decision = Get-CleanupDecision -Joined (Test-DeviceJoined) -OtherEnabledAdmins (Get-OtherEnabledAdminCount -Exclude $AccountName) -Force $Force.IsPresent
    Write-CleanupLog ("Entscheidung: {0} ({1})" -f $decision.Proceed, $decision.Reason)
    if (-not $decision.Proceed) { return $false }
    if ($DryRun) { Write-CleanupLog 'DryRun - keine Aenderung.'; return $false }

    # AutoLogon-Reste entfernen (DefaultPassword liegt sonst im Klartext in der Registry)
    $wl = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon'
    Set-ItemProperty -Path $wl -Name AutoAdminLogon -Value '0' -ErrorAction SilentlyContinue
    foreach ($n in 'DefaultPassword', 'AutoLogonCount', 'DefaultUserName') { Remove-ItemProperty -Path $wl -Name $n -ErrorAction SilentlyContinue }

    $sid = $acct.SID.Value
    Disable-LocalUser -SID $sid -ErrorAction SilentlyContinue
    if ($Action -eq 'disable') { Write-CleanupLog 'Konto deaktiviert.'; return $true }

    $prof = Get-CimInstance -ClassName Win32_UserProfile | Where-Object { $_.SID -eq $sid }
    if ($prof -and $prof.Loaded) { Write-CleanupLog 'Profil ist geladen (Benutzer angemeldet) - Entfernen wird beim naechsten Lauf wiederholt.'; return $false }
    if ($prof) { $prof | Remove-CimInstance -ErrorAction SilentlyContinue }
    Remove-LocalUser -SID $sid -ErrorAction Stop
    Write-CleanupLog 'Konto und Profil entfernt.'
    $true
}

# Hauptteil nur bei direkter Ausfuehrung (beim Dot-Sourcing in Tests nicht)
if ($MyInvocation.InvocationName -ne '.') {
    try {
        $done = Invoke-TempAccountCleanup
        if ($done -and $Unregister) {
            Unregister-ScheduledTask -TaskName 'WinImager-TempAccountCleanup' -Confirm:$false -ErrorAction SilentlyContinue
            Write-CleanupLog 'Aufgabe entfernt.'
        }
    }
    catch { Write-CleanupLog ("FEHLER: " + $_.Exception.Message) }
}
