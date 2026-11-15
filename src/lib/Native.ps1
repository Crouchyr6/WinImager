# Aufruf externer Programme (DISM, oscdimg, expand ...) mit Streaming ins Log.

function Format-NativeArg {
    # Setzt Anfuehrungszeichen, wenn der Wert Leerzeichen oder Quotes enthaelt.
    param([string]$Value)
    if ($Value -match '[\s"]') {
        # Backslashes vor dem schliessenden Anfuehrungszeichen verdoppeln ("C:\a b\" wuerde sonst das Quote escapen)
        $v = [regex]::Replace($Value, '(\\+)$', '$1$1')
        '"' + $v.Replace('"', '\"') + '"'
    }
    else { $Value }
}

function Format-NativeOption {
    # /Name:"Wert" - Anfuehrungszeichen nur wenn noetig
    param([string]$Name, [string]$Value)
    '{0}:{1}' -f $Name, (Format-NativeArg $Value)
}

function Invoke-Native {
    param(
        [Parameter(Mandatory)][string]$FilePath,
        [string[]]$Arguments = @(),
        [int[]]$AllowedExitCodes = @(0),
        [string]$Activity = '',
        [switch]$NoLogOutput
    )
    if (-not $Activity) { $Activity = [System.IO.Path]::GetFileName($FilePath) }
    Write-WinImagerLog ("> {0} {1}" -f [System.IO.Path]::GetFileName($FilePath), ($Arguments -join ' ')) -Level Debug

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $FilePath
    $psi.Arguments = ($Arguments -join ' ')
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $p = New-Object System.Diagnostics.Process
    $p.StartInfo = $psi
    [void]$p.Start()
    $errTask = $p.StandardError.ReadToEndAsync()

    $out = New-Object System.Collections.Generic.List[string]
    while ($null -ne ($line = $p.StandardOutput.ReadLine())) {
        $out.Add($line)
        # DISM-Fortschrittsbalken ("[=====  25.0% ]") nicht ins Log schreiben
        if ($line -match '^\s*\[[= ]*\s*[\d.,]+%\s*[= ]*\]\s*$') { continue }
        if (-not $NoLogOutput -and $line.Trim()) { Write-WinImagerLog ("  | " + $line.TrimEnd()) }
    }
    $p.WaitForExit()
    $stderr = $errTask.Result
    if ($stderr -and -not $NoLogOutput) {
        foreach ($l in ($stderr -split "`r?`n")) { if ($l.Trim()) { Write-WinImagerLog ("  ! " + $l.TrimEnd()) -Level Warn } }
    }
    $code = $p.ExitCode
    $p.Dispose()

    if ($AllowedExitCodes -notcontains $code) {
        $tail = ($out | Where-Object { $_.Trim() } | Select-Object -Last 8) -join ' / '
        $errTail = (($stderr -split "`r?`n") | Where-Object { $_.Trim() } | Select-Object -Last 4) -join ' / '
        if ($errTail) { $tail = (@($tail, "Fehlerausgabe: $errTail") | Where-Object { $_ }) -join ' / ' }
        throw ("{0} fehlgeschlagen (Exit {1}). Letzte Ausgabe: {2}" -f $Activity, $code, (Protect-LogText $tail))
    }
    [pscustomobject]@{ ExitCode = $code; Output = $out.ToArray() }
}
