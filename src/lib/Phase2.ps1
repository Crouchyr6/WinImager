# Phase 2: Domaenen-Join waehrend des Setups (Unattend-Komponente Microsoft-Windows-UnattendedJoin im specialize-Pass).
# Manuell ein-/ausschaltbar: phase2.enabled (Standard: aus) + phase2.mode = domain; Ziel in phase2.domain (name, ou, computerNameMode, computerNamePrefix).
#
# Ablauf: Der Build legt NUR Domaene, OU und Namensschema in die runtime.json der boot.wim (keine Geheimnisse). Der WinPE-Wrapper
# fragt Join-Konto und Kennwort beim Techniker ab, rendert sie in die kurzlebige unattend.runtime.xml (RAM der WinPE) und loescht diese
# nach dem Setup; ein leeres Konto heisst "ohne Join fortfahren". Zugangsdaten gehoeren niemals in Konfiguration, Image, Manifest oder Logs.
# Reste der Unattend im installierten Windows entfernt Invoke-WinImagerPostSetup (SetupComplete).
# Empfehlung: ein eigenes Join-Konto mit nur dem Recht "Computerobjekte erstellen" in der Ziel-OU verwenden (nie ein Domain-Admin).
# Entra-Join ist per Unattend nicht moeglich (eher Provisioning-Paket / Autopilot) und nicht umgesetzt.

function Get-DomainJoinRuntime {
    # Teil der runtime.json (rein): aktiv nur bei phase2.enabled UND mode = domain.
    param([Parameter(Mandatory)]$Config)
    $p2 = $Config.phase2
    [ordered]@{
        enabled            = [bool]($p2.enabled -and [string]$p2.mode -eq 'domain')
        name               = [string]$p2.domain.name
        ou                 = [string]$p2.domain.ou
        computerNameMode   = [string]$p2.domain.computerNameMode
        computerNamePrefix = [string]$p2.domain.computerNamePrefix
    }
}

function Get-Phase2Contribution {
    # Schnittstelle fuer den Build: was Phase 2 beitraegt.
    #   UnattendSettings   - fest gerenderte Fragmente (keine: der Join-Block entsteht erst zur Laufzeit im Wrapper)
    #   SetupCompleteLines - zusaetzliche Zeilen fuer SetupComplete (keine: das Aufraeumen der Unattend-Reste ist Standard)
    #   RuntimePrompts     - Eingaben, die der Wrapper zur Laufzeit abfragen muss (nie im Image speichern)
    #   Runtime            - Inhalt fuer runtime.json
    param([Parameter(Mandatory)]$Config)
    if (-not $Config.phase2.enabled) {
        return [pscustomobject]@{ Enabled = $false; UnattendSettings = @(); SetupCompleteLines = @(); RuntimePrompts = @(); Runtime = (Get-DomainJoinRuntime -Config $Config) }
    }
    if ([string]$Config.phase2.mode -ne 'domain') {
        throw "Phase 2 mit mode '$($Config.phase2.mode)' ist nicht umgesetzt (nur mode = domain)."
    }
    [pscustomobject]@{
        Enabled            = $true
        UnattendSettings   = @()
        SetupCompleteLines = @()
        RuntimePrompts     = @('JoinAccount', 'JoinPassword')
        Runtime            = (Get-DomainJoinRuntime -Config $Config)
    }
}
