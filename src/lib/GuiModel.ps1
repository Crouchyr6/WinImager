# Datenmodell der GUI: Seiten/Felder (wie die Baumstruktur bei NTLite: Quelle -> Integration -> Setup -> Anwenden).
# Rein und ohne WPF, damit testbar. Die Anzeige liegt in src\gui\Gui.ps1.

function Get-ByPath {
    param([Parameter(Mandatory)]$Object, [Parameter(Mandatory)][string]$Path)
    $cur = $Object
    foreach ($seg in $Path.Split('.')) {
        if ($null -eq $cur) { return $null }
        if ($cur -is [System.Collections.IDictionary]) { $cur = $cur[$seg] } else { $cur = $cur.$seg }
    }
    $cur
}

function Set-ByPath {
    param([Parameter(Mandatory)]$Object, [Parameter(Mandatory)][string]$Path, $Value)
    $segs = $Path.Split('.')
    $cur = $Object
    for ($i = 0; $i -lt $segs.Count - 1; $i++) {
        if (-not $cur.Contains($segs[$i])) { $cur[$segs[$i]] = [ordered]@{} }
        $cur = $cur[$segs[$i]]
    }
    $cur[$segs[-1]] = $Value
}

function ConvertFrom-GuiText {
    # Text aus einem Eingabefeld -> typisierter Konfigurationswert
    param([string]$Type, [AllowNull()]$Value)
    switch ($Type) {
        'int' { $n = 0; if ([int]::TryParse(([string]$Value).Trim(), [ref]$n)) { $n } else { [string]$Value } }
        'bool' { [bool]$Value }
        'lines' { , @(([string]$Value -split "`r?`n") | ForEach-Object { $_.Trim() } | Where-Object { $_ }) }
        default { ([string]$Value).Trim() }
    }
}

function ConvertTo-GuiText {
    param([string]$Type, $Value)
    switch ($Type) {
        'bool' { [bool]$Value }
        'lines' { (@($Value) -join "`r`n") }
        default { if ($null -eq $Value) { '' } else { [string]$Value } }
    }
}

function Get-GuiPages {
    # Typen: text, int, bool, enum (Options), path (Pick = file|folder, Filter), lines
    @(
        @{ Id = 'source'; Title = 'Quelle'; Help = 'Windows-11-Quell-ISO, Edition und Arbeitsverzeichnisse. Die ISO muss die neueste Version sein; der Build wird aus dem Image gelesen. Mit der automatischen Erkennung (manuell ein-/ausschaltbar) sucht das Programm die Windows- und die Sprach-/FoD-ISO selbst; die Art erkennt es am Inhalt, nicht am Dateinamen.'; Fields = @(
                @{ Path = 'source.autoDetect'; Label = 'ISOs automatisch erkennen (ersetzt beim Start der GUI und beim Build die beiden ISO-Pfade)'; Type = 'bool' }
                @{ Path = 'source.autoDetectFolders'; Label = 'Suchordner fuer die Erkennung (eine pro Zeile; leer = input\iso und input\langpack)'; Type = 'lines' }
                @{ Path = 'source.isoPath'; Label = 'Windows-11-ISO'; Type = 'path'; Pick = 'file'; Filter = 'ISO-Dateien (*.iso)|*.iso' }
                @{ Path = 'source.edition'; Label = 'Edition (exakter Name)'; Type = 'text' }
                @{ Path = 'source.minFreeGb'; Label = 'Mindestens freier Platz (GB)'; Type = 'int' }
                @{ Path = 'paths.workDir'; Label = 'Arbeitsverzeichnis'; Type = 'path'; Pick = 'folder' }
                @{ Path = 'paths.outputDir'; Label = 'Ausgabeverzeichnis'; Type = 'path'; Pick = 'folder' }
                @{ Path = 'paths.logDir'; Label = 'Log-Verzeichnis'; Type = 'path'; Pick = 'folder' }
                @{ Path = 'paths.adkRoot'; Label = 'ADK-Pfad (auto = automatisch suchen)'; Type = 'text' }
                @{ Path = 'prerequisites.allowBuildMismatch'; Label = 'Build-Abweichung von ADK/Sprach-ISO nur warnen (statt abbrechen)'; Type = 'bool' }
                @{ Path = 'logging.level'; Label = 'Log-Detailgrad'; Type = 'enum'; Options = @('Debug', 'Info', 'Warn', 'Error') }
                @{ Path = 'logging.keepBuilds'; Label = 'Build-Logs behalten'; Type = 'int' }
            ) }
        @{ Id = 'languages'; Title = 'Sprachen'; Help = 'Basissprache, zusaetzliche Anzeigesprachen, Tastatur und Zeitzone. Mit "Sprachen auswaehlen..." per Liste statt Code-Eingabe. Die Language-Pack-/FoD-ISO muss zur Build-Version des Images passen.'; Fields = @(
                @{ Path = 'languages.base'; Label = 'Basissprache'; Type = 'text' }
                @{ Path = 'languages.additional'; Label = 'Zusaetzliche Anzeigesprachen (eine pro Zeile)'; Type = 'lines' }
                @{ Path = 'languages.inputLocale'; Label = 'Tastatur (z. B. 0407:00000407 = Deutsch)'; Type = 'text' }
                @{ Path = 'languages.timeZone'; Label = 'Zeitzone (Windows-ID)'; Type = 'text' }
                @{ Path = 'languages.lpFodIsoPath'; Label = 'Languages-and-Optional-Features-ISO'; Type = 'path'; Pick = 'file'; Filter = 'ISO-Dateien (*.iso)|*.iso' }
                @{ Path = 'languages.fods'; Label = 'Features on Demand (eine pro Zeile)'; Type = 'lines' }
            ) }
        @{ Id = 'updates'; Title = 'Updates'; Help = 'Updates werden aus dem Microsoft Update Catalog geladen und/oder manuell abgelegt. Reihenfolge: SSU, LCU (Checkpoint-Updates liefert der Katalog-Download automatisch mit), .NET, SafeOS.'; Grid = 'updates'; Fields = @(
                @{ Path = 'updates.catalog.enabled'; Label = 'Aus dem Update Catalog herunterladen'; Type = 'bool' }
                @{ Path = 'updates.catalog.osVersion'; Label = 'Windows-Version (z. B. 25H2)'; Type = 'text' }
                @{ Path = 'updates.catalog.architecture'; Label = 'Architektur'; Type = 'enum'; Options = @('x64', 'arm64') }
                @{ Path = 'updates.catalog.includeLcu'; Label = 'Kumulatives Update (LCU)'; Type = 'bool' }
                @{ Path = 'updates.catalog.includeNet'; Label = '.NET-Update'; Type = 'bool' }
                @{ Path = 'updates.catalog.includeSafeOs'; Label = 'Safe-OS-Dynamic-Update (WinRE)'; Type = 'bool' }
                @{ Path = 'updates.requireLcu'; Label = 'Build abbrechen, wenn kein kumulatives Update integriert wurde'; Type = 'bool' }
                @{ Path = 'updates.catalog.allowPreview'; Label = 'Vorabversionen (Preview) zulassen'; Type = 'bool' }
                @{ Path = 'updates.folder'; Label = 'Update-Ordner (Downloads und manuelle Dateien)'; Type = 'path'; Pick = 'folder' }
                @{ Path = 'updates.resetBase'; Label = 'Komponentenbereinigung mit /ResetBase'; Type = 'bool' }
                @{ Path = 'updates.applyToBootWim'; Label = 'Kumulatives Update auch in die boot.wim'; Type = 'bool' }
                @{ Path = 'updates.updateWinRe'; Label = 'WinRE aktualisieren'; Type = 'bool' }
            ) }
        @{ Id = 'drivers'; Title = 'Treiber'; Help = 'Ein Ordner pro Modell (entpacktes Dell-Driver-Pack), getrennt und austauschbar. Der Wrapper erkennt das Modell beim Installieren und laedt nur das passende Paket. Eigene Pakete (CAB/EXE oder entpackter Ordner) lassen sich weiterhin importieren; die Spalte Umfang steuert je Modell, ob das ganze Paket (all) oder nur die wichtigen Treiber (essential) aufs Medium kommen (leer = globale Einstellung). Auf das Medium kommen standardmaessig nur die wichtigsten Treiber (Speicher, Netzwerk, Chipsatz), weil danach Dell Command Update den Rest prueft. Pakete koennen automatisch aus dem Dell-Katalog geladen werden (Modellsuche oder "Dieses Geraet erkennen"); mit "Beim Build aktualisieren" prueft der Build wie bei den Windows-Updates auf neuere Pakete.'; Grid = 'drivers'; Fields = @(
                @{ Path = 'drivers.root'; Label = 'Treiber-Stammordner'; Type = 'path'; Pick = 'folder' }
                @{ Path = 'drivers.essentialOnly'; Label = 'Nur die wichtigsten Treiber ins Image (Speicher, Netzwerk, Chipsatz) - Rest uebernimmt Dell Command Update'; Type = 'bool' }
                @{ Path = 'drivers.essentialClasses'; Label = 'Wichtige INF-Klassen (eine pro Zeile; SCSIAdapter = RAID/VMD/NVMe, HDC = SATA, Net = LAN/WLAN, System = Chipsatz)'; Type = 'lines' }
                @{ Path = 'drivers.dell.autoUpdate'; Label = 'Dell-Pakete beim Build auf neueste Version pruefen und aktualisieren (Modelle mit Dell-System-ID)'; Type = 'bool' }
                @{ Path = 'drivers.dell.winpeAuto'; Label = 'WinPE-Speichertreiber (RAID/VMD) automatisch aus dem Dell-Katalog laden'; Type = 'bool' }
                @{ Path = 'drivers.dell.osCode'; Label = 'Dell-Paket fuer Betriebssystem'; Type = 'enum'; Options = @('Windows11', 'Windows10') }
                @{ Path = 'drivers.winpeStoragePack'; Label = 'WinPE-Speichertreiber manuell (optional, Ordner; hat Vorrang vor der Automatik nur wenn gesetzt)'; Type = 'path'; Pick = 'folder' }
                @{ Path = 'drivers.onNoMatch'; Label = 'Wenn kein Paket passt'; Type = 'enum'; Options = @('prompt', 'continue', 'abort') }
            ) }
        @{ Id = 'software'; Title = 'Programme'; Help = 'Vorinstallierte Programme (z. B. Agent-Client). Installer und Zusatzdateien (z. B. Konfigdatei) werden unveraendert ins Image kopiert und beim ersten Start in Listenreihenfolge installiert. Inhalte werden nie gelesen oder angezeigt. Serverdaten/Zugangsdaten gehoeren in die Konfigdatei, nicht in die Argumente.'; Grid = 'software'; Fields = @() }
        @{ Id = 'apps'; Title = 'Windows-Apps'; Help = 'Vorinstallierte Windows-Apps aus dem Image entfernen (Haken = entfernen, nicht installieren). System-Apps (Store, App-Installer, Sicherheit, Laufzeiten, Codecs) sind geschuetzt und werden nie entfernt. Entfernte Apps lassen sich nur mit einer neuen ISO zurueckholen; ob eine App entbehrlich ist, sollte die Fachabteilung bestaetigen.'; Custom = 'apps'; Fields = @() }
        @{ Id = 'features'; Title = 'Features & Funktionen'; Help = 'Windows-Features (DISM-Namen, z. B. NetFx3, Microsoft-Hyper-V-All, Containers-DisposableClientVM, Microsoft-Windows-Subsystem-Linux, SMB1Protocol, MicrosoftWindowsPowerShellV2Root) und Funktionen/Capabilities (z. B. Microsoft.Windows.Notepad.System, Microsoft.Windows.MSPaint, Browser.InternetExplorer, App.StepsRecorder) schalten. Je Zeile ein Name; Namen am besten ueber "Inventar aus ISO lesen" waehlen. Unbekannte Features brechen den Build ab (abschaltbar).'; Inventory = $true; Fields = @(
                @{ Path = 'features.enable'; Label = 'Features aktivieren (eine pro Zeile)'; Type = 'lines' }
                @{ Path = 'features.disable'; Label = 'Features deaktivieren (eine pro Zeile)'; Type = 'lines' }
                @{ Path = 'features.removePayload'; Label = 'Beim Deaktivieren die Dateien aus dem Image entfernen (/Remove)'; Type = 'bool' }
                @{ Path = 'features.failOnUnknown'; Label = 'Build abbrechen bei unbekannten Feature-Namen'; Type = 'bool' }
                @{ Path = 'capabilities.remove'; Label = 'Funktionen (Capabilities) entfernen (eine pro Zeile, Name ohne Version)'; Type = 'lines' }
                @{ Path = 'capabilities.add'; Label = 'Funktionen (Capabilities) installieren (Quelle: Sprach-/FoD-ISO)'; Type = 'lines' }
            ) }
        @{ Id = 'privacy'; Title = 'Datenschutz & Telemetrie'; Help = 'Richtlinien im Image (Registry): Datenschutz, Telemetrie, Vorschlaege. Alles ist standardmaessig AUS bzw. "unveraendert". Welche Richtlinie in welcher Windows-Edition wirkt, haengt von Edition und Build ab; die Einstellungen sollten mit Datenschutz/Betriebsrat abgestimmt werden (keine Rechtsberatung).'; Fields = @(
                @{ Path = 'settings.telemetry.level'; Label = 'Diagnosedaten (Telemetrie)'; Type = 'enum'; Options = @('unchanged', 'security', 'basic', 'enhanced', 'full') }
                @{ Path = 'settings.telemetry.disableFeedbackNotifications'; Label = 'Feedback-Benachrichtigungen ausschalten'; Type = 'bool' }
                @{ Path = 'settings.privacy.disableAdvertisingId'; Label = 'Werbe-ID deaktivieren'; Type = 'bool' }
                @{ Path = 'settings.privacy.disableTailoredExperiences'; Label = 'Massgeschneiderte Erlebnisse (Diagnosedaten) deaktivieren'; Type = 'bool' }
                @{ Path = 'settings.privacy.disableActivityHistory'; Label = 'Aktivitaetsverlauf deaktivieren'; Type = 'bool' }
                @{ Path = 'settings.privacy.disableLocation'; Label = 'Standortdienst deaktivieren'; Type = 'bool' }
                @{ Path = 'settings.privacy.disableWebSearch'; Label = 'Websuche im Startmenue deaktivieren'; Type = 'bool' }
                @{ Path = 'settings.privacy.disableConsumerContent'; Label = 'Vorschlaege und automatisch installierte Store-Apps (Consumer-Inhalte) deaktivieren'; Type = 'bool' }
                @{ Path = 'settings.privacy.disableCopilot'; Label = 'Copilot deaktivieren'; Type = 'bool' }
                @{ Path = 'settings.privacy.disableRecall'; Label = 'Recall (Schnappschuesse/KI-Datenanalyse) deaktivieren'; Type = 'bool' }
                @{ Path = 'settings.privacy.disableWidgets'; Label = 'Widgets/News-Feed per Richtlinie abschalten'; Type = 'bool' }
                @{ Path = 'settings.privacy.disableOneDriveSync'; Label = 'OneDrive-Dateisynchronisation per Richtlinie sperren'; Type = 'bool' }
            ) }
        @{ Id = 'edge'; Title = 'Microsoft Edge'; Help = 'Startseite und Startverhalten per Edge-Richtlinie. Die Einstellungen gelten fuer alle Benutzer (Richtlinie), nicht nur fuer neue Profile.'; Fields = @(
                @{ Path = 'settings.edge.enabled'; Label = 'Edge-Richtlinien setzen'; Type = 'bool' }
                @{ Path = 'settings.edge.homepage'; Label = 'Startseite (https://...)'; Type = 'text' }
                @{ Path = 'settings.edge.newTabPage'; Label = 'Neue-Tab-Seite (https://...)'; Type = 'text' }
                @{ Path = 'settings.edge.startupMode'; Label = 'Beim Start oeffnen'; Type = 'enum'; Options = @('unchanged', 'homepage', 'newtab', 'restore') }
                @{ Path = 'settings.edge.showHomeButton'; Label = 'Startseite-Schaltflaeche anzeigen'; Type = 'bool' }
                @{ Path = 'settings.edge.hideFirstRun'; Label = 'Willkommensseite beim ersten Start ausblenden'; Type = 'bool' }
            ) }
        @{ Id = 'shell'; Title = 'Standard-Apps & Startmenue'; Help = 'Standard-Apps (Dateitypen/Protokolle) und Startmenue-/Taskleisten-Layout fuer NEUE Benutzerprofile. Standard-Apps: entweder eine exportierte XML-Datei ODER Zeilen "Endung|ProgId|Anzeigename" (z. B. .pdf|AcroExch.Document.DC|Adobe Acrobat); die ProgId muss auf dem Zielsystem existieren. Layout: LayoutModification.json (Startmenue-Pins) bzw. .xml (Taskleiste) nach Microsoft-Schema [pruefen: Verhalten je Edition/Build].'; Fields = @(
                @{ Path = 'settings.defaultApps.associationsFile'; Label = 'Standard-Apps-Datei (XML, DISM-Export)'; Type = 'path'; Pick = 'file'; Filter = 'XML-Dateien (*.xml)|*.xml' }
                @{ Path = 'settings.defaultApps.associations'; Label = 'Oder Zuordnungen (eine pro Zeile: Endung|ProgId|Anzeigename)'; Type = 'lines' }
                @{ Path = 'settings.startMenu.layoutFile'; Label = 'Startmenue-Layout (LayoutModification.json)'; Type = 'path'; Pick = 'file'; Filter = 'JSON-Dateien (*.json)|*.json' }
                @{ Path = 'settings.startMenu.taskbarLayoutFile'; Label = 'Taskleisten-Layout (LayoutModification.xml)'; Type = 'path'; Pick = 'file'; Filter = 'XML-Dateien (*.xml)|*.xml' }
            ) }
        @{ Id = 'bitpower'; Title = 'BitLocker & Energie'; Help = 'BitLocker-Vorbereitung: nur Richtlinien (Verschluesselungsstaerke, optional automatische Geraeteverschluesselung verhindern). Es wird NICHT verschluesselt und es entstehen keine Wiederherstellungsschluessel; die Verschluesselung folgt spaeter per Richtlinie/Intune mit Schluessel-Hinterlegung. Energieeinstellungen werden beim ersten Start per powercfg gesetzt (-1 = unveraendert, 0 = nie).'; Fields = @(
                @{ Path = 'settings.bitlocker.prepare'; Label = 'BitLocker vorbereiten (Richtlinien setzen)'; Type = 'bool' }
                @{ Path = 'settings.bitlocker.encryptionMethod'; Label = 'Verschluesselungsstaerke'; Type = 'enum'; Options = @('XtsAes256', 'XtsAes128') }
                @{ Path = 'settings.bitlocker.preventAutoDeviceEncryption'; Label = 'Automatische Geraeteverschluesselung verhindern'; Type = 'bool' }
                @{ Path = 'settings.power.enabled'; Label = 'Energieeinstellungen setzen'; Type = 'bool' }
                @{ Path = 'settings.power.scheme'; Label = 'Energieschema'; Type = 'enum'; Options = @('unchanged', 'balanced', 'highPerformance', 'powerSaver') }
                @{ Path = 'settings.power.monitorTimeoutMin'; Label = 'Bildschirm ausschalten nach (Minuten, -1 = unveraendert, 0 = nie)'; Type = 'int' }
                @{ Path = 'settings.power.sleepTimeoutMin'; Label = 'Standby nach (Minuten, -1 = unveraendert, 0 = nie)'; Type = 'int' }
                @{ Path = 'settings.power.hibernate'; Label = 'Ruhezustand'; Type = 'enum'; Options = @('unchanged', 'off') }
                @{ Path = 'settings.power.fastStartup'; Label = 'Schnellstart'; Type = 'enum'; Options = @('unchanged', 'off') }
                @{ Path = 'settings.power.lidCloseAction'; Label = 'Aktion beim Zuklappen (Notebook)'; Type = 'enum'; Options = @('unchanged', 'nothing', 'sleep', 'hibernate', 'shutdown') }
            ) }
        @{ Id = 'registry'; Title = 'Eigene Registry-Werte'; Help = 'Eigene Registry-Werte ins Image schreiben. HKLM nur unter SOFTWARE\ und SYSTEM\CurrentControlSet\; HKCU = Default-Benutzer (gilt fuer neue Profile). Werte werden nicht ins Log geschrieben. Keine Zugangsdaten eintragen.'; Grid = 'registry'; Fields = @() }
        @{ Id = 'oobe'; Title = 'Setup / OOBE'; Help = 'Seiten der Ersteinrichtung ueberspringen und Editionsauswahl.'; Fields = @(
                @{ Path = 'oobe.hideEula'; Label = 'Lizenzbedingungen-Seite ausblenden'; Type = 'bool' }
                @{ Path = 'oobe.hideNetwork'; Label = 'Netzwerkseite ausblenden'; Type = 'bool' }
                @{ Path = 'oobe.hideAccount'; Label = 'Konto-Seiten ausblenden'; Type = 'bool' }
                @{ Path = 'oobe.hidePrivacy'; Label = 'Datenschutzseiten ausblenden'; Type = 'bool' }
                @{ Path = 'productKey.mode'; Label = 'Edition/Schluessel (generic-pro = Pro ohne Eingabe)'; Type = 'enum'; Options = @('generic-pro', 'none') }
            ) }
        @{ Id = 'account'; Title = 'Temporaeres Konto'; Help = 'Lokales Administratorkonto fuer die Ersteinrichtung. Das Passwort wird nie gespeichert: zufaellig bei der Installation (wird einmal angezeigt) oder dort eingegeben.'; Fields = @(
                @{ Path = 'account.name'; Label = 'Kontoname'; Type = 'text' }
                @{ Path = 'account.passwordSource'; Label = 'Passwortquelle'; Type = 'enum'; Options = @('random-at-install', 'prompt-at-install') }
                @{ Path = 'account.autoLogonCount'; Label = 'Automatische Anmeldungen'; Type = 'int' }
                @{ Path = 'account.cleanup.mode'; Label = 'Aufraeumen'; Type = 'enum'; Options = @('task-on-join', 'manual-script', 'none') }
                @{ Path = 'account.cleanup.action'; Label = 'Aktion beim Aufraeumen'; Type = 'enum'; Options = @('remove', 'disable') }
            ) }
        @{ Id = 'disk'; Title = 'Datentraeger & Sicherheit'; Help = 'Die erste interne Platte (UEFI/GPT) wird geloescht. USB-/SD-Medien und die Platte mit dem Installationsmedium werden nie gewaehlt. Vor dem Loeschen erfolgt IMMER eine Sicherheitsabfrage (nicht abschaltbar).'; Fields = @(
                @{ Path = 'safety.confirmationMode'; Label = 'Bestaetigung per'; Type = 'enum'; Options = @('type-serial-suffix', 'type-word') }
                @{ Path = 'disk.efiMb'; Label = 'EFI-Partition (MB)'; Type = 'int' }
                @{ Path = 'disk.recoveryMb'; Label = 'Recovery-Partition (MB)'; Type = 'int' }
                @{ Path = 'disk.minDiskGb'; Label = 'Mindestgroesse der Zielplatte (GB)'; Type = 'int' }
            ) }
        @{ Id = 'iso'; Title = 'ISO'; Help = 'ISO-Erzeugung. Groesser als 4 GB: install.wim wird gesplittet, damit der Stick auch FAT32-tauglich ist.'; Fields = @(
                @{ Path = 'iso.label'; Label = 'Volumenbezeichnung'; Type = 'text' }
                @{ Path = 'iso.splitWim'; Label = 'install.wim splitten'; Type = 'enum'; Options = @('auto', 'always', 'never') }
                @{ Path = 'iso.splitSizeMb'; Label = 'SWM-Teilgroesse (MB)'; Type = 'int' }
                @{ Path = 'iso.recompressWim'; Label = 'install.wim nach dem Servicing neu komprimieren'; Type = 'bool' }
            ) }
        @{ Id = 'phase2'; Title = 'Domaenen-Join'; Help = 'Automatischer Beitritt zu einer Active-Directory-Domaene waehrend der Installation (manuell ein-/ausschaltbar, Standard: aus). Hier steht nur das Ziel: Domaene, OU und Namensschema. Join-Konto und Kennwort werden NIE gespeichert, sondern bei der Installation in der WinPE abgefragt (leer lassen = ohne Join fortfahren). Empfehlung: ein eigenes Konto mit dem Recht, Computerobjekte in der Ziel-OU anzulegen. Der Beitritt braucht beim ersten Start Verbindung zu einem Domaenencontroller (LAN/DHCP/DNS). Entra-Join ist per Unattend nicht moeglich und nicht umgesetzt.'; Fields = @(
                @{ Path = 'phase2.enabled'; Label = 'Domaenen-Join in der Installation aktivieren'; Type = 'bool' }
                @{ Path = 'phase2.mode'; Label = 'Art (domain = Active Directory; entra ist nicht umgesetzt)'; Type = 'enum'; Options = @('none', 'domain', 'entra') }
                @{ Path = 'phase2.domain.name'; Label = 'Domaene (DNS-Name, z. B. corp.example.com)'; Type = 'text' }
                @{ Path = 'phase2.domain.ou'; Label = 'Ziel-OU (optional, Distinguished Name)'; Type = 'text' }
                @{ Path = 'phase2.domain.computerNameMode'; Label = 'Computername'; Type = 'enum'; Options = @('windows', 'serial') }
                @{ Path = 'phase2.domain.computerNamePrefix'; Label = 'Praefix des Computernamens (nur bei serial, max. 10 Zeichen)'; Type = 'text' }
            ) }
        @{ Id = 'smoke'; Title = 'Smoke-Test (Hyper-V)'; Help = 'Nach dem Build die ISO automatisch in Hyper-V (Generation 2) testen: Wrapper-Eingaben, Installation, postsetup.status.json und Image-Einstellungen werden geprueft. Ergebnis: Bestanden, Durchgefallen oder Nicht ausgefuehrt (Exitcode 3 bei Durchgefallen). Der Test braucht ein bekanntes Passwort; deshalb wird eine Test-ISO abgeleitet, die sich NUR in Bestaetigung (Wort) und Passwort-Eingabe unterscheidet. Dauer typisch 20-60 Minuten; Voraussetzung: Windows mit Hyper-V und Administratorrechten.'; Fields = @(
                @{ Path = 'smokeTest.enabled'; Label = 'Nach dem Build automatisch in Hyper-V testen'; Type = 'bool' }
                @{ Path = 'smokeTest.required'; Label = 'Ohne verwendbares Hyper-V gilt der Build als nicht abgenommen (Exitcode 3)'; Type = 'bool' }
                @{ Path = 'smokeTest.memoryGB'; Label = 'Arbeitsspeicher der Test-VM (GB)'; Type = 'int' }
                @{ Path = 'smokeTest.diskGB'; Label = 'Festplatte der Test-VM (GB)'; Type = 'int' }
                @{ Path = 'smokeTest.cpuCount'; Label = 'Prozessoren der Test-VM'; Type = 'int' }
                @{ Path = 'smokeTest.switchName'; Label = 'Virtueller Switch (leer = ohne Netzwerk)'; Type = 'text' }
                @{ Path = 'smokeTest.installTimeoutMin'; Label = 'Zeitlimit fuer die Installation (Minuten)'; Type = 'int' }
                @{ Path = 'smokeTest.keepVm'; Label = 'Test-VM zur Analyse behalten'; Type = 'bool' }
            ) }
        @{ Id = 'apply'; Title = 'Anwenden'; Help = 'Konfiguration pruefen und ISO bauen. Test in Hyper-V (Gen 2) vor dem Einsatz auf Geraeten nicht vergessen.'; Fields = @(); Apply = $true }
    )
}

function Get-GuiGridDefinitions {
    @{
        updates = @{ ConfigPath = 'updates.items'; Columns = @(@{ Name = 'file'; Header = 'Datei (.msu/.cab)' }, @{ Name = 'kind'; Header = 'Art'; Options = @('SSU', 'LCU', 'NET', 'SafeOS', 'Other') }) }
        software = @{ ConfigPath = 'software.items'; Columns = @(
                @{ Name = 'name'; Header = 'Name' }, @{ Name = 'enabled'; Header = 'Aktiv'; Options = @('true', 'false') },
                @{ Name = 'installer'; Header = 'Installer' }, @{ Name = 'files'; Header = 'Zusatzdateien (Semikolon-getrennt)' },
                @{ Name = 'args'; Header = 'Argumente' }, @{ Name = 'type'; Header = 'Typ'; Options = @('exe', 'msi', 'ps1', 'cmd') },
                @{ Name = 'successCodes'; Header = 'Erfolgscodes (Komma)' }, @{ Name = 'detectService'; Header = 'Dienst zur Pruefung' },
                @{ Name = 'timeoutMin'; Header = 'Timeout (min)' }, @{ Name = 'deleteStaging'; Header = 'Dateien danach loeschen'; Options = @('true', 'false') }) }
        registry = @{ ConfigPath = 'settings.registry'; Columns = @(@{ Name = 'hive'; Header = 'Hive'; Options = @('HKLM', 'HKCU') }, @{ Name = 'path'; Header = 'Pfad'}, @{ Name = 'name'; Header = 'Name' }, @{ Name = 'type'; Header = 'Typ'; Options = @('DWord', 'QWord', 'String', 'ExpandString') }, @{ Name = 'value'; Header = 'Wert' }) }
        drivers = @{ ConfigPath = 'drivers.models'; Columns = @(@{ Name = 'id'; Header = 'Modell-ID' }, @{ Name = 'match'; Header = 'Erkennung (Komma-getrennt)' }, @{ Name = 'path'; Header = 'Ordner' }, @{ Name = 'dellSystemId'; Header = 'Dell-System-ID' }, @{ Name = 'scope'; Header = 'Umfang'; Options = @('', 'essential', 'all') }) }
    }
}

function ConvertTo-GridRows {
    # Konfig-Array -> einfache Zeilen (Hashtables mit Textwerten)
    param([string]$Grid, $Items)
    $rows = @()
    foreach ($it in @($Items)) {
        if ($null -eq $it) { continue }   # Get-ByPath liefert fuer leere Arrays $null (Pipeline-Entpacken) -> @($null) hat ein Null-Element
        if ($Grid -eq 'drivers') { $rows += @{ id = [string]$it.id; match = (@($it.match) -join ', '); path = [string]$it.path; dellSystemId = $(if ($it.Contains('dellSystemId')) { [string]$it['dellSystemId'] } else { '' }); scope = $(if ($it.Contains('scope')) { [string]$it['scope'] } else { '' }) } }
        elseif ($Grid -eq 'registry') { $rows += @{ hive = [string]$it.hive; path = [string]$it.path; name = [string]$it.name; type = [string]$it.type; value = [string]$it.value } }
        elseif ($Grid -eq 'software') {
            $rows += @{
                name = [string]$it.name; enabled = ([string]([bool]$it.enabled)).ToLower(); installer = [string]$it.installer; files = (@($it.files) -join '; ')
                args = [string]$it.args; type = [string]$it.type; successCodes = (@($it.successCodes) -join ', '); detectService = [string]$it.detectService
                timeoutMin = [string]$it.timeoutMin; deleteStaging = ([string]([bool]$it.deleteStagingAfterInstall)).ToLower()
            }
        }
        else { $rows += @{ file = [string]$it.file; kind = [string]$it.kind } }
    }
    , $rows
}

function ConvertFrom-GridRows {
    param([string]$Grid, $Rows)
    $out = @()
    foreach ($r in @($Rows)) {
        if ($null -eq $r) { continue }
        if ($Grid -eq 'drivers') {
            if (-not $r.id -and -not $r.path) { continue }
            $m = [ordered]@{ id = ([string]$r.id).Trim(); match = @(([string]$r.match -split ',') | ForEach-Object { $_.Trim() } | Where-Object { $_ }); path = ([string]$r.path).Trim() }
            if (([string]$r.dellSystemId).Trim()) { $m['dellSystemId'] = ([string]$r.dellSystemId).Trim().ToUpper() }
            if (([string]$r.scope).Trim()) { $m['scope'] = ([string]$r.scope).Trim() }
            $out += $m
        }
        elseif ($Grid -eq 'registry') {
            if (-not $r.path -and -not $r.name) { continue }
            $out += [ordered]@{ hive = ([string]$r.hive).Trim().ToUpper(); path = ([string]$r.path).Trim(); name = ([string]$r.name).Trim(); type = ([string]$r.type).Trim(); value = ([string]$r.value) }
        }
        elseif ($Grid -eq 'software') {
            if (-not $r.name -and -not $r.installer) { continue }
            $codes = @(([string]$r.successCodes -split ',') | ForEach-Object { $_.Trim() } | Where-Object { $_ } | ForEach-Object { $x = 0; if ([int]::TryParse($_, [ref]$x)) { $x } else { $_ } })
            if ($codes.Count -eq 0) { $codes = @(0, 3010, 1641) }
            $tm = 15; if (-not [int]::TryParse(([string]$r.timeoutMin).Trim(), [ref]$tm)) { $tm = ([string]$r.timeoutMin).Trim() }
            if (-not ([string]$r.timeoutMin).Trim()) { $tm = 15 }
            $out += [ordered]@{
                name = ([string]$r.name).Trim(); enabled = (([string]$r.enabled).Trim() -ne 'false'); installer = ([string]$r.installer).Trim()
                files = @(([string]$r.files -split ';') | ForEach-Object { $_.Trim() } | Where-Object { $_ }); args = ([string]$r.args).Trim()
                type = ([string]$r.type).Trim(); successCodes = $codes; detectService = ([string]$r.detectService).Trim(); timeoutMin = $tm
                deleteStagingAfterInstall = (([string]$r.deleteStaging).Trim() -ne 'false')
            }
        }
        else {
            if (-not $r.file) { continue }
            $out += [ordered]@{ file = ([string]$r.file).Trim(); kind = ([string]$r.kind).Trim() }
        }
    }
    , $out
}
